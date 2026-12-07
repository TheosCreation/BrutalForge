using BrutalForge.Graphics;
namespace BrutalForge.Runtime.Rendering;

/// <summary>Measures GPU frame duration with asynchronous OpenGL timestamp queries.</summary>
/// <remarks>Create and dispose on the owning OpenGL context thread. Pending results never block rendering.</remarks>
public sealed class GpuFrameTimer : IDisposable
{
    private const int QueryResultAvailable = 0x8867, QueryResult = 0x8866, Timestamp = 0x8E28;
    private readonly GpuQuery[] starts = new GpuQuery[4], ends = new GpuQuery[4];
    private readonly bool[] pending = new bool[4];
    private int next;
    /// <summary>Last completed GPU measurement, or NaN until a result becomes available.</summary>
    public float Milliseconds { get; private set; } = float.NaN;
    /// <summary>Allocates timestamp queries on the current OpenGL context.</summary>
    public GpuFrameTimer()
    {
        Gpu.GenQueries(starts);
        Gpu.GenQueries(ends);
    }
    /// <summary>Polls completed results and returns a query slot, or -1 when disabled or busy.</summary>
    public int BeginFrame(bool enabled)
    {
        Poll();
        if (!enabled)
            return -1;
        for (var offset = 0; offset < pending.Length; offset++)
        {
            var slot = (next + offset) % pending.Length;
            if (pending[slot])
                continue;
            Gpu.QueryCounter(starts[slot]);
            return slot;
        }
        return -1;
    }
    /// <summary>Ends the measurement for the slot returned by BeginFrame; -1 is ignored.</summary>
    public void EndFrame(int slot)
    {
        if (slot < 0)
            return;
        Gpu.QueryCounter(ends[slot]);
        pending[slot] = true;
        next = (slot + 1) % pending.Length;
    }
    private void Poll()
    {
        Span<int> available = stackalloc int[1];
        Span<ulong> start = stackalloc ulong[1];
        Span<ulong> end = stackalloc ulong[1];
        for (var slot = 0; slot < pending.Length; slot++)
        {
            if (!pending[slot])
                continue;
            Gpu.GetQueryObjectiv(ends[slot].Id, BrutalForge.Graphics.QueryResult.ResultAvailable, available);
            if (available[0] == 0)
                continue;
            Gpu.GetQueryObjectui64v(starts[slot].Id, BrutalForge.Graphics.QueryResult.Result, start);
            Gpu.GetQueryObjectui64v(ends[slot].Id, BrutalForge.Graphics.QueryResult.Result, end);
            Milliseconds = (float)((end[0] - start[0]) / 1_000_000d);
            pending[slot] = false;
        }
    }
    /// <summary>Releases queries on their owning OpenGL context.</summary>
    public void Dispose()
    {
        Gpu.DeleteQueries(starts);
        Gpu.DeleteQueries(ends);
    }
}
