using System.Runtime.Versioning;
using Vortice.Direct3D12;

namespace BrutalForge.Graphics.D3D12;

/// <summary>Upload memory: a buffer in the upload heap, mapped for the CPU to write.</summary>
[SupportedOSPlatform("windows")]
internal sealed unsafe class UploadChunk(ID3D12Resource resource, long size)
{
    public readonly ID3D12Resource Resource = resource;
    public readonly long Size = size;
    public readonly byte* Mapped = MapAll(resource);
    public readonly ulong GpuAddress = resource.GPUVirtualAddress;
    /// <summary>A chunk of <see cref="D3D12Gpu.TransientChunk"/> bytes, returned to the pool when its submission finishes.</summary>
    public bool Pooled;

    private static byte* MapAll(ID3D12Resource resource)
    {
        void* pointer;
        resource.Map(0, null, &pointer).CheckError();
        return (byte*)pointer;
    }
}

/// <summary>A range of upload memory, valid until the submission it was taken for finishes.</summary>
[SupportedOSPlatform("windows")]
internal readonly unsafe record struct Allocation(UploadChunk? Chunk, long Offset, long Size)
{
    public bool IsNull => Chunk == null;
    public byte* Mapped => Chunk!.Mapped + Offset;
    public ulong GpuAddress => Chunk!.GpuAddress + (ulong)Offset;
    public ID3D12Resource Resource => Chunk!.Resource;
}

/// <summary>
/// A shader-visible descriptor heap used as a ring: tables are written at the head and stay valid until the GPU has
/// finished the submissions that used them (<see cref="Completed"/>). Positions count up forever; a table never wraps
/// around the end of the heap.
/// </summary>
[SupportedOSPlatform("windows")]
internal sealed class DescriptorRing
{
    public readonly ID3D12DescriptorHeap Heap;
    public readonly long Capacity;
    public readonly uint Increment;
    private readonly CpuDescriptorHandle cpuStart;
    private readonly GpuDescriptorHandle gpuStart;
    /// <summary>Next position to write; positions below <see cref="Completed"/> are free again.</summary>
    public long Head, Completed;

    public DescriptorRing(ID3D12Device device, DescriptorHeapType type, int capacity)
    {
        var description = new DescriptorHeapDescription(type, (uint)capacity, DescriptorHeapFlags.ShaderVisible);
        Heap = device.CreateDescriptorHeap(in description);
        Capacity = capacity;
        Increment = device.GetDescriptorHandleIncrementSize(type);
        cpuStart = Heap.GetCPUDescriptorHandleForHeapStart();
        gpuStart = Heap.GetGPUDescriptorHandleForHeapStart();
    }

    /// <summary>The position of <paramref name="count"/> free descriptors in a row, or -1 when the GPU still uses them.</summary>
    public long TryAllocate(int count)
    {
        var start = Head;
        var offset = start % Capacity;
        if (offset + count > Capacity)
            start += Capacity - offset;
        if (start + count - Completed > Capacity)
            return -1;
        Head = start + count;
        return start;
    }

    /// <summary>A table at <paramref name="position"/> is still intact (the ring has not come round to it again).</summary>
    public bool Intact(long position) => position >= Head - Capacity;

    public CpuDescriptorHandle Cpu(long position) => cpuStart + (int)(position % Capacity * Increment);
    public GpuDescriptorHandle Gpu(long position) => gpuStart + (int)(position % Capacity * Increment);
}

/// <summary>Non-shader-visible descriptors (render target and depth views), handed out one at a time and freed.</summary>
[SupportedOSPlatform("windows")]
internal sealed class DescriptorPool(ID3D12Device device, DescriptorHeapType type)
{
    private const int HeapSize = 1024;
    private readonly List<ID3D12DescriptorHeap> heaps = [];
    private readonly Stack<CpuDescriptorHandle> free = new();
    private readonly uint increment = device.GetDescriptorHandleIncrementSize(type);

    public CpuDescriptorHandle Allocate()
    {
        if (free.Count == 0)
        {
            var description = new DescriptorHeapDescription(type, HeapSize);
            var heap = device.CreateDescriptorHeap(in description);
            heaps.Add(heap);
            var start = heap.GetCPUDescriptorHandleForHeapStart();
            for (var i = HeapSize - 1; i >= 0; i--)
                free.Push(start + (int)(i * increment));
        }
        return free.Pop();
    }

    public void Free(CpuDescriptorHandle handle) => free.Push(handle);

    public void Dispose()
    {
        foreach (var heap in heaps)
            heap.Dispose();
        heaps.Clear();
    }
}

[SupportedOSPlatform("windows")]
internal sealed unsafe partial class D3D12Gpu
{
    internal const long TransientChunk = 8L << 20;
    /// <summary>Offset alignment that suits every kind of buffer binding (constant buffers need 256).</summary>
    internal const int BufferAlignment = 256;
    private readonly Stack<UploadChunk> freeChunks = new();
    private UploadChunk? transientChunk;
    private long transientOffset;

    private UploadChunk CreateUploadChunk(long size)
    {
        var resource = Device.CreateCommittedResource(HeapType.Upload, HeapFlags.None, ResourceDescription.Buffer((ulong)size), ResourceStates.GenericRead);
        return new UploadChunk(resource, size);
    }

    /// <summary>Upload memory for this submission only (constants, staging for copies), aligned to <paramref name="alignment"/>.</summary>
    internal Allocation Transient(long size, int alignment = BufferAlignment)
    {
        size = Math.Max(size, 4);
        var aligned = (transientOffset + alignment - 1) / alignment * alignment;
        if (transientChunk == null || aligned + size > transientChunk.Size)
        {
            if (size > TransientChunk / 4)
            {
                var large = CreateUploadChunk((size + 0xFFFF) & ~0xFFFFL);
                Current.Transient.Add(new Allocation(large, 0, large.Size));
                return new Allocation(large, 0, size);
            }
            transientChunk = freeChunks.Count > 0 ? freeChunks.Pop() : CreateUploadChunk(TransientChunk);
            transientChunk.Pooled = true;
            Current.Transient.Add(new Allocation(transientChunk, 0, TransientChunk));
            aligned = 0;
        }
        transientOffset = aligned + size;
        return new Allocation(transientChunk, aligned, size);
    }

    private void FreeUpload(Allocation allocation)
    {
        if (allocation.Chunk is not { } chunk)
            return;
        if (chunk.Pooled)
            freeChunks.Push(chunk);
        else
            chunk.Resource.Dispose();
    }

    private void ResetTransient()
    {
        transientChunk = null;
        transientOffset = 0;
    }

    /// <summary>Memory the CPU reads back after the GPU copied into it (readbacks of images).</summary>
    private ID3D12Resource? readback;
    private long readbackSize;
    private byte* readbackMapped;

    internal (ID3D12Resource Resource, IntPtr Mapped) Readback(long size)
    {
        if (readback == null || readbackSize < size)
        {
            if (readback != null)
                DisposeLater(readback);
            readbackSize = Math.Max(size, 1L << 20);
            readback = Device.CreateCommittedResource(HeapType.Readback, HeapFlags.None, ResourceDescription.Buffer((ulong)readbackSize), ResourceStates.CopyDest);
            void* pointer;
            readback.Map(0, null, &pointer).CheckError();
            readbackMapped = (byte*)pointer;
        }
        return (readback, (IntPtr)readbackMapped);
    }

    private void DisposeMemory()
    {
        foreach (var chunk in freeChunks)
            chunk.Resource.Dispose();
        freeChunks.Clear();
        readback?.Dispose();
        readback = null;
    }

    // ---- Descriptors ----

    private DescriptorRing viewRing = null!, samplerRing = null!;
    internal DescriptorPool RenderTargetViews = null!, DepthViews = null!;
    /// <summary>A render target view of nothing, for colour slots a framebuffer leaves empty.</summary>
    internal CpuDescriptorHandle NullTargetView;

    private void InitializeDescriptors()
    {
        viewRing = new DescriptorRing(Device, DescriptorHeapType.ConstantBufferViewShaderResourceViewUnorderedAccessView, 500_000);
        samplerRing = new DescriptorRing(Device, DescriptorHeapType.Sampler, 2048);
        RenderTargetViews = new DescriptorPool(Device, DescriptorHeapType.RenderTargetView);
        DepthViews = new DescriptorPool(Device, DescriptorHeapType.DepthStencilView);
        NullTargetView = RenderTargetViews.Allocate();
        var nothing = new RenderTargetViewDescription { Format = Vortice.DXGI.Format.R8G8B8A8_UNorm, ViewDimension = RenderTargetViewDimension.Texture2D };
        Device.CreateRenderTargetView(null, nothing, NullTargetView);
    }

    /// <summary><paramref name="count"/> descriptors in a row of <paramref name="ring"/>, waiting for the GPU (and sending the
    /// recording first) when the ring is full. Callers write tables before setting command list state, as sending the
    /// recording starts a new command list.</summary>
    private long AllocateDescriptors(DescriptorRing ring, int count)
    {
        var position = ring.TryAllocate(count);
        if (position >= 0)
            return position;
        // Everything the ring holds may belong to the recording: send it, then wait for the oldest work until there is room.
        Submit();
        while ((position = ring.TryAllocate(count)) < 0 && pendingSubmissions.Count > 0)
            WaitFor(pendingSubmissions[0].Serial);
        if (position < 0)
            throw new InvalidOperationException("A Direct3D 12 descriptor table is larger than its heap.");
        return position;
    }

    private void DisposeDescriptors()
    {
        viewRing.Heap.Dispose();
        samplerRing.Heap.Dispose();
        RenderTargetViews.Dispose();
        DepthViews.Dispose();
    }
}
