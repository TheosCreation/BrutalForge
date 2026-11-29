using System.Diagnostics;
using System.Runtime.InteropServices;

namespace BrutalForge.Runtime.Player;

/// <summary>
/// Paces a player hosted by the editor. Its window stays hidden, so SwapBuffers does not wait for vsync and the frame
/// loop would otherwise run as fast as the CPU and GPU allow, although the editor shows at most
/// <see cref="FramesPerSecond"/> game frames per second. Fixed-step simulation is unaffected; only surplus frames go.
/// </summary>
internal sealed class HostedFramePacer : IDisposable
{
    /// <summary>Matches the editor's Game view capture rate.</summary>
    public const int FramesPerSecond = 60;
    private static readonly long Interval = Stopwatch.Frequency / FramesPerSecond;
    private long deadline;
    private nint timer;
    private bool timerUnavailable;

    /// <summary>Waits until this frame's slot ends. A late frame starts a new cadence instead of bursting to catch up.</summary>
    public void Wait()
    {
        var now = Stopwatch.GetTimestamp();
        if (deadline > now)
        {
            Sleep(deadline - now);
            deadline += Interval;
        }
        else
            deadline = now + Interval;
    }

    private void Sleep(long ticks)
    {
        if (OperatingSystem.IsWindows() && !timerUnavailable)
        {
            // The default Windows timer resolution (15.6 ms) would turn Thread.Sleep into a 30 FPS cap.
            if (timer == 0)
            {
                timer = CreateWaitableTimerExW(0, 0, CreateWaitableTimerHighResolution, TimerAllAccess);
                timerUnavailable = timer == 0;
            }
            var due = -Math.Max(1, ticks * 10_000_000 / Stopwatch.Frequency);
            if (timer != 0 && SetWaitableTimer(timer, in due, 0, 0, 0, false))
            {
                WaitForSingleObject(timer, uint.MaxValue);
                return;
            }
        }
        // Elsewhere Thread.Sleep is precise; on old Windows round down so pacing never costs a whole frame.
        var milliseconds = (int)(ticks * 1000 / Stopwatch.Frequency);
        if (milliseconds > 0)
            Thread.Sleep(milliseconds);
    }

    public void Dispose()
    {
        if (timer != 0)
            CloseHandle(timer);
        timer = 0;
    }

    private const uint CreateWaitableTimerHighResolution = 0x2, TimerAllAccess = 0x1F0003;
    [DllImport("kernel32.dll")] private static extern nint CreateWaitableTimerExW(nint attributes, nint name, uint flags, uint access);
    [DllImport("kernel32.dll")] private static extern bool SetWaitableTimer(nint timer, in long dueTime, int period, nint completion, nint argument, bool resume);
    [DllImport("kernel32.dll")] private static extern uint WaitForSingleObject(nint handle, uint milliseconds);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(nint handle);
}
