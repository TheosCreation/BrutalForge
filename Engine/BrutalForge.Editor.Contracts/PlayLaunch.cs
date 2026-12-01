namespace BrutalForge.Editor.Contracts;

/// <summary>
/// One Play start, as the editor is about to launch it. The editor fills in the player executable and the arguments that
/// load the scene; <see cref="IPlayLaunchExtension"/>s then add arguments, helper processes (such as a dedicated server)
/// and extra player windows before anything starts.
/// </summary>
public sealed class PlayLaunch
{
    /// <summary>The built-in Play mode: one player, embedded in the editor.</summary>
    public const string Standalone = "Standalone";
    /// <summary>The Play mode chosen in Project > Play Mode: <see cref="Standalone"/> or a name an extension offers.</summary>
    public required string Mode { get; init; }
    /// <summary>The game's game.project.json.</summary>
    public required string ProjectFile { get; init; }
    /// <summary>The scene snapshot the players load.</summary>
    public required string ScenePath { get; init; }
    /// <summary>The player executable.</summary>
    public required string PlayerExecutable { get; init; }
    /// <summary>The built server executable when game.project.json declares a server project, else null.</summary>
    public string? ServerExecutable { get; init; }
    /// <summary>Arguments of the player embedded in the editor. Extensions may add to them.</summary>
    public required List<string> PlayerArguments { get; init; }
    /// <summary>Processes started first, in order; each with a ready line is waited for before the next starts.</summary>
    public List<PlayLaunchProcess> Processes { get; } = [];
    /// <summary>Extra players in their own windows with their own input, started after <see cref="Processes"/>.</summary>
    public List<PlayLaunchProcess> Players { get; } = [];
}

/// <summary>
/// A process the editor starts for Play and stops with it. <paramref name="Label"/> prefixes its Console output;
/// with <paramref name="ReadyLine"/> the editor waits (up to 30 seconds) until a line of its output starts with it.
/// </summary>
public sealed record PlayLaunchProcess(string Label, string Executable, IReadOnlyList<string> Arguments, string? ReadyLine = null);

/// <summary>Adds Play modes to Project > Play Mode and shapes every Play start, e.g. two connected players.</summary>
public interface IPlayLaunchExtension
{
    /// <summary>Play mode names this extension adds next to <see cref="PlayLaunch.Standalone"/>.</summary>
    IReadOnlyList<string> Modes { get; }
    /// <summary>Called for every Play start, whichever mode is chosen, before any process starts.</summary>
    void Configure(PlayLaunch launch);
}
