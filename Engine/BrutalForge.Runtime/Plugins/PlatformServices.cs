namespace BrutalForge.Runtime.Plugins;

/// <summary>
/// Static bootstrap for optional platform services (e.g. Steam, Epic Online Services). Games call this instead of referencing
/// a specific platform. Several platform plugins may be enabled at once; each decides at session start whether it applies to
/// this launch (for example, Epic only signs in when started by the Epic Games Launcher).
/// Setting <see cref="SelectionVariable"/> (the editor's Project &gt; Play Platform menu does this) runs one platform only.
/// </summary>
public static class PlatformServices
{
    private static readonly List<IPlatformServices> adapters = [];

    /// <summary>Environment variable naming the only platform to run: a platform <see cref="IPlatformServices.Name"/>,
    /// <see cref="NoPlatform"/>, or <see cref="Automatic"/> (also when unset).</summary>
    public const string SelectionVariable = "BRUTALFORGE_PLATFORM";
    /// <summary><see cref="SelectionVariable"/> value that lets every platform decide for itself.</summary>
    public const string Automatic = "Auto";
    /// <summary><see cref="SelectionVariable"/> value that runs no platform (offline).</summary>
    public const string NoPlatform = "None";

    /// <summary>The platform this process was told to use, or null when every platform decides for itself.</summary>
    public static string? Selected => Environment.GetEnvironmentVariable(SelectionVariable)?.Trim() is { Length: > 0 } value
        && !value.Equals(Automatic, StringComparison.OrdinalIgnoreCase) ? value : null;

    /// <summary>True when <paramref name="name"/> was chosen explicitly. A chosen platform should start even when it would
    /// otherwise skip this launch (for example, Epic outside the Epic Games Launcher).</summary>
    public static bool IsSelected(string name) => Selected?.Equals(name, StringComparison.OrdinalIgnoreCase) == true;

    /// <summary>Names of the registered platforms, in registration order.</summary>
    public static IReadOnlyList<string> Names => Snapshot().Select(adapter => adapter.Name).ToArray();

    // Platforms allowed to run in this process.
    private static IPlatformServices[] Active() => Selected == null ? Snapshot() : Snapshot().Where(adapter => IsSelected(adapter.Name)).ToArray();

    /// <summary>Register an implementation from a plugin. Registering the same instance twice has no effect.</summary>
    public static void Register(IPlatformServices value)
    {
        ArgumentNullException.ThrowIfNull(value);
        lock (adapters)
            if (!adapters.Contains(value)) adapters.Add(value);
    }

    private static IPlatformServices[] Snapshot()
    {
        lock (adapters) return adapters.ToArray();
    }

    /// <summary>Start a session on every registered platform. Returns a no-op disposable if no platform is available.</summary>
    public static IDisposable StartSession(string projectRoot)
    {
        // Platform adapters must register before the player starts its session and creates a graphics window.
        PluginRuntime.Load(projectRoot);
        var sessions = new List<IDisposable>();
        try
        {
            foreach (var adapter in Active())
                if (adapter.StartSession(projectRoot) is { } session) sessions.Add(session);
        }
        catch
        {
            Dispose(sessions);
            throw;
        }
        return sessions.Count == 0 ? NoOp.Instance : new Sessions(sessions);
    }

    /// <summary>True if any platform requests a restart (e.g. Steam relaunch).</summary>
    public static bool RestartRequested => Active().Any(adapter => adapter.RestartRequested);

    /// <summary>First error message reported by a platform, if any.</summary>
    public static string? LastError => Active().Select(adapter => adapter.LastError).FirstOrDefault(error => error != null);

    /// <summary>True if a platform overlay (e.g. the Steam or Epic overlay) is currently active.</summary>
    public static bool OverlayActive => Active().Any(adapter => adapter.OverlayActive);

    /// <summary>Call each frame to process platform callbacks.</summary>
    public static void Update()
    {
        foreach (var adapter in Active())
            adapter.Update();
    }

    private static void Dispose(List<IDisposable> sessions)
    {
        List<Exception>? errors = null;
        // Reverse start order, so a later platform never outlives one it may rely on.
        for (var i = sessions.Count - 1; i >= 0; i--)
        {
            try { sessions[i].Dispose(); }
            catch (Exception error) { (errors ??= []).Add(error); }
        }
        if (errors != null) throw new AggregateException("A platform session failed to shut down.", errors);
    }

    private sealed class Sessions(List<IDisposable> sessions) : IDisposable
    {
        private bool disposed;
        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            PlatformServices.Dispose(sessions);
        }
    }

    private sealed class NoOp : IDisposable
    {
        public static readonly NoOp Instance = new();
        public void Dispose() { }
    }
}
