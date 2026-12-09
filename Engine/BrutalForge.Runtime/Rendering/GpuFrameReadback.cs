using BrutalForge.Graphics;
using static BrutalForge.Graphics.Gpu;
namespace BrutalForge.Runtime.Rendering;

/// <summary>Queues exact RGBA8 framebuffer copies without waiting for the current GPU frame.</summary>
/// <remarks>Use and dispose on the owning OpenGL context. The caller keeps its last image until a copy completes.</remarks>
internal sealed class GpuFrameReadback : IDisposable
{
    private const int AlreadySignaled = 0x911A, ConditionSatisfied = 0x911C, WaitFailed = 0x911D;
    private sealed class Slot
    {
        internal GpuBuffer Buffer;
        internal GpuSync Fence;
        internal bool Pending;
        internal int Width, Height, Capacity;
        internal long Sequence;
    }
    private readonly Slot[] slots;
    private long sequence;
    private byte[]? pixels;

    /// <summary>Keeps up to <paramref name="slotCount"/> copies in flight.</summary>
    internal GpuFrameReadback(int slotCount = 3)
    {
        slots = new Slot[Math.Max(1, slotCount)];
        for (var index = 0; index < slots.Length; index++)
            slots[index] = new Slot();
    }

    /// <summary>Whether a copy is still in flight.</summary>
    internal bool AnyPending => slots.Any(slot => slot.Pending);

    /// <summary>Copies the current read framebuffer into a free slot; returns false when all slots are busy.</summary>
    internal unsafe bool TryEnqueue(int width, int height)
    {
        if (width <= 0 || height <= 0)
            throw new ArgumentOutOfRangeException(nameof(width));
        var length = checked(width * height * 4);
        Slot? free = null;
        foreach (var slot in slots)
            if (!slot.Pending) { free = slot; break; }
        if (free == null)
            return false;
        Span<int> previous = stackalloc int[5];
        GetIntegerv(StateQuery.PixelPackBufferBinding, previous[..1]);
        GetIntegerv(PixelStore.PackAlignment, previous.Slice(1, 1));
        GetIntegerv(PixelStore.PackRowLength, previous.Slice(2, 1));
        GetIntegerv(PixelStore.PackSkipPixels, previous.Slice(3, 1));
        GetIntegerv(PixelStore.PackSkipRows, previous.Slice(4, 1));
        if (free.Capacity == 0)
            free.Buffer = GenBuffer();
        free.Buffer.Bind(BufferTarget.PixelPack);
        try
        {
            if (free.Capacity != length)
            {
                BufferData(BufferTarget.PixelPack, length, null, BufferUsageHint.StreamRead);
                free.Capacity = length;
            }
            PixelStorei(PixelStore.PackAlignment, 1);
            PixelStorei(PixelStore.PackRowLength, 0);
            PixelStorei(PixelStore.PackSkipPixels, 0);
            PixelStorei(PixelStore.PackSkipRows, 0);
            ReadPixels(0, 0, width, height, PixelLayout.Rgba, PixelType.UnsignedByte, null);
            free.Fence = FenceSync();
            free.Width = width; free.Height = height;
            free.Sequence = ++sequence; free.Pending = true;
            // Submit the fence even when the player window is hidden and no swap flushes its context.
            Flush();
            return true;
        }
        finally
        {
            BindBuffer(BufferTarget.PixelPack, new((uint)previous[0]));
            PixelStorei(PixelStore.PackAlignment, previous[1]);
            PixelStorei(PixelStore.PackRowLength, previous[2]);
            PixelStorei(PixelStore.PackSkipPixels, previous[3]);
            PixelStorei(PixelStore.PackSkipRows, previous[4]);
        }
    }

    /// <summary>Polls with a zero timeout and copies only the newest completed frame into reusable CPU storage.</summary>
    internal unsafe bool TryReadLatest(out int width, out int height, out byte[]? result)
    {
        width = height = 0; result = null;
        Slot? latest = null;
        foreach (var slot in slots)
        {
            if (!slot.Pending) continue;
            var status = ClientWaitSync(slot.Fence, false, 0);
            if (status == SyncResult.WaitFailed)
                throw new InvalidOperationException("GPU frame readback fence failed.");
            if (status != SyncResult.AlreadySignaled && status != SyncResult.ConditionSatisfied)
                continue;
            DeleteSync(slot.Fence); slot.Pending = false;
            if (latest == null || slot.Sequence > latest.Sequence)
                latest = slot;
        }
        if (latest == null) return false;
        var length = latest.Width * latest.Height * 4;
        if (pixels?.Length != length) pixels = new byte[length];
        Span<int> previous = stackalloc int[1];
        GetIntegerv(StateQuery.PixelPackBufferBinding, previous);
        latest.Buffer.Bind(BufferTarget.PixelPack);
        try
        {
            fixed (byte* destination = pixels)
                GetBufferSubData(BufferTarget.PixelPack, 0, length, destination);
        }
        finally { BindBuffer(BufferTarget.PixelPack, new((uint)previous[0])); }
        width = latest.Width; height = latest.Height; result = pixels;
        return true;
    }

    /// <summary>
    /// Copies the oldest queued frame into <paramref name="destination"/> once the GPU has finished it, so every frame is read
    /// in order (recordings). With <paramref name="wait"/>, blocks until that frame is ready.
    /// </summary>
    internal unsafe bool TryReadOldest(bool wait, Func<int, int, byte[]> destination, out int width, out int height, out byte[]? result)
    {
        width = height = 0; result = null;
        Slot? oldest = null;
        foreach (var slot in slots)
            if (slot.Pending && (oldest == null || slot.Sequence < oldest.Sequence))
                oldest = slot;
        if (oldest == null)
            return false;
        var status = ClientWaitSync(oldest.Fence, true, wait ? 5_000_000_000UL : 0);
        if (status == SyncResult.WaitFailed)
            throw new InvalidOperationException("GPU frame readback fence failed.");
        if (status != SyncResult.AlreadySignaled && status != SyncResult.ConditionSatisfied)
            return false;
        DeleteSync(oldest.Fence); oldest.Pending = false;
        var length = oldest.Width * oldest.Height * 4;
        var target = destination(oldest.Width, oldest.Height);
        if (target.Length < length)
            throw new ArgumentException("The destination is smaller than the frame.", nameof(destination));
        Span<int> previous = stackalloc int[1];
        GetIntegerv(StateQuery.PixelPackBufferBinding, previous);
        oldest.Buffer.Bind(BufferTarget.PixelPack);
        try
        {
            fixed (byte* pointer = target)
                GetBufferSubData(BufferTarget.PixelPack, 0, length, pointer);
        }
        finally { BindBuffer(BufferTarget.PixelPack, new((uint)previous[0])); }
        width = oldest.Width; height = oldest.Height; result = target;
        return true;
    }

    internal unsafe void DiscardPending()
    {
        foreach (var slot in slots)
            if (slot.Pending) { DeleteSync(slot.Fence); slot.Pending = false; }
    }

    public void Dispose()
    {
        DiscardPending();
        foreach (var slot in slots)
        {
            if (slot.Capacity != 0) DeleteBuffers([slot.Buffer]);
            slot.Capacity = 0; slot.Buffer = default;
        }
        pixels = null;
    }
}
