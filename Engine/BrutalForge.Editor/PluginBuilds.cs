namespace BrutalForge.Editor;

public sealed partial class EditorApp
{
    private readonly List<(string Label, Action Action, bool Enabled)> pluginBuildMenus = [];
    private readonly List<Action> pluginWindows = [];
    private readonly System.Collections.Concurrent.ConcurrentQueue<string> pluginConsoleOutput = new();
    private readonly List<BrutalForge.Editor.Contracts.EditorPlayerSettingsSection> pluginPlayerSettings = [];
    private string[] playerBuildTargets = ["win-x64"];
    private Func<IReadOnlyDictionary<string, string>, CancellationToken, Task<string>>? playerPublisher;

    private void RequestPluginPublish(Func<string, CancellationToken, Task<string>> publisher)
        => RequestPluginBuildPublish(["win-x64"], (outputs, token) => publisher(outputs["win-x64"], token));

    private void RequestTargetPlayerPublish(params string[] targets)
    {
        if (targets is not [BuildSupport.AndroidTarget])
            ValidateBuildTargets(targets);
        RequestPlayerPublish();
        if (playerCompileRequested && playerBuildOutputDirectory != null) playerBuildTargets = targets.ToArray();
    }
    private static void ValidateBuildTargets(string[] targets)
    {
        if (targets.Length == 0 || targets.Distinct().Count() != targets.Length || targets.Any(target => target is not ("win-x64" or "linux-x64")))
            throw new ArgumentException("Choose Windows x64, Linux x64, or both.", nameof(targets));
    }
    private void RequestPluginBuildPublish(string[] targets, Func<IReadOnlyDictionary<string, string>, CancellationToken, Task<string>> publisher)
    {
        if (play != null || playerBuildTask != null || playerCompileRequested)
            throw new InvalidOperationException("Wait for Play or the current build to finish before uploading.");
        ValidateBuildTargets(targets);
        RequestPlayerPublish();
        if (playerCompileRequested && playerBuildOutputDirectory != null)
        {
            // Each upload gets a fresh directory so stale files cannot enter its depot.
            playerBuildOutputDirectory = Path.Combine(playerBuildOutputDirectory, "build-" + Guid.NewGuid().ToString("N"));
            playerBuildTargets = targets.ToArray();
            playerPublisher = publisher;
        }
    }
}
