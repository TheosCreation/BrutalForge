using System.Globalization;
using BrutalForge.Runtime.Assets;
using BrutalForge.Runtime.Projects;

namespace BrutalForge.Import;

internal static class ModelImportCommand
{
    public static void Run(string[] args)
    {
        string? Option(string key)
        {
            var i = Array.IndexOf(args, key);
            return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
        }
        var path = Option("--import-model") ?? throw new ArgumentException("Pass --import-model <path to FBX, glTF, GLB or OBJ>.");
        var root = Option("--asset-root") ?? FindAssetRoot(path);
        var catalog = new GameAssetCatalog(root);
        var defaultScale = Path.GetExtension(path).Equals(".fbx", StringComparison.OrdinalIgnoreCase) && SourceModelCatalog.IsSourceModel(catalog, path) ? .01f : 1f;
        var scale = float.Parse(Option("--model-scale") ?? defaultScale.ToString(CultureInfo.InvariantCulture), CultureInfo.InvariantCulture);
        var result = ModelImporter.Import(catalog, path, new(scale, args.Contains("--model-collider")));
        Console.WriteLine($"{(result.Cached ? "Cached" : "Imported")} {Path.GetFileName(path)}: {result.Meshes} meshes, {result.Bones} bone bindings, {result.Animations} clips.");
        Console.WriteLine("Prefab: " + result.PrefabId);
        Console.WriteLine("Package: " + result.Folder);
        foreach (var warning in result.Warnings)
            Console.WriteLine("Import note: " + warning);
    }

    private static string FindAssetRoot(string source)
    {
        for (var directory = Path.GetDirectoryName(Path.GetFullPath(source)); directory != null; directory = Path.GetDirectoryName(directory))
        {
            var project = Path.Combine(directory, "game.project.json");
            if (File.Exists(project))
                return new GameProject(project).AssetRoot;
        }
        throw new ArgumentException("Pass --asset-root <project Assets directory> when the model is outside a game project.");
    }
}
