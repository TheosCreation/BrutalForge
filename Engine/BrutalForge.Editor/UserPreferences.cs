using System.Text.Json;
using BrutalForge.Runtime.Documents;
using BrutalForge.Runtime.Projects;

namespace BrutalForge.Editor;

internal sealed class UserPreferences
{
    private static readonly JsonSerializerOptions JsonOptions = new() { IncludeFields = true, PropertyNameCaseInsensitive = true, WriteIndented = true };
    internal static string FilePath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "BrutalForge", "Editor", "user-preferences.json");
    private static string LegacyFilePath => Path.ChangeExtension(FilePath, ".json");
    public int Version = 1;
    public string Theme = "Dark", FontPath = "", Language = "en";
    public string SourceIde = "Rider";
    public string SourceIdeExecutable = "";
    public float UiScale = 1, SceneSpeed = 10, SceneSpeedMultiplier = 1;
    public bool RememberScene = true, ShowGrid = true, AutoCompileOnFocus = true, CompileOnSave;
    /// <summary>The Scene view mode: Lit, Unlit or Wireframe (<see cref="BrutalForge.Runtime.Rendering.SceneViewMode"/>).</summary>
    public string SceneViewMode = "Lit";
    /// <summary>Scene toolbar state, restored next session: the transform tool (ImGuizmo operation: 0 view, 7 move,
    /// 120 rotate, 896 scale, 1024 rect), local axes, snapping and its step, stop at collisions and its source, scene icons.</summary>
    public int TransformTool = 7;
    public bool LocalGizmo = true, MoveSnap = true, StopAtCollisions, CollisionIncludesColliders = true, ShowSceneIcons = true, AnimateScene;
    public float MoveSnapStep = 1;
    /// <summary>Windows of the in-game (Workshop) editor left open: "Level settings" and the game's panel labels.</summary>
    public List<string> EmbeddedWindows = [];
    /// <summary>Scene tools' toolbar states (<see cref="BrutalForge.Editor.Contracts.IEditorSceneTool.ToolbarState"/>) by tool type name.</summary>
    public Dictionary<string, string> SceneToolStates = [];
    /// <summary>The edit-mode Game view's shot size, such as "3840x1240"; empty fills the panel (Free Aspect).</summary>
    public string GamePreviewSize = "";
    /// <summary>Platform the Play player runs: Auto, None, or a platform plugin's name such as Steam or Epic (Project &gt; Play Platform).</summary>
    public string PlayPlatform = BrutalForge.Runtime.Plugins.PlatformServices.Automatic;
    public bool RenderDocEnabled;
    public string RenderDocLibrary = "";
    public int? RenderDocOverlayBits;
    public string? RenderDocCapturePath;
    public Dictionary<string, JsonElement> RenderDocCaptureOptions = [];
    public static UserPreferences Load()
    {
        var result = new UserPreferences();
        if (File.Exists(FilePath))
            result = JsonSerializer.Deserialize<UserPreferences>(File.ReadAllText(FilePath), JsonOptions) ?? result;
        else if (File.Exists(LegacyFilePath))
            result.LoadLegacy(LegacyFilePath);
        result.Normalize();
        return result;
    }
    private void LoadLegacy(string path)
    {
        var xml = GameProject.ReadDocument(path);
        Theme = (string?)xml.Property("theme") ?? "Dark";
        FontPath = (string?)xml.Property("font") ?? "";
        Language = (string?)xml.Property("language") == "zh-Hans" ? "zh-Hans" : "en";
        UiScale = (float?)xml.Property("uiScale") ?? 1;
        SceneSpeed = (float?)xml.Property("sceneSpeed") ?? 10;
        SceneSpeedMultiplier = (float?)xml.Property("sceneSpeedMultiplier") ?? 1;
        RememberScene = (bool?)xml.Property("rememberScene") ?? true;
        ShowGrid = (bool?)xml.Property("showGrid") ?? true;
        AutoCompileOnFocus = (bool?)xml.Property("autoCompileOnFocus") ?? true;
        CompileOnSave = (bool?)xml.Property("compileOnSave") ?? false;
    }
    private void Normalize()
    {
        if (SourceIde is not ("Rider" or "VS Code" or "Visual Studio" or "Custom"))
        {
            SourceIde = "Rider";
        }
        SourceIdeExecutable ??= "";
        RenderDocCaptureOptions ??= [];
        EmbeddedWindows ??= [];
        SceneToolStates ??= [];
        if (TransformTool is not (0 or 7 or 120 or 896 or 1024))
            TransformTool = 7;
        if (!float.IsFinite(MoveSnapStep) || MoveSnapStep is <= 0 or > 100)
            MoveSnapStep = 1;
        if (!Enum.GetNames<BrutalForge.Runtime.Rendering.SceneViewMode>().Contains(SceneViewMode))
            SceneViewMode = "Lit";
        if (Language != "zh-Hans")
            Language = "en";
        if (!float.IsFinite(UiScale) || UiScale is < .75f or > 2)
            UiScale = 1;
        if (!float.IsFinite(SceneSpeed) || SceneSpeed is < 1 or > 100)
            SceneSpeed = 10;
        if (!float.IsFinite(SceneSpeedMultiplier) || SceneSpeedMultiplier is < .1f or > 100)
            SceneSpeedMultiplier = 1;
    }
    public void Save()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        var temporary = FilePath + ".tmp";
        File.WriteAllText(temporary, JsonSerializer.Serialize(this, JsonOptions));
        File.Move(temporary, FilePath, true);
    }
}
