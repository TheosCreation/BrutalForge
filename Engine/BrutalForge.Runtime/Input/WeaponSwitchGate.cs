namespace BrutalForge.Runtime.Input;

internal sealed class WeaponSwitchGate
{
    private double next;
    public bool TrySwitch(double now, Func<bool> switchWeapon, float delay = .05f)
    {
        if (now < next || !switchWeapon())
            return false;
        return Accept(now, delay);
    }
    public bool Accept(double now, float delay = .05f)
    {
        if (now < next)
            return false;
        next = now + Math.Max(.01f, delay);
        return true;
    }
}
