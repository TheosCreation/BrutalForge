namespace BrutalForge.Runtime.Player;

/// <summary>Accumulates simulation time while limiting catch-up work in each rendered frame.</summary>
public sealed class FixedStepClock
{
    private double accumulated;
    private int steps;
    private readonly int maxSteps;

    /// <summary>Creates a clock with a positive fixed interval and catch-up limit.</summary>
    public FixedStepClock(double stepSeconds, int maxSteps = 4)
    {
        if (!double.IsFinite(stepSeconds) || stepSeconds <= 0)
            throw new ArgumentOutOfRangeException(nameof(stepSeconds));
        if (maxSteps <= 0)
            throw new ArgumentOutOfRangeException(nameof(maxSteps));
        StepSeconds = stepSeconds;
        this.maxSteps = maxSteps;
    }

    /// <summary>Duration of one simulation step in seconds.</summary>
    public double StepSeconds
    {
        get;
    }
    /// <summary>Remaining fraction of a step, for interpolated rendering after completing the frame.</summary>
    public double Interpolation => Math.Clamp(accumulated / StepSeconds, 0, 1);

    /// <summary>Adds elapsed simulation time. Paused callers may omit this or add exactly one step.</summary>
    public void Accumulate(double seconds)
    {
        if (!double.IsFinite(seconds) || seconds < 0)
            throw new ArgumentOutOfRangeException(nameof(seconds));
        accumulated += seconds;
    }

    /// <summary>Consumes one complete interval if time and this frame's catch-up budget permit it.</summary>
    public bool TryStep()
    {
        if (steps >= maxSteps || accumulated < StepSeconds)
            return false;
        accumulated -= StepSeconds;
        steps++;
        return true;
    }

    /// <summary>Drops unprocessed whole intervals, preserving the fractional remainder for the next frame.</summary>
    public void CompleteFrame()
    {
        if (accumulated >= StepSeconds)
            accumulated %= StepSeconds;
        steps = 0;
    }

    /// <summary>Clears pending time and resets the catch-up budget.</summary>
    public void Reset()
    {
        accumulated = 0;
        steps = 0;
    }
}
