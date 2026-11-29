using BrutalForge.Runtime.Assets;
using BrutalForge.Runtime.Documents;
using BrutalForge.Runtime.Projects;

namespace BrutalForge.Editor;

public sealed partial class EditorApp
{
    private string EnsureTextureReference(ContentEntry entry)
    {
        if (entry.Id != null || entry.Type != "Texture") return entry.Id ?? entry.Path;
        if (entry.Source.Length != 0 || !File.Exists(ContentFullPath(entry)))
            throw new InvalidDataException("The texture must be an available project asset.");
        var path = GameAssetCatalog.CatalogFilePath(project.AssetRoot);
        var catalog = File.Exists(path) ? GameProject.ReadDocument(path) : new AssetNode("assets", new AssetProperty("version", 1));
        var id = RegisterTextureReference(catalog, entry.PackagePath, Path.GetFileNameWithoutExtension(entry.Name));
        SaveContentXml(path, catalog);
        referenceNamesLoaded = false;
        RefreshContentIndex();
        return id;
    }

    internal static string RegisterTextureReference(AssetNode catalog, string path, string name)
    {
        if (catalog.Name != "assets" || (int?)catalog.Property("version") != 1)
            throw new InvalidDataException("Unsupported asset catalog format.");
        path = path.Replace('\\', '/');
        var existing = catalog.Children("asset").FirstOrDefault(asset =>
            string.Equals(((string?)asset.Property("path"))?.Replace('\\', '/'), path, StringComparison.OrdinalIgnoreCase));
        if (existing != null)
        {
            if ((string?)existing.Property("type") is not ("Texture" or "Engine.Texture2D"))
                throw new InvalidDataException("This file is already registered as a different asset type.");
            existing.SetProperty("type", "Engine.Texture2D");
            return (string?)existing.Property("id") ?? throw new InvalidDataException("Texture asset has no ID.");
        }
        var id = Guid.NewGuid().ToString("N");
        catalog.Add(new AssetNode("asset", new AssetProperty("id", id), new AssetProperty("name", name),
            new AssetProperty("type", "Engine.Texture2D"), new AssetProperty("path", path)));
        return id;
    }
}
