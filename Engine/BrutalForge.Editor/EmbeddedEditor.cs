using Brutal.GlfwApi;
using Brutal.ImGuiApi;
using Brutal.Numerics;
using BrutalForge.Runtime.Assets;
using BrutalForge.Runtime.Authoring;
using BrutalForge.Runtime.Documents;
using BrutalForge.Runtime.Scenes;
using BrutalForge.Runtime.Text;

namespace BrutalForge.Editor;

public sealed class EditorHostOptions
{
    public required string WritableRoot { get; init; }
    public Func<BrutalForge.Editor.Contracts.ISceneViewport>? PreviewFactory { get; init; }
    public IGameModule? Module { get; init; }
    public string? HierarchyRoot { get; init; }
    public Func<SceneDocument, string>? PreparePlay { get; init; }
    public Func<SceneDocument, EditorPlayIssue?>? ValidatePlay { get; init; }
    public Func<SceneDocument, GameAssetCatalog, string, AssetNode?, float3?, AssetNode>? PlacePrefab { get; init; }
    public Action<EditorAuthoringContext>? Inspector { get; init; }
    public Action<EditorAuthoringContext>? Gizmos { get; init; }
    public Func<GameAsset, string>? ContentPath { get; init; }
    public Action<EditorAuthoringContext>? Settings { get; init; }
    public Action<SceneDocument, AssetNode>? ValidateAddition { get; init; }
    public IReadOnlyDictionary<string, Action<EditorAuthoringContext>> CreateObjects { get; init; } = new Dictionary<string, Action<EditorAuthoringContext>>();
    /// <summary>
    /// Sandbox editing: the level cannot be saved (no Save, Ctrl+S or save prompt), prefabs cannot be opened (they would
    /// need saving to return), and Play (F5 or F6) is the only way back; leaving discards the edits.
    /// </summary>
    public bool Sandbox { get; init; }
}
public sealed record EditorAuthoringContext(SceneDocument Scene, GameAssetCatalog Assets, AssetNode? Selected,
    Action<Action> Change, Action<AssetNode?> Select, Action<string> Status, Action<AssetNode> RecordChange, Action<AssetNode> PreviewTransform, Action<int> SetTool);
public sealed record EditorPlayIssue(string Message, string? FixLabel = null, Action<EditorAuthoringContext>? Fix = null);

public sealed partial class EditorApp : IEmbeddedAuthoring
{
    private EditorHostOptions? embeddedOptions;
    private GameAssetCatalog? embeddedAssets;
    private bool embeddedInitialized, embeddedExitPrompt, embeddedCloseRequested;
    private bool embeddedPriorDebug;
    private AuthoringAction embeddedAction;
    private EditorPlayIssue? embeddedPlayIssue;
    private bool embeddedPlayPrompt;
    private bool embeddedSettingsOpen;
    private (float3 Eye, float3 Forward)? embeddedCameraRequest;
    private bool Sandbox => embeddedOptions?.Sandbox == true;
    private readonly Stack<EditorDocument> embeddedParents = [];
    private readonly Dictionary<EditorDocument, BrutalForge.Editor.Contracts.ViewCamera> embeddedCameras = [];
    public SceneDocument Document => document.Scene;
    public bool Dirty => !Sandbox && (document.Dirty || embeddedParents.Any(parent => parent.Dirty) || contentDocument?.Dirty == true);
    public bool CapturesPointer => sceneMouseCaptured;
    public static string? PickAudio()
    {
        using var picker = new AssetDialogs();
        return picker.PickCustomAssetFile(Environment.GetFolderPath(Environment.SpecialFolder.MyMusic), "Music", ["wav", "ogg", "mp3"]);
    }
    public static string? PickImage()
    {
        using var picker = new AssetDialogs(); return picker.PickFile(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), true);
    }
    public string? PlayPath { get; private set; }
    public (float3 Eye, float3 Forward) Camera
    {
        get => embeddedCameraRequest ?? (camera.Eye, camera.Forward);
        set => embeddedCameraRequest = value;
    }
    // After the first draw has loaded the viewport (which picks its own starting camera).
    private void ApplyCameraRequest()
    {
        if (embeddedCameraRequest is not { } view) return;
        embeddedCameraRequest = null;
        var forward = view.Forward.LengthSquared() > 1e-6f ? float3.Normalize(view.Forward) : -float3.UnitZ;
        camera = camera with { Eye = view.Eye, Forward = forward, Up = float3.UnitY };
        yaw = MathF.Atan2(forward.X, -forward.Z); pitch = Math.Clamp(MathF.Asin(Math.Clamp(forward.Y, -1, 1)), -1.5f, 1.5f);
    }
    public EditorApp(string projectPath, string scenePath, EditorHostOptions options) : this(projectPath, scenePath, false)
    {
        embeddedOptions = options;
        embeddedPriorDebug = BrutalForge.Runtime.Diagnostics.DebugGizmos.Enabled;
        embeddedAssets = GameAssetCatalog.ForProject(project);
        settingsOpen = pluginManagerOpen = gpuDebuggerOpen = false;
        Select(EditableSceneRoot?.Children("entity").FirstOrDefault() ?? document.Scene.Entities.FirstOrDefault());
        foreach (var (name, create) in options.CreateObjects) pluginMenus.Add((name, () => create(AuthoringContext())));
    }
    private EditorAuthoringContext AuthoringContext() => new(document.Scene, embeddedAssets!, Selected, edit => Change(edit), Select, value => status = value,
        before => { document.RecordAppliedChange(before, ImGui.IsMouseDown(0)); viewportDirty = true; lastEdit = DateTime.UtcNow; },
        entity => { if (viewport?.PreviewAuthoredTransform(entity) == true) viewportDirty = false; }, value => transformTool = value);
    private bool Writable(string path) => embeddedOptions == null || Inside(embeddedOptions.WritableRoot, path);
    private static bool Inside(string root, string path) => Path.GetFullPath(path).StartsWith(
        Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    private void RequireWritable(string path)
    {
        if (!Writable(path)) throw new InvalidOperationException("Built-in content is read-only. Make a copy in your content folder to edit it.");
    }
    private AssetNode? EditableSceneRoot => !prefabMode && embeddedOptions?.HierarchyRoot is { } name
        ? document.Scene.Entities.FirstOrDefault(entity => ((string?)entity.Property("name"))?.Replace(" ", "") == name.Replace(" ", "")) : null;
    private bool Editable(AssetNode entity) => EditableSceneRoot is not { } root || entity != root && entity.Ancestors("entity").Contains(root);
    public void Save()
    {
        if (Sandbox) throw new InvalidOperationException("The sandbox level can't be saved.");
        RequireWritable(document.Path); FlushContentAsset(); document.Save();
        foreach (var parent in embeddedParents) { RequireWritable(parent.Path); parent.Save(); }
    }
    public void RequestClose() { if (Dirty) embeddedExitPrompt = true; else embeddedCloseRequested = true; }
    private void EmbeddedPlay()
    {
        if (embeddedOptions?.PreparePlay == null) return;
        var level = embeddedParents.Count > 0 ? embeddedParents.Last().Scene : document.Scene;
        if (embeddedOptions.ValidatePlay?.Invoke(level) is { } issue) { embeddedPlayIssue = issue; embeddedPlayPrompt = true; return; }
        PlayPath = embeddedOptions.PreparePlay(level);
        embeddedAction = AuthoringAction.Play;
    }
    private void CopyBuiltInAsset(ContentEntry entry)
    {
        if (embeddedOptions == null) return;
        var folder = Path.Combine(project.AssetRoot, "Custom"); Directory.CreateDirectory(folder);
        var source = ContentFullPath(entry);
        var target = Path.Combine(folder, entry.Name + "-" + Guid.NewGuid().ToString("N")[..8] + (IsPrefabAsset(entry) ? ".prefab.json" : Path.GetExtension(source)));
        if (IsPrefabAsset(entry))
        {
            CopyPrefabAsset(source, target);
            var copy = SceneDocument.Load(target, embeddedAssets);
            foreach (var entity in copy.Entities)
            {
                entity.Property("prefabPath")?.Remove(); entity.Property("prefabSource")?.Remove();
            }
            copy.Save(target);
        }
        else File.Copy(source, target);
        var catalogPath = GameAssetCatalog.CatalogFilePath(project.AssetRoot); var catalog = GameAssetCatalog.ReadDocument(catalogPath);
        catalog.Add(new AssetNode("asset", new AssetProperty("id", Guid.NewGuid().ToString("N")), new AssetProperty("name", entry.Name + " Copy"),
            new AssetProperty("type", entry.Type), new AssetProperty("path", Path.GetRelativePath(project.AssetRoot, target).Replace('\\', '/'))));
        catalog.Save(catalogPath); contentFolder = "Custom"; RefreshContentIndex(); status = "Editable copy created in Custom.";
    }
    private void EmbeddedToolbar()
    {
        if (!ImGui.BeginMenuBar()) return;
        if (Sandbox)
        {
            if (ImGui.MenuItem("Undo"u8, "Ctrl+Z"u8)) UndoInspectorSelection(false);
            if (ImGui.MenuItem("Redo"u8, "Ctrl+Y"u8)) UndoInspectorSelection(true);
            if (embeddedOptions?.Settings != null && ImGui.MenuItem("Level settings"u8)) embeddedSettingsOpen = true;
            if (ImGui.MenuItem("Play"u8, "F6"u8)) Try(EmbeddedPlay);
            ImGui.TextDisabled(U8.Get(status));
            ImGui.EndMenuBar();
            return;
        }
        if (embeddedParents.Count == 0) SceneTemplatesMenu();
        if (ImGui.MenuItem("Save"u8, "Ctrl+S"u8)) Try(SaveInspectorSelection);
        if (ImGui.MenuItem("Undo"u8, "Ctrl+Z"u8)) UndoInspectorSelection(false);
        if (ImGui.MenuItem("Redo"u8, "Ctrl+Y"u8)) UndoInspectorSelection(true);
        if (embeddedParents.Count > 0 && ImGui.MenuItem("Back to level"u8)) Try(EmbeddedBackToLevel);
        if (ImGui.MenuItem("Test level"u8, "F5"u8)) Try(EmbeddedPlay);
        if (embeddedOptions?.Settings != null && ImGui.MenuItem("Level settings"u8)) embeddedSettingsOpen = true;
        if (ImGui.MenuItem("Back to Workshop"u8)) RequestClose();
        ImGui.TextDisabled(U8.Get(status));
        ImGui.EndMenuBar();
    }
    private void EmbeddedBackToLevel()
    {
        if (document.Dirty) throw new InvalidOperationException("Save this prefab before returning to the level.");
        document = embeddedParents.Pop(); prefabMode = document.Scene.Root.Name == "prefab";
        if (embeddedCameras.Remove(document, out var previous)) camera = previous;
        cameraDocumentPath = document.Path; yaw = MathF.Atan2(camera.Forward.X, -camera.Forward.Z); pitch = MathF.Asin(camera.Forward.Y);
        Select(EditableSceneRoot?.Children("entity").FirstOrDefault()); viewportDirty = true; docked = false;
    }
    public AuthoringAction Draw(GlfwWindow hostWindow, float deltaTime)
    {
        if (embeddedOptions == null) throw new InvalidOperationException("This editor was not configured for embedding.");
        if (!embeddedInitialized)
        {
            window = hostWindow; embeddedInitialized = true; persistPreferences = false;
            ImGui.GetIO().ConfigFlags |= ImGuiConfigFlags.DockingEnable;
            SceneGizmo.Initialize(); dialogs = new();
            fileDropCallback = QueueDroppedFiles; window.OnDrop += fileDropCallback;
            Try(RefreshViewport); EnsureContentIndex();
        }
        ApplyCameraRequest();
        CompleteDocumentLoad(); CompleteNavigationBuild(); CompleteAcousticsBake(); CompleteLightingBake(); RefreshPrefabInstances();
        embeddedOptions.Gizmos?.Invoke(AuthoringContext());
        SceneGizmo.Begin(); DrawEditorControls();
        if ((ImGui.IsKeyPressed(ImGuiKey.F5, false) || Sandbox && ImGui.IsKeyPressed(ImGuiKey.F6, false)) && !ImGui.GetIO().WantTextInput) Try(EmbeddedPlay);
        DrawEditorWindows(window.FramebufferSize, deltaTime, 5);
        if (embeddedSettingsOpen)
        {
            if (ImGui.Begin("Level settings"u8, ref embeddedSettingsOpen)) embeddedOptions.Settings?.Invoke(AuthoringContext());
            ImGui.End();
        }
        CompleteContentAssetDrop();
        if (embeddedPlayPrompt) { embeddedPlayPrompt = false; ImGui.OpenPopup("Level needs attention"u8); }
        if (ImGui.BeginPopupModal("Level needs attention"u8, ImGuiWindowFlags.AlwaysAutoResize))
        {
            ImGui.TextWrapped(U8.Get(embeddedPlayIssue?.Message ?? "Check the level before testing."));
            if (embeddedPlayIssue is { Fix: not null, FixLabel: not null } issue && ImGui.Button(U8.Get(issue.FixLabel)))
                Try(() => { issue.Fix(AuthoringContext()); ImGui.CloseCurrentPopup(); });
            ImGui.SameLine(); if (ImGui.Button("Back to editing"u8)) ImGui.CloseCurrentPopup();
            ImGui.EndPopup();
        }
        if (embeddedExitPrompt) { embeddedExitPrompt = false; ImGui.OpenPopup("Save creator changes?"u8); }
        if (ImGui.BeginPopupModal("Save creator changes?"u8, ImGuiWindowFlags.AlwaysAutoResize))
        {
            ImGui.TextWrapped("Save your changes before leaving the editor?"u8);
            if (ImGui.Button("Save and exit"u8)) Try(() => { Save(); embeddedCloseRequested = true; ImGui.CloseCurrentPopup(); });
            ImGui.SameLine(); if (ImGui.Button("Discard"u8)) { embeddedCloseRequested = true; ImGui.CloseCurrentPopup(); }
            ImGui.SameLine(); if (ImGui.Button("Cancel"u8)) { embeddedAction = AuthoringAction.CancelClose; ImGui.CloseCurrentPopup(); }
            ImGui.EndPopup();
        }
        if (embeddedCloseRequested) return AuthoringAction.Close;
        var action = embeddedAction; embeddedAction = AuthoringAction.None; return action;
    }
}
