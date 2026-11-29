using Brutal.OpenGlApi;
using static Brutal.OpenGlApi.OpenGl;

namespace BrutalForge.Runtime.Rendering;

/// <summary>Queues exact RGBA8 framebuffer copies without waiting for the current GPU frame.</summary>
/// <remarks>Use and dispose on the owning OpenGL context. The caller keeps its last image until a copy completes.</remarks>
internal sealed class GpuFrameReadback : IDisposable
{
    private const int AlreadySignaled = 0x911A, ConditionSatisfied = 0x911C, WaitFailed = 0x911D;
    private sealed class Slot
    {
        internal GlBuffer Buffer;
        internal GlSync Fence;
        internal bool Pending;
        internal int Width, Height, Capacity;
        internal long Sequence;
    }
    private readonly Slot[] slots = [new(), new(), new()];
    private long sequence;
    private byte[]? pixels;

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
        GetIntegerv(GL_PIXEL_PACK_BUFFER_BINDING, previous[..1]);
        GetIntegerv(GL_PACK_ALIGNMENT, previous.Slice(1, 1));
        GetIntegerv(GL_PACK_ROW_LENGTH, previous.Slice(2, 1));
        GetIntegerv(GL_PACK_SKIP_PIXELS, previous.Slice(3, 1));
        GetIntegerv(GL_PACK_SKIP_ROWS, previous.Slice(4, 1));
        if (free.Capacity == 0)
            free.Buffer = GenBuffer();
        free.Buffer.Bind(GlBindTarget.PixelPackBuffer);
        try
        {
            if (free.Capacity != length)
            {
                Native.glBufferData(GL_PIXEL_PACK_BUFFER, length, null, GL_STREAM_READ);
                free.Capacity = length;
            }
            PixelStorei(GL_PACK_ALIGNMENT, 1);
            PixelStorei(GL_PACK_ROW_LENGTH, 0);
            PixelStorei(GL_PACK_SKIP_PIXELS, 0);
            PixelStorei(GL_PACK_SKIP_ROWS, 0);
            ReadPixels(0, 0, width, height, GL_RGBA, GL_UNSIGNED_BYTE, null);
            free.Fence = Native.glFenceSync(GL_SYNC_GPU_COMMANDS_COMPLETE, 0);
            free.Width = width; free.Height = height;
            free.Sequence = ++sequence; free.Pending = true;
            // Submit the fence even when the player window is hidden and no swap flushes its context.
            Flush();
            return true;
        }
        finally
        {
            Native.glBindBuffer(GL_PIXEL_PACK_BUFFER, new((uint)previous[0]));
            PixelStorei(GL_PACK_ALIGNMENT, previous[1]);
            PixelStorei(GL_PACK_ROW_LENGTH, previous[2]);
            PixelStorei(GL_PACK_SKIP_PIXELS, previous[3]);
            PixelStorei(GL_PACK_SKIP_ROWS, previous[4]);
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
            var status = Native.glClientWaitSync(slot.Fence, 0, 0);
            if (status == (GlEnum)WaitFailed)
                throw new InvalidOperationException("GPU frame readback fence failed.");
            if (status != (GlEnum)AlreadySignaled && status != (GlEnum)ConditionSatisfied)
                continue;
            Native.glDeleteSync(slot.Fence); slot.Pending = false;
            if (latest == null || slot.Sequence > latest.Sequence)
                latest = slot;
        }
        if (latest == null) return false;
        var length = latest.Width * latest.Height * 4;
        if (pixels?.Length != length) pixels = new byte[length];
        Span<int> previous = stackalloc int[1];
        GetIntegerv(GL_PIXEL_PACK_BUFFER_BINDING, previous);
        latest.Buffer.Bind(GlBindTarget.PixelPackBuffer);
        try
        {
            fixed (byte* destination = pixels)
                Native.glGetBufferSubData(GL_PIXEL_PACK_BUFFER, 0, length, destination);
        }
        finally { Native.glBindBuffer(GL_PIXEL_PACK_BUFFER, new((uint)previous[0])); }
        width = latest.Width; height = latest.Height; result = pixels;
        return true;
    }

    internal unsafe void DiscardPending()
    {
        foreach (var slot in slots)
            if (slot.Pending) { Native.glDeleteSync(slot.Fence); slot.Pending = false; }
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
