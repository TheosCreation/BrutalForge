namespace BrutalForge.Runtime.Plugins;

/// <summary>Static bootstrap for optional platform services (e.g. Steam). Games call this instead of referencing a specific platform.</summary>
public static class PlatformServices
{
    private static IPlatformServices? _impl;

    /// <summary>Register an implementation from a plugin.</summary>
    public static void Register(IPlatformServices value) => _impl = value;

    /// <summary>Start a platform session. Returns a no-op disposable if no platform is available.</summary>
    public static IDisposable StartSession(string projectRoot)
    {
        // Platform adapters must register before the player starts its session and creates a graphics window.
        PluginRuntime.Load(projectRoot);
        if (_impl == null) return NoOp.Instance;
        return _impl.StartSession(projectRoot) ?? NoOp.Instance;
    }

    /// <summary>True if the platform requests a restart (e.g. Steam relaunch).</summary>
    public static bool RestartRequested => _impl?.RestartRequested == true;

    /// <summary>Last error message from the platform, if any.</summary>
    public static string? LastError => _impl?.LastError;

    /// <summary>True if the platform overlay (e.g. Steam overlay) is currently active.</summary>
    public static bool OverlayActive => _impl?.OverlayActive == true;

    /// <summary>Call each frame to process platform callbacks.</summary>
    public static void Update() => _impl?.Update();

    private sealed class NoOp : IDisposable
    {
        public static readonly NoOp Instance = new();
        public void Dispose() { }
    }
}
