using Brutal.ImGuiApi;
using BrutalForge.Runtime.Assets;
using BrutalForge.Runtime.Audio;
using BrutalForge.Runtime.Documents;
using BrutalForge.Runtime.Plugins;
using BrutalForge.Runtime.Scenes;
using BrutalForge.Runtime.Text;

namespace BrutalForge.Editor;

public sealed partial class EditorApp
{
    private Task? acousticsBuild;
    private EditorDocument? acousticsDocument;
    private AssetNode? acousticsComponent;
    private string acousticsRelative = "", acousticsMessage = "";

    private void AcousticWorldInspector(AssetNode component)
    {
        ImGui.TextWrapped("Steam Audio augments the selected FMOD/OpenAL backend. Mark static surfaces with AcousticGeometry and empty listening regions with AcousticProbeVolume."u8);
        ImGui.BeginDisabled(acousticsBuild != null);
        if (ImGui.Button("Bake Acoustics"u8))
        {
            try { BeginAcousticsBake(component); }
            catch (Exception error) { status = acousticsMessage = error.Message; }
        }
        ImGui.EndDisabled();
        if (acousticsMessage.Length > 0) ImGui.TextWrapped(U8.Get(acousticsMessage));
    }
    private void BeginAcousticsBake(AssetNode component)
    {
        PluginRuntime.Load(project.Root);
        var provider = AudioAcoustics.Factory ?? throw new InvalidOperationException("Install and enable the Steam Audio plugin, then restart the editor.");
        var settings = ComponentDocument.Load<AcousticWorld>(component);
        var relative = string.IsNullOrWhiteSpace(settings.BakedData)
            ? "Audio/" + Path.GetFileNameWithoutExtension(document.Path) + ".bfacoustics" : settings.BakedData;
        var destination = AcousticScene.DataPath(project.AssetRoot, relative);
        var snapshot = document.Scene.Clone();
        var catalog = GameAssetCatalog.ForProject(project);
        // The worker owns the scene snapshot and never touches the live document.
        acousticsDocument = document; acousticsComponent = component; acousticsRelative = relative.Replace('\\', '/');
        status = acousticsMessage = "Baking acoustic probes...";
        acousticsBuild = Task.Run(() =>
        {
            var input = AcousticScene.Export(snapshot, catalog: catalog);
            provider.Bake(input, destination);
        });
    }

    private void CompleteAcousticsBake()
    {
        if (acousticsBuild?.IsCompleted != true) return;
        var task = acousticsBuild; acousticsBuild = null;
        try
        {
            task.GetAwaiter().GetResult();
            if (acousticsDocument != null && acousticsComponent != null)
            {
                var target = acousticsComponent;
                acousticsDocument.Change(() =>
                {
                    var settings = ComponentDocument.Load<AcousticWorld>(target);
                    settings.BakedData = acousticsRelative;
                    settings.SyncToDocument(target);
                });
            }
            status = acousticsMessage = "Acoustic bake complete. Save the scene to keep its baked-data reference.";
        }
        catch (Exception error) { status = acousticsMessage = "Acoustic bake failed: " + error.GetBaseException().Message; }
        finally { acousticsDocument = null; acousticsComponent = null; }
    }
}
