using BrutalForge.Runtime.Documents;

namespace BrutalForge.Runtime.Assets;

public sealed partial class GameAssetCatalog
{
    private static string[] ParseTags(string? value) => (value ?? "").Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
        .Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase).ToArray();

    /// <summary>Find assets by a persistent catalog tag. Tags are case insensitive.</summary>
    public IEnumerable<GameAsset> FindByTag(string tag) => Assets.Values.Where(asset => asset.Tags.Contains(tag, StringComparer.OrdinalIgnoreCase));

    /// <summary>Resolve tagged assets through the same typed cache as individual asset references.</summary>
    public IEnumerable<T> LoadByTag<T>(string tag) where T : AssetObject => FindByTag(tag).Select(asset => Load<T>(asset.Id)!).Where(asset => asset != null);

    public void SetTags(string id, IEnumerable<string> tags)
    {
        if (!Assets.TryGetValue(id, out var selected)) throw new ArgumentException("Unknown asset: " + id);
        var normalized = tags.Select(tag => tag.Trim()).Where(tag => tag.Length > 0).ToArray();
        if (normalized.Any(tag => tag.Contains(',') || tag.Any(char.IsControl)))
            throw new ArgumentException("Asset tags cannot contain commas or control characters.");
        var modsRoot = Resolve("Mods");
        var modDirectories = Directory.Exists(modsRoot) ? Directory.EnumerateDirectories(modsRoot).Where(directory => File.Exists(Path.Combine(directory, "mod.json"))) : [];
        var path = new[] { Root }.Concat(ImportedPackageDirectories(Root)).Concat(modDirectories).Select(CatalogFilePath).Where(File.Exists)
            .FirstOrDefault(file => ReadDocument(file).Children("asset").Any(asset => (string?)asset.Property("id") == id
                && Path.GetFullPath(Path.Combine(file.StartsWith(modsRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
                    ? Path.GetDirectoryName(file)! : Root, (string)asset.Property("path")!)).Equals(Resolve(selected.Path), StringComparison.OrdinalIgnoreCase)))
            ?? throw new InvalidDataException("Asset has no editable catalog.");
        if (!AssetDocument.IsSource(path)) throw new InvalidOperationException("Edit tags in the source assets.json catalog, then rebuild the game.");
        var document = ReadDocument(path);
        var entry = document.Children("asset").Single(asset => (string?)asset.Property("id") == id);
        entry.SetProperty("tags", string.Join(",", ParseTags(string.Join(",", normalized))));
        document.Save(path + ".tmp.json");
        File.Move(path + ".tmp.json", path, true);
        ReloadImports();
    }
}
