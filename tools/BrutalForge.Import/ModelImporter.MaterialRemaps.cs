using BrutalForge.Runtime.Assets;
using BrutalForge.Runtime.Documents;

namespace BrutalForge.Import;

public sealed partial class ModelImporter
{
    private void PreserveLegacyMaterialRemaps(GameAssetCatalog catalog, string model, string[] keys)
    {
        var path = GameAssetCatalog.CatalogFilePath(catalog.Root);
        var document = GameAssetCatalog.ReadDocument(path);
        var changed = false;
        foreach (var remap in document.Children("material-remap").Where(node => node.Property("sourceModel") == null))
        {
            if (!catalog.Assets.TryGetValue((string?)remap.Property("source") ?? "", out var previous) || previous.Type != "Engine.Material") continue;
            var materialPath = catalog.Resolve(previous.Path);
            var folder = Path.GetDirectoryName(Path.GetDirectoryName(materialPath));
            if (folder == null || !int.TryParse(Path.GetFileNameWithoutExtension(materialPath), out var index) || index < 0 || index >= keys.Length) continue;
            var manifestPath = AssetDocument.ResolvePath(Path.Combine(folder, "import.json"));
            if (!File.Exists(manifestPath)) continue;
            var manifest = GameAssetCatalog.ReadDocument(manifestPath);
            if (!string.Equals((string?)manifest.Property("source"), source, StringComparison.OrdinalIgnoreCase)) continue;
            remap.SetProperty("sourceModel", model); remap.SetProperty("materialKey", keys[index]);
            changed = true;
        }
        if (changed) AssetDocument.Save(path, document);
    }
}
