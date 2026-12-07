using Brutal.GlfwApi;

namespace BrutalForge.Runtime.Rendering;

/// <summary>
/// How many times a second the screen the game shows on refreshes: the frame rate worth rendering at. Platforms whose
/// window backend cannot tell (Android, where the system or a vendor's game mode may switch the panel's rate while the game
/// runs) report it with <see cref="Report"/>; elsewhere it comes from the primary monitor's video mode.
/// </summary>
public static class DisplayRefreshRate
{
    private static volatile float reported;

    /// <summary>The current refresh rate in hertz; 60 when unknown.</summary>
    public static float Hertz
    {
        get
        {
            if (reported > 0)
                return reported;
            try
            {
                var monitor = Glfw.PrimaryMonitor;
                if (monitor.NativeHandle != 0 && monitor.VideoMode.RefreshRate > 0)
                    return monitor.VideoMode.RefreshRate;
            }
            catch (Exception error) when (error is DllNotFoundException or EntryPointNotFoundException or InvalidOperationException) { }
            return 60;
        }
    }

    /// <summary>Called by a platform backend (any thread) when the display's refresh rate is known or changes.</summary>
    public static void Report(float hertz)
    {
        if (float.IsFinite(hertz) && hertz > 0)
            reported = hertz;
    }
}
