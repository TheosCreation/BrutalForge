using BrutalForge.Runtime.Documents;

namespace BrutalForge.Runtime.Scenes;

/// <summary>Reusable scene documents with independent identities for each new level.</summary>
public static class SceneTemplates
{
    public static string Folder(string assetRoot) => Path.Combine(assetRoot, "SceneTemplates");
    public static string[] List(string assetRoot) => Directory.Exists(Folder(assetRoot))
        ? Directory.GetFiles(Folder(assetRoot), "*.template.json").Order(StringComparer.OrdinalIgnoreCase).ToArray() : [];
    public static string? Default(string assetRoot)
    {
        var settings = Path.Combine(Folder(assetRoot), "default.txt");
        if (!File.Exists(settings)) return null;
        var name = File.ReadAllText(settings).Trim();
        if (name.Length == 0) return null;
        if (name != Path.GetFileName(name)) throw new InvalidDataException("Invalid default scene template.");
        var path = Path.Combine(Folder(assetRoot), name);
        if (!File.Exists(path)) throw new FileNotFoundException("The default scene template is missing.", path);
        return path;
    }
    public static void SetDefault(string assetRoot, string? path)
    {
        Directory.CreateDirectory(Folder(assetRoot));
        if (path != null && !List(assetRoot).Contains(Path.GetFullPath(path), StringComparer.OrdinalIgnoreCase))
            throw new InvalidOperationException("Choose a template from this project's SceneTemplates folder.");
        File.WriteAllText(Path.Combine(Folder(assetRoot), "default.txt"), path == null ? "" : Path.GetFileName(path));
    }
    public static string Save(string assetRoot, string name, AssetNode scene)
    {
        if (scene.Name is not ("scene" or "level")) throw new InvalidOperationException("Only scenes and levels can become scene templates.");
        name = name.Trim();
        if (name.Length == 0 || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || name is "." or "..")
            throw new ArgumentException("Enter a valid template name.");
        var folder = Folder(assetRoot);
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, name + ".template.json");
        if (File.Exists(path)) throw new IOException("A template with this name already exists.");
        var copy = new AssetNode(scene);
        copy.SetProperty("name", name);
        // The template keeps current prefab copies, each with the prefab as its baseline, so later prefab changes still merge in.
        if (PrefabCopies.Update != null && PrefabCopies.CatalogFor(folder) is { } assets)
            PrefabCopies.UpdateAll(copy, assets);
        copy.Save(path);
        return path;
    }
    public static SceneDocument Instantiate(string? path, string name = "New Scene")
    {
        var root = path == null ? new AssetNode("scene", new AssetProperty("version", 1)) : AssetDocument.Read(path);
        if (root.Name is not ("scene" or "level")) throw new InvalidDataException("A scene template must contain a scene or level.");
        root = SceneObjects.CloneHierarchy([root])[0];
        if (root.Property("id") == null) root.SetProperty("id", Guid.NewGuid().ToString("N"));
        root.SetProperty("name", name);
        root.Property("source")?.Remove();
        // A new level must bake its own navigation instead of overwriting the source scene's data.
        root.Property("navigation")?.Remove();
        // The template holds prefab copies as they were when it was saved: bring them to the prefabs as they are now.
        if (path != null && PrefabCopies.Update != null && PrefabCopies.CatalogFor(path) is { } assets)
            PrefabCopies.UpdateAll(root, assets);
        return new(root);
    }
}
