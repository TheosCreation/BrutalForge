namespace BrutalForge.Editor.Contracts;

/// <summary>
/// A store the Build Player window can upload to (Steam, Epic Games Store, Google Play...). The window shows one checkbox
/// per destination; the editor builds every selected platform once, then hands each ticked destination the builds it supports.
/// </summary>
/// <param name="Id">Stable identifier, used to remember the last build setup (for example <c>steam</c>).</param>
/// <param name="Name">Name shown in the Build Player window.</param>
/// <param name="Targets">Runtime IDs the store takes (<c>win-x64</c>, <c>linux-x64</c>, <c>android-arm64</c>). Selecting the
/// destination needs at least one of them selected.</param>
/// <param name="Prepare">Called on the editor thread when the build starts, with the selected runtime IDs this destination
/// takes. It validates the saved settings (throw to stop before building) and returns the upload, which runs after every
/// build succeeded and receives the output folder of each of those runtime IDs.</param>
public sealed record EditorPublishDestination(string Id, string Name, IReadOnlyList<string> Targets,
    Func<IReadOnlyList<string>, Func<IReadOnlyDictionary<string, string>, CancellationToken, Task<string>>> Prepare)
{
    /// <summary>Optional tooltip for the destination's checkbox.</summary>
    public string Description { get; init; } = "";
    /// <summary>Optional reason the destination cannot be used now (missing settings or tools); null when ready.</summary>
    public Func<string?>? Unavailable { get; init; }
}
