using System.Diagnostics;

namespace BrutalForge.Runtime.Platform;

/// <summary>
/// The on-screen keyboard. The UI reports each frame whether a text field has focus; a platform host that has a soft
/// keyboard (the Android activity) shows or hides it when that changes.
/// </summary>
public static class SoftKeyboard
{
    /// <summary>True while a text field has keyboard focus.</summary>
    public static bool Wanted { get; private set; }

    /// <summary>Raised on the game thread when <see cref="Wanted"/> changes.</summary>
    public static event Action<bool>? Changed;

    private static bool requested;

    /// <summary>Called by a text field that is being typed into this frame.</summary>
    public static void Request() => requested = true;

    /// <summary>Called once at the end of each UI frame; <paramref name="wanted"/> is ImGui's own text-input flag.</summary>
    public static void Update(bool wanted)
    {
        wanted |= requested;
        requested = false;
        if (wanted == Wanted) return;
        Wanted = wanted;
        Changed?.Invoke(wanted);
    }
}

/// <summary>
/// Opens web pages and other links (https, mailto) in the system's apps. Desktop players use the shell; platform hosts
/// without one (the Android activity) set <see cref="Handler"/>.
/// </summary>
public static class ExternalLinks
{
    /// <summary>Opens a link and returns true, or throws when it cannot. Null uses the operating system shell.</summary>
    public static Func<string, bool>? Handler { get; set; }

    /// <summary>Opens <paramref name="url"/>. Throws <see cref="InvalidOperationException"/> when no app can open it.</summary>
    public static void Open(string url)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(url);
        if (Handler is { } handler)
        {
            if (!handler(url)) throw new InvalidOperationException("No app can open " + url);
            return;
        }
        try
        {
            using var process = Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch (Exception error) when (error is System.ComponentModel.Win32Exception or PlatformNotSupportedException)
        {
            throw new InvalidOperationException(error.Message, error);
        }
    }
}

/// <summary>What to pick in <see cref="FilePicker.PickFiles"/>.</summary>
/// <param name="Title">Dialog title, where the platform shows one.</param>
/// <param name="Extensions">Allowed extensions without dots (for example "png"); empty allows any file.</param>
/// <param name="Multiple">Whether several files may be picked at once.</param>
public sealed record FilePickRequest(string Title, IReadOnlyList<string> Extensions, bool Multiple);

/// <summary>
/// Lets the player choose files from their device, for attachments and imports. Desktop players register the native file
/// dialog; the Android activity registers the system document picker, which hands back copies in the app's cache folder.
/// </summary>
public static class FilePicker
{
    /// <summary>Picks files and returns their local paths (empty when cancelled). Null when the platform cannot pick files.</summary>
    public static Func<FilePickRequest, Task<IReadOnlyList<string>>>? Handler { get; set; }

    /// <summary>True when this platform can pick files.</summary>
    public static bool Available => Handler != null;

    /// <summary>Asks the player for files. The task completes on another thread on some platforms.</summary>
    public static Task<IReadOnlyList<string>> PickFiles(FilePickRequest request)
        => Handler is { } handler ? handler(request) : Task.FromException<IReadOnlyList<string>>(new PlatformNotSupportedException("Picking files is not supported on this platform."));
}

/// <summary>
/// Problems a player should see although the game keeps running, such as a shader that does not compile on their GPU.
/// Every report is logged; a platform host whose log is out of the player's reach (the Android activity) also sets
/// <see cref="Handler"/> to show it, so a tester can copy the details without a debugger.
/// </summary>
public static class ProblemReports
{
    private static readonly HashSet<string> reported = new(StringComparer.Ordinal);

    /// <summary>Shows a report (title, details) to the player. Called on the thread that reports; null only logs.</summary>
    public static Action<string, string>? Handler { get; set; }

    /// <summary>Reports a problem once: the same title and details again are ignored.</summary>
    public static void Report(string title, string details)
    {
        lock (reported)
            if (reported.Count >= 20 || !reported.Add(title + "\n" + details))
                return;
        Logging.DebugConsole.Runtime.Warning($"{title}: {details}");
        try
        {
            Handler?.Invoke(title, details);
        }
        catch (Exception error)
        {
            Logging.DebugConsole.Runtime.Warning($"Could not show a problem report: {error.Message}");
        }
    }
}
