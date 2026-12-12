using Brutal;
using Brutal.VulkanApi;
using Brutal.VulkanApi.Abstractions;

namespace BrutalForge.Graphics.Vulkan;

/// <summary>A range of a memory block. Buffer blocks are one VkBuffer covering the whole block.</summary>
/// <summary>Where buffer memory lives: <see cref="Device"/> is device local where the GPU has host-visible device-local
/// memory (phones, desktop GPUs with resizable BAR); <see cref="Host"/> is system memory, for staging copies into it
/// (writes across PCIe cost the CPU more); <see cref="Cached"/> is cached system memory the CPU reads back.</summary>
internal enum BufferMemory : byte
{
    Device,
    Host,
    Cached
}

internal readonly record struct Allocation(VulkanGpu.MemoryBlock? Block, long Offset, long Size)
{
    public bool IsNull => Block == null;
    public VkBuffer Buffer => Block!.Buffer;
    public unsafe byte* Mapped => Block!.Mapped + Offset;
}

internal sealed unsafe partial class VulkanGpu
{
    private const long BufferBlockSize = 64L << 20, ImageBlockSize = 128L << 20, TransientChunk = 8L << 20;
    private VkPhysicalDeviceMemoryProperties memoryProperties;
    /// <summary>Offset alignment that suits every kind of buffer binding.</summary>
    internal int BufferAlignment;

    /// <summary>A VkDeviceMemory carved into allocations (first fit, freed ranges merged).</summary>
    internal sealed class MemoryBlock
    {
        public VkDeviceMemory Memory;
        public VkBuffer Buffer;
        public byte* Mapped;
        public long Size;
        public int MemoryType;
        public bool Dedicated, Images;
        public BufferMemory Kind;
        /// <summary>Free ranges, by offset.</summary>
        public readonly SortedList<long, long> Free = [];
    }

    private readonly List<MemoryBlock> blocks = [];
    private int hostMemoryType = -1, systemMemoryType = -1;
    /// <summary>BRUTALFORGE_VULKAN_HOST_BUFFERS=1 puts every buffer in system memory; =0 writes respecified buffers directly
    /// (see <see cref="StagesUploads"/>).</summary>
    private static readonly string? HostBuffers = Environment.GetEnvironmentVariable("BRUTALFORGE_VULKAN_HOST_BUFFERS");

    private int MemoryType(int typeBits, VkMemoryPropertyFlags required, VkMemoryPropertyFlags preferred = 0)
    {
        for (var pass = 0; pass < 2; pass++)
            for (var i = 0; i < memoryProperties.MemoryTypeCount; i++)
            {
                if ((typeBits & (1 << i)) == 0)
                    continue;
                var flags = memoryProperties.MemoryTypes[i].PropertyFlags;
                var wanted = pass == 0 ? required | preferred : required;
                if ((flags & wanted) == wanted)
                    return i;
            }
        throw new InvalidOperationException($"No Vulkan memory type has {required}.");
    }

    private const VkBufferUsageFlags AllBufferUsage = VkBufferUsageFlags.TransferSrcBit | VkBufferUsageFlags.TransferDstBit
        | VkBufferUsageFlags.UniformTexelBufferBit | VkBufferUsageFlags.StorageTexelBufferBit | VkBufferUsageFlags.UniformBufferBit
        | VkBufferUsageFlags.StorageBufferBit | VkBufferUsageFlags.IndexBufferBit | VkBufferUsageFlags.VertexBufferBit
        | VkBufferUsageFlags.IndirectBufferBit;

    private int cachedMemoryType = -1;

    private MemoryBlock CreateBufferBlock(long size, bool dedicated, BufferMemory kind)
    {
        var info = new VkBufferCreateInfo { Size = new ByteSize64((ulong)size), Usage = AllBufferUsage, SharingMode = VkSharingMode.Exclusive };
        var buffer = Device.CreateBuffer(in info, null);
        var requirements = Device.GetBufferMemoryRequirements(buffer);
        if (kind == BufferMemory.Host)
        {
            // Host-visible memory that is not device local where there is such (desktop), else the device's.
            if (systemMemoryType < 0)
            {
                const VkMemoryPropertyFlags host = VkMemoryPropertyFlags.HostVisibleBit | VkMemoryPropertyFlags.HostCoherentBit;
                for (var i = 0; i < memoryProperties.MemoryTypeCount && systemMemoryType < 0; i++)
                {
                    var flags = memoryProperties.MemoryTypes[i].PropertyFlags;
                    if ((requirements.MemoryTypeBits & (1 << i)) != 0 && (flags & host) == host && (flags & VkMemoryPropertyFlags.DeviceLocalBit) == 0)
                        systemMemoryType = i;
                }
                if (systemMemoryType < 0)
                    systemMemoryType = MemoryType(requirements.MemoryTypeBits, host);
            }
            var systemAllocate = new VkMemoryAllocateInfo { AllocationSize = requirements.Size, MemoryTypeIndex = systemMemoryType };
            var systemMemory = Device.AllocateMemory(in systemAllocate, null);
            Device.BindBufferMemory(buffer, systemMemory, new ByteSize64(0));
            var systemMap = new MapInfo(systemMemory);
            var systemBlock = new MemoryBlock { Memory = systemMemory, Buffer = buffer, Mapped = (byte*)Device.MapMemory(in systemMap).Pointer, Size = size, MemoryType = systemMemoryType, Dedicated = dedicated, Kind = kind };
            systemBlock.Free.Add(0, size);
            blocks.Add(systemBlock);
            return systemBlock;
        }
        if (kind == BufferMemory.Cached)
        {
            // Memory the CPU reads back: cached host memory (write-combined memory reads crawl).
            if (cachedMemoryType < 0)
                cachedMemoryType = MemoryType(requirements.MemoryTypeBits, VkMemoryPropertyFlags.HostVisibleBit | VkMemoryPropertyFlags.HostCoherentBit, VkMemoryPropertyFlags.HostCachedBit);
            var cachedAllocate = new VkMemoryAllocateInfo { AllocationSize = requirements.Size, MemoryTypeIndex = cachedMemoryType };
            var cachedMemory = Device.AllocateMemory(in cachedAllocate, null);
            Device.BindBufferMemory(buffer, cachedMemory, new ByteSize64(0));
            var cachedMap = new MapInfo(cachedMemory);
            var cachedBlock = new MemoryBlock { Memory = cachedMemory, Buffer = buffer, Mapped = (byte*)Device.MapMemory(in cachedMap).Pointer, Size = size, MemoryType = cachedMemoryType, Dedicated = dedicated, Kind = kind };
            cachedBlock.Free.Add(0, size);
            blocks.Add(cachedBlock);
            return cachedBlock;
        }
        // Host visible, so the CPU writes buffers directly; device local too where the GPU has such memory (phones, and
        // desktop GPUs with resizable BAR).
        if (hostMemoryType < 0)
            hostMemoryType = MemoryType(requirements.MemoryTypeBits, VkMemoryPropertyFlags.HostVisibleBit | VkMemoryPropertyFlags.HostCoherentBit,
                HostBuffers == "1" ? 0 : VkMemoryPropertyFlags.DeviceLocalBit);
        var allocate = new VkMemoryAllocateInfo { AllocationSize = requirements.Size, MemoryTypeIndex = hostMemoryType };
        VkDeviceMemory memory;
        try
        {
            memory = Device.AllocateMemory(in allocate, null);
        }
        catch (Exception) when ((memoryProperties.MemoryTypes[hostMemoryType].PropertyFlags & VkMemoryPropertyFlags.DeviceLocalBit) != 0)
        {
            // The device-local host-visible heap is small on some desktop GPUs without resizable BAR: use plain host memory.
            hostMemoryType = MemoryType(requirements.MemoryTypeBits, VkMemoryPropertyFlags.HostVisibleBit | VkMemoryPropertyFlags.HostCoherentBit);
            allocate.MemoryTypeIndex = hostMemoryType;
            memory = Device.AllocateMemory(in allocate, null);
        }
        Device.BindBufferMemory(buffer, memory, new ByteSize64(0));
        var map = new MapInfo(memory);
        var block = new MemoryBlock { Memory = memory, Buffer = buffer, Mapped = (byte*)Device.MapMemory(in map).Pointer, Size = size, MemoryType = hostMemoryType, Dedicated = dedicated, Kind = kind };
        block.Free.Add(0, size);
        blocks.Add(block);
        return block;
    }

    private MemoryBlock CreateImageBlock(long size, int memoryType, bool dedicated)
    {
        var allocate = new VkMemoryAllocateInfo { AllocationSize = new ByteSize64((ulong)size), MemoryTypeIndex = memoryType };
        var block = new MemoryBlock { Memory = Device.AllocateMemory(in allocate, null), Size = size, MemoryType = memoryType, Dedicated = dedicated, Images = true };
        block.Free.Add(0, size);
        blocks.Add(block);
        return block;
    }

    private static long Take(MemoryBlock block, long size, long alignment)
    {
        foreach (var (offset, length) in block.Free)
        {
            var start = (offset + alignment - 1) / alignment * alignment;
            if (start + size > offset + length)
                continue;
            block.Free.Remove(offset);
            if (start > offset)
                block.Free.Add(offset, start - offset);
            if (offset + length > start + size)
                block.Free.Add(start + size, offset + length - (start + size));
            return start;
        }
        return -1;
    }

    /// <summary>Buffer memory (host visible, of <paramref name="kind"/>): <paramref name="size"/> bytes at
    /// <see cref="BufferAlignment"/>.</summary>
    internal Allocation AllocateBuffer(long size, BufferMemory kind = BufferMemory.Device)
    {
        size = Math.Max(16, (size + 15) & ~15L);
        if (size > BufferBlockSize / 2)
        {
            var dedicated = CreateBufferBlock(size, true, kind);
            dedicated.Free.Clear();
            return new Allocation(dedicated, 0, size);
        }
        foreach (var block in blocks)
            if (!block.Images && !block.Dedicated && block.Kind == kind && Take(block, size, BufferAlignment) is var offset and >= 0)
                return new Allocation(block, offset, size);
        var created = CreateBufferBlock(BufferBlockSize, false, kind);
        return new Allocation(created, Take(created, size, BufferAlignment), size);
    }

    /// <summary>Image memory (device local) meeting <paramref name="requirements"/>.</summary>
    internal Allocation AllocateImage(VkMemoryRequirements requirements)
    {
        var type = MemoryType(requirements.MemoryTypeBits, VkMemoryPropertyFlags.DeviceLocalBit);
        var size = (long)requirements.Size.Value;
        // Buffers and images never share a block, so bufferImageGranularity needs no care.
        var alignment = Math.Max((long)requirements.Alignment.Value, 256);
        if (size > ImageBlockSize / 2)
        {
            var dedicated = CreateImageBlock(size, type, true);
            dedicated.Free.Clear();
            return new Allocation(dedicated, 0, size);
        }
        foreach (var block in blocks)
            if (block.Images && !block.Dedicated && block.MemoryType == type && Take(block, size, alignment) is var offset and >= 0)
                return new Allocation(block, offset, size);
        var created = CreateImageBlock(ImageBlockSize, type, false);
        return new Allocation(created, Take(created, size, alignment), size);
    }

    /// <summary>Returns an allocation's range to its block now (the GPU must be done with it: see <see cref="FreeLater"/>).</summary>
    internal void Free(Allocation allocation)
    {
        var block = allocation.Block;
        if (block == null)
            return;
        if (block.Dedicated)
        {
            if (!block.Buffer.IsNull())
            {
                Device.DestroyBuffer(block.Buffer, null);
                DescriptorGeneration++;
            }
            Device.FreeMemory(block.Memory, null);
            blocks.Remove(block);
            return;
        }
        var start = allocation.Offset;
        var end = start + allocation.Size;
        // Merge with the free neighbours: the ranges just after and just before (found by binary search).
        var keys = block.Free.Keys;
        var values = block.Free.Values;
        int low = 0, high = keys.Count;
        while (low < high)
        {
            var middle = (low + high) >> 1;
            if (keys[middle] < start)
                low = middle + 1;
            else
                high = middle;
        }
        if (low < keys.Count && keys[low] == end)
        {
            end += values[low];
            block.Free.RemoveAt(low);
        }
        if (low > 0 && keys[low - 1] + values[low - 1] == start)
        {
            start = keys[low - 1];
            block.Free.RemoveAt(low - 1);
        }
        block.Free[start] = end - start;
    }

    /// <summary>Frees once the work recorded so far has finished.</summary>
    internal void FreeLater(Allocation allocation)
    {
        if (!allocation.IsNull)
            Current.Transient.Add(allocation);
    }

    // ---- Transient memory: uniform data and staging copies, valid until the submission finishes ----

    private Allocation transientChunk;
    private long transientOffset;

    /// <summary>Memory for this submission only (uniform data, upload staging), aligned for any buffer binding.</summary>
    internal Allocation Transient(long size)
    {
        var aligned = (transientOffset + BufferAlignment - 1) / BufferAlignment * BufferAlignment;
        if (transientChunk.IsNull || aligned + size > transientChunk.Size)
        {
            if (size > TransientChunk / 4)
            {
                var large = AllocateBuffer(size);
                FreeLater(large);
                return large;
            }
            transientChunk = AllocateBuffer(TransientChunk);
            FreeLater(transientChunk);
            aligned = 0;
        }
        transientOffset = aligned + size;
        return new Allocation(transientChunk.Block, transientChunk.Offset + aligned, size);
    }

    /// <summary>A new submission starts a new transient chunk (the previous one is freed with its submission).</summary>
    private void ResetTransient()
    {
        transientChunk = default;
        transientOffset = 0;
    }

    private void DisposeMemory()
    {
        foreach (var block in blocks)
        {
            if (!block.Buffer.IsNull())
                Device.DestroyBuffer(block.Buffer, null);
            Device.FreeMemory(block.Memory, null);
        }
        blocks.Clear();
    }

    // ---- Descriptor pools ----

    private readonly Stack<VkDescriptorPool> freeDescriptorPools = new();
    /// <summary>The pool new descriptor sets come from, and every pool holding sets of the cache (see
    /// <see cref="FlushDescriptorSets"/>).</summary>
    private VkDescriptorPool descriptorPool;
    private readonly List<VkDescriptorPool> descriptorPools = [];
    /// <summary>Bumped when an object a descriptor can name (image view, buffer view, buffer) is destroyed: Vulkan may then
    /// hand its handle to a new object, so cached sets that named it must not be found again.</summary>
    internal int DescriptorGeneration;
    private int descriptorCacheGeneration;
    private int cachedDescriptorSets;
    private const int MaxCachedDescriptorSets = 16384;
    private readonly List<ProgramObject> programsWithSets = [];

    /// <summary>Forgets every cached descriptor set. Their pools are reset once the work recorded so far has finished (sets
    /// in them may be bound by it).</summary>
    /// <summary>Times the cached descriptor sets were dropped (a program's last set is only reused from the same flush).</summary>
    private long descriptorFlushes;

    private void FlushDescriptorSets()
    {
        descriptorFlushes++;
        foreach (var program in programsWithSets)
            program.DescriptorSets?.Clear();
        programsWithSets.Clear();
        blitSets.Clear();
        Current.DescriptorPools.AddRange(descriptorPools);
        descriptorPools.Clear();
        descriptorPool = default;
        cachedDescriptorSets = 0;
        descriptorCacheGeneration = DescriptorGeneration;
        boundGraphicsSet = default;
    }

    private VkDescriptorPool NewDescriptorPool()
    {
        if (freeDescriptorPools.TryPop(out var pool))
            return pool;
        Span<VkDescriptorPoolSize> sizes =
        [
            new() { Type = VkDescriptorType.UniformBuffer, DescriptorCount = 8192 },
            new() { Type = VkDescriptorType.UniformBufferDynamic, DescriptorCount = 8192 },
            new() { Type = VkDescriptorType.CombinedImageSampler, DescriptorCount = 32768 },
            new() { Type = VkDescriptorType.StorageBuffer, DescriptorCount = 4096 },
            new() { Type = VkDescriptorType.StorageImage, DescriptorCount = 1024 },
            new() { Type = VkDescriptorType.UniformTexelBuffer, DescriptorCount = 2048 },
            new() { Type = VkDescriptorType.StorageTexelBuffer, DescriptorCount = 512 }
        ];
        fixed (VkDescriptorPoolSize* pointer = sizes)
        {
            var info = new VkDescriptorPoolCreateInfo { MaxSets = 4096, PoolSizeCount = sizes.Length, PoolSizes = pointer };
            return Device.CreateDescriptorPool(in info, null);
        }
    }

    /// <summary>A descriptor set with <paramref name="layout"/> for the cache, valid until <see cref="FlushDescriptorSets"/>.</summary>
    internal VkDescriptorSet AllocateDescriptorSet(VkDescriptorSetLayout layout)
    {
        cachedDescriptorSets++;
        for (var attempt = 0; attempt < 2; attempt++)
        {
            if (descriptorPool.IsNull())
            {
                descriptorPool = NewDescriptorPool();
                descriptorPools.Add(descriptorPool);
            }
            var allocate = new VkDescriptorSetAllocateInfo { DescriptorPool = descriptorPool, DescriptorSetCount = 1, SetLayouts = &layout };
            VkDescriptorSet set;
            var result = Device.PInvoke.vkAllocateDescriptorSets.Invoke(Device.Handle, &allocate, &set);
            if (result == VkResult.Success)
                return set;
            descriptorPool = default;
        }
        throw new InvalidOperationException("Vulkan descriptor sets could not be allocated.");
    }
}
