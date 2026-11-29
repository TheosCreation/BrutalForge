using BrutalForge.Runtime.Assets;
using BrutalForge.Runtime.Documents;
using BrutalForge.Runtime.Projects;
using BrutalForge.Runtime.Scenes;

namespace BrutalForge.Editor;

public sealed partial class EditorApp
{
    private string CreateBuiltinAsset(string assetType) => CreateBuiltinAssetCore(assetType, null);
    private string CreateBuiltinSceneAsset(string? templatePath) => CreateBuiltinAssetCore("Engine.Scene", templatePath);
    private string CreateBuiltinAssetCore(string assetType, string? templatePath)
    {
        if (ContentAssetDeletionRunning || !contentIndexReady)
            throw new InvalidOperationException("Wait for the Content Browser to finish its current operation.");
        var (label, extension) = assetType switch
        {
            "Engine.Scene" => ("Scene", ".scene.json"),
            "Engine.Material" => ("Material", ".material.json"),
            "Engine.AnimationClip" => ("Animation Clip", ".animation.json"),
            "Engine.AnimatorController" => ("Animator Controller", ".controller.json"),
            "Engine.AnimatorOverrideController" => ("Animator Override Controller", ".overrideController.json"),
            _ => throw new ArgumentException("This asset type requires an imported source or a dedicated authoring workflow.", nameof(assetType))
        };
        if (assetType == "Engine.Scene" && templatePath != null)
            label = Path.GetFileName(templatePath).Replace(".template.json", "");
        var root = Path.GetFullPath(project.AssetRoot).TrimEnd(Path.DirectorySeparatorChar);
        var directory = Path.GetFullPath(Path.Combine(root, contentFolder));
        if (!string.Equals(directory, root, StringComparison.OrdinalIgnoreCase) && !directory.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("The asset destination leaves the project.");
        if (!Directory.Exists(directory))
            throw new DirectoryNotFoundException("The destination folder no longer exists.");
        var name = "New " + label;
        var path = Path.Combine(directory, name + extension);
        var suffix = 1;
        while (File.Exists(path) || Directory.Exists(path))
        {
            name = "New " + label + " " + suffix++;
            path = Path.Combine(directory, name + extension);
        }
        var id = Guid.NewGuid().ToString("N");
        var xml = assetType switch
        {
            "Engine.Scene" => SceneTemplates.Instantiate(templatePath, name).Root,
            "Engine.Material" => VertexOcclusionSettings.CreateMaterial(),
            "Engine.AnimationClip" => new AssetNode("animation", new AssetProperty("duration", 1), new AssetProperty("loop", false)),
            "Engine.AnimatorController" => new AssetNode("animationController", new AssetProperty("defaultState", ""), new AssetNode("states"), new AssetNode("transitions")),
            _ => new AssetNode("animationOverrideController", new AssetProperty("type", assetType))
        };
        if (assetType == "Engine.Material") MaterialShaderProperties.Ensure(xml, (string?)xml.Property("shader") ?? "Native/Lit");
        xml.SetProperty("version", 1);
        xml.SetProperty("id", id);
        xml.SetProperty("name", name);
        if (assetType == "Engine.AnimatorOverrideController")
        {
            AnimatorControllerData.Set(xml, "m_Name", name);
            AnimatorControllerData.Set(xml, "m_Controller", "", true);
            AnimatorControllerData.Set(xml, "m_Clips.Array.size", "0");
        }
        // AddScene saves the project atomically before changing its in-memory scene list.
        SaveNewContentAsset(root, path, xml, id, name, assetType, assetType == "Engine.Scene" ? () => project.AddScene(path, name) : null);
        return id;
    }

    /// <summary>
    /// Creates a material in the project's Materials folder (the CSG material browser's New). <paramref name="textureId"/>, when
    /// given, becomes its main texture. Returns the material's ID.
    /// </summary>
    private string CreateMaterialAsset(string name, string? textureId)
    {
        if (ContentAssetDeletionRunning || !contentIndexReady)
            throw new InvalidOperationException("Wait for the Content Browser to finish its current operation.");
        var root = Path.GetFullPath(project.AssetRoot).TrimEnd(Path.DirectorySeparatorChar);
        var directory = Path.Combine(root, "Materials");
        Directory.CreateDirectory(directory);
        var invalid = Path.GetInvalidFileNameChars();
        var baseName = new string(name.Trim().Select(c => invalid.Contains(c) ? '_' : c).ToArray()).Trim('.', ' ');
        if (baseName.Length == 0)
            baseName = "Material";
        var fileName = baseName;
        var path = Path.Combine(directory, fileName + ".material.json");
        for (var suffix = 1; File.Exists(path) || Directory.Exists(path); suffix++)
            path = Path.Combine(directory, (fileName = baseName + " " + suffix) + ".material.json");
        var id = Guid.NewGuid().ToString("N");
        var xml = VertexOcclusionSettings.CreateMaterial();
        MaterialShaderProperties.Ensure(xml, (string?)xml.Property("shader") ?? "Native/Lit");
        xml.SetProperty("version", 1);
        xml.SetProperty("id", id);
        xml.SetProperty("name", fileName);
        if (!string.IsNullOrEmpty(textureId) && xml.Children("property").FirstOrDefault(p => (string?)p.Property("name") == "_MainTex") is { } texture)
            texture.SetProperty("ref", textureId);
        SaveNewContentAsset(root, path, xml, id, fileName, "Engine.Material");
        // Brushes reference the material straight away: the scene and the in-game editor's game catalog must resolve it.
        document.Scene.Materials = new PrimitiveMaterialLibrary(GameAssetCatalog.ForProject(project));
        embeddedAssets?.ReloadImports();
        return id;
    }

    /// <summary>Writes a new asset file and its catalog entry, restoring both if either fails, then refreshes the content index.</summary>
    private void SaveNewContentAsset(string root, string path, AssetNode xml, string id, string name, string assetType, Action? afterSave = null)
    {
        var catalogPath = GameAssetCatalog.CatalogFilePath(root);
        var catalog = File.Exists(catalogPath) ? GameProject.ReadDocument(catalogPath) : new AssetNode("assets", new AssetProperty("version", 1));
        if (catalog.Name != "assets" || (int?)catalog.Property("version") != 1)
            throw new InvalidDataException("Unsupported asset catalog format.");
        catalog.Add(new AssetNode("asset", new AssetProperty("id", id), new AssetProperty("name", name), new AssetProperty("type", assetType),
            new AssetProperty("path", Path.GetRelativePath(root, path).Replace('\\', '/'))));
        FlushContentAsset();
        var previousCatalog = File.Exists(catalogPath) ? File.ReadAllBytes(catalogPath) : null;
        var catalogSaved = false;
        try
        {
            SaveContentXml(path, xml);
            SaveContentXml(catalogPath, catalog);
            catalogSaved = true;
            afterSave?.Invoke();
        }
        catch
        {
            if (File.Exists(path))
                File.Delete(path);
            var cache = AssetDocument.CachePath(path);
            if (File.Exists(cache))
                File.Delete(cache);
            if (catalogSaved)
            {
                if (previousCatalog == null)
                    File.Delete(catalogPath);
                else
                    File.WriteAllBytes(catalogPath, previousCatalog);
                var catalogCache = AssetDocument.CachePath(catalogPath);
                if (File.Exists(catalogCache))
                    File.Delete(catalogCache);
            }
            throw;
        }
        pendingContentReveal = id;
        pendingCreatedAssetInspection = id;
        RefreshContentIndex();
        referenceNamesLoaded = false;
        contentThumbnails?.Refresh(viewport as BrutalForge.Editor.Contracts.IAssetPreviewSource);
        status = "Created " + name;
    }
    private string RegisterMeshAsset(GameMesh mesh, string name)
    {
        var root = Path.GetFullPath(project.AssetRoot).TrimEnd(Path.DirectorySeparatorChar);
        var directory = Path.Combine(root, "Meshes");
        Directory.CreateDirectory(directory);
        var baseName = string.IsNullOrWhiteSpace(name) ? "CSG" : name;
        var path = Path.Combine(directory, baseName + ".mesh");
        var suffix = 1;
        while (File.Exists(path))
            path = Path.Combine(directory, baseName + " " + suffix++ + ".mesh");
        var id = Guid.NewGuid().ToString("N");
        var catalogPath = GameAssetCatalog.CatalogFilePath(root);
        var catalog = File.Exists(catalogPath) ? GameProject.ReadDocument(catalogPath) : new AssetNode("assets", new AssetProperty("version", 1));
        if (catalog.Name != "assets" || (int?)catalog.Property("version") != 1)
            throw new InvalidDataException("Unsupported asset catalog format.");
        mesh.Save(path);
        catalog.Add(new AssetNode("asset", new AssetProperty("id", id), new AssetProperty("name", Path.GetFileNameWithoutExtension(path)),
            new AssetProperty("type", "Engine.Mesh"), new AssetProperty("path", Path.GetRelativePath(root, path).Replace('\\', '/'))));
        SaveContentXml(catalogPath, catalog);
        RefreshContentIndex();
        status = "Baked " + Path.GetFileNameWithoutExtension(path);
        return id;
    }
}
