using BrutalForge.Runtime.Text;
using Brutal.Numerics;
using BrutalForge.Runtime.Documents;
using System.Runtime.Loader;
using System.Diagnostics;
using Brutal.GlfwApi;
using Brutal.ImGuiApi;
using BrutalForge.Runtime.Projects;
using BrutalForge.Runtime.Assets;
using BrutalForge.Runtime.Diagnostics;
using BrutalForge.Runtime.Logging;
using BrutalForge.Runtime.Scenes;
using BrutalForge.Runtime.Rendering;
using BrutalForge.Runtime.Threading;
using BrutalForge.Editor.Contracts;
using static BrutalForge.Graphics.Gpu;
using BrutalForge.Graphics;
namespace BrutalForge.Editor;

public sealed partial class EditorApp : IDisposable
{
    private static readonly bool profileUiSelection = Environment.GetEnvironmentVariable("BRUTALFORGE_PROFILE_UI_SELECTION") == "1";
    private GameProject project;
    private string? mainEditorContentChannel;
    private readonly EditorPreferences preferences;
    private EditorDocument document;
    private string? selected;
    private AssetNode? selectedNode;
    private AssetNode? selectedNodeRoot;
    private int selectionRevision;
    private bool selectionProfilePending;
    private long inspectorPrefabProfileTicks, inspectorRectProfileTicks, uiCanvasProfileTicks, uiCanvasNodeProfileTicks;
    private string status = "Ready";
    private Dictionary<string, ImInputString> buffers = [];
    private readonly List<(string Label, Action Action)> pluginMenus = [];
    private ISceneViewport? viewport;
    private ViewCamera camera = new(new(5, 4, 8), float3.Normalize(new(-5, -4, -8)), float3.UnitY);
    private string? cameraDocumentPath;
    private bool docked, rawEdit;
    private float yaw, pitch;
    private bool viewportRefreshDeferred; private DateTime lastEdit;
    private bool viewportDirtyValue;
    private string? viewportDirtySource;
    /// <summary>A full scene view reload is pending. Remembers the code that requested it, so slow reloads can say why.</summary>
    private bool viewportDirty
    {
        get => viewportDirtyValue;
        set
        {
            if (value && !viewportDirtyValue)
                viewportDirtySource = ViewportRequester(new System.Diagnostics.StackTrace(1, false));
            viewportDirtyValue = value;
        }
    }
    private static string ViewportRequester(System.Diagnostics.StackTrace trace) => string.Join(" <- ", trace.GetFrames()
        .Select(frame => frame.GetMethod())
        .Where(method => method?.DeclaringType != null && method.DeclaringType.Namespace?.StartsWith("System", StringComparison.Ordinal) != true)
        .Select(method => (method!.DeclaringType!.DeclaringType ?? method.DeclaringType).Name + "." + method.Name.Split('>')[0].TrimStart('<').Replace("g__", ""))
        .Where(name => !name.EndsWith(".set_viewportDirty", StringComparison.Ordinal))
        .Distinct().Take(4));
    private PlaySession? play;
    private bool focusGameView, focusConsoleAfterPlay, debugFiltersOpen, debugGizmosEnabled, gameGizmosVisible;
    private readonly HashSet<string> visibleComponentValues = new(StringComparer.Ordinal);
    private int debugFilterVersion;
    private bool focusSceneView, sceneVisibleForSmoke, sceneViewVisible, gameViewVisible;
    private AssetNode? playHierarchySnapshot;
    public bool DetachGameForSmoke
    {
        get; set;
    }
    private bool detachGame, redockGame;
    private uint sceneDock;
    private string? hierarchyRename;
    private readonly ImInputString hierarchyName = new(1024);
    private bool focusHierarchyName;
    private AssetDialogs? dialogs;
    private GlfwWindow window = null!;
    private GlfwDropCallback? fileDropCallback;
    private System.Runtime.InteropServices.GCHandle layoutPin;
    private bool persistPreferences;
    private Task<SceneDocument>? documentLoad;
    private string? documentLoadPath, backgroundTask;
    private bool documentLoadIsPrefab, documentLoadIsReload;
    private DateTime reloadRetryAfter;
    private ImFontPtr previewFont;
    private bool hasPreviewFont;
    private readonly List<string> messages = [];
    private CodeFileWatcher? codeWatcher;
    private Task<PlayerBuildResult>? playerBuildTask;
    private Process? playerBuildProcess;
    private readonly object playerBuildGate = new();
    private readonly CancellationTokenSource playerBuildCancellation = new();
    private string L(string text) => EditorLocalization.Translate(userPreferences.Language, text);
    private bool playerCompileRequested, editorWasFocused, codeChangesPending, compileOnFocusPending, restartPlayAfterCompile;
    private string? playerBuildOutputDirectory;
    private bool playerBuildIsPublish;
    private PlayerBuildProfile? playerBuildProfile;
    private PlayerBuildProfile[]? playerBuildProfiles;
    private bool buildProgressOpen, buildProgressActive, buildProgressKeepOpen, playBuildWasActive;
    private string buildProgressMessage = "", buildProgressOutput = "";
    private long observedCodeVersion;
    private sealed record PlayerBuildResult(int ExitCode, string Output);
    public EditorApp(string projectPath, string? scenePath = null) : this(projectPath, scenePath, true) { }
    private EditorApp(string projectPath, string? scenePath, bool standalone)
    {
        RegisterPrefabCopyUpdates();
        project = new(projectPath);
        BrutalForge.Runtime.Plugins.PluginRuntime.Load(project.Root);
        preferences = new(project.FilePath);
        // Loading player settings applies the project's physics settings. An editor embedded in a running player (the
        // Workshop creator) opens a generated project with none, so it would put the engine defaults (layers, and a
        // 1/60 s timestep the player's 1/120 s loop then runs twice as fast) under the player. Keep the host's.
        var hostPhysics = standalone ? null : BrutalForge.Runtime.Physics.PhysicsLayerSettings.Current;
        playerSettings = PlayerSettings.Load(project);
        if (hostPhysics != null)
            BrutalForge.Runtime.Physics.PhysicsLayerSettings.Current = hostPhysics;
        showGrid = userPreferences.ShowGrid;
        sceneViewMode = Enum.Parse<BrutalForge.Runtime.Rendering.SceneViewMode>(userPreferences.SceneViewMode);
        RestoreSceneToolbar();
        var initialDocument = project.EditorDocumentPath(scenePath ?? (userPreferences.RememberScene ? preferences.LastScene : null) ?? project.Startup.Path);
        document = new(initialDocument, SceneDocument.Load(initialDocument, project.BaseAssetRoot == null ? null : GameAssetCatalog.ForProject(project)));
        cameraDocumentPath = document.Path;
        camera = preferences.CameraFor(document.Path) ?? camera;
        yaw = MathF.Atan2(camera.Forward.X, -camera.Forward.Z);
        pitch = MathF.Asin(camera.Forward.Y);
        prefabMode = document.Scene.Root.Name == "prefab";
        if (prefabMode)
            preferences = new(document.Path);
        gpuDebuggerOpen = preferences.GpuDebuggerOpen;
        animationEditorOpen = preferences.AnimationEditorOpen;
        animationEditorPath = preferences.AnimationEditorPath;
        controllerEditorOpen = preferences.ControllerEditorOpen;
        controllerEditorPath = preferences.ControllerEditorPath;
        stateGraphOpen = preferences.StateGraphOpen;
        spriteEditorOpen = preferences.SpriteEditorOpen;
        spriteEditorPath = preferences.SpriteEditorPath;
        settingsOpen = preferences.SettingsOpen;
        pluginManagerOpen = preferences.PluginManagerOpen;
        debugFiltersOpen = preferences.DebugFiltersOpen;
        debugGizmosEnabled = preferences.DebugGizmosEnabled;
        gameGizmosVisible = preferences.GameGizmosVisible;
        visibleComponentValues.UnionWith(preferences.VisibleComponentValues);
        if (standalone) DebugGizmos.Enabled = debugGizmosEnabled;
        foreach (var (id, enabled) in preferences.DebugFilterEnabled)
            if (DebugLogFilters.IsValidId(id))
                DebugLogFilters.SetEnabled(id, enabled);
        var initialSelection = document.Scene.Root.Descendants("rect").FirstOrDefault() ?? document.Scene.Entities.FirstOrDefault();
        uiMode = prefabMode && initialSelection != null && RectData(initialSelection) != null && SceneObjects.CanvasFor(initialSelection) != null;
        Select(initialSelection);
        InitializeInspectorWindows();
        EditorPluginLoader.Load(project, new EditorPluginContext
        {
            ProjectRoot = project.Root,
            WriteConsole = line => pluginConsoleOutput.Enqueue(line),
            PickFile = (current, title, extensions) => (dialogs ?? throw new InvalidOperationException("The file picker is unavailable.")).PickCustomAssetFile(current, title, extensions),
            // The in-game Workshop editor gets the game's scene tools and create menus only: no build, publish, player
            // settings or tool windows.
            RegisterBuildMenu = standalone ? (label, action, enabled) => pluginBuildMenus.Add((label, action, enabled)) : null,
            RegisterWindow = standalone ? draw => pluginWindows.Add(draw) : null,
            RegisterPlayerSettings = standalone ? section => pluginPlayerSettings.Add(section) : null,
            BuildWindowsAndPublish = standalone ? RequestPluginPublish : null,
            BuildAndPublish = standalone ? RequestPluginBuildPublish : null,
            RegisterPublishDestination = standalone ? publishDestinations.Add : null,
            RegisterPlayLaunch = standalone ? playLaunchExtensions.Add : null,
            RegisterSceneTool = RegisterSceneTool,
            Scene = () => document.Scene,
            Selection = () => selectedNode,
            Change = edit => Change(() =>
            {
                // Objects a plugin creates at the scene root belong under the Workshop's editable root (LevelObjects).
                var before = document.Scene.Root.Children("entity").ToHashSet();
                edit();
                if (EditableSceneRoot is { } editable)
                    foreach (var added in document.Scene.Root.Children("entity").Where(entity => !before.Contains(entity)).ToArray())
                    {
                        added.Remove();
                        editable.Add(added);
                    }
            }),
            RegisterMenu = (label, action) => pluginMenus.Add((label, action)),
            Select = Select,
            RegisterMeshAsset = (mesh, name) => RegisterMeshAsset(mesh, name)
        // An embedded (Workshop) editor's project has no plugins: use the hosting game's (CSG, roads, terrain tools...).
        }, standalone ? null : BrutalForge.Runtime.Plugins.PluginRuntime.LockFiles);
    }
    private void CaptureWindowPreferences()
    {
        preferences.GpuDebuggerOpen = gpuDebuggerOpen;
        preferences.AnimationEditorOpen = animationEditorOpen;
        preferences.AnimationEditorPath = animationEditorPath;
        preferences.ControllerEditorOpen = controllerEditorOpen;
        preferences.ControllerEditorPath = controllerEditorPath;
        preferences.StateGraphOpen = stateGraphOpen;
        preferences.StateGraphInitial = stateGraph?.Initial ?? preferences.StateGraphInitial;
        preferences.SpriteEditorOpen = spriteEditorOpen;
        preferences.SpriteEditorPath = spriteEditorPath;
        preferences.SettingsOpen = settingsOpen;
        preferences.PluginManagerOpen = pluginManagerOpen;
        preferences.DebugFiltersOpen = debugFiltersOpen;
        preferences.DebugGizmosEnabled = debugGizmosEnabled;
        preferences.GameGizmosVisible = gameGizmosVisible;
        preferences.VisibleComponentValues.Clear();
        preferences.VisibleComponentValues.UnionWith(visibleComponentValues);
        if (contentPreferencesRestored)
        {
            preferences.ContentFolder = contentFolder;
            preferences.InspectedContent = InspectedContentPreference;
        }
        CaptureInspectorPreferences();
    }
    private string? InspectedContentPreference => contentInspectorActive && inspectedContent is { } entry ? entry.Id ?? entry.Path : null;
    private void SaveWindowPreferencesIfChanged()
    {
        if (!persistPreferences)
            return;
        var changed = preferences.GpuDebuggerOpen != gpuDebuggerOpen
            || preferences.AnimationEditorOpen != animationEditorOpen || preferences.AnimationEditorPath != animationEditorPath
            || preferences.ControllerEditorOpen != controllerEditorOpen || preferences.ControllerEditorPath != controllerEditorPath
            || preferences.StateGraphOpen != stateGraphOpen || preferences.StateGraphInitial != (stateGraph?.Initial ?? preferences.StateGraphInitial)
            || preferences.SpriteEditorOpen != spriteEditorOpen || preferences.SpriteEditorPath != spriteEditorPath
            || preferences.SettingsOpen != settingsOpen || preferences.PluginManagerOpen != pluginManagerOpen
            || preferences.DebugFiltersOpen != debugFiltersOpen || preferences.DebugGizmosEnabled != debugGizmosEnabled || preferences.GameGizmosVisible != gameGizmosVisible
            || !preferences.VisibleComponentValues.SetEquals(visibleComponentValues)
            || contentPreferencesRestored && (preferences.ContentFolder != contentFolder || preferences.InspectedContent != InspectedContentPreference)
            || !InspectorPreferencesMatch();
        if (!changed)
            return;
        CaptureWindowPreferences();
        Try(() => preferences.Save(document.Path));
    }
    public static string FindDefaultProject()
    {
        foreach (var start in new[] { Environment.CurrentDirectory, AppContext.BaseDirectory })
            for (var dir = new DirectoryInfo(start); dir != null; dir = dir.Parent)
            {
                var localJson = Path.Combine(dir.FullName, "game.project.json");
                if (File.Exists(localJson))
                    return localJson;
                var local = Path.Combine(dir.FullName, "game.project.json");
                if (File.Exists(local))
                    return local;
                var games = Path.Combine(dir.FullName, "Games");
                if (!Directory.Exists(games))
                    continue;
                var project = Directory.EnumerateDirectories(games).SelectMany(d => new[] { Path.Combine(d, "game.project.json"), Path.Combine(d, "game.project.json") }).Order(StringComparer.OrdinalIgnoreCase).FirstOrDefault(File.Exists);
                if (project != null)
                    return project;
            }
        throw new FileNotFoundException("Pass --project path/to/game.project.json.");
    }
    public void SetMainEditorContentChannel(string channel) => mainEditorContentChannel = channel;
    private AssetNode? Selected
    {
        get
        {
            if (selected == null)
                return null;
            var root = document.Scene.Root;
            // Undo/Redo restore in place, so a cached node can be replaced without the root changing.
            if (!ReferenceEquals(selectedNodeRoot, root) || selectedNode is not { } cached
                || !ReferenceEquals(cached.Root, root) || (string?)cached.Property("id") != selected)
            {
                selectedNodeRoot = root;
                selectedNode = root.Descendants().FirstOrDefault(e => (string?)e.Property("id") == selected);
            }
            return selectedNode;
        }
    }
    private void Select(AssetNode? node)
    {
        if (node != null && !Editable(node)) return;
        LeaveContentInspector();
        QueueHierarchyAncestors(node);
        selected = (string?)node?.Property("id");
        selectedNode = node;
        selectedNodeRoot = document.Scene.Root;
        hierarchySelection.Clear();
        if (selected != null)
            hierarchySelection.Add(selected);
        hierarchySelectionAnchor = selected;
        colliderGizmoOwnerId = null;
        colliderGizmoIndex = -1;
        colliderGizmoStart = null;
        navigationGizmoOwnerId = null;
        navigationGizmoIndex = -1;
        navigationGizmoStart = null;
        navigationGizmoDragging = false;
        probeGizmoOwnerId = null;
        probeGizmoIndex = -1;
        probeGizmoStart = null;
        sceneTools.ForEach(tool => tool.Reset());
        interactableGizmoOwnerId = null;
        interactableGizmoIndex = -1;
        interactableGizmoStart = null;
        buffers.Clear();
        selectionRevision++;
    }
    public void SelectObject(string id)
    {
        Select(document.Scene.Root.Descendants().FirstOrDefault(e => (string?)e.Property("id") == id));
    }
    private void Change(Action edit, bool? gestureOverride = null)
    {
        if (drawingContentInspector && contentDocument != null) RequireWritable(contentDocument.Path);
        // Select refuses objects outside the editable hierarchy, so a selection that is not editable is stale (restored from
        // an earlier session or made before the host locked it): drop it rather than refuse scene-wide edits.
        else if (Selected is { } node && !Editable(node)) Select(null);
        viewportDirtyBeforeChange = viewportDirty;
        var dragging = gestureOverride ?? ImGui.GetIO().MouseDown[0];
        if (stateGraphEditingDocument != null && stateGraph != null)
        {
            stateGraph.Change(stateGraphEditingDocument, edit, dragging);
            return;
        }
        if (drawingContentInspector && contentDocument != null)
        {
            if(materialBatch is { } batch) batch.Change(edit,dragging,materialEditField);
            else contentDocument.Change(edit, dragging);
            return;
        }
        if (animationRecording && animationEditorOpen && animationEditorXml != null)
        {
            var before = new AssetNode(document.Scene.Root);
            var priorClip = new AssetNode(animationEditorXml);
            edit();
            CaptureAnimationRecording(before);
            if (!AssetNode.DeepEquals(priorClip, animationEditorXml))
            {
                // Recording belongs to the clip, including undo; never save a sampled pose into the scene.
                document.Scene.Root.ReplaceProperties(before.Properties());
                document.Scene.Root.ReplaceChildren(before.Children());
            }
            else if (!AssetNode.DeepEquals(before, document.Scene.Root))
                document.RecordAppliedChange(before, dragging);
        }
        else
            document.Change(edit, dragging);
        if (uiMode)
            viewportRefreshDeferred = true;
        else
        {
            viewportDirty = true;
            lastEdit = DateTime.UtcNow;
        }
    }
    private void Try(Action action)
    {
        try
        {
            action();
        }
        catch (Exception e) { status = e.Message; AddConsoleMessage(e.ToString(), ConsoleSeverity.Error); }
    }
    private void Open(string path)
    {
        if (ContentAssetDeletionRunning)
            throw new InvalidOperationException("Wait for asset deletion to finish before opening another scene.");
        pendingNew = false;
        if (document.Dirty)
        {
            pendingOpen = path;
            showUnsaved = true;
            return;
        }
        Load(path);
    }
    private void Load(string path)
    {
        pendingNew = false;
        BeginDocumentLoad(project.EditorDocumentPath(path), false);
    }
    private void BeginDocumentLoad(string path, bool prefab, bool reload = false)
    {
        // A prefab change may still be writing levels: never open one half written.
        CompletePrefabPropagation(wait: true);
        if (ContentAssetDeletionRunning && !reload)
            throw new InvalidOperationException("Wait for asset deletion to finish before opening another document.");
        if (documentLoad != null)
            throw new InvalidOperationException("A document is already loading.");
        var loadPath = documentLoadPath = Path.GetFullPath(path);
        documentLoadIsPrefab = prefab;
        documentLoadIsReload = reload;
        backgroundTask = prefab ? "Opening prefab..." : reload ? "Reloading prefab..." : "Loading scene...";
        documentLoad = BackgroundJobs.RunAsync(() => SceneDocument.Load(loadPath, GameAssetCatalog.ForProject(project)), backgroundTask);
    }
    private void CompleteDocumentLoad()
    {
        if (documentLoad?.IsCompleted != true)
            return;
        var task = documentLoad;
        var path = documentLoadPath!;
        var prefab = documentLoadIsPrefab;
        var reload = documentLoadIsReload;
        documentLoad = null;
        documentLoadPath = null;
        documentLoadIsPrefab = false;
        documentLoadIsReload = false;
        backgroundTask = null;
        try
        {
            var scene = task.GetAwaiter().GetResult();
            if (prefab)
            {
                if (scene.Root.Name != "prefab")
                    throw new InvalidDataException("Select a prefab asset.");
                StartPrefabEditor(path);
            }
            else if (reload)
                ApplyReloadedDocument(scene);
            else
                ApplyLoadedDocument(path, scene);
        }
        catch (Exception error)
        {
            if (reload)
                reloadRetryAfter = DateTime.UtcNow.AddSeconds(2);
            status = error.Message;
            AddConsoleMessage(error.ToString(), ConsoleSeverity.Error);
        }
    }
    private void ApplyLoadedDocument(string path, SceneDocument scene)
    {
        pendingNew = false;
        if (cameraDocumentPath != null) preferences.RememberCamera(cameraDocumentPath, camera);
        document = new(path, scene);
        cameraDocumentPath = document.Path;
        camera = preferences.CameraFor(document.Path) ?? new ViewCamera(new(5, 4, 8), float3.Normalize(new float3(-5, -4, -8)), float3.UnitY);
        yaw = MathF.Atan2(camera.Forward.X, -camera.Forward.Z);
        pitch = MathF.Asin(camera.Forward.Y);
        Select(document.Scene.Entities.FirstOrDefault() ?? document.Scene.Root.Children("rect").FirstOrDefault());
        viewportDirty = true;
        Try(RefreshViewport);
        status = "Loaded " + Path.GetFileName(path);
    }
    private void ApplyReloadedDocument(SceneDocument scene)
    {
        document.Reload(scene);
        Select(document.Scene.Root.Descendants().FirstOrDefault(e => (string?)e.Property("id") == selected) ?? document.Scene.Entities.FirstOrDefault());
        viewportDirty = true;
        Try(RefreshViewport);
        status = "Reloaded " + Path.GetFileName(document.Path);
    }
    private void RequestPlayerCompile()
    {
        var restartingPlay = play != null;
        if (restartingPlay)
        {
            restartPlayAfterCompile = true;
            StopPlay();
        }
        playerCompileRequested = true;
        status = restartingPlay ? "Game compile queued; Play will restart after a successful build." : "Game compile queued.";
        if (restartingPlay)
            AddConsoleMessage(status, ConsoleSeverity.Info);
    }
    private void RequestPlayerPublish()
    {
        if (play != null || playerBuildTask != null || playerCompileRequested)
        {
            status = "Wait for Play or the current game build to finish before building the player.";
            return;
        }
        if (dialogs is not { } picker)
            throw new InvalidOperationException("The folder picker is unavailable.");
        var outputDirectory = picker.PickFolder(project.Root);
        if (outputDirectory == null)
            return;
        playerBuildProfile = null;
        playerPublisher = null;
        playerBuildTargets = ["win-x64"];
        playerBuildOutputDirectory = Path.GetFullPath(outputDirectory);
        playerCompileRequested = true;
        status = "Player build queued.";
    }
    private void StartRequestedPlayerCompile()
    {
        if (!playerCompileRequested || play != null || playerBuildTask != null)
            return;
        playerCompileRequested = false;
        codeChangesPending = false;
        compileOnFocusPending = false;
        observedCodeVersion = codeWatcher?.Version ?? observedCodeVersion;
        var dotnet = DotnetHost.Path;
        var outputDirectory = playerBuildOutputDirectory;
        playerBuildIsPublish = outputDirectory != null;
        playerBuildTask = Task.Run(() => BuildPlayerAsync(dotnet, outputDirectory, playerBuildCancellation.Token));
        buildProgressOutput = "";
        buildProgressMessage = playerBuildIsPublish ? playerBuildProfile is { } profile ? "Building " + profile.Name + "..." : "Building player..." : "Compiling game code...";
        buildProgressOpen = true;
        buildProgressActive = true;
        buildProgressKeepOpen = playerBuildIsPublish;
    }
    private async Task<PlayerBuildResult> BuildPlayerAsync(string dotnet, string? outputDirectory, CancellationToken cancellationToken)
    {
        if (outputDirectory == null)
        {
            // Saves that leave the game's sources byte-identical (and focus changes after them) need no compile.
            if (PlayerBuildCache.IsCurrent(project))
                return new(0, "Game code is up to date; nothing to compile.");
            return await BuildPlayerTargetAsync(dotnet, null, cancellationToken, "win-x64");
        }
        var outputs = new Dictionary<string, string>();
        var combinedOutput = new System.Text.StringBuilder();
        foreach (var runtimeIdentifier in playerBuildTargets)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var targetDirectory = playerBuildTargets.Length == 1 ? outputDirectory : Path.Combine(outputDirectory, runtimeIdentifier);
            buildProgressMessage = "Building " + runtimeIdentifier + "...";
            var result = await BuildPlayerTargetAsync(dotnet, targetDirectory, cancellationToken, runtimeIdentifier);
            combinedOutput.AppendLine(result.Output);
            if (result.ExitCode != 0) return new(result.ExitCode, combinedOutput.ToString());
            // Symbols and reports go beside the build, never inside the folder a Steam upload takes as its content root.
            BrutalForge.Runtime.Projects.PlayerLayout.MoveDiagnostics(targetDirectory);
            outputs.Add(runtimeIdentifier, targetDirectory);
        }
        if (playerPublisher is { } publisher)
        {
            cancellationToken.ThrowIfCancellationRequested();
            buildProgressMessage = "Uploading builds...";
            try
            {
                combinedOutput.AppendLine(await publisher(outputs, cancellationToken));
            }
            catch (Exception error) when (error is not OperationCanceledException)
            {
                // Keep the build log: the builds are in place and only the upload needs repeating.
                combinedOutput.AppendLine(error.GetBaseException().Message);
                return new(1, combinedOutput.ToString());
            }
        }
        return new(0, combinedOutput.ToString());
    }
    private async Task<PlayerBuildResult> BuildPlayerTargetAsync(string dotnet, string? outputDirectory, CancellationToken cancellationToken, string runtimeIdentifier)
    {
        var info = new ProcessStartInfo(dotnet) { WorkingDirectory = project.Root, CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
        var playerSettings = PlayerSettings.Load(project);
        var applicationIcon = runtimeIdentifier == "win-x64" && outputDirectory != null ? PlayerSettings.WriteWindowsIcon(project, playerSettings.Icon, Path.Combine(AppContext.BaseDirectory, "Branding", "engine-icon.png")) : "";
        if (outputDirectory != null && runtimeIdentifier.StartsWith("android-", StringComparison.Ordinal))
            info = AndroidBuildStartInfo(outputDirectory, runtimeIdentifier);
        else if (outputDirectory != null && playerBuildProfile is { } profile)
        {
            info = profile.CreateStartInfo(project, outputDirectory, applicationIcon, runtimeIdentifier);
        }
        else if (outputDirectory == null)
            GameBuildArguments.AddBuild(info, project, project.PlayerProject);
        else
        {
            info.ArgumentList.Add("publish");
            info.ArgumentList.Add(project.PlayerProject);
            info.ArgumentList.Add("-c");
            info.ArgumentList.Add("Release");
            info.ArgumentList.Add("-r");
            info.ArgumentList.Add(runtimeIdentifier);
            info.ArgumentList.Add("--self-contained");
            info.ArgumentList.Add("true");
            info.ArgumentList.Add("-p:PublishSingleFile=true");
            info.ArgumentList.Add("-p:IncludeNativeLibrariesForSelfExtract=false");
            info.ArgumentList.Add("-p:PublishTrimmed=false");
            // Precompiled code: methods first run mid-game (a weapon's first shot) would otherwise stop to compile.
            info.ArgumentList.Add("-p:PublishReadyToRun=true");
            info.ArgumentList.Add("-o");
            info.ArgumentList.Add(outputDirectory);
        }
        if ((playerBuildProfile == null || outputDirectory == null) && info.FileName == dotnet)
        {
            // Development compiles get the icon from GameBuildArguments, shared with Play.
            if (applicationIcon.Length > 0 && outputDirectory != null) info.ArgumentList.Add("-p:ApplicationIcon=" + applicationIcon);
            info.ArgumentList.Add("-v");
            info.ArgumentList.Add("quiet");
        }
        var started = DateTime.UtcNow;
        var (exitCode, output) = await RunBuildProcessAsync(info, outputDirectory == null, cancellationToken);
        if (exitCode == 0 && outputDirectory == null)
            PlayerBuildCache.RecordRestore(project, project.PlayerProject, started);
        return new(exitCode, output);
    }
    /// <summary>
    /// Runs a build process as the current player build (cancellable, killed with the editor). Output lines starting
    /// with <c>[step]</c> (the engine's build tools) become the progress message.
    /// </summary>
    private async Task<(int ExitCode, string Output)> RunBuildProcessAsync(ProcessStartInfo info, bool lowerPriority, CancellationToken cancellationToken)
    {
        using var process = new Process { StartInfo = info };
        lock (playerBuildGate)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!process.Start())
                throw new InvalidOperationException("The game compiler could not be started.");
            playerBuildProcess = process;
            if (lowerPriority)
            {
                try
                {
                    process.PriorityClass = ProcessPriorityClass.BelowNormal;
                }
                catch (InvalidOperationException) { } // A fast build may already have exited.
                catch (System.ComponentModel.Win32Exception error) { System.Diagnostics.Debug.WriteLine("Could not lower compiler priority: " + error.Message); }
            }
        }
        var outputText = new System.Text.StringBuilder();
        async Task Read(StreamReader reader)
        {
            while (await reader.ReadLineAsync() is { } line)
            {
                lock (outputText)
                    outputText.AppendLine(line);
                if (line.StartsWith("[step] ", StringComparison.Ordinal))
                    buildProgressMessage = line[7..];
            }
        }
        var standardOutput = Read(process.StandardOutput);
        var standardError = Read(process.StandardError);
        try
        {
            await process.WaitForExitAsync(cancellationToken);
        }
        catch (OperationCanceledException)
        {
            try
            {
                if (!process.HasExited)
                    process.Kill(true);
            }
            catch (InvalidOperationException) { }
            await process.WaitForExitAsync();
            await Task.WhenAll(standardOutput, standardError);
            throw;
        }
        finally
        {
            lock (playerBuildGate)
            if (ReferenceEquals(playerBuildProcess, process))
                playerBuildProcess = null;
        }
        await Task.WhenAll(standardOutput, standardError);
        return (process.ExitCode, outputText.ToString());
    }
    private void CompletePlayerCompile()
    {
        if (playerBuildTask?.IsCompleted != true)
            return;
        var task = playerBuildTask;
        playerBuildTask = null;
        var publishing = playerBuildIsPublish;
        var uploaded = playerPublisher != null;
        var outputDirectory = playerBuildOutputDirectory;
        var job = buildSupportJob;
        buildSupportJob = null;
        playerBuildIsPublish = false;
        playerBuildOutputDirectory = null;
        playerBuildProfile = null;
        playerPublisher = null;
        try
        {
            var result = task.GetAwaiter().GetResult();
            if (publishing && result.ExitCode == 0 && outputDirectory != null)
            {
                BrutalForge.Runtime.Projects.PlayerLayout.MoveDiagnostics(outputDirectory);
            }
            var severity = result.ExitCode == 0 ? ConsoleSeverity.Info : ConsoleSeverity.Error;
            var lines = result.Output.Split(["\r\n", "\n"], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (result.ExitCode == 0)
                lines = lines.Where(line => !ConsoleLog.IsSuccessfulBuildNoise(line)).ToArray();
            buildProgressOutput = string.Join(Environment.NewLine, lines);
            foreach (var line in lines)
                AddConsoleMessage(line, result.ExitCode == 0 ? ConsoleLog.Severity(line) : severity);
            status = job != null ? result.ExitCode == 0 ? job + " finished." : job + " failed."
                : result.ExitCode == 0
                ? publishing ? (uploaded ? "Player build and upload succeeded: ": "Player build succeeded: ") + outputDirectory : "Game compilation succeeded."
                : publishing ? uploaded ? "Player build or upload failed: see the output below." : "Player build failed." : "Game compilation failed.";
            buildProgressMessage = status;
            if (result.ExitCode != 0)
                AddConsoleMessage(status, severity);
            if (result.ExitCode == 0 && job == null)
            {
                if (!publishing)
                    PlayerBuildCache.Record(project);
                StartComponentIndex();
                RefreshEventFunctions();
            }
            if (!publishing && restartPlayAfterCompile)
            {
                restartPlayAfterCompile = false;
                if (result.ExitCode == 0)
                {
                    try
                    {
                        StartPlay(alreadyBuilt: true);
                    }
                    catch (Exception error)
                    {
                        StopPlay();
                        status = "Game compiled, but Play could not restart.";
                        buildProgressMessage = status;
                        buildProgressOutput += Environment.NewLine + error;
                        AddConsoleMessage(error.ToString(), ConsoleSeverity.Error);
                    }
                }
                else
                {
                    status += " Play was not restarted because compilation failed.";
                    buildProgressMessage = status;
                    AddConsoleMessage(status, ConsoleSeverity.Error);
                }
            }
        }
        catch (OperationCanceledException)
        {
            var restarting = !publishing && restartPlayAfterCompile;
            restartPlayAfterCompile = false;
            status = job != null ? job + " was cancelled." : publishing ? "Player build cancelled." : "Game compilation cancelled.";
            if (restarting)
                status += " Play was not restarted.";
            buildProgressMessage = status;
        }
        catch (Exception error)
        {
            var restarting = !publishing && restartPlayAfterCompile;
            restartPlayAfterCompile = false;
            status = job != null ? job + " failed." : publishing ? "Player build failed." : "Game compilation failed.";
            if (restarting)
                status += " Play was not restarted.";
            buildProgressMessage = status;
            buildProgressOutput = error.ToString();
            AddConsoleMessage(error.ToString(), ConsoleSeverity.Error);
        }
    }
    private void UpdateBuildProgress()
    {
        while (pluginConsoleOutput.TryDequeue(out var line))
            AddConsoleMessage(line, ConsoleLog.Severity(line));
        var compiling = playerBuildTask != null;
        var playBuilding = play?.Building == true;
        if (playBuilding && !playBuildWasActive)
        {
            buildProgressOutput = "";
            buildProgressMessage = "Building player...";
            buildProgressActive = true;
            buildProgressKeepOpen = false;
        }
        if (buildProgressActive && !compiling && !playBuilding)
        {
            buildProgressActive = false;
            if (playBuildWasActive)
                buildProgressMessage = play?.Status == "Loading player..." ? "Starting player..." : play?.Status ?? "Player build finished.";
            if (!buildProgressKeepOpen)
                buildProgressOpen = false;
        }
        if (playBuilding)
            playBuildWasActive = true;
        else if (play == null)
            playBuildWasActive = false;
    }
    private void UpdateCodeCompilation()
    {
        if (codeWatcher is { } watcher)
        {
            while (watcher.TryDequeueError(out var error))
                AddConsoleMessage("Code watcher: " + error.Message, ConsoleSeverity.Warning);
            if (watcher.Version != observedCodeVersion)
            {
                observedCodeVersion = watcher.Version;
                codeChangesPending = true;
            }
            var focused = EditorInForeground();
            if (focused && !editorWasFocused)
                compileOnFocusPending = true;
            editorWasFocused = focused;
            if (codeChangesPending && DateTime.UtcNow - watcher.LastChangeUtc >= TimeSpan.FromMilliseconds(600))
            {
                if (userPreferences.CompileOnSave || userPreferences.AutoCompileOnFocus && compileOnFocusPending)
                {
                    RequestPlayerCompile();
                    compileOnFocusPending = false;
                    codeChangesPending = false;
                }
            }
        }
        CompletePlayerCompile();
        StartRequestedPlayerCompile();
    }
    private string? pendingOpen;
    private bool showUnsaved, pendingClose, pendingNew, allowClose;
    private void RequestNewScene() => RequestSceneTemplate(DefaultSceneTemplate());
    private void RequestNewSceneCore()
    {
        if (ContentAssetDeletionRunning)
            throw new InvalidOperationException("Wait for asset deletion to finish before creating a scene.");
        pendingOpen = null;
        if (document.Dirty)
        {
            pendingNew = true;
            showUnsaved = true;
            return;
        }
        CreateNewScene();
    }
    private void CreateNewScene()
    {
        if (ContentAssetDeletionRunning)
            throw new InvalidOperationException("Wait for asset deletion to finish before creating a scene.");
        var scene = SceneTemplates.Instantiate(pendingSceneTemplate);
        if (embeddedOptions != null)
        {
            // A workshop draft keeps its existing save/playtest path.
            ApplyLoadedDocument(document.Path, scene);
            document.Change(() => { });
            pendingSceneTemplate = null;
            return;
        }
        pendingSceneTemplate = null;
        var folder = Path.Combine(project.AssetRoot, "Scenes");
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, "Scene-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + "-" + Guid.NewGuid().ToString("N")[..8] + ".scene.json");
        scene.Save(path);
        project.AddScene(path, "New Scene");
        RefreshContentIndex();
        ApplyLoadedDocument(path, scene);
    }
    private void RefreshViewport()
    {
        var reason = viewportDirtySource;
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var incremental = false;
        try
        {
            // Most edits patch the loaded level; only the rest rebuild it.
            try
            {
                incremental = TryIncrementalViewportRefresh();
            }
            catch (Exception error)
            {
                AddConsoleMessage("Incremental scene view update failed; reloading the level. " + error.Message, ConsoleSeverity.Warning);
            }
            if (incremental)
                viewportDirty = false;
            else
            {
                RefreshViewportNow();
                RecordViewportBaseline();
            }
        }
        finally
        {
            // Full reloads rebuild the whole level; report slow ones and what asked for them.
            if (watch.ElapsedMilliseconds > 250)
                AddConsoleMessage(FormattableString.Invariant($"Scene view {(incremental ? "updated changed objects" : "reloaded the whole level")} in {watch.ElapsedMilliseconds} ms (requested by {reason ?? "unknown"})."), ConsoleSeverity.Warning);
        }
    }
    private void RefreshViewportNow()
    {
        // Consume this request even if loading fails. Another edit or Refresh can retry;
        // rebuilding a broken scene every frame blocks input and floods the console.
        viewportDirty = false;
        var previewAssembly = project.PreviewAssembly;
        if (previewAssembly != null)
        {
            var bundle = Path.Combine(AppContext.BaseDirectory, "GamePreview");
            var marker = Path.Combine(bundle, "project-path.txt");
            var assemblyPath = Path.Combine(bundle, Path.GetFileName(previewAssembly));
            if (File.Exists(marker) && File.Exists(assemblyPath) && string.Equals(File.ReadAllText(marker).Trim(), project.FilePath, StringComparison.OrdinalIgnoreCase))
                previewAssembly = assemblyPath;
        }
        if (previewAssembly == null && embeddedOptions?.PreviewFactory == null)
        {
            viewportDirty = false;
            return;
        }
        RepairPrefabInstanceTransforms();
        if (viewport == null)
        {
            if (embeddedOptions?.PreviewFactory is { } factory) viewport = factory();
            else
            {
            var previewFile = previewAssembly ?? throw new InvalidOperationException("No preview assembly is configured.");
            var directory = Path.GetDirectoryName(previewFile)!;
            var resolver = new AssemblyDependencyResolver(previewFile);
            AssemblyLoadContext.Default.Resolving += (_, name) =>
            {
                var path = resolver.ResolveAssemblyToPath(name) ?? Path.Combine(directory, name.Name + ".dll");
                return File.Exists(path) ? AssemblyLoadContext.Default.LoadFromAssemblyPath(path) : null;
            };
            AssemblyLoadContext.Default.ResolvingUnmanagedDll += (_, name) =>
            {
                var path = resolver.ResolveUnmanagedDllToPath(name);
                return path != null ? System.Runtime.InteropServices.NativeLibrary.Load(path) : 0;
            };
            var assembly = AssemblyLoadContext.Default.LoadFromAssemblyPath(previewFile);
            viewport = (ISceneViewport)Activator.CreateInstance(assembly.GetType(project.PreviewType!, true)!)!;
            }
            // The game viewport draws levels and prefabs (see SceneView), so their saves need no primitive preview bake.
            EditorDocument.SkipsPrimitiveBake = scene => scene.Root.Name is "level" or "prefab";
            if (viewport is IUiSceneViewport uiPreview)
                uiPreview.ConfigureUi(hasPreviewFont ? previewFont : ImGui.GetFont());
            viewport.Load(project, document.Scene, document.Path);
            if (preferences.CameraFor(document.Path) == null)
                camera = viewport.InitialCamera;
        }
        else
            viewport?.Load(project, document.Scene, document.Path);
        if (!string.Equals(cameraDocumentPath, document.Path, StringComparison.OrdinalIgnoreCase))
        {
            camera = preferences.CameraFor(document.Path) ?? viewport!.InitialCamera;
            cameraDocumentPath = document.Path;
        }
        yaw = MathF.Atan2(camera.Forward.X, -camera.Forward.Z);
        pitch = MathF.Asin(camera.Forward.Y);
        viewportDirty = false;
    }
    private void DrawEditorControls()
    {
                ResetReferenceDropTargets();
                if (!ImGui.GetIO().MouseDown[0])
                {
                    if (!gizmoDragging)
                        document.EndGesture();
                    contentDocument?.EndGesture();
                    materialBatch?.EndGesture();
                }
                if (play?.GameViewInputActive != true && ImGui.GetIO().KeyCtrl && !ImGui.GetIO().WantTextInput)
                {
                    // The sandbox level is never saved.
                    if (ImGui.IsKeyPressed(ImGuiKey.S, false) && embeddedOptions?.Sandbox != true)
                    {
                        if (stateGraphOpen && stateGraphFocused)
                            Try(SaveStateGraph);
                        else if (animationEditorOpen && animationTimelineFocused)
                            Try(SaveAnimationEditor);
                        else
                            Try(SaveInspectorSelection);
                    }
                    if (ImGui.IsKeyPressed(ImGuiKey.Z, false))
                    {
                        if (stateGraphOpen && stateGraphFocused)
                            UndoStateGraph(false);
                        else if (animationEditorOpen && animationTimelineFocused)
                            AnimationUndo(false);
                        else
                            UndoInspectorSelection(false);
                    }
                    if (ImGui.IsKeyPressed(ImGuiKey.Y, false))
                    {
                        if (stateGraphOpen && stateGraphFocused)
                            UndoStateGraph(true);
                        else if (animationEditorOpen && animationTimelineFocused)
                            AnimationUndo(true);
                        else
                            UndoInspectorSelection(true);
                    }
                }
    }
    /// <summary>BRUTALFORGE_EDITOR_FRAME_TRACE prints a per-window breakdown of every frame over 30 ms to stdout.</summary>
    private DateTime lastSlowFrameWarning;
    private int framesBeforeComponentIndex;
    private static readonly bool FrameTrace = Environment.GetEnvironmentVariable("BRUTALFORGE_EDITOR_FRAME_TRACE") is { Length: > 0 };
    private void DrawEditorWindows(int2 size, float dt, int frames, PrefabWindowSession? prefabSession = null)
    {
                // Slow-frame report: which part of the editor took the time (full reloads report themselves).
                var frameStart = Stopwatch.GetTimestamp();
                long reloadEnd = frameStart, contentEnd, hierarchyEnd, inspectorEnd, sceneEnd;
                if (viewportDirty && (sceneViewVisible || gameViewVisible) && !ImGui.GetIO().MouseDown[0] && (!uiMode || !viewportRefreshDeferred) && (DateTime.UtcNow - lastEdit).TotalSeconds > .2)
                {
                    Try(RefreshViewport);
                    reloadEnd = Stopwatch.GetTimestamp();
                }
                // Index project components in the background shortly after opening, so Add Component is ready when first used.
                if (projectComponentIndex == null && !prefabMode && ++framesBeforeComponentIndex > 30)
                    StartComponentIndex();
                if (prefabMode && embeddedOptions == null)
                    PrefabWorkspace();
                else
                    Workspace();
                if (!prefabMode || embeddedOptions != null)
                    ContentWindow();
                else
                    EnsureContentIndex();
                UpdateAnimationPlayback();
                UpdateAnimatorPreview();
                contentEnd = Stopwatch.GetTimestamp();
                var selectionRevisionAtFrameStart = selectionRevision;
                var hierarchyProfileStart = profileUiSelection ? Stopwatch.GetTimestamp() : 0;
                Hierarchy();
                hierarchyEnd = Stopwatch.GetTimestamp();
                var hierarchyProfileTicks = profileUiSelection ? Stopwatch.GetTimestamp() - hierarchyProfileStart : 0;
                inspectorPrefabProfileTicks = inspectorRectProfileTicks = uiCanvasProfileTicks = uiCanvasNodeProfileTicks = 0;
                var inspectorProfileStart = profileUiSelection ? Stopwatch.GetTimestamp() : 0;
                Inspector();
                inspectorEnd = Stopwatch.GetTimestamp();
                var inspectorProfileTicks = profileUiSelection ? Stopwatch.GetTimestamp() - inspectorProfileStart : 0;
                var sceneProfileStart = profileUiSelection ? Stopwatch.GetTimestamp() : 0;
                var selectionRevisionBeforeScene = selectionRevision;
                SceneView(size, dt);
                sceneEnd = Stopwatch.GetTimestamp();
                var sceneProfileTicks = profileUiSelection ? Stopwatch.GetTimestamp() - sceneProfileStart : 0;
                var selectionChangedDuringScene = selectionRevision != selectionRevisionBeforeScene;
                if (profileUiSelection && (selectionProfilePending || selectionRevision != selectionRevisionAtFrameStart))
                {
                    static double Milliseconds(long ticks) => ticks * 1000.0 / Stopwatch.Frequency;
                    AddConsoleMessage($"UI selection timing [{selected ?? "none"}]: hierarchy {Milliseconds(hierarchyProfileTicks):0.0} ms; inspector {Milliseconds(inspectorProfileTicks):0.0} ms (prefab {Milliseconds(inspectorPrefabProfileTicks):0.0}, rect {Milliseconds(inspectorRectProfileTicks):0.0}); scene {Milliseconds(sceneProfileTicks):0.0} ms (UI canvas {Milliseconds(uiCanvasProfileTicks):0.0}, node draw {Milliseconds(uiCanvasNodeProfileTicks):0.0}).", ConsoleSeverity.Info);
                }
                selectionProfilePending = profileUiSelection && selectionChangedDuringScene;
                if (prefabMode && prefabSession != null)
                    ProcessPrefabWindowDrops(prefabSession);
                if (!prefabMode && embeddedOptions == null)
                {
                    ConsolePanel();
                    DebugFiltersWindow();
                    if (frames < 4)
                        ImGui.SetWindowFocus("Content###Project"u8);
                    SettingsWindow();
                }
                PluginManagerWindow();
                foreach (var draw in pluginWindows) Try(draw);
                // Scene tool windows (e.g. the CSG material browser) belong to level editing: both editors draw them.
                if (!uiMode)
                    foreach (var tool in sceneTools) Try(tool.DrawWindows);
                DrawAnimationEditors();
                DrawSpriteEditor();
                DrawInputActionsWindow();
                DrawStateMachineEditor();
                DrawGpuDebugger();
                SaveWindowPreferencesIfChanged();
                UnsavedDialog();
                DrawBuildProgressWindow();
                DrawAndroidSigningWindow();
                DrawGooglePlayWindow();
                DrawBuildPlayerWindow();
                DrawPlayDiagnosticOverlay();
                DrawBackgroundTaskPopup();
                var frameEnd = Stopwatch.GetTimestamp();
                static double Ms(long ticks) => ticks * 1000.0 / Stopwatch.Frequency;
                if (FrameTrace && Ms(frameEnd - frameStart) > 30)
                    Console.WriteLine(FormattableString.Invariant($"frame {frames}{(play != null ? " (playing)" : "")}: {Ms(frameEnd - frameStart):0} ms (reload {Ms(reloadEnd - frameStart):0}, content {Ms(contentEnd - reloadEnd):0}, hierarchy {Ms(hierarchyEnd - contentEnd):0}, inspector {Ms(inspectorEnd - hierarchyEnd):0}, scene view {Ms(sceneEnd - inspectorEnd):0}, other windows {Ms(frameEnd - sceneEnd):0})"));
                // Never while playing, and at most every few seconds: each message grows the console, which slows later frames.
                if (Ms(frameEnd - reloadEnd) > 250 && frames > 10 && play == null && (DateTime.UtcNow - lastSlowFrameWarning).TotalSeconds > 5)
                    lastSlowFrameWarning = DateTime.UtcNow;
                else
                    return;
                AddConsoleMessage(FormattableString.Invariant($"Slow editor frame: {Ms(frameEnd - reloadEnd):0} ms (content {Ms(contentEnd - reloadEnd):0}, hierarchy {Ms(hierarchyEnd - contentEnd):0}, inspector {Ms(inspectorEnd - hierarchyEnd):0}, scene view {Ms(sceneEnd - inspectorEnd):0}, other windows {Ms(frameEnd - sceneEnd):0})."), ConsoleSeverity.Warning);
    }
    public void Run(bool smoke) => Run(smoke, false);
    public void Run(bool smoke, bool playSmoke, bool pairSmoke = false)
    {
        using var prefabSession = prefabMode ? PrefabWindowSession.Acquire(document.Path) : null;
        if (prefabMode && prefabSession == null)
            return;
        using var contentSession = prefabMode ? null : new MainEditorContentSession();
        if (contentSession != null)
            mainEditorContentChannel = contentSession.Name;
        var layoutPath = prefabMode ? Path.Combine(preferences.DirectoryPath, "layout-prefab.ini") : preferences.LayoutPath;
        persistPreferences = !smoke && startupCameraRenderPath == null;
        captureEditorLoading = smoke;
        editorCapturePath = Path.Combine(Path.GetTempPath(), prefabMode ? $"BrutalForge-prefab-{Environment.ProcessId}.ppm" : "BrutalForge-editor.ppm");
        EditorTaskbar.Initialize();
        InitializeGpuDebugging();
        if (!Glfw.Init())
            throw new InvalidOperationException("GLFW initialization failed.");
        try
        {
            Glfw.WindowHint(GlfwWindowHint.ContextVersionMajor, 4);
            Glfw.WindowHint(GlfwWindowHint.ContextVersionMinor, 1);
            Glfw.WindowHint(GlfwWindowHint.OpenGlProfile, Glfw.Constants.GLFW_OPENGL_CORE_PROFILE);
            // Windows captures the taskbar group icon when the first window becomes visible.
            Glfw.WindowHint(GlfwWindowHint.Visible, 0);
            Glfw.WindowHint(GlfwWindowHint.Decorated, 0);
            Glfw.WindowHint(GlfwWindowHint.Resizable, 0);
            window = BrutalForge.Runtime.Rendering.GraphicsWindow.Create(new GlfwWindow.CreateInfo { Title = (prefabMode ? "BrutalForge Prefab | " + document.Scene.Name : "BrutalForge Editor | " + project.Name), Size = new int2(620, 420) });
            EditorTaskbar.Apply(window);
            CenterEditorWindow(new(620, 420));
            window.MakeContextCurrent();
            Glfw.SwapInterval(1);
            fileDropCallback = QueueDroppedFiles;
            window.OnDrop += fileDropCallback;
            SetRenderDocWindow();
            // Restore defaults for detached editor panels and future player windows.
            Glfw.WindowHint(GlfwWindowHint.Visible, 1);
            Glfw.WindowHint(GlfwWindowHint.Decorated, 1);
            Glfw.WindowHint(GlfwWindowHint.Resizable, 1);
            using var ui = new UiContext(window, true);
            EditorTaskbar.Apply((nint)ImGui.GetMainViewport().PlatformHandleRaw);
            window.Visible = true;
            if (prefabSession != null)
                prefabSession.WindowHandle = (nint)ImGui.GetMainViewport().PlatformHandleRaw;
            ApplyUserPreferences();
            using var loadingLogo = new BrutalForge.Runtime.Player.SplashRenderer();
            SceneGizmo.Initialize();
            var font = userPreferences.FontPath.Length > 0 && File.Exists(userPreferences.FontPath) ? userPreferences.FontPath : preferences.Font is { } preferred && !preferred.Contains("VCR_OSD", StringComparison.OrdinalIgnoreCase) ? preferred : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Fonts), "segoeui.ttf");
            var fonts = ImGui.GetIO().Fonts;
            if (File.Exists(font))
                ImGui.GetIO().FontDefault = fonts.AddFontFromFileTTF(U8.Get(font), 16);
            if (persistPreferences)
            {
                Directory.CreateDirectory(preferences.DirectoryPath);
                var bytes = System.Text.Encoding.UTF8.GetBytes(layoutPath + '\0');
                layoutPin = System.Runtime.InteropServices.GCHandle.Alloc(bytes, System.Runtime.InteropServices.GCHandleType.Pinned);
                ImGui.GetIO().IniFilename = (Brutal.Pointers.Ptr<byte>)layoutPin.AddrOfPinnedObject();
                if (File.Exists(layoutPath))
                    ImGui.LoadIniSettingsFromDisk(U8.Get(layoutPath));
                docked = File.Exists(layoutPath);
            }
            if (!DrawEditorLoading(ui, loadingLogo, .1f, "Initializing editor..."))
                return;
            if (!DrawEditorLoading(ui, loadingLogo, .3f, "Loading fonts and editor layout..."))
                return;
            EnsureContentIndex();
            var cjkFont = ImGuiFontSupport.FindCjkFont(GameAssetCatalog.ForProject(project));
            ImGuiFontSupport.MergeCjkFallback(fonts, cjkFont, 16);
            if (project.PreviewFont is { } preview && File.Exists(preview))
            {
                previewFont = fonts.AddFontFromFileTTF(U8.Get(preview), 32);
                hasPreviewFont = true;
            }
            if (!DrawEditorLoading(ui, loadingLogo, .55f, "Opening project: " + project.Name))
                return;
            dialogs = new();
            if (!DrawEditorLoading(ui, loadingLogo, .7f, "Loading scene: " + document.Scene.Name))
                return;
            if (smoke)
                RefreshViewport();
            else
                Try(RefreshViewport);
            while (contentIndexTask != null)
            {
                if (!DrawEditorLoading(ui, loadingLogo, -1, prefabMode && mainEditorContentChannel != null
                    ? "Receiving assets from main editor..." : "Indexing project assets..."))
                    return;
                EnsureContentIndex();
            }
            if (smoke && !contentIndexReady)
                throw new InvalidOperationException("Project assets were not indexed before the editor became ready: " + contentIndexError);
            if (!DrawEditorLoading(ui, loadingLogo, 1, "Ready"))
                return;
            // Resizing a visible window lets the compositor stretch the last
            // loading frame. Keep it hidden until the editor layout is rendered.
            window.Visible = false;
            loadingLogo.Dispose();
            window.SetAttribute(GlfwWindowAttribute.Decorated, 1);
            window.SetAttribute(GlfwWindowAttribute.Resizable, 1);
            if (persistPreferences && preferences.Maximized && initialWindowPosition == null)
                window.Maximize();
            else
                CenterEditorWindow(new(1440, 900));
            var expectedPlayScene = playSmoke
                ? (string.Equals(project.PreviewScenePath(document.Path), document.Path, StringComparison.OrdinalIgnoreCase)
                    ? document.Scene.Name : SceneDocument.Load(project.PreviewScenePath(document.Path)).Name)
                : null;
            var frames = 0;
            var timer = System.Diagnostics.Stopwatch.StartNew();
            var last = timer.Elapsed.TotalSeconds;
            var readyFrames = 0;
            var sceneReadyFrames = 0;
            var sawDetached = false;
            var detachmentRequested = false;
            var redockRequested = false;
            var sceneSwitchRequested = false;
            var sceneFrames = 0;
            var authoredBeforePlay = document.Scene.Root.ToString();
            var liveEditRequested = false;
            codeWatcher = new(project.PlayerProject);
            observedCodeVersion = codeWatcher.Version;
            editorWasFocused = EditorInForeground();
            while (!window.ShouldClose)
            {
                if (prefabMode)
                    prefabSession?.FollowRename(document.Path);
                if (frames > 1 && prefabSession?.TakeFocus() == true)
                {
                    PrefabWindowSession.FocusWindow(prefabSession.WindowHandle);
                    window.Focus();
                }
                PumpEvents(smoke || playSmoke);
                while (contentSession?.TakeReveal(out var reference) == true)
                {
                    RevealContentReference(reference);
                    PrefabWindowSession.FocusWindow((nint)ImGui.GetMainViewport().PlatformHandleRaw);
                    window.Focus();
                }
                CompleteDocumentLoad();
                CompleteNavigationBuild();
                CompleteAcousticsBake(); CompleteLightingBake();
                RefreshPrefabInstances();
                UpdateCodeCompilation();
                UpdateBuildProgress();
                UpdateDiscordPresence();
                if (window.ShouldClose && document.Dirty && !allowClose)
                {
                    window.ShouldClose = false;
                    pendingClose = true;
                    showUnsaved = true;
                }
                if (prefabMode && documentLoad == null && DateTime.UtcNow >= reloadRetryAfter && document.ExternalChangePending)
                {
                    BeginDocumentLoad(document.Path, false, true);
                    lastEdit = DateTime.MinValue;
                }
                editorUiScale.Apply(new float2(window.Size.X, window.Size.Y), userPreferences.UiScale);
                ui.Begin(suppressMouseInput: play?.PointerCaptured == true);
                SceneGizmo.Begin();
                var now = timer.Elapsed.TotalSeconds;
                var dt = (float)Math.Clamp(now - last, 0, .1);
                last = now;
                DrawEditorControls();
                var size = window.FramebufferSize;
                Viewport(0, 0, size.X, size.Y);
                ClearColor(new float4(.08f, .09f, .11f, 1));
                Clear(BrutalForge.Graphics.ClearMask.Color | BrutalForge.Graphics.ClearMask.Depth);
                DrawEditorWindows(size, dt, frames, prefabSession);
                if (UpdateStartupCameraRender(size))
                    window.ShouldClose = true;
                if (playSmoke && frames == 5)
                    StartPlay();
                if (playSmoke && frames == 6 && (playHierarchySnapshot == null || lastGameViewTexture != 0 && gameViewSnapshotTexture == 0
                    || buildProgressOpen || focusConsoleAfterPlay))
                    throw new InvalidOperationException("Play did not focus the Console without opening a build window.");
                if (!prefabMode)
                    CompleteContentAssetDrop();
                UpdateClickableCursor();
                ui.Render();
                EditorTaskbar.RefreshPlatformWindows(window);
                if (!prefabMode)
                    CompleteCrossWindowPrefabDrag();
                if (smoke && frames == 59)
                    Capture(size);
                window.SwapBuffers();
                // Give docking a second frame to settle at the final window size
                // before presenting the editor for the first time.
                if (frames == 1)
                    window.Visible = true;
                frames++;
                if (playSmoke)
                {
                    if (pairSmoke && play?.Ready == true && play.ExtraPlayersRunning && ++readyFrames >= 60)
                    {
                        Console.WriteLine("Editor pair smoke passed: embedded player presented a frame; separate player running.");
                        break;
                    }
                    if (play?.Ready == true && play.Inspection != null)
                    {
                        readyFrames++;
                        if (readyFrames == 5 && !sceneSwitchRequested)
                        {
                            sceneSwitchRequested = true;
                            focusSceneView = true;
                        }
                    }
                    if (play?.SceneFrameReceived == true)
                    {
                        sceneReadyFrames++;
                        if (sceneReadyFrames == 8 && play.Inspection != null)
                        {
                            var objects = play.Inspection.Hierarchy.Descendants("entity");
                            var inspect = objects.FirstOrDefault(e => e.Children("component").Any(c => (string?)c.Property("type") == "PlayerController")) ?? objects.FirstOrDefault() ?? play.Inspection.Hierarchy.Children("rect").FirstOrDefault();
                            if (inspect != null)
                                SelectRuntimeObject((string)inspect.Property("id")!);
                        }
                        if (sceneReadyFrames == 15)
                            play!.TogglePause();
                        if (sceneReadyFrames == 18 && runtimeSelected != null)
                        {
                            SendLiveEdit(new(runtimeSelected, "@name", "Live inspector transport check"));
                            liveEditRequested = true;
                        }
                    }
                    if (DetachGameForSmoke && sceneReadyFrames == 20 && !detachmentRequested)
                    {
                        detachmentRequested = true;
                        detachGame = true;
                        focusGameView = true;
                    }
                    if (play?.Ready == true && play.Detached)
                        sawDetached = true;
                    if (DetachGameForSmoke && sceneReadyFrames == 40 && !redockRequested)
                    {
                        redockRequested = true;
                        redockGame = true;
                        focusGameView = true;
                    }
                    if (sceneReadyFrames == 30)
                        play!.Step();
                    if (sceneReadyFrames == 45)
                        play!.TogglePause();
                    if (sceneReadyFrames == 50)
                        focusGameView = true;
                    if (sceneSwitchRequested && sceneVisibleForSmoke && ++sceneFrames == 3)
                        Capture(size);
                    if (play?.Ready == true && readyFrames >= 300 && !play.SceneFrameReceived)
                        throw new InvalidOperationException("The running player did not provide a live Scene-camera frame.");
                    if (sceneReadyFrames >= 60)
                    {
                        var actualScene = (string?)play?.Inspection?.Hierarchy.Property("name");
                        if (!string.Equals(actualScene, expectedPlayScene, StringComparison.Ordinal))
                            throw new InvalidOperationException($"Play loaded '{actualScene}' instead of the editor scene '{expectedPlayScene}'.");
                        if (sceneFrames < 3)
                            throw new InvalidOperationException("Scene tab did not render while the player was running.");
                        if (!play!.SceneFrameReceived)
                            throw new InvalidOperationException("The running player did not provide a live Scene-camera frame.");
                        if (runtimeSelected != null && (string?)play?.Inspection?.Selection?.Property("id") != runtimeSelected)
                            throw new InvalidOperationException("Selected runtime object details did not arrive from the player.");
                        if (liveEditRequested && ((string?)play?.Inspection?.Selection?.Property("name") != "Live inspector transport check" || play.Inspection.EditRevision < 1 || play.Inspection.EditError != null))
                            throw new InvalidOperationException("Live inspector edit did not reach the player: " + play?.Inspection?.EditError);
                        if (document.Scene.Root.ToString() != authoredBeforePlay)
                            throw new InvalidOperationException("Live edits changed the authored scene.");
                        if (DetachGameForSmoke && (!sawDetached || play.Detached))
                            throw new InvalidOperationException("Game panel did not detach and redock with its player.");
                        if (!play.GameFrameReceived)
                            throw new InvalidOperationException("The Game view did not receive a player frame.");
                        Console.WriteLine("Editor play smoke passed: player frame/input transport, live hierarchy, details and edits; Scene/Game switching; pause, step and resume; " + (DetachGameForSmoke ? "Game panel detached and redocked; " : "") + "edit scene stayed isolated.");
                        break;
                    }
                    // Debug prefab expansion and background-window throttling can
                    // outlast the old 45-second cold-start budget.
                    if (timer.Elapsed.TotalSeconds > 120)
                        throw new InvalidOperationException($"Player smoke incomplete (ready={play?.Ready}, inspection={play?.Inspection != null}, gameFrames={readyFrames}, sceneFrames={sceneFrames}): " + play?.Status + " / " + string.Join(" | ", messages.TakeLast(25)));
                }
                else if (smoke && frames >= 60)
                    break;
            }
            if (stateGraph?.Dirty == true)
                Try(SaveStateGraph);
            if (persistPreferences)
                ImGui.SaveIniSettingsToDisk(U8.Get(layoutPath));
            if (smoke && !playSmoke)
                Console.WriteLine($"Editor smoke passed: {project.Name}; {document.Scene.Name}; no game player instantiated in edit mode.");
        }
        finally { WaitForContentOperations(); Try(() => CompletePrefabPropagation(wait: true)); codeWatcher?.Dispose(); codeWatcher = null; Try(FlushContentAsset); FlushLockedContentInspectors(); DisposeRuntimeSceneTexture(); DisposeGameViewSnapshot(); DisposePlayerGameTexture(); DisposeCanvasPreview(); contentTexturePreview?.Dispose(); playerIconPreview?.Dispose(); playerCursorPreview?.Dispose(); contentThumbnails?.Dispose(); contentThumbnails = null; if (persistPreferences) { if (cameraDocumentPath != null) preferences.RememberCamera(cameraDocumentPath, camera); CaptureWindowPreferences(); preferences.Maximized = window.GetAttribute(GlfwWindowAttribute.Maximized) != 0; preferences.Save(document.Path); if (!prefabMode) { userPreferences.ShowGrid = showGrid; userPreferences.SceneViewMode = sceneViewMode.ToString(); userPreferences.Save(); } } splashPreview?.Dispose(); if (layoutPin.IsAllocated) layoutPin.Free(); play?.ReleaseEditorPointerCapture(window); play?.Dispose(); viewport?.Dispose(); viewport = null; dialogs?.Dispose(); dialogs = null; if (fileDropCallback != null) { window.OnDrop -= fileDropCallback; fileDropCallback = null; } window.Dispose(); Glfw.Terminate(); }
    }
    private static string editorCapturePath = Path.Combine(Path.GetTempPath(), "BrutalForge-editor.ppm");
    private static unsafe void Capture(int2 size)
    {
        var frame = new byte[size.X * size.Y * 4];
        fixed (byte* p = frame)
            ReadPixels(0, 0, size.X, size.Y, PixelLayout.Rgba, PixelType.UnsignedByte, p);
        using var file = File.Create(editorCapturePath);
        file.Write(System.Text.Encoding.ASCII.GetBytes($"P6\n{size.X} {size.Y}\n255\n"));
        for (var y = size.Y - 1; y >= 0; y--)
        for (var x = 0; x < size.X; x++)
            file.Write(frame.AsSpan((y * size.X + x) * 4, 3));
    }
    private void Workspace()
    {
        var v = ImGui.GetMainViewport();
        ImGui.SetNextWindowPos(v.Pos);
        ImGui.SetNextWindowSize(v.Size);
        ImGui.SetNextWindowViewport(v.ID);
        ImGui.Begin("Workspace"u8, ImGuiWindowFlags.NoDecoration | ImGuiWindowFlags.NoMove | ImGuiWindowFlags.NoSavedSettings | ImGuiWindowFlags.NoDocking | ImGuiWindowFlags.NoBringToFrontOnFocus | ImGuiWindowFlags.MenuBar);
        Toolbar();
        releaseUpdates.Draw();
        var id = ImGui.GetID("BrutalForge.Dock"u8);
        var size = ImGui.GetContentRegionAvail();
        if (!docked)
        {
            var root = ImGui.Internal.DockBuilderAddNode(id, (ImGuiDockNodeFlags)(1 << 10));
            ImGui.Internal.DockBuilderSetNodeSize(root, size);
            ImGui.Internal.DockBuilderSplitNode(root, ImGuiDir.Left, .19f, out var left, out var center);
            ImGui.Internal.DockBuilderSplitNode(center, ImGuiDir.Right, .29f, out var right, out center);
            ImGui.Internal.DockBuilderSplitNode(center, ImGuiDir.Down, .25f, out var bottom, out var top);
            ImGui.Internal.DockBuilderDockWindow("Hierarchy"u8, left);
            ImGui.Internal.DockBuilderDockWindow("Inspector"u8, right);
            ImGui.Internal.DockBuilderDockWindow("Scene"u8, top);
            if (embeddedOptions == null)
                ImGui.Internal.DockBuilderDockWindow("Game"u8, top);
            ImGui.Internal.DockBuilderDockWindow("Console"u8, bottom);
            ImGui.Internal.DockBuilderDockWindow("Content###Project"u8, bottom);
            ImGui.Internal.DockBuilderFinish(root);
            docked = true;
            if (embeddedOptions != null) embeddedLayoutReady = true;
        }
        ImGui.DockSpace(id, size, ImGuiDockNodeFlags.None);
        ImGui.End();
    }
    private void Hierarchy()
    {
        if (hierarchyScrollTo != null)
            ImGui.SetNextWindowFocus();
        ImGui.Begin("Hierarchy"u8);
        if (play != null)
            RuntimeHierarchy();
        else
            HierarchyTree(document.Scene.Root, false);
        ImGui.End();
    }
    private void BeginHierarchyRename()
    {
        if (Selected is not { } node)
            return;
        hierarchyRename = (string)node.Property("id")!;
        hierarchyName.SetValue(((string?)node.Property("name") ?? hierarchyRename).AsSpan());
        focusHierarchyName = true;
    }
    private void DeleteHierarchySelection()
    {
        if (play != null)
            return;
        Try(() =>
        {
            var removed = document.ObjectRoots(HierarchySelectedIds());
            if (!document.DeleteObjects(HierarchySelectedIds())) return;
            Select(null);
            hierarchyRename = null;
            // Plain objects are hidden in the loaded scene at once; procedural geometry and lights still reload.
            if (uiMode || viewport?.PreviewDeleted(removed) != true)
                viewportDirty = true;
            else if (ReferenceEquals(viewportBaselineRoot, document.Scene.Root) && viewportBaseline != null && !viewportDirty)
                // The viewport now shows the deletion; undo then diffs as re-added objects and re-imports them.
                RecordViewportBaseline();
            lastEdit = DateTime.UtcNow;
        });
    }
    private void DuplicateHierarchySelection()
    {
        if (play != null)
            return;
        Try(() => { foreach (var root in document.ObjectRoots(HierarchySelectedIds())) embeddedOptions?.ValidateAddition?.Invoke(document.Scene, root); var copies = document.DuplicateObjects(HierarchySelectedIds()); if (copies.Length == 0) return; SetHierarchySelection(copies.Select(e => (string)e.Property("id")!)); viewportDirty = true; lastEdit = DateTime.UtcNow; });
    }
    private void CreateHierarchyChild(AssetNode parent) => CreateSceneObject("Empty", parent);
    private void UnsavedDialog()
    {
        if (showUnsaved)
        {
            ImGui.OpenPopup("Unsaved scene"u8);
            showUnsaved = false;
        }
        var viewport = ImGui.GetMainViewport();
        ImGui.SetNextWindowViewport(viewport.ID);
        ImGui.SetNextWindowPos(viewport.Pos + viewport.Size * .5f, ImGuiCond.Appearing, new float2(.5f));
        if (!ImGui.BeginPopupModal("Unsaved scene"u8, ImGuiWindowFlags.AlwaysAutoResize | ImGuiWindowFlags.NoSavedSettings))
            return;
        ImGui.Text(pendingClose ? "Save changes before closing the editor?"u8 : pendingNew ? "Save changes before creating a new scene?"u8 : "Save changes before opening another scene?"u8);
        if (ImGui.Button("Save"u8))
            Try(() => { document.Save(); Proceed(); });
        ImGui.SameLine();
        if (ImGui.Button("Discard"u8))
            Try(Proceed);
        ImGui.SameLine();
        if (ImGui.Button("Cancel"u8))
        {
            pendingOpen = null;
            pendingNew = false;
            pendingClose = false;
            ImGui.CloseCurrentPopup();
        }
        ImGui.EndPopup();
        void Proceed()
        {
            if (pendingClose)
            {
                allowClose = true;
                window.ShouldClose = true;
                pendingClose = false;
            }
            else if (pendingNew)
                CreateNewScene();
            else if (pendingOpen != null)
                Load(pendingOpen);
            pendingOpen = null;
            pendingNew = false;
            ImGui.CloseCurrentPopup();
        }
    }
    private void DrawBackgroundTaskPopup()
    {
        var label = backgroundTask;
        if (label == null)
            return;
        var viewport = ImGui.GetMainViewport();
        ImGui.SetNextWindowPos(viewport.Pos + viewport.Size * .5f, ImGuiCond.Always, new float2(.5f));
        ImGui.SetNextWindowBgAlpha(.96f);
        var flags = ImGuiWindowFlags.NoDecoration | ImGuiWindowFlags.AlwaysAutoResize | ImGuiWindowFlags.NoSavedSettings | ImGuiWindowFlags.NoDocking | ImGuiWindowFlags.NoMove | ImGuiWindowFlags.NoInputs;
        ImGui.Begin("##background-task-popup"u8, flags);
        ImGui.Text(U8.Get(label));
        ImGui.TextDisabled(U8.Get(new string('.', 1 + (int)(ImGui.GetTime() * 3) % 3)));
        ImGui.End();
    }
    private void DrawBuildProgressWindow()
    {
        if (!buildProgressOpen)
            return;
        if (buildProgressActive)
            buildProgressOpen = true;
        var viewport = ImGui.GetMainViewport();
        ImGui.SetNextWindowPos(viewport.Pos + viewport.Size * .5f, ImGuiCond.FirstUseEver, new float2(.5f));
        ImGui.SetNextWindowSize(new float2(560, 340), ImGuiCond.FirstUseEver);
        var flags = ImGuiWindowFlags.NoDocking | ImGuiWindowFlags.NoCollapse;
        if (!buildProgressKeepOpen)
            flags |= ImGuiWindowFlags.NoFocusOnAppearing;
        if (ImGui.Begin(U8.Get(buildProgressKeepOpen ? "Player Build Progress" : "Game Build Progress"), ref buildProgressOpen, flags))
        {
            var active = playerBuildTask != null || play?.Building == true;
            var label = playerBuildTask != null ? buildProgressMessage : play?.Building == true ? "Building player..." : buildProgressMessage;
            ImGui.TextWrapped(U8.Get(label));
            if (active)
                ImGui.TextDisabled(U8.Get(new string('.', 1 + (int)(ImGui.GetTime() * 3) % 3)));
            if (buildProgressOutput.Length > 0)
                ImGui.Separator();
            if (ImGui.BeginChild("Build output"u8, new float2(0, 0)))
            {
                if (buildProgressOutput.Length > 0)
                    ImGui.TextWrapped(U8.Get(buildProgressOutput));
                if (active)
                    ImGui.SetScrollHereY(1);
            }
            ImGui.EndChild();
        }
        ImGui.End();
    }
    public void Dispose()
    {
        if (embeddedInitialized && fileDropCallback != null) window.OnDrop -= fileDropCallback;
        WaitForContentOperations();
        editorDiscord?.Dispose();
        editorDiscord = null;
        if (sceneMouseCaptured)
            SetSceneMouseCapture(false);
        playerBuildCancellation.Cancel();
        lock (playerBuildGate)
        if (playerBuildProcess is { HasExited: false } process)
        {
            try
            {
                process.Kill(true);
            }
            catch (InvalidOperationException) { }
        }
        codeWatcher?.Dispose();
        codeWatcher = null;
        contentThumbnails?.Dispose();
        contentThumbnails = null;
        foreach (var process in prefabWindows.Values)
        {
            try
            {
                if (!process.HasExited)
                {
                    if (!process.CloseMainWindow() || !process.WaitForExit(1500))
                        process.Kill(true);
                }
            }
            catch (InvalidOperationException) { }
            finally { process.Dispose(); }
        }
        prefabWindows.Clear();
        play?.Dispose();
        viewport?.Dispose();
        if (embeddedInitialized)
        {
            BrutalForge.Runtime.Diagnostics.DebugGizmos.Enabled = embeddedPriorDebug;
            DisposeRuntimeSceneTexture(); DisposeGameViewSnapshot(); DisposePlayerGameTexture(); DisposeCanvasPreview();
            contentTexturePreview?.Dispose(); dialogs?.Dispose(); dialogs = null;
        }
        buffers.Clear();
    }
}
