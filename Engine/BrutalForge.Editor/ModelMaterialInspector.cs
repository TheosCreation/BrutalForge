using Brutal.ImGuiApi;
using BrutalForge.Import;
using BrutalForge.Runtime.Assets;
using BrutalForge.Runtime.Documents;
using BrutalForge.Runtime.Scenes;
using BrutalForge.Runtime.Text;

namespace BrutalForge.Editor;

public sealed partial class EditorApp
{
    private (string Path, DateTime Stamp, long Length)? modelMaterialStamp;
    private GameAssetCatalog? modelMaterialCatalog;
    private ModelMaterialSlot[] modelMaterialSlots = [];
    internal static void ApplyModelMaterialRemaps(AssetNode instance, GameAssetCatalog catalog)
    {
        foreach (var field in instance.DescendantsAndSelf())
        {
            var name = (string?)field.Property("name") ?? "";
            if (field.Name != "material" && !name.StartsWith("m_Materials.Array.data[", StringComparison.Ordinal)) continue;
            if (field.Property("ref") is not { Value.Length: > 0 } reference) continue;
            reference.Value = catalog.MaterialReference(reference.Value);
        }
    }
    internal sealed record ModelMaterialSlot(string Id, int Uses);
    internal static ModelMaterialSlot[] ModelMaterialSlots(AssetNode prefab) => prefab.Descendants()
        .Where(node => node.Name == "material" && node.Property("ref") is { Value.Length: > 0 })
        .GroupBy(node => (string)node.Property("ref")!, StringComparer.Ordinal)
        .Select(group => new ModelMaterialSlot(group.Key, group.Count())).ToArray();

    private void DrawModelMaterialInspector(ContentEntry entry)
    {
        var path = ContentFullPath(entry);
        var file = new FileInfo(path);
        var stamp = (path, file.LastWriteTimeUtc, file.Length);
        if (modelMaterialStamp != stamp)
        {
            var catalog = GameAssetCatalog.ForProject(project);
            var scale = Path.GetExtension(path).Equals(".fbx", StringComparison.OrdinalIgnoreCase)
                && SourceModelCatalog.IsSourceModel(catalog, path) ? .01f : 1f;
            var imported = ModelImporter.Import(catalog, path, new ModelImportOptions(scale));
            modelMaterialSlots = ModelMaterialSlots(SceneDocument.Load(catalog.PathFor(imported.PrefabId)).Root);
            modelMaterialCatalog = catalog;
            modelMaterialStamp = stamp;
            RefreshContentIndex();
        }
        ImGui.Separator();
        ImGui.Text("Materials"u8);
        if (modelMaterialSlots.Length == 0) ImGui.TextDisabled("This model has no material slots."u8);
        foreach (var slot in modelMaterialSlots)
        {
            ImGui.PushID(U8.Get(slot.Id));
            var name = modelMaterialCatalog!.Assets.TryGetValue(slot.Id, out var material) ? material.Name : slot.Id;
            FieldLabel(name + (slot.Uses > 1 ? $" ({slot.Uses} uses)" : ""));
            var current = modelMaterialCatalog.MaterialReference(slot.Id);
            ReferenceControl(current, target => Try(() => SetModelMaterial(slot.Id, target)), "Engine.Material");
            if (ImGui.Button("Edit Material"u8)) SelectAsset(current);
            ImGui.PopID();
        }
    }
    private void SetModelMaterial(string source, string target)
    {
        var path = GameAssetCatalog.CatalogFilePath(project.AssetRoot);
        var catalog = GameAssetCatalog.ReadDocument(path);
        catalog.Children("material-remap").Where(node => (string?)node.Property("source") == source).Remove();
        if (modelMaterialCatalog!.MaterialIdentity(source) is { } previousIdentity)
            catalog.Children("material-remap").Where(node => (string?)node.Property("sourceModel") == previousIdentity.Model && (string?)node.Property("materialKey") == previousIdentity.Key).Remove();
        if (target.Length > 0 && target != source)
        {
            var remap = new AssetNode("material-remap", new AssetProperty("source", source), new AssetProperty("target", target));
            if (modelMaterialCatalog!.MaterialIdentity(source) is { } identity)
            {
                catalog.Children("material-remap").Where(node => (string?)node.Property("sourceModel") == identity.Model && (string?)node.Property("materialKey") == identity.Key).Remove();
                remap.SetProperty("sourceModel", identity.Model); remap.SetProperty("materialKey", identity.Key);
            }
            catalog.Add(remap);
        }
        // Validate references and cycles before changing the project catalog.
        if (target.Length > 0 && (!modelMaterialCatalog!.Assets.TryGetValue(target, out var asset) || asset.Type != "Engine.Material"
            || modelMaterialCatalog.MaterialReference(target) == source && target != source))
            throw new InvalidDataException("Choose a material without a cyclic model remap.");
        SaveContentXml(path, catalog);
        modelMaterialCatalog = GameAssetCatalog.ForProject(project);
        viewportDirty = true;
        RefreshContentIndex();
    }
}
