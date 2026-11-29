using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using BrutalForge.Runtime.Projects;
using Brutal.Numerics;
using BrutalForge.Editor.Contracts;

namespace BrutalForge.Editor;

internal sealed class EditorPreferences
{
    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true, WriteIndented = true };
    public string DirectoryPath
    {
        get;
    }
    public string LayoutPath => Path.Combine(DirectoryPath, "layout.ini");
    private string SettingsPath => Path.Combine(DirectoryPath, "preferences.json");
    public string? LastScene
    {
        get; private set;
    }
    private readonly Dictionary<string, CameraPreference> cameras = new(StringComparer.OrdinalIgnoreCase);
    public void RememberCamera(string scene, ViewCamera camera)
    {
        cameras[Path.GetFullPath(scene)] = new CameraPreference
        {
            Eye = [camera.Eye.X, camera.Eye.Y, camera.Eye.Z],
            Forward = [camera.Forward.X, camera.Forward.Y, camera.Forward.Z],
            Up = [camera.Up.X, camera.Up.Y, camera.Up.Z],
            Fov = camera.Fov,
            Orthographic = camera.Orthographic,
            OrthographicHeight = camera.OrthographicHeight
        };
    }
    public ViewCamera? CameraFor(string scene)
    {
        if (!cameras.TryGetValue(Path.GetFullPath(scene), out var saved) ||
            saved.Eye is not { Length: 3 } || saved.Forward is not { Length: 3 } || saved.Up is not { Length: 3 } ||
            !saved.Eye.Concat(saved.Forward).Concat(saved.Up).All(float.IsFinite) ||
            !float.IsFinite(saved.Fov) || saved.Fov is <= 1 or >= 179 ||
            !float.IsFinite(saved.OrthographicHeight) || saved.OrthographicHeight <= 0)
            return null;
        var forward = new float3(saved.Forward[0], saved.Forward[1], saved.Forward[2]);
        var up = new float3(saved.Up[0], saved.Up[1], saved.Up[2]);
        if (forward.LengthSquared() < .0001f || up.LengthSquared() < .0001f) return null;
        return new ViewCamera(new float3(saved.Eye[0], saved.Eye[1], saved.Eye[2]), forward, up, saved.Fov)
            { Orthographic = saved.Orthographic, OrthographicHeight = saved.OrthographicHeight };
    }
    public string? Font
    {
        get; private set;
    }
    public bool Maximized
    {
        get; set;
    }
    public bool GpuDebuggerOpen
    {
        get; set;
    }
    public bool AnimationEditorOpen
    {
        get; set;
    }
    public bool ControllerEditorOpen
    {
        get; set;
    }
    public bool StateGraphOpen
    {
        get; set;
    }
    public bool SpriteEditorOpen
    {
        get; set;
    }
    public bool SettingsOpen
    {
        get; set;
    }
    public bool PluginManagerOpen
    {
        get; set;
    }
    public bool DebugFiltersOpen
    {
        get; set;
    }
    public bool DebugGizmosEnabled
    {
        get; set;
    }
    public bool GameGizmosVisible { get; set; } = true;
    public string? AnimationEditorPath
    {
        get; set;
    }
    public string? ControllerEditorPath
    {
        get; set;
    }
    public string? StateGraphInitial
    {
        get; set;
    }
    public string? SpriteEditorPath
    {
        get; set;
    }
    /// <summary>The Content browser folder, relative to the asset root ("" is the root).</summary>
    public string ContentFolder { get; set; } = "";
    /// <summary>Id or path of the asset the main Inspector showed, or null when it showed the scene selection.</summary>
    public string? InspectedContent { get; set; }
    public List<InspectorWindowPreference> Inspectors { get; } = [];
    public Dictionary<string, bool> ComponentFoldouts { get; } = [];
    public Dictionary<string, bool> DebugFilterEnabled { get; } = [];
    public HashSet<string> VisibleComponentValues { get; } = new(StringComparer.Ordinal);
    public float ContentIconSize = 80;
    public bool ConsoleCollapse, ConsoleClearOnPlay = true, ConsoleErrorPause;
    public EditorPreferences(string project, string? directoryOverride = null)
    {
        var id = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(project).ToUpperInvariant())))[..16];
        DirectoryPath = directoryOverride == null
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "BrutalForge", "Editor", id)
            : Path.GetFullPath(directoryOverride);
        var legacyDirectory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "HelloBrutal", "editor-preferences.json");
        var legacyLocal = Path.Combine(DirectoryPath, "preferences.json");
        if (File.Exists(SettingsPath))
        {
            var preferences = JsonSerializer.Deserialize<PreferencesFile>(File.ReadAllText(SettingsPath), JsonOptions);
            if (preferences != null)
                Apply(preferences);
        }
        else
        {
            var legacy = File.Exists(legacyLocal) ? legacyLocal : legacyDirectory;
            if (File.Exists(legacy))
                LoadLegacy(legacy);
        }
    }
    private void Apply(PreferencesFile preferences)
    {
        if (preferences.Scene is { } scene && File.Exists(scene))
            LastScene = scene;
        if (preferences.Font is { } font && File.Exists(font))
            Font = font;
        Maximized = preferences.Maximized;
        GpuDebuggerOpen = preferences.GpuDebuggerOpen;
        AnimationEditorOpen = preferences.AnimationEditorOpen;
        ControllerEditorOpen = preferences.ControllerEditorOpen;
        StateGraphOpen = preferences.StateGraphOpen;
        SpriteEditorOpen = preferences.SpriteEditorOpen;
        SettingsOpen = preferences.SettingsOpen;
        PluginManagerOpen = preferences.PluginManagerOpen;
        DebugFiltersOpen = preferences.DebugFiltersOpen;
        DebugGizmosEnabled = preferences.DebugGizmosEnabled;
        GameGizmosVisible = preferences.GameGizmosVisible;
        cameras.Clear();
        foreach (var (path, pose) in preferences.Cameras ?? []) cameras[path] = pose;
        AnimationEditorPath = preferences.AnimationEditorPath;
        ControllerEditorPath = preferences.ControllerEditorPath;
        StateGraphInitial = preferences.StateGraphInitial;
        SpriteEditorPath = preferences.SpriteEditorPath;
        ContentFolder = preferences.ContentFolder ?? "";
        InspectedContent = preferences.InspectedContent;
        Inspectors.Clear();
        Inspectors.AddRange(preferences.Inspectors ?? []);
        foreach (var (type, open) in preferences.ComponentFoldouts ?? [])
            ComponentFoldouts[type] = open;
        foreach (var (id, enabled) in preferences.DebugFilterEnabled ?? [])
            DebugFilterEnabled[id] = enabled;
        VisibleComponentValues.UnionWith(preferences.VisibleComponentValues ?? []);
        ContentIconSize = Math.Clamp(preferences.ContentIconSize, 20, 128);
        ConsoleCollapse = preferences.ConsoleCollapse;
        ConsoleClearOnPlay = preferences.ConsoleClearOnPlay;
        ConsoleErrorPause = preferences.ConsoleErrorPause;
    }
    private void LoadLegacy(string path)
    {
        var xml = GameProject.ReadDocument(path);
        var scene = (string?)xml.Property("scene");
        if (File.Exists(scene))
            LastScene = scene;
        var font = (string?)xml.Property("font");
        if (File.Exists(font))
            Font = font;
        foreach (var fold in xml.Children("component-foldout"))
        if (fold.Property("type") is { } type)
            ComponentFoldouts[type.Value] = (bool?)fold.Property("open") ?? true;
        ContentIconSize = Math.Clamp((float?)xml.Child("content")?.Property("iconSize") ?? 80, 20, 128);
        if (xml.Child("console") is { } console)
        {
            ConsoleCollapse = (bool?)console.Property("collapse") ?? false;
            ConsoleClearOnPlay = (bool?)console.Property("clearOnPlay") ?? true;
            ConsoleErrorPause = (bool?)console.Property("errorPause") ?? false;
        }
    }
    public void Save(string scene)
    {
        Directory.CreateDirectory(DirectoryPath);
        var preferences = new PreferencesFile
        {
            Scene = scene,
            Cameras = cameras,
            Font = Font,
            Maximized = Maximized,
            ComponentFoldouts = ComponentFoldouts,
            ContentIconSize = ContentIconSize,
            ConsoleCollapse = ConsoleCollapse,
            ConsoleClearOnPlay = ConsoleClearOnPlay,
            ConsoleErrorPause = ConsoleErrorPause,
            GpuDebuggerOpen = GpuDebuggerOpen,
            AnimationEditorOpen = AnimationEditorOpen,
            ControllerEditorOpen = ControllerEditorOpen,
            StateGraphOpen = StateGraphOpen,
            SpriteEditorOpen = SpriteEditorOpen,
            SettingsOpen = SettingsOpen,
            PluginManagerOpen = PluginManagerOpen,
            DebugFiltersOpen = DebugFiltersOpen,
            DebugGizmosEnabled = DebugGizmosEnabled,
            GameGizmosVisible = GameGizmosVisible,
            DebugFilterEnabled = DebugFilterEnabled,
            VisibleComponentValues = VisibleComponentValues.Order(StringComparer.Ordinal).ToArray(),
            AnimationEditorPath = AnimationEditorPath,
            ControllerEditorPath = ControllerEditorPath,
            StateGraphInitial = StateGraphInitial,
            SpriteEditorPath = SpriteEditorPath,
            ContentFolder = ContentFolder,
            InspectedContent = InspectedContent
        };
        preferences.Inspectors = Inspectors.ToList();
        var temporary = SettingsPath + ".tmp";
        File.WriteAllText(temporary, JsonSerializer.Serialize(preferences, JsonOptions));
        File.Move(temporary, SettingsPath, true);
        LastScene = scene;
    }
    private sealed class PreferencesFile
    {
        public int Version { get; set; } = 1;
        public string? Scene
        {
            get; set;
        }
        public Dictionary<string, CameraPreference>? Cameras { get; set; }
        public string? Font
        {
            get; set;
        }
        public bool Maximized
        {
            get; set;
        }
        public bool GpuDebuggerOpen
        {
            get; set;
        }
        public bool AnimationEditorOpen
        {
            get; set;
        }
        public bool ControllerEditorOpen
        {
            get; set;
        }
        public bool StateGraphOpen
        {
            get; set;
        }
        public bool SpriteEditorOpen
        {
            get; set;
        }
        public bool SettingsOpen
        {
            get; set;
        }
        public bool PluginManagerOpen
        {
            get; set;
        }
        public bool DebugFiltersOpen
        {
            get; set;
        }
        public bool DebugGizmosEnabled
        {
            get; set;
        }
        public bool GameGizmosVisible { get; set; } = true;
        public string? AnimationEditorPath
        {
            get; set;
        }
        public string? ControllerEditorPath
        {
            get; set;
        }
        public string? StateGraphInitial
        {
            get; set;
        }
        public string? SpriteEditorPath
        {
            get; set;
        }
        public string? ContentFolder { get; set; }
        public string? InspectedContent { get; set; }
        public List<InspectorWindowPreference>? Inspectors { get; set; } = [];
        public Dictionary<string, bool>? ComponentFoldouts { get; set; } = [];
        public Dictionary<string, bool>? DebugFilterEnabled { get; set; } = [];
        public string[]? VisibleComponentValues { get; set; } = [];
        public float ContentIconSize { get; set; } = 80;
        public bool ConsoleCollapse
        {
            get; set;
        }
        public bool ConsoleClearOnPlay { get; set; } = true;
        public bool ConsoleErrorPause
        {
            get; set;
        }
    }
    private sealed class CameraPreference
    {
        public float[] Eye { get; set; } = [];
        public float[] Forward { get; set; } = [];
        public float[] Up { get; set; } = [];
        public float Fov { get; set; } = 80;
        public bool Orthographic { get; set; }
        public float OrthographicHeight { get; set; } = 10;
    }
}

internal sealed class InspectorWindowPreference
{
    public int Id
    {
        get; set;
    }
    public bool Locked
    {
        get; set;
    }
    public string? TargetDocumentPath
    {
        get; set;
    }
    public string? TargetSelection
    {
        get; set;
    }
    public string? RuntimeTarget
    {
        get; set;
    }
    public bool RuntimeMode
    {
        get; set;
    }
    public string? TargetAnchor
    {
        get; set;
    }
    public string? TargetContent
    {
        get; set;
    }
    public string[] TargetSelectionIds { get; set; } = [];
}
