using BrutalForge.Runtime.Documents;
using BrutalForge.Runtime.Assets;

namespace BrutalForge.Editor;

public sealed partial class EditorApp
{
    private Type[] codeAssetTypes = [];
    private int codeAssetAssemblyCount = -1;
    private Type[] CodeAssetImplementations()
    {
        BuildComponentCatalog();
        var assemblyCount = AppDomain.CurrentDomain.GetAssemblies().Length;
        if (codeAssetAssemblyCount == assemblyCount)
            return codeAssetTypes;
        codeAssetTypes = CodeAsset.Implementations().Where(t => t.GetConstructor(Type.EmptyTypes) != null)
            .OrderBy(t => t.Name, StringComparer.Ordinal).ToArray();
        codeAssetAssemblyCount = assemblyCount;
        return codeAssetTypes;
    }
    private void CreateCodeAsset(Type implementation)
    {
        var prototype = (CodeAsset)Activator.CreateInstance(implementation)!;
        var folder = Path.GetFullPath(Path.Combine(project.AssetRoot, contentFolder));
        var relative = Path.GetRelativePath(project.AssetRoot, folder);
        if (Path.IsPathRooted(relative) || relative == ".." || relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            throw new InvalidDataException("Asset folder leaves the project assets.");
        Directory.CreateDirectory(folder);
        var name = "New " + FieldName(implementation.Name);
        var path = Path.Combine(folder, name + ".json");
        var suffix = 1;
        while (File.Exists(path))
            path = Path.Combine(folder, name + " " + suffix++ + ".json");
        name = Path.GetFileNameWithoutExtension(path);
        var id = Guid.NewGuid().ToString("D");
        var catalogPath = GameAssetCatalog.CatalogFilePath(project.AssetRoot);
        var catalog = File.Exists(catalogPath) ? GameAssetCatalog.ReadDocument(catalogPath) : new AssetNode("assets", new AssetProperty("version", 1));
        catalog.Add(new AssetNode("asset", new AssetProperty("id", id), new AssetProperty("name", name), new AssetProperty("type", prototype.AssetType),
            new AssetProperty("path", Path.GetRelativePath(project.AssetRoot, path).Replace('\\', '/'))));
        FlushContentAsset();
        SaveContentXml(path, prototype.ToDocument());
        try
        {
            SaveContentXml(catalogPath, catalog);
        }
        catch { File.Delete(path); throw; }
        pendingContentReveal = id;
        pendingCreatedAssetInspection = id;
        RefreshContentIndex();
        referenceNamesLoaded = false;
        status = "Created " + name;
    }
}
