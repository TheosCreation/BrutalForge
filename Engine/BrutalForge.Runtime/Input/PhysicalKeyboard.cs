namespace BrutalForge.Runtime.Input;

/// <summary>
/// Whether a real keyboard is attached. Desktops always have one; on phones and tablets the platform backend reports
/// external keyboards as they come and go, so games can hide keyboard-only settings (key rebinding) on a touch screen.
/// </summary>
public static class PhysicalKeyboard
{
    private static volatile bool reported, connected;

    /// <summary>A keyboard is attached (always true where the platform does not report keyboards).</summary>
    public static bool Connected => !reported || connected;

    /// <summary>Called by a platform backend (any thread) with whether a keyboard is attached now.</summary>
    public static void Report(bool attached)
    {
        connected = attached;
        reported = true;
    }
}
