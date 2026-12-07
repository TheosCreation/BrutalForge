using Brutal.ImGuiApi;
using BrutalForge.Editor.Contracts;
using BrutalForge.Runtime.Assets;
using BrutalForge.Runtime.Rendering;
using BrutalForge.Runtime.Scenes;
using BrutalForge.Runtime.Text;

namespace BrutalForge.Editor;

public sealed partial class EditorApp
{
    private Task<string>? lightingBake;
    private EditorDocument? lightingBakeDocument;
    private string lightingBakeMessage = "";

    /// <summary>Under each Light: bakes the saved level's Mixed and Baked lights into lightmaps (StaticLighting).</summary>
    private void LightingBakeInspector()
    {
        if (document.Scene.Root.Name is not ("level" or "scene"))
            return;
        ImGui.SeparatorText("Lighting Bake"u8);
        ImGui.TextWrapped("Mixed and Baked lights (the sun included) are baked into lightmaps for static level geometry, with their shadows. Moving objects keep real-time lighting from Mixed and Realtime lights."u8);
        ImGui.BeginDisabled(lightingBake != null);
        if (ImGui.Button("Bake Level Lighting"u8))
        {
            try { BeginLightingBake(); }
            catch (Exception error) { status = lightingBakeMessage = error.Message; }
        }
        ImGui.EndDisabled();
        if (lightingBakeMessage.Length > 0)
            ImGui.TextWrapped(U8.Get(lightingBakeMessage));
    }

    private void BeginLightingBake()
    {
        if (lightingBake != null)
            return;
        if (document.Dirty || !File.Exists(document.Path))
            throw new InvalidOperationException("Save the level before baking its lighting: the bake must match the saved level.");
        var path = document.Path;
        var source = viewport as ILightingBakeSource;
        var currentProject = project;
        lightingBakeDocument = document;
        status = lightingBakeMessage = "Baking lighting...";
        lightingBake = Task.Run(() =>
        {
            var started = System.Diagnostics.Stopwatch.StartNew();
            var geometry = source?.LightingGeometry(currentProject, path)
                ?? new SceneGeometryLoader { Catalog = GameAssetCatalog.ForProject(currentProject), LoadLightingBake = false }.Load(path);
            StaticLighting.Bake(geometry);
            var destination = Path.ChangeExtension(path, ".bvl");
            StaticLighting.Save(geometry, destination);
            var size = geometry.Lightmaps is { } atlas ? $"{atlas.Width}x{atlas.Height}" : "no";
            return $"Baked lighting into {Path.GetFileName(destination)}: {geometry.Surfaces.Count(s => s.BakedLight)} surfaces, {size} lightmap, {started.Elapsed.TotalSeconds:0.0} s.";
        });
    }

    private void CompleteLightingBake()
    {
        if (lightingBake?.IsCompleted != true)
            return;
        var task = lightingBake;
        lightingBake = null;
        try
        {
            status = lightingBakeMessage = task.GetAwaiter().GetResult();
            // Show the bake in the Scene view.
            if (ReferenceEquals(document, lightingBakeDocument))
                viewport?.Load(project, document.Scene, document.Path);
        }
        catch (Exception error) { status = lightingBakeMessage = "Lighting bake failed: " + error.GetBaseException().Message; }
        finally { lightingBakeDocument = null; }
    }
}
