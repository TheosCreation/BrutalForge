using Brutal.ImGuiApi;
using BrutalForge.Runtime.Scenes;
using BrutalForge.Runtime.Text;

namespace BrutalForge.Editor;

public sealed partial class EditorApp
{
    private readonly ImInputString sceneTemplateName = new(256);
    private string? pendingSceneTemplate;
    private string? DefaultSceneTemplate() => File.Exists(Path.Combine(SceneTemplates.Folder(project.AssetRoot), "default.txt"))
        ? SceneTemplates.Default(project.AssetRoot)
        : project.BaseAssetRoot is { } root ? SceneTemplates.Default(root) : null;
    private string[] AvailableSceneTemplates() => SceneTemplates.List(project.AssetRoot)
        .Concat(project.BaseAssetRoot is { } root ? SceneTemplates.List(root) : [])
        .OrderBy(Path.GetFileName, StringComparer.OrdinalIgnoreCase).ToArray();
    private void SceneTemplatesMenu()
    {
        if (!ImGui.BeginMenu("Scene Templates"u8)) return;
        ImGui.BeginDisabled(document.Scene.Root.Name is not ("level" or "scene"));
        ImGui.InputText("Template name"u8, sceneTemplateName);
        if (ImGui.MenuItem("Save current scene as template"u8)) Try(() =>
        {
            var path = SceneTemplates.Save(project.AssetRoot, sceneTemplateName.ToString(), document.Scene.Root);
            RefreshContentIndex();
            status = "Saved scene template: " + Path.GetFileName(path);
        });
        ImGui.EndDisabled();
        if (ImGui.BeginMenu("Default for new scenes"u8))
        {
            if (ImGui.MenuItem("None (blank scene)"u8)) Try(() => SceneTemplates.SetDefault(project.AssetRoot, null));
            foreach (var path in SceneTemplates.List(project.AssetRoot))
                if (ImGui.MenuItem(U8.Get(Path.GetFileName(path)))) Try(() => SceneTemplates.SetDefault(project.AssetRoot, path));
            ImGui.EndMenu();
        }
        ImGui.EndMenu();
    }
    private void RequestSceneTemplate(string? path)
    {
        pendingSceneTemplate = path;
        RequestNewSceneCore();
    }
}
