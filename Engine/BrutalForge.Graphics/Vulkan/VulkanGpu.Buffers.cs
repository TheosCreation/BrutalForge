using Brutal;
using Brutal.VulkanApi;

namespace BrutalForge.Graphics.Vulkan;

/// <summary>
/// An OpenGL-style buffer: its current storage (an allocation in host-visible memory) and what has used it. Updates
/// never change data the GPU may still read: idle storage is written directly; busy storage of a small or frequently
/// updated buffer is replaced by a new copy (renaming, from a CPU shadow); other busy buffers are updated by a GPU copy
/// recorded in order.
/// </summary>
internal sealed class BufferObject
{
    public Allocation Storage;
    public bool HasStorage => !Storage.IsNull;
    public long Size;
    public BufferUsageHint Usage = BufferUsageHint.StaticDraw;
    /// <summary>Serial of the last submission that used (or copied into) the storage.</summary>
    public ulong LastUse;
    /// <summary>Written by the GPU (storage buffer, pixel pack, copies): no CPU shadow can stand in for its contents.</summary>
    public bool GpuWritten;
    public byte[]? Shadow;
    /// <summary>Partial updates or non-invalidating maps showed the buffer needs a CPU shadow; until then a buffer respecified
    /// whole (<see cref="VulkanGpu.BufferData"/>) is copied once, not twice.</summary>
    public bool ShadowWanted;
    /// <summary>Texel buffer views by format, for the current storage.</summary>
    public Dictionary<VkFormat, VkBufferView> Views = [];
    /// <summary>A write mapping (<see cref="VulkanGpu.MapBufferRange"/>): CPU memory applied at unmap.</summary>
    public (long Offset, byte[] Data, bool Write)? Mapping;
    /// <summary>Storage this buffer used before (same capacity), with its views (made for <c>Size</c> bytes): reused once the
    /// GPU has finished the work up to <c>Serial</c>, so buffers updated every frame cycle through a few allocations instead of
    /// making new ones.</summary>
    public List<(Allocation Storage, Dictionary<VkFormat, VkBufferView> Views, long Size, ulong Serial)>? Spares;

    public void DestroyViews(VulkanGpu gpu) => DestroyViews(gpu, Views);

    private static void DestroyViews(VulkanGpu gpu, Dictionary<VkFormat, VkBufferView> views)
    {
        foreach (var view in views.Values)
        {
            var copy = view;
            gpu.Defer(() =>
            {
                gpu.Device.DestroyBufferView(copy, null);
                gpu.DescriptorGeneration++;
            });
        }
        views.Clear();
    }

    /// <summary>Frees the spare storage (the size changed, or the buffer is deleted).</summary>
    public void ReleaseSpares(VulkanGpu gpu)
    {
        if (Spares == null)
            return;
        foreach (var spare in Spares)
        {
            DestroyViews(gpu, spare.Views);
            gpu.FreeLater(spare.Storage);
        }
        Spares.Clear();
    }
}

/// <summary>Vertex input: attribute formats with the buffers they read, and the index buffer.</summary>
internal sealed class VertexArrayObject
{
    public struct Attribute
    {
        public bool Enabled;
        public int Count;
        public PixelType Type;
        public AttributeScaling Scaling;
        public int Stride;
        public long Offset;
        public uint Buffer;
        public uint Divisor;
    }
    public readonly Attribute[] Attributes = new Attribute[16];
    public uint IndexBuffer;
}

internal sealed unsafe partial class VulkanGpu
{
    // ---- Objects ----

    public override GpuBuffer GenBuffer() => new(Buffers.Add(new BufferObject()));

    public override void DeleteBuffer(GpuBuffer buffer)
    {
        if (Buffers[buffer.Id] is not { } item)
            return;
        item.DestroyViews(this);
        item.ReleaseSpares(this);
        FreeLater(item.Storage);
        Buffers.Remove(buffer.Id);
        foreach (var key in boundBuffers.Where(pair => pair.Value == buffer.Id).Select(pair => pair.Key).ToArray())
            boundBuffers[key] = 0;
    }

    public override void BindBuffer(BufferTarget target, GpuBuffer buffer)
    {
        if (target == BufferTarget.Index)
        {
            if (VertexArrays[CurrentVertexArray] is { } vertexArray)
                vertexArray.IndexBuffer = buffer.Id;
            return;
        }
        boundBuffers[target] = buffer.Id;
    }

    public override void BindBufferRange(BufferTarget target, uint index, GpuBuffer buffer, nint offset, nint size)
    {
        boundBuffers[target] = buffer.Id;
        if (index >= IndexedBindings)
            return;
        if (target == BufferTarget.Uniform)
            UniformBindings[index] = (buffer.Id, offset, size);
        else if (target is BufferTarget.Storage or BufferTarget.AtomicCounter)
            StorageBindings[index] = (buffer.Id, offset, size);
    }

    private BufferObject? Bound(BufferTarget target) => Buffers[BoundBuffer(target)];

    // ---- Data ----

    /// <summary>Buffers a CPU shadow can stand in for: not GPU-written, and small or updated often.</summary>
    private static bool ShadowFits(BufferObject buffer) => !buffer.GpuWritten
        && (buffer.Usage is BufferUsageHint.StreamDraw or BufferUsageHint.DynamicDraw or BufferUsageHint.StreamCopy or BufferUsageHint.DynamicCopy
            || buffer.Size <= 256 << 10);

    private static bool KeepsShadow(BufferObject buffer) => buffer.ShadowWanted && ShadowFits(buffer);

    /// <summary>Gives <paramref name="buffer"/> a CPU shadow from its storage, waiting for the GPU's work on it first (once
    /// per buffer: later updates keep the shadow).</summary>
    private void WantShadow(BufferObject buffer)
    {
        buffer.ShadowWanted = true;
        if (buffer.Shadow != null || !ShadowFits(buffer) || buffer.Storage.IsNull)
            return;
        WaitForBuffer(buffer);
        buffer.Shadow = new byte[buffer.Storage.Size];
        new ReadOnlySpan<byte>(buffer.Storage.Mapped, (int)buffer.Size).CopyTo(buffer.Shadow);
    }

    /// <summary>
    /// The storage a buffer of <paramref name="size"/> bytes gets: buffers respecified often (<paramref name="dynamic"/>, such
    /// as UI vertices whose size changes every frame) round up to a power of two, so their storage and spares keep fitting.
    /// </summary>
    private static long Capacity(long size, bool dynamic)
    {
        if (size <= 0)
            return 0;
        if (!dynamic)
            return Math.Max(16, (size + 15) & ~15L);
        var capacity = 256L;
        while (capacity < size)
            capacity <<= 1;
        return capacity;
    }

    private static bool Dynamic(BufferUsageHint usage) => usage is BufferUsageHint.StreamDraw or BufferUsageHint.DynamicDraw
        or BufferUsageHint.StreamCopy or BufferUsageHint.DynamicCopy;

    /// <summary>
    /// Gives <paramref name="buffer"/> storage of <paramref name="capacity"/> bytes the GPU is not using, for
    /// <paramref name="size"/> bytes of data, keeping the old storage (and its views) for the work that still reads it: a spare
    /// from earlier renames when one is idle, else new memory. Buffers the CPU reads back (<paramref name="cached"/>: pixel
    /// pack, readback) live in cached memory.
    /// </summary>
    private void ReplaceStorage(BufferObject buffer, long size, long capacity, BufferMemory kind)
    {
        var old = buffer.Storage;
        var viewsKept = false;
        if (!old.IsNull && old.Size == capacity && old.Block!.Kind == kind && !old.Block.Dedicated && (buffer.Spares?.Count ?? 0) < 8)
        {
            (buffer.Spares ??= []).Add((old, buffer.Views, buffer.Size, RecordingSerial));
            viewsKept = true;
        }
        else
        {
            buffer.DestroyViews(this);
            FreeLater(old);
            if (old.IsNull || old.Size != capacity || old.Block!.Kind != kind)
                buffer.ReleaseSpares(this);
        }
        buffer.LastUse = 0;
        if (buffer.Spares is { Count: > 0 } spares)
            for (var i = 0; i < spares.Count; i++)
                if (spares[i].Serial <= completedSerial && spares[i].Storage.Size == capacity && spares[i].Storage.Block!.Kind == kind)
                {
                    (buffer.Storage, buffer.Views) = (spares[i].Storage, spares[i].Views);
                    // Views cover the size they were made for.
                    if (spares[i].Size != size)
                        buffer.DestroyViews(this);
                    spares.RemoveAt(i);
                    return;
                }
        if (viewsKept)
            buffer.Views = [];
        buffer.Storage = capacity > 0 ? AllocateBuffer(capacity, kind) : default;
    }

    public override void BufferData(BufferTarget target, nint size, void* data, BufferUsageHint usage)
    {
        if (Bound(target) is not { } buffer)
            return;
        // New storage (OpenGL's orphaning) unless the GPU is done with the current one: what the GPU still reads keeps the
        // old storage until it is done.
        var kind = usage is BufferUsageHint.StreamRead or BufferUsageHint.StaticRead or BufferUsageHint.DynamicRead ? BufferMemory.Cached
            : BufferMemory.Device;
        var capacity = Capacity(size, Dynamic(usage));
        if (buffer.LastUse > completedSerial || buffer.Storage.IsNull || buffer.Storage.Size != capacity || buffer.Storage.Block!.Kind != kind)
            ReplaceStorage(buffer, size, capacity, kind);
        else if (buffer.Size != size)
            buffer.DestroyViews(this);
        buffer.Size = size;
        buffer.Usage = usage;
        buffer.GpuWritten = false;
        // The shadow may be longer than the data (it is reused while it fits).
        buffer.Shadow = !KeepsShadow(buffer) ? null : buffer.Shadow?.Length >= size ? buffer.Shadow : new byte[capacity];
        if (buffer.Storage.IsNull)
            return;
        if (data != null)
        {
            if (Dynamic(usage) && size >= StagedUploadSize && StagesUploads(buffer))
                StageUpload(buffer, data, size);
            else
                Buffer.MemoryCopy(data, buffer.Storage.Mapped, size, size);
            if (buffer.Shadow != null)
                new ReadOnlySpan<byte>(data, (int)size).CopyTo(buffer.Shadow);
        }
        else
        {
            new Span<byte>(buffer.Storage.Mapped, (int)Math.Min(size, int.MaxValue)).Clear();
            buffer.Shadow?.AsSpan(0, (int)size).Clear();
        }
    }

    /// <summary>Smallest respecified buffer sent through <see cref="StageUpload"/>.</summary>
    private const long StagedUploadSize = 64 << 10;

    /// <summary>
    /// Whether the buffer's memory is video memory the CPU writes across PCIe (desktop GPUs with resizable BAR). There,
    /// buffers respecified often are written into system memory and copied by the GPU before the submission's draws: the
    /// CPU writes system memory faster, and the passes still read video memory (reading system memory instead doubled the
    /// GPU time of a level drawing animated foliage several times a frame). <c>BRUTALFORGE_VULKAN_HOST_BUFFERS=0</c> writes
    /// them directly; <c>=1</c> puts every buffer in system memory.
    /// </summary>
    private bool StagesUploads(BufferObject buffer) => HostBuffers != "0" && !OperatingSystem.IsAndroid() && !buffer.Storage.IsNull
        && buffer.Storage.Block!.Kind == BufferMemory.Device
        && (memoryProperties.MemoryTypes[buffer.Storage.Block.MemoryType].PropertyFlags & VkMemoryPropertyFlags.DeviceLocalBit) != 0;

    /// <summary>Copies <paramref name="size"/> bytes into the buffer through system memory and a GPU copy that runs before
    /// this submission's main commands. The storage is new or idle: nothing recorded so far reads it.</summary>
    private void StageUpload(BufferObject buffer, void* data, long size)
    {
        var staging = AllocateBuffer(size, BufferMemory.Host);
        FreeLater(staging);
        Buffer.MemoryCopy(data, staging.Mapped, size, size);
        var region = new VkBufferCopy { SrcOffset = new ByteSize64((ulong)staging.Offset), DstOffset = new ByteSize64((ulong)buffer.Storage.Offset), Size = new ByteSize64((ulong)size) };
        UploadCommands.CopyBuffer(staging.Buffer, buffer.Storage.Buffer, new ReadOnlySpan<VkBufferCopy>(&region, 1));
        buffer.LastUse = RecordingSerial;
    }

    public override void BufferSubData(BufferTarget target, nint offset, nint size, void* data)
    {
        if (Bound(target) is { } buffer)
            WriteBuffer(buffer, offset, new ReadOnlySpan<byte>(data, (int)size));
    }

    /// <summary>Writes <paramref name="data"/> into a buffer at <paramref name="offset"/>, in recording order.</summary>
    internal void WriteBuffer(BufferObject buffer, long offset, ReadOnlySpan<byte> data)
    {
        if (data.IsEmpty || buffer.Storage.IsNull || offset + data.Length > buffer.Size)
            return;
        if (buffer.LastUse <= completedSerial)
        {
            // Idle storage holds the current contents: the shadow (once wanted) starts from it.
            if (buffer.ShadowWanted && buffer.Shadow == null)
                WantShadow(buffer);
            data.CopyTo(new Span<byte>(buffer.Storage.Mapped + offset, data.Length));
            if (buffer.Shadow != null)
                data.CopyTo(buffer.Shadow.AsSpan((int)offset));
            return;
        }
        // The first partial update of a busy buffer is a GPU copy; a buffer updated that way again gets a shadow (waiting once)
        // and renames from then on.
        if (buffer.Shadow == null && ShadowFits(buffer))
        {
            if (buffer.ShadowWanted)
            {
                // Waits for the GPU, which leaves the storage idle: written directly.
                WantShadow(buffer);
                WriteBuffer(buffer, offset, data);
                return;
            }
            buffer.ShadowWanted = true;
        }
        if (buffer.Shadow != null)
        {
            // Renaming: a fresh copy holds the update; the old storage stays with the work that reads it.
            data.CopyTo(buffer.Shadow.AsSpan((int)offset));
            ReplaceStorage(buffer, buffer.Size, buffer.Storage.Size, buffer.Storage.Block!.Kind);
            buffer.Shadow.AsSpan(0, (int)buffer.Size).CopyTo(new Span<byte>(buffer.Storage.Mapped, (int)buffer.Size));
            return;
        }
        // A GPU copy from staging, ordered after what earlier submissions (or this one, so far) did with the buffer.
        var staging = Transient(data.Length);
        data.CopyTo(new Span<byte>(staging.Mapped, data.Length));
        var region = new VkBufferCopy { SrcOffset = new ByteSize64((ulong)staging.Offset), DstOffset = new ByteSize64((ulong)(buffer.Storage.Offset + offset)), Size = new ByteSize64((ulong)data.Length) };
        if (buffer.LastUse == RecordingSerial)
        {
            StatUploadsInPass++;
            var commandBuffer = OutsidePass();
            commandBuffer.CopyBuffer(staging.Buffer, buffer.Storage.Buffer, new ReadOnlySpan<VkBufferCopy>(&region, 1));
            FullBarrier(commandBuffer);
        }
        else
            UploadCommands.CopyBuffer(staging.Buffer, buffer.Storage.Buffer, new ReadOnlySpan<VkBufferCopy>(&region, 1));
        buffer.LastUse = RecordingSerial;
    }

    /// <summary>Waits until the GPU is done with <paramref name="buffer"/>, so its memory can be read.</summary>
    private void WaitForBuffer(BufferObject buffer)
    {
        if (buffer.LastUse > completedSerial)
            WaitFor(buffer.LastUse);
    }

    public override void GetBufferSubData(BufferTarget target, nint offset, nint size, void* data)
    {
        if (Bound(target) is not { } buffer || buffer.Storage.IsNull)
            return;
        WaitForBuffer(buffer);
        Buffer.MemoryCopy(buffer.Storage.Mapped + offset, data, size, Math.Min(size, buffer.Size - offset));
    }

    public override void* MapBufferRange(BufferTarget target, nint offset, nint length, MapAccess access)
    {
        if (Bound(target) is not { } buffer || buffer.Storage.IsNull)
            return null;
        var data = new byte[length];
        if ((access & MapAccess.Read) != 0)
        {
            WaitForBuffer(buffer);
            new ReadOnlySpan<byte>(buffer.Storage.Mapped + offset, (int)length).CopyTo(data);
        }
        else if ((access & (MapAccess.InvalidateRange | MapAccess.InvalidateBuffer)) == 0)
        {
            // The mapping keeps what it does not write: it starts from the buffer's contents.
            if (buffer.Shadow == null)
                WantShadow(buffer);
            if (buffer.Shadow != null)
                buffer.Shadow.AsSpan((int)offset, (int)length).CopyTo(data);
        }
        buffer.Mapping = (offset, data, (access & MapAccess.Write) != 0);
        mappedPins[buffer] = System.Runtime.InteropServices.GCHandle.Alloc(data, System.Runtime.InteropServices.GCHandleType.Pinned);
        return (void*)mappedPins[buffer].AddrOfPinnedObject();
    }

    private readonly Dictionary<BufferObject, System.Runtime.InteropServices.GCHandle> mappedPins = [];

    public override bool UnmapBuffer(BufferTarget target)
    {
        if (Bound(target) is not { Mapping: { } mapping } buffer)
            return false;
        buffer.Mapping = null;
        if (mappedPins.Remove(buffer, out var pin))
            pin.Free();
        if (mapping.Write)
            WriteBuffer(buffer, mapping.Offset, mapping.Data);
        return true;
    }

    public override void CopyBufferSubData(BufferTarget readTarget, BufferTarget writeTarget, nint readOffset, nint writeOffset, nint size)
    {
        if (Bound(readTarget) is not { } source || Bound(writeTarget) is not { } destination || source.Storage.IsNull || destination.Storage.IsNull)
            return;
        var commandBuffer = OutsidePass();
        var region = new VkBufferCopy
        {
            SrcOffset = new ByteSize64((ulong)(source.Storage.Offset + readOffset)),
            DstOffset = new ByteSize64((ulong)(destination.Storage.Offset + writeOffset)),
            Size = new ByteSize64((ulong)size)
        };
        commandBuffer.CopyBuffer(source.Storage.Buffer, destination.Storage.Buffer, new ReadOnlySpan<VkBufferCopy>(&region, 1));
        FullBarrier(commandBuffer);
        MarkWritten(destination);
        source.LastUse = RecordingSerial;
    }

    /// <summary>The GPU writes this buffer: CPU shadows no longer describe it.</summary>
    internal void MarkWritten(BufferObject buffer)
    {
        buffer.GpuWritten = true;
        buffer.Shadow = null;
        buffer.LastUse = RecordingSerial;
    }

    /// <summary>A texel buffer view of the buffer's storage.</summary>
    internal VkBufferView TexelView(BufferObject buffer, VkFormat format)
    {
        if (buffer.Views.TryGetValue(format, out var view))
            return view;
        var elementSize = format switch
        {
            VkFormat.R32G32B32A32SFloat or VkFormat.R32G32B32A32UInt or VkFormat.R32G32B32A32SInt => 16,
            VkFormat.R16G16B16A16SFloat or VkFormat.R32G32SFloat or VkFormat.R32G32UInt => 8,
            VkFormat.R8UNorm or VkFormat.R8UInt => 1,
            VkFormat.R16SFloat or VkFormat.R8G8UNorm => 2,
            _ => 4
        };
        var elements = Math.Min(buffer.Size / elementSize, Properties.Limits.MaxTexelBufferElements);
        var info = new VkBufferViewCreateInfo
        {
            Buffer = buffer.Storage.Buffer,
            Format = format,
            Offset = new ByteSize64((ulong)buffer.Storage.Offset),
            Range = new ByteSize64((ulong)(elements * elementSize))
        };
        return buffer.Views[format] = Device.CreateBufferView(in info, null);
    }

    // ---- Vertex arrays ----

    public override GpuVertexArray GenVertexArray() => new(VertexArrays.Add(new VertexArrayObject()));
    public override void DeleteVertexArray(GpuVertexArray vertexArray)
    {
        VertexArrays.Remove(vertexArray.Id);
        if (CurrentVertexArray == vertexArray.Id)
            CurrentVertexArray = 0;
    }
    public override void BindVertexArray(GpuVertexArray vertexArray) => CurrentVertexArray = VertexArrays[vertexArray.Id] != null ? vertexArray.Id : 0;

    public override void VertexAttribPointer(uint location, int count, PixelType type, AttributeScaling scaling, int stride, nint offset)
    {
        if (location >= 16 || VertexArrays[CurrentVertexArray] is not { } vertexArray)
            return;
        ref var attribute = ref vertexArray.Attributes[location];
        attribute.Count = count;
        attribute.Type = type;
        attribute.Scaling = scaling;
        attribute.Stride = stride != 0 ? stride : count * TypeSize(type);
        attribute.Offset = offset;
        attribute.Buffer = BoundBuffer(BufferTarget.Vertex);
    }

    internal static int TypeSize(PixelType type) => type switch
    {
        PixelType.Byte or PixelType.UnsignedByte => 1,
        PixelType.Short or PixelType.UnsignedShort or PixelType.HalfFloat => 2,
        _ => 4
    };

    public override void EnableVertexAttribArray(uint location, bool enable)
    {
        if (location < 16 && VertexArrays[CurrentVertexArray] is { } vertexArray)
            vertexArray.Attributes[location].Enabled = enable;
    }

    public override void VertexAttribDivisor(uint location, uint divisor)
    {
        if (location < 16 && VertexArrays[CurrentVertexArray] is { } vertexArray)
            vertexArray.Attributes[location].Divisor = divisor;
    }
}
