using System.Runtime.Versioning;
using System.Runtime.InteropServices;
using BrutalForge.Graphics.Vulkan;
using Vortice.Direct3D12;

namespace BrutalForge.Graphics.D3D12;

/// <summary>
/// An OpenGL-style buffer: a buffer resource in GPU memory, written by copies from upload memory recorded in order (so an
/// update never changes what earlier draws read). Buffers the CPU reads back live in cached CPU memory instead
/// (<see cref="Cached"/>), read directly once the GPU is done with them.
/// </summary>
[SupportedOSPlatform("windows")]
internal sealed unsafe class D3D12Buffer
{
    public ID3D12Resource? Resource;
    public ulong GpuAddress;
    public long Capacity, Size;
    public BufferUsageHint Usage = BufferUsageHint.StaticDraw;
    public ResourceStates State = ResourceStates.Common;
    /// <summary>In CPU memory (pixel pack and readback buffers), mapped at <see cref="Mapped"/>.</summary>
    public bool Cached;
    public byte* Mapped;
    /// <summary>Serial of the last submission that used (or copied into) the buffer.</summary>
    public ulong LastUse;
    /// <summary>Written by the GPU (storage buffer, pixel pack, copies): no CPU shadow can stand in for its contents.</summary>
    public bool GpuWritten;
    /// <summary>A CPU copy of the contents, kept only for buffers that are read back (see <see cref="ShadowWanted"/>).</summary>
    public byte[]? Shadow;
    /// <summary>Mapped without invalidating, or read as pixel-unpack data: keeping <see cref="Shadow"/> saves a GPU wait.</summary>
    public bool ShadowWanted;
    /// <summary>A write mapping (<see cref="D3D12Gpu.MapBufferRange"/>): CPU memory applied at unmap.</summary>
    public (long Offset, byte[] Data, bool Write, GCHandle Pin)? Mapping;
    /// <summary>Changes whenever <see cref="Resource"/> is replaced: identifies it in cached descriptor tables.</summary>
    public long ResourceId;
    public bool HasStorage => Resource != null;

    public void Destroy(D3D12Gpu gpu)
    {
        gpu.DisposeLater(Resource);
        Resource = null;
        Mapped = null;
        GpuAddress = 0;
    }
}

[SupportedOSPlatform("windows")]
internal sealed unsafe partial class D3D12Gpu
{
    private static long nextResourceId = 1;
    internal static long NewResourceId() => nextResourceId++;

    // ---- Resource states ----

    /// <summary>Transitions waiting for the next flush; one per resource and subresource (a later change replaces the target state).</summary>
    private readonly List<(ID3D12Resource Resource, uint Subresource, ResourceStates Before, ResourceStates After)> pendingBarriers = [];

    private void Transition(ID3D12Resource resource, ResourceStates before, ResourceStates after, uint subresource)
    {
        for (var i = 0; i < pendingBarriers.Count; i++)
        {
            var pending = pendingBarriers[i];
            if (!ReferenceEquals(pending.Resource, resource) || pending.Subresource != subresource)
                continue;
            if (pending.Before == after)
                pendingBarriers.RemoveAt(i);
            else
                pendingBarriers[i] = pending with { After = after };
            return;
        }
        pendingBarriers.Add((resource, subresource, before, after));
    }
    /// <summary>Storage was written by shaders since the last UAV barrier.</summary>
    private bool storageWritten;

    /// <summary>Whether a resource in <paramref name="current"/> may be used as <paramref name="wanted"/> without a barrier.</summary>
    private static bool Satisfies(ResourceStates current, ResourceStates wanted)
    {
        if (current == wanted)
            return true;
        const ResourceStates reads = ResourceStates.GenericRead | ResourceStates.DepthRead;
        // Read states combine: a resource in several read states serves each of them.
        return (wanted & ~reads) == 0 && (current & ~reads) == 0 && (current & wanted) == wanted && wanted != 0;
    }

    /// <summary>Records (for the next flush) the barrier that puts <paramref name="buffer"/> in <paramref name="state"/>.</summary>
    internal void Require(D3D12Buffer buffer, ResourceStates state)
    {
        if (buffer.Resource == null || buffer.Cached)
            return;
        if (Satisfies(buffer.State, state))
            return;
        // Read states are entered all at once, so later reads of another kind need no barrier.
        var target = (state & ~(ResourceStates.GenericRead)) == 0 ? ResourceStates.GenericRead : state;
        Transition(buffer.Resource, buffer.State, target, uint.MaxValue);
        buffer.State = target;
    }

    /// <summary>Records the barriers that put subresources of <paramref name="texture"/> in <paramref name="state"/>: one level
    /// (or all with -1) of one layer (or all with -1).</summary>
    internal void Require(D3D12Texture texture, ResourceStates state, int level = -1, int layer = -1)
    {
        if (texture.Resource == null)
            return;
        var states = texture.States;
        int firstLevel = level < 0 ? 0 : level, levelCount = level < 0 ? texture.Levels : 1;
        int firstLayer = layer < 0 ? 0 : layer, layerCount = layer < 0 ? texture.Layers : 1;
        // The whole resource in one barrier when every subresource is in the same state.
        if (levelCount == texture.Levels && layerCount == texture.Layers)
        {
            var same = true;
            for (var i = 1; i < states.Length && same; i++)
                same = states[i] == states[0];
            if (same)
            {
                if (!Satisfies(states[0], state))
                {
                    Transition(texture.Resource, states[0], state, uint.MaxValue);
                    Array.Fill(states, state);
                }
                return;
            }
        }
        var planes = states.Length / (texture.Levels * texture.Layers);
        for (var plane = 0; plane < planes; plane++)
            for (var l = firstLayer; l < firstLayer + layerCount; l++)
                for (var m = firstLevel; m < firstLevel + levelCount; m++)
                {
                    var index = m + l * texture.Levels + plane * texture.Levels * texture.Layers;
                    if (Satisfies(states[index], state))
                        continue;
                    Transition(texture.Resource, states[index], state, (uint)index);
                    states[index] = state;
                }
    }

    /// <summary>Records the barriers asked for so far; with <see cref="storageWritten"/>, a UAV barrier for all resources first.</summary>
    internal void FlushBarriers()
    {
        var count = pendingBarriers.Count + (storageWritten ? 1 : 0);
        if (count == 0)
            return;
        var barriers = new ResourceBarrier[count];
        var at = 0;
        if (storageWritten)
            barriers[at++] = new ResourceBarrier(new ResourceUnorderedAccessViewBarrier(null));
        storageWritten = false;
        foreach (var (resource, subresource, before, after) in pendingBarriers)
            barriers[at++] = ResourceBarrier.BarrierTransition(resource, before, after, subresource);
        StatBarriers += count;
        Commands.ResourceBarrier(barriers);
        pendingBarriers.Clear();
    }

    // ---- Objects ----

    public override GpuBuffer GenBuffer() => new(Buffers.Add(new D3D12Buffer()));

    public override void DeleteBuffer(GpuBuffer buffer)
    {
        if (Buffers[buffer.Id] is not { } item)
            return;
        item.Destroy(this);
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

    private D3D12Buffer? Bound(BufferTarget target) => Buffers[BoundBuffer(target)];

    // ---- Data ----

    // Most buffers are only ever written, and a shadow would copy every upload twice (posed vertices each frame): one is kept
    // only once the buffer has been read back.
    private static bool KeepsShadow(D3D12Buffer buffer) => buffer.ShadowWanted && !buffer.GpuWritten && !buffer.Cached;

    /// <summary>Starts keeping a CPU copy of <paramref name="buffer"/> after a read that had to wait for the GPU.</summary>
    internal void WantShadow(D3D12Buffer buffer)
    {
        if (buffer.ShadowWanted)
            return;
        buffer.ShadowWanted = true;
        if (!KeepsShadow(buffer) || buffer.Size <= 0 || buffer.Size > int.MaxValue)
            return;
        var shadow = new byte[buffer.Size];
        fixed (byte* pointer = shadow)
            ReadStorage(buffer, 0, buffer.Size, pointer);
        buffer.Shadow = shadow;
    }

    /// <summary>Storage for <paramref name="size"/> bytes: buffers respecified often round up to a power of two, so their
    /// storage keeps fitting as the size changes.</summary>
    private static long Capacity(long size, bool dynamic)
    {
        if (size <= 0)
            return 0;
        if (!dynamic)
            return Math.Max(256, (size + 255) & ~255L);
        var capacity = 256L;
        while (capacity < size)
            capacity <<= 1;
        return capacity;
    }

    private static bool Dynamic(BufferUsageHint usage) => usage is BufferUsageHint.StreamDraw or BufferUsageHint.DynamicDraw
        or BufferUsageHint.StreamCopy or BufferUsageHint.DynamicCopy;

    private void CreateStorage(D3D12Buffer buffer, long capacity, bool cached)
    {
        buffer.Destroy(this);
        buffer.Capacity = capacity;
        buffer.Cached = cached;
        buffer.ResourceId = NewResourceId();
        buffer.LastUse = 0;
        if (capacity <= 0)
            return;
        var description = ResourceDescription.Buffer((ulong)capacity, cached ? ResourceFlags.None : ResourceFlags.AllowUnorderedAccess);
        if (cached)
        {
            // Cached CPU memory: the CPU reads it quickly once the GPU has written it.
            var properties = new HeapProperties(CpuPageProperty.WriteBack, MemoryPool.L0);
            buffer.Resource = Device.CreateCommittedResource(properties, HeapFlags.None, description, ResourceStates.Common);
            void* pointer;
            buffer.Resource.Map(0, null, &pointer).CheckError();
            buffer.Mapped = (byte*)pointer;
        }
        else
            buffer.Resource = Device.CreateCommittedResource(HeapType.Default, HeapFlags.None, description, ResourceStates.Common);
        buffer.State = ResourceStates.Common;
        buffer.GpuAddress = buffer.Resource.GPUVirtualAddress;
    }

    public override void BufferData(BufferTarget target, nint size, void* data, BufferUsageHint usage)
    {
        if (Bound(target) is not { } buffer)
            return;
        var cached = usage is BufferUsageHint.StreamRead or BufferUsageHint.StaticRead or BufferUsageHint.DynamicRead;
        var dynamic = Dynamic(usage);
        var capacity = Capacity(size, dynamic);
        // Dynamic buffers keep larger storage (a buffer respecified with differing sizes in one frame, such as UI draw lists,
        // would otherwise get new storage each time), unless it is far too big.
        var fits = buffer.Capacity == capacity || dynamic && buffer.Capacity > capacity && (buffer.Capacity <= 1 << 20 || buffer.Capacity <= capacity * 8);
        // Cached storage the GPU may still use is replaced (the CPU writes it directly); GPU storage is written in order.
        if (buffer.Resource == null || !fits || buffer.Cached != cached || cached && buffer.LastUse > completedSerial)
            CreateStorage(buffer, capacity, cached);
        buffer.Size = size;
        buffer.Usage = usage;
        buffer.GpuWritten = false;
        buffer.Shadow = !KeepsShadow(buffer) ? null : buffer.Shadow?.Length >= size ? buffer.Shadow : new byte[capacity];
        if (buffer.Resource == null)
            return;
        if (data != null)
        {
            WriteStorage(buffer, 0, new ReadOnlySpan<byte>(data, (int)size));
            if (buffer.Shadow != null)
                new ReadOnlySpan<byte>(data, (int)size).CopyTo(buffer.Shadow);
        }
        else
        {
            // OpenGL leaves new storage undefined; zeros keep readers deterministic.
            if (buffer.Cached)
                new Span<byte>(buffer.Mapped, (int)Math.Min(size, int.MaxValue)).Clear();
            else
                ClearStorage(buffer, size);
            buffer.Shadow?.AsSpan(0, (int)size).Clear();
        }
    }

    public override void BufferSubData(BufferTarget target, nint offset, nint size, void* data)
    {
        if (Bound(target) is { } buffer)
            WriteBuffer(buffer, offset, new ReadOnlySpan<byte>(data, (int)size));
    }

    /// <summary>Writes <paramref name="data"/> into a buffer at <paramref name="offset"/>, in recording order.</summary>
    internal void WriteBuffer(D3D12Buffer buffer, long offset, ReadOnlySpan<byte> data)
    {
        if (data.IsEmpty || buffer.Resource == null || offset + data.Length > buffer.Size)
            return;
        if (buffer.Shadow != null)
            data.CopyTo(buffer.Shadow.AsSpan((int)offset));
        WriteStorage(buffer, offset, data);
    }

    private void WriteStorage(D3D12Buffer buffer, long offset, ReadOnlySpan<byte> data)
    {
        if (buffer.Cached)
        {
            if (buffer.LastUse > completedSerial)
                WaitFor(buffer.LastUse);
            data.CopyTo(new Span<byte>(buffer.Mapped + offset, data.Length));
            return;
        }
        var staging = Transient(data.Length, 16);
        data.CopyTo(new Span<byte>(staging.Mapped, data.Length));
        Require(buffer, ResourceStates.CopyDest);
        FlushBarriers();
        Commands.CopyBufferRegion(buffer.Resource, (ulong)offset, staging.Resource, (ulong)staging.Offset, (ulong)data.Length);
        StatCopies++;
        buffer.LastUse = RecordingSerial;
    }

    private void ClearStorage(D3D12Buffer buffer, long size)
    {
        var zeros = ZeroUpload(size);
        Require(buffer, ResourceStates.CopyDest);
        FlushBarriers();
        Commands.CopyBufferRegion(buffer.Resource, 0, zeros.Resource, (ulong)zeros.Offset, (ulong)size);
        buffer.LastUse = RecordingSerial;
    }

    /// <summary>Zeroed upload memory of at least <paramref name="size"/> bytes.</summary>
    private Allocation ZeroUpload(long size)
    {
        var zeros = Transient(size, 16);
        new Span<byte>(zeros.Mapped, (int)Math.Min(size, int.MaxValue)).Clear();
        return zeros;
    }

    /// <summary>Copies a buffer's contents into memory the CPU can read (waits for the GPU).</summary>
    private void ReadStorage(D3D12Buffer buffer, long offset, long size, byte* destination)
    {
        size = Math.Min(size, buffer.Size - offset);
        if (size <= 0 || buffer.Resource == null)
            return;
        if (buffer.Cached)
        {
            if (buffer.LastUse > completedSerial)
                WaitFor(buffer.LastUse);
            Buffer.MemoryCopy(buffer.Mapped + offset, destination, size, size);
            return;
        }
        var (readback, mapped) = Readback(size);
        Require(buffer, ResourceStates.CopySource);
        FlushBarriers();
        Commands.CopyBufferRegion(readback, 0, buffer.Resource, (ulong)offset, (ulong)size);
        buffer.LastUse = RecordingSerial;
        WaitFor(RecordingSerial);
        Buffer.MemoryCopy((void*)mapped, destination, size, size);
    }

    public override void GetBufferSubData(BufferTarget target, nint offset, nint size, void* data)
    {
        if (Bound(target) is { } buffer)
            ReadStorage(buffer, offset, size, (byte*)data);
    }

    public override void* MapBufferRange(BufferTarget target, nint offset, nint length, MapAccess access)
    {
        if (Bound(target) is not { } buffer || buffer.Resource == null)
            return null;
        var data = new byte[length];
        fixed (byte* pointer = data)
        {
            if ((access & MapAccess.Read) != 0)
                ReadStorage(buffer, offset, length, pointer);
            else if ((access & (MapAccess.InvalidateRange | MapAccess.InvalidateBuffer)) == 0)
            {
                WantShadow(buffer);
                if (buffer.Shadow != null)
                    buffer.Shadow.AsSpan((int)offset, (int)length).CopyTo(data);
                else
                    ReadStorage(buffer, offset, length, pointer);
            }
        }
        var pin = GCHandle.Alloc(data, GCHandleType.Pinned);
        buffer.Mapping = (offset, data, (access & MapAccess.Write) != 0, pin);
        return (void*)pin.AddrOfPinnedObject();
    }

    public override bool UnmapBuffer(BufferTarget target)
    {
        if (Bound(target) is not { Mapping: { } mapping } buffer)
            return false;
        buffer.Mapping = null;
        mapping.Pin.Free();
        if (mapping.Write)
            WriteBuffer(buffer, mapping.Offset, mapping.Data);
        return true;
    }

    public override void CopyBufferSubData(BufferTarget readTarget, BufferTarget writeTarget, nint readOffset, nint writeOffset, nint size)
    {
        if (Bound(readTarget) is not { HasStorage: true } source || Bound(writeTarget) is not { HasStorage: true } destination || size <= 0)
            return;
        if (destination.Cached && destination.LastUse > completedSerial)
            WaitFor(destination.LastUse);
        Require(source, ResourceStates.CopySource);
        Require(destination, ResourceStates.CopyDest);
        FlushBarriers();
        Commands.CopyBufferRegion(destination.Resource, (ulong)writeOffset, source.Resource, (ulong)readOffset, (ulong)size);
        MarkWritten(destination);
        source.LastUse = RecordingSerial;
    }

    /// <summary>The GPU writes this buffer: CPU shadows no longer describe it.</summary>
    internal void MarkWritten(D3D12Buffer buffer)
    {
        buffer.GpuWritten = true;
        buffer.Shadow = null;
        buffer.LastUse = RecordingSerial;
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
        attribute.Stride = stride != 0 ? stride : count * VulkanGpu.TypeSize(type);
        attribute.Offset = offset;
        attribute.Buffer = BoundBuffer(BufferTarget.Vertex);
    }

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
