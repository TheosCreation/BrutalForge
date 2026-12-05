using System.Diagnostics;

namespace BrutalForge.Runtime.Player;

/// <summary>Measures frame timing and process memory without coupling the player to a renderer.</summary>
public sealed class FrameStatistics
{
    private readonly Func<double> sampleSeconds;
    private readonly Func<long> sampleAllocated;
    private readonly Func<long> sampleWorkingSet;
    private double previous, frameStart, window, worst;
    private long allocatedStart, allocatedWindow;
    private int frames;
    private double phaseStart;
    private readonly double[] phaseWindow = new double[FramePhaseCount];
    private readonly float[] phaseMilliseconds = new float[FramePhaseCount];
    private int stepsWindow;

    /// <summary>The frame phases <see cref="EndPhase"/> times: input and update, fixed steps, after the steps, render, frame end.</summary>
    public const int FramePhaseCount = 5;

    /// <summary>Creates statistics using monotonic timestamps and current-thread allocation measurements.</summary>
    public FrameStatistics() : this(CreateClock(), GC.GetAllocatedBytesForCurrentThread, () => Environment.WorkingSet) { }

    internal FrameStatistics(Func<double> sampleSeconds, Func<long> sampleAllocated, Func<long> sampleWorkingSet)
    {
        this.sampleSeconds = sampleSeconds;
        this.sampleAllocated = sampleAllocated;
        this.sampleWorkingSet = sampleWorkingSet;
        previous = sampleSeconds();
    }

    private static Func<double> CreateClock()
    {
        var start = Stopwatch.GetTimestamp();
        return () => Stopwatch.GetElapsedTime(start).TotalSeconds;
    }

    /// <summary>Elapsed time on the measurement clock in seconds.</summary>
    public double ElapsedSeconds
    {
        get; private set;
    }
    /// <summary>Elapsed frame interval clamped to the range zero to 0.1 seconds for variable updates.</summary>
    public double DeltaSeconds
    {
        get; private set;
    }
    /// <summary>Unclamped nonnegative frame interval used for performance measurements.</summary>
    public double FrameSeconds
    {
        get; private set;
    }
    /// <summary>Average frames per second in the most recently completed half-second window.</summary>
    public float FramesPerSecond
    {
        get; private set;
    }
    /// <summary>Average frame duration in milliseconds over the last completed window.</summary>
    public float FrameMilliseconds
    {
        get; private set;
    }
    /// <summary>Longest frame interval in milliseconds over the last completed window.</summary>
    public float WorstFrameMilliseconds
    {
        get; private set;
    }
    /// <summary>CPU wall time in milliseconds between the last begin and end calls.</summary>
    public float CpuMilliseconds
    {
        get; private set;
    }
    /// <summary>Average current-thread allocation per frame over the last completed window.</summary>
    public double AllocatedBytesPerFrame
    {
        get; private set;
    }
    /// <summary>Process working set sampled at the end of the last completed window, in mebibytes.</summary>
    public double WorkingSetMegabytes
    {
        get; private set;
    }

    /// <summary>Average CPU milliseconds per frame of each phase (see <see cref="FramePhaseCount"/>) over the last completed window.</summary>
    public ReadOnlySpan<float> PhaseMilliseconds => phaseMilliseconds;
    /// <summary>Average fixed simulation steps per frame over the last completed window.</summary>
    public float StepsPerFrame
    {
        get; private set;
    }
    /// <summary>Ends frame phase <paramref name="phase"/>, which ran since the previous phase ended (or the frame began).</summary>
    public void EndPhase(int phase)
    {
        var now = sampleSeconds();
        phaseWindow[phase] += now - phaseStart;
        phaseStart = now;
    }
    /// <summary>Counts one fixed simulation step in this frame.</summary>
    public void CountStep() => stepsWindow++;

    /// <summary>Starts a frame and returns its clamped variable-update interval in seconds.</summary>
    public double BeginFrame()
    {
        var now = sampleSeconds();
        frameStart = now;
        phaseStart = now;
        allocatedStart = sampleAllocated();
        FrameSeconds = Math.Max(0, now - previous);
        previous = Math.Max(previous, now);
        ElapsedSeconds = Math.Max(ElapsedSeconds, now);
        DeltaSeconds = Math.Clamp(FrameSeconds, 0, .1);
        return DeltaSeconds;
    }

    /// <summary>Records completed-frame CPU and allocation costs and publishes rolling measurements.</summary>
    public void EndFrame()
    {
        CpuMilliseconds = (float)(Math.Max(0, sampleSeconds() - frameStart) * 1000);
        allocatedWindow += Math.Max(0, sampleAllocated() - allocatedStart);
        window += FrameSeconds;
        frames++;
        worst = Math.Max(worst, FrameSeconds);
        if (window < .5)
            return;
        FramesPerSecond = (float)(frames / window);
        FrameMilliseconds = (float)(window / frames * 1000);
        WorstFrameMilliseconds = (float)(worst * 1000);
        AllocatedBytesPerFrame = allocatedWindow / (double)frames;
        WorkingSetMegabytes = sampleWorkingSet() / 1048576d;
        for (var i = 0; i < FramePhaseCount; i++)
        {
            phaseMilliseconds[i] = (float)(phaseWindow[i] / frames * 1000);
            phaseWindow[i] = 0;
        }
        StepsPerFrame = stepsWindow / (float)frames;
        stepsWindow = 0;
        window = 0;
        frames = 0;
        worst = 0;
        allocatedWindow = 0;
    }
}
