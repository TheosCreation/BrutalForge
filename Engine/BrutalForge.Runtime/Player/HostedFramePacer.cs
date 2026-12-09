using System.Diagnostics;
using System.Runtime.InteropServices;
using BrutalForge.Runtime.Rendering;

namespace BrutalForge.Runtime.Player;

/// <summary>
/// Paces a player hosted by the editor. Its window stays hidden, so presenting does not wait for vsync. With the game's
/// vsync on, the loop is paced to the display's refresh rate (what the editor's Game view can show); with vsync off it runs
/// unlimited, like a standalone player. Fixed-step simulation is unaffected; only surplus frames go.
/// </summary>
internal sealed class HostedFramePacer : IDisposable
{
    private static readonly long RefreshCheckInterval = Stopwatch.Frequency * 2;
    private long deadline, nextRefreshCheck;
    private nint timer;
    private bool timerUnavailable;

    /// <summary>The display's refresh rate, rechecked every two seconds: the editor's Game view capture rate.</summary>
    public int FramesPerSecond { get; private set; } = 60;

    /// <summary>Re-reads the display refresh rate when due. Call once per frame.</summary>
    public void Update()
    {
        var now = Stopwatch.GetTimestamp();
        if (now < nextRefreshCheck)
            return;
        nextRefreshCheck = now + RefreshCheckInterval;
        FramesPerSecond = Math.Clamp((int)MathF.Round(DisplayRefreshRate.Hertz), 30, 1000);
    }

    /// <summary>
    /// With <paramref name="vsync"/>, waits until this frame's slot ends; a late frame starts a new cadence instead of
    /// bursting to catch up. Without it returns at once.
    /// </summary>
    public void Wait(bool vsync)
    {
        var now = Stopwatch.GetTimestamp();
        if (!vsync)
        {
            deadline = now;
            return;
        }
        var interval = Stopwatch.Frequency / FramesPerSecond;
        if (deadline > now)
        {
            Sleep(deadline - now);
            deadline += interval;
        }
        else
            deadline = now + interval;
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
