using System.Text.Json;
using Brutal.ImGuiApi;
using BrutalForge.Editor.Contracts;
using BrutalForge.Runtime.Text;

namespace BrutalForge.Editor;

/// <summary>
/// File &gt; Build Player: one window to choose platforms and stores. Every ticked platform is built once into a fresh
/// folder, then each ticked store uploads the builds it takes. The setup is remembered per project, so the next build
/// starts with the same choices.
/// </summary>
public sealed partial class EditorApp
{
    private static readonly (string Id, string Name)[] BuildPlatforms = [("win-x64", "Windows"), ("linux-x64", "Linux"), (BuildSupport.AndroidTarget, "Android")];
    private readonly List<EditorPublishDestination> publishDestinations = [];
    private bool buildPlayerOpen;
    private BuildSetup? buildSetup;
    private readonly ImInputString buildOutputField = new(1024);
    private string buildPlayerMessage = "";
    // Android.json "versionCode", read when the window opens and after a build changes it (not every frame).
    private long? shownVersionCode;

    private long AndroidVersionCode() => AndroidSettings()["versionCode"]?.GetValue<long>() ?? 1;

    /// <summary>The choices of the last build, kept in the project's editor preferences folder.</summary>
    private sealed class BuildSetup
    {
        public List<string> Platforms { get; set; } = ["win-x64"];
        public string AndroidFormat { get; set; } = "apk";
        /// <summary>Ticked uploads as <c>store:platform</c> pairs (<c>steam:win-x64</c>): a store only takes the platforms ticked under it.</summary>
        public List<string> Destinations { get; set; } = [];
        public string OutputDirectory { get; set; } = "";
        public string Profile { get; set; } = "";
        /// <summary>Raise ProjectSettings/Android.json "versionCode" by one before each Android build.</summary>
        public bool IncreaseVersionCode { get; set; } = true;
    }

    private string BuildSetupPath => Path.Combine(preferences.DirectoryPath, "build-setup.json");

    private BuildSetup Setup()
    {
        if (buildSetup != null)
            return buildSetup;
        try
        {
            if (File.Exists(BuildSetupPath))
                buildSetup = JsonSerializer.Deserialize<BuildSetup>(File.ReadAllText(BuildSetupPath));
        }
        catch (Exception error) when (error is IOException or JsonException or UnauthorizedAccessException)
        {
            buildPlayerMessage = "Could not read the last build setup: " + error.Message;
        }
        buildSetup ??= new();
        // Entries without a platform came from the first version of this window, which ticked stores, not uploads per platform.
        buildSetup.Destinations.RemoveAll(entry => !entry.Contains(':'));
        buildOutputField.SetValue(buildSetup.OutputDirectory.AsSpan());
        return buildSetup;
    }

    private void SaveBuildSetup()
    {
        try
        {
            Directory.CreateDirectory(preferences.DirectoryPath);
            File.WriteAllText(BuildSetupPath, JsonSerializer.Serialize(Setup(), new JsonSerializerOptions { WriteIndented = true }));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            AddConsoleMessage("Could not save the build setup: " + error.Message, ConsoleSeverity.Warning);
        }
    }

    private IEnumerable<EditorPublishDestination> AllPublishDestinations() => publishDestinations.Prepend(GooglePlayDestination());

    private static string Upload(EditorPublishDestination destination, string platform) => destination.Id + ":" + platform;

    /// <summary>The platforms a store uploads: ticked under it, and themselves ticked to build.</summary>
    private static string[] UploadedPlatforms(BuildSetup setup, EditorPublishDestination destination)
        => BuildPlatforms.Select(p => p.Id).Where(id => destination.Targets.Contains(id) && setup.Platforms.Contains(id) && setup.Destinations.Contains(Upload(destination, id))).ToArray();

    private static void Toggle(List<string> list, string id, bool on)
    {
        list.Remove(id);
        if (on)
            list.Add(id);
    }

    private void BuildPlayerMenuItems()
    {
        if (ImGui.MenuItem(U8.Get(L("Build Player..."))))
        {
            buildPlayerOpen = true;
            shownVersionCode = null;
        }
        var setup = Setup();
        ImGui.BeginDisabled(setup.Platforms.Count == 0 || setup.OutputDirectory.Length == 0 || play != null || playerBuildTask != null || playerCompileRequested);
        if (ImGui.MenuItem("Build Again"u8))
            Try(StartSetupBuild);
        ImGui.EndDisabled();
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            ImGui.SetTooltip(U8.Get("Builds with the last setup: " + DescribeSetup(setup)));
    }

    private string DescribeSetup(BuildSetup setup)
    {
        var parts = BuildPlatforms.Where(p => setup.Platforms.Contains(p.Id)).Select(p =>
        {
            var stores = AllPublishDestinations().Where(d => UploadedPlatforms(setup, d).Contains(p.Id)).Select(d => d.Name).ToList();
            return stores.Count == 0 ? p.Name : p.Name + " to " + string.Join(" + ", stores);
        }).ToList();
        return parts.Count == 0 ? "no platforms" : string.Join(", ", parts);
    }

    private void DrawBuildPlayerWindow()
    {
        if (!buildPlayerOpen)
            return;
        var setup = Setup();
        ImGui.SetNextWindowSize(new Brutal.Numerics.float2(560, 0), ImGuiCond.FirstUseEver);
        if (ImGui.Begin("Build Player"u8, ref buildPlayerOpen, ImGuiWindowFlags.NoDocking | ImGuiWindowFlags.NoCollapse))
        {
            var changed = false;
            var androidAvailable = BuildSupport.AndroidAvailable;
            var androidInstalled = androidAvailable && BuildSupport.AndroidInstalled;
            var destinations = AllPublishDestinations().ToList();
            var googlePlay = destinations.Any(d => d.Id == GooglePlayDestinationId && UploadedPlatforms(setup, d).Length > 0);

            // One row per platform; under it, only the stores that take that platform's build.
            ImGui.SeparatorText("Platforms and stores"u8);
            foreach (var (id, name) in BuildPlatforms)
            {
                var android = id == BuildSupport.AndroidTarget;
                var on = setup.Platforms.Contains(id);
                ImGui.BeginDisabled(android && !androidInstalled);
                if (ImGui.Checkbox(U8.Get(name), ref on))
                {
                    Toggle(setup.Platforms, id, on);
                    changed = true;
                }
                ImGui.EndDisabled();
                if (android)
                {
                    AndroidDisabledTooltip(androidInstalled, androidAvailable);
                    if (on && androidInstalled)
                    {
                        ImGui.SameLine();
                        ImGui.BeginDisabled(googlePlay);
                        var bundle = googlePlay || setup.AndroidFormat == "aab";
                        ImGui.SetNextItemWidth(170);
                        if (ImGui.BeginCombo("##android-format"u8, bundle ? "App Bundle (.aab)"u8 : "APK (.apk)"u8))
                        {
                            if (ImGui.Selectable("APK (.apk)"u8, !bundle)) { setup.AndroidFormat = "apk"; changed = true; }
                            if (ImGui.Selectable("App Bundle (.aab)"u8, bundle)) { setup.AndroidFormat = "aab"; changed = true; }
                            ImGui.EndCombo();
                        }
                        ImGui.EndDisabled();
                        if (googlePlay && ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                            ImGui.SetTooltip("Google Play takes App Bundles."u8);
                    }
                }
                var stores = destinations.Where(d => d.Targets.Contains(id)).ToList();
                if (stores.Count == 0)
                    continue;
                ImGui.Indent(28);
                var first = true;
                foreach (var destination in stores)
                {
                    if (!first)
                        ImGui.SameLine(0, 24);
                    first = false;
                    var key = Upload(destination, id);
                    var upload = setup.Destinations.Contains(key);
                    var reason = destination.Unavailable?.Invoke();
                    // A store under an unticked platform stays visible but off: nothing of that platform is built.
                    ImGui.BeginDisabled(!on || reason != null && !upload);
                    var shown = upload && on;
                    if (ImGui.Checkbox(U8.Get("Upload to " + destination.Name + "##" + key), ref shown))
                    {
                        Toggle(setup.Destinations, key, shown);
                        changed = true;
                    }
                    ImGui.EndDisabled();
                    if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled)
                        && (!on ? "Tick " + name + " to build it first." : reason ?? destination.Description) is { Length: > 0 } tip)
                        ImGui.SetTooltip(U8.Get(tip));
                }
                if (android && on && androidInstalled)
                {
                    shownVersionCode ??= AndroidVersionCode();
                    ImGui.TextDisabled(U8.Get("Version code " + shownVersionCode));
                    ImGui.SameLine(0, 24);
                    var increase = setup.IncreaseVersionCode;
                    if (ImGui.Checkbox(U8.Get("Increase to " + (shownVersionCode + 1) + " when building"), ref increase))
                    {
                        setup.IncreaseVersionCode = increase;
                        changed = true;
                    }
                    if (ImGui.IsItemHovered())
                        ImGui.SetTooltip(googlePlay
                            ? "Every Google Play upload needs a higher version code; the upload also raises it above the latest one on Google Play."u8
                            : "Devices only install an update over an older install when its version code is higher."u8);
                }
                ImGui.Unindent(28);
            }

            ImGui.SeparatorText("Output"u8);
            ImGui.SetNextItemWidth(-90);
            if (ImGui.InputText("##build-output"u8, buildOutputField))
            {
                setup.OutputDirectory = buildOutputField.ToString().Trim();
                changed = true;
            }
            ImGui.SameLine();
            if (ImGui.Button("Browse..."u8))
                Try(() =>
                {
                    var start = Directory.Exists(setup.OutputDirectory) ? setup.OutputDirectory : project.Root;
                    if ((dialogs ?? throw new InvalidOperationException("The folder picker is unavailable.")).PickFolder(start) is { } folder)
                    {
                        setup.OutputDirectory = Path.GetFullPath(folder);
                        buildOutputField.SetValue(setup.OutputDirectory.AsSpan());
                        SaveBuildSetup();
                    }
                });
            var profiles = playerBuildProfiles ??= PlayerBuildProfile.Load(project);
            if (profiles.Length > 0)
            {
                var current = profiles.FirstOrDefault(p => p.Id == setup.Profile);
                ImGui.SetNextItemWidth(260);
                if (ImGui.BeginCombo("Content"u8, U8.Get(current == null ? "Full game" : L(current.Name))))
                {
                    if (ImGui.Selectable("Full game"u8, current == null)) { setup.Profile = ""; changed = true; }
                    foreach (var profile in profiles)
                        if (ImGui.Selectable(U8.Get(L(profile.Name) + "##" + profile.Id), profile == current)) { setup.Profile = profile.Id; changed = true; }
                    ImGui.EndCombo();
                }
            }

            ImGui.SeparatorText("Settings"u8);
            ImGui.BeginDisabled(!androidInstalled);
            if (ImGui.Button("Android Signing..."u8))
                androidSigningOpen = true;
            ImGui.SameLine();
            if (ImGui.Button("Google Play Upload Settings..."u8))
                googlePlayOpen = true;
            ImGui.EndDisabled();
            ImGui.SameLine();
            ImGui.BeginDisabled(!androidAvailable || play != null || playerBuildTask != null || playerCompileRequested);
            if (ImGui.Button(androidInstalled ? "Repair Android Build Support"u8 : "Install Android Build Support..."u8))
                Try(RequestAndroidBuildSupportInstall);
            ImGui.EndDisabled();
            if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                ImGui.SetTooltip(U8.Get("Downloads the .NET Android workload, Android SDK, Java JDK and NDK (several GB) into " + BuildSupport.AndroidRoot
                    + ". The workload install may ask for administrator rights."));
            foreach (var item in pluginBuildMenus)
            {
                ImGui.BeginDisabled(!item.Enabled || play != null || playerBuildTask != null || playerCompileRequested);
                if (ImGui.Button(U8.Get(item.Label))) Try(item.Action);
                ImGui.EndDisabled();
            }

            if (changed)
                SaveBuildSetup();
            ImGui.Separator();
            var busy = play != null || playerBuildTask != null || playerCompileRequested;
            ImGui.BeginDisabled(busy || setup.Platforms.Count == 0);
            if (ImGui.Button(U8.Get(AllPublishDestinations().Any(d => UploadedPlatforms(setup, d).Length > 0) ? "Build and Upload" : "Build"), new Brutal.Numerics.float2(160, 0)))
                Try(() =>
                {
                    buildPlayerMessage = "";
                    StartSetupBuild();
                    if (playerCompileRequested)
                        buildPlayerOpen = false;
                });
            ImGui.EndDisabled();
            ImGui.SameLine();
            ImGui.TextDisabled(U8.Get(busy ? "Wait for Play or the current build to finish." : DescribeSetup(setup)));
            if (buildPlayerMessage.Length > 0)
                ImGui.TextWrapped(U8.Get(buildPlayerMessage));
        }
        ImGui.End();
    }

    private void SetAndroidVersionCode(long versionCode)
    {
        var settings = AndroidSettings();
        settings["versionCode"] = versionCode;
        SaveAndroidSettings(settings);
    }

    /// <summary>Starts a build of the remembered setup: validates every ticked store first, so nothing builds when one is misconfigured.</summary>
    private void StartSetupBuild()
    {
        if (play != null || playerBuildTask != null || playerCompileRequested)
            throw new InvalidOperationException("Wait for Play or the current build to finish before building.");
        var setup = Setup();
        var targets = BuildPlatforms.Select(p => p.Id).Where(setup.Platforms.Contains).ToArray();
        if (targets.Length == 0)
            throw new InvalidOperationException("Choose at least one platform.");
        if (targets.Contains(BuildSupport.AndroidTarget) && !BuildSupport.AndroidInstalled)
            throw new InvalidOperationException("Android build support is not installed (File > Build Player > Install Android Build Support).");
        var output = setup.OutputDirectory;
        if (output.Length == 0 || !Path.IsPathFullyQualified(output))
        {
            output = (dialogs ?? throw new InvalidOperationException("The folder picker is unavailable.")).PickFolder(project.Root) ?? "";
            if (output.Length == 0)
                return;
            setup.OutputDirectory = Path.GetFullPath(output);
            buildOutputField.SetValue(setup.OutputDirectory.AsSpan());
        }
        var profile = (playerBuildProfiles ??= PlayerBuildProfile.Load(project)).FirstOrDefault(p => p.Id == setup.Profile);
        var destinations = AllPublishDestinations().Where(d => UploadedPlatforms(setup, d).Length > 0).ToList();
        var uploads = new List<(string Name, string[] Targets, Func<IReadOnlyDictionary<string, string>, CancellationToken, Task<string>> Upload)>();
        foreach (var destination in destinations)
            if (destination.Unavailable?.Invoke() is { } reason)
                throw new InvalidOperationException(destination.Name + ": " + reason);
        // Raised before the stores prepare, so Google Play starts from it; put back when a store stops the build.
        long? previousVersionCode = null;
        if (setup.IncreaseVersionCode && targets.Contains(BuildSupport.AndroidTarget))
        {
            previousVersionCode = AndroidVersionCode();
            SetAndroidVersionCode(previousVersionCode.Value + 1);
        }
        try
        {
            foreach (var destination in destinations)
            {
                var taken = UploadedPlatforms(setup, destination);
                uploads.Add((destination.Name, taken, destination.Prepare(taken)));
            }
        }
        catch when (previousVersionCode is { } previous)
        {
            SetAndroidVersionCode(previous);
            throw;
        }
        shownVersionCode = null;
        SaveBuildSetup();
        androidPackageFormat = destinations.Any(d => d.Id == GooglePlayDestinationId) ? "aab" : setup.AndroidFormat;
        var directory = profile != null ? profile.OutputDirectory(setup.OutputDirectory, targets.Length == 1 ? targets[0] : "all") : setup.OutputDirectory;
        // Each upload gets a fresh directory so stale files cannot enter a store's depot.
        if (uploads.Count > 0)
            directory = Path.Combine(directory, "build-" + DateTime.Now.ToString("yyyyMMdd-HHmmss"));
        playerBuildProfile = profile;
        playerBuildTargets = targets;
        playerBuildOutputDirectory = directory;
        playerPublisher = uploads.Count == 0 ? null : async (outputs, token) =>
        {
            var results = new System.Text.StringBuilder();
            var failed = new List<string>();
            foreach (var (name, taken, upload) in uploads)
            {
                token.ThrowIfCancellationRequested();
                buildProgressMessage = "Uploading to " + name + "...";
                try
                {
                    results.AppendLine(name + ": " + await upload(taken.ToDictionary(t => t, t => outputs[t]), token));
                }
                catch (Exception error) when (error is not OperationCanceledException)
                {
                    failed.Add(name);
                    results.AppendLine(name + " failed: " + error.GetBaseException().Message);
                }
            }
            // Every store is tried even when one fails; the build then reports failure with each store's result.
            if (failed.Count > 0)
                throw new InvalidOperationException("Upload failed for " + string.Join(", ", failed) + "." + Environment.NewLine + results);
            return results.ToString().TrimEnd();
        };
        playerCompileRequested = true;
        status = "Building " + DescribeSetup(setup) + "...";
    }
}
