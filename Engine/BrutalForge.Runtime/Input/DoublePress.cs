namespace BrutalForge.Runtime.Input;

internal sealed class DoublePress(double window = .3)
{
    private double first = double.NegativeInfinity;
    private bool held;
    public bool Update(bool down, double now, bool enabled)
    {
        var pressed = down && !held;
        held = down;
        if (!enabled)
        {
            first = double.NegativeInfinity;
            return false;
        }
        if (!pressed)
            return false;
        if (now - first <= window)
        {
            first = double.NegativeInfinity;
            return true;
        }
        first = now;
        return false;
    }
}
