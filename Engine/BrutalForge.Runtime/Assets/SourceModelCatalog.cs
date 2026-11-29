using System.Security.Cryptography;
using BrutalForge.Runtime.Documents;
using Brutal.Numerics;

namespace BrutalForge.Runtime.Assets;

/// <summary>Source Model Catalog.</summary>
/// <remarks>Full reference: <seealso href="file:///C:/Users/Theo/RiderProjects/HelloBrutal/.build/ScriptReference/BrutalForge.Runtime.Assets.SourceModelCatalog.html">Open in Script Reference</seealso>.</remarks>
public static class SourceModelCatalog
{
    private const string CatalogPath = "SourceModels/source-models.json";
    public static float4x4 NativeRotation(GameAssetCatalog assets, string prefabId)
    {
        var path = assets.Resolve(CatalogPath);
        if (!File.Exists(path))
            return float4x4.Identity;
        var model = GameAssetCatalog.ReadDocument(path).Children("model").LastOrDefault(m => (string?)m.Property("prefab") == prefabId);
        if (model?.Property("nativeRotation") is not { } rotation)
            return float4x4.Identity;
        float3 degrees = GameAssetCatalog.Vector(rotation.Value);
        return float4x4.CreateFromQuaternion(floatQuat.CreateFromYawPitchRoll(degrees.Y * MathF.PI / 180, degrees.X * MathF.PI / 180, degrees.Z * MathF.PI / 180));
    }

    public static string? ControllerPrefab(GameAssetCatalog assets, string prefabId)
    {
        var path = assets.Resolve(CatalogPath);
        if (!File.Exists(path))
            return null;
        return (string?)GameAssetCatalog.ReadDocument(path).Children("model").LastOrDefault(m => (string?)m.Property("prefab") == prefabId)?.Property("controllerPrefab");
    }

    public static string? ResolvePrefab(GameAssetCatalog assets, string idOrName)
    {
        var name = assets.Assets.TryGetValue(idOrName, out var asset) ? asset.Name : idOrName;
        var path = assets.Resolve(CatalogPath);
        if (!File.Exists(path))
            return null;
        var catalog = GameAssetCatalog.ReadDocument(path);
        if (catalog.Name != "source-models" || (int?)catalog.Property("version") != 1)
            throw new InvalidDataException("Unsupported source model catalog: " + path);
        var id = catalog.Children("model").LastOrDefault(model => string.Equals((string?)model.Property("name"), name, StringComparison.OrdinalIgnoreCase))?.Property("prefab")?.Value;
        return id != null && assets.Assets.ContainsKey(id) ? id : null;
    }

    public static bool IsCurrent(GameAssetCatalog assets, string sourcePath)
    {
        var relative = SourceRelativePath(assets, sourcePath);
        if (relative == null)
            return false;
        var path = assets.Resolve(CatalogPath);
        if (!File.Exists(path))
            return false;
        var catalog = GameAssetCatalog.ReadDocument(path);
        if (catalog.Name != "source-models" || (int?)catalog.Property("version") != 1)
            throw new InvalidDataException("Unsupported source model catalog: " + path);
        var model = catalog.Children("model").LastOrDefault(entry => string.Equals((string?)entry.Property("source"), relative, StringComparison.OrdinalIgnoreCase));
        var id = (string?)model?.Property("prefab");
        if (id == null || !assets.Assets.ContainsKey(id))
            return false;
        var sourceHash = SourceHash(sourcePath);
        return string.Equals((string?)model?.Property("sourceHash"), sourceHash, StringComparison.Ordinal);
    }

    public static bool IsSourceModel(GameAssetCatalog assets, string sourcePath) => SourceRelativePath(assets, sourcePath) != null;

    public static void Register(GameAssetCatalog assets, string sourcePath, string prefabId, string fingerprint)
    {
        var relative = SourceRelativePath(assets, sourcePath);
        if (relative == null)
            return;
        var catalogPath = assets.Resolve(CatalogPath);
        Directory.CreateDirectory(Path.GetDirectoryName(catalogPath)!);
        var catalog = File.Exists(catalogPath) ? GameAssetCatalog.ReadDocument(catalogPath) : new AssetNode("source-models", new AssetProperty("version", 1));
        if (catalog.Name != "source-models" || (int?)catalog.Property("version") != 1)
            throw new InvalidDataException("Unsupported source model catalog: " + catalogPath);
        var fullSource = Path.GetFullPath(sourcePath);
        var name = Path.GetFileNameWithoutExtension(fullSource);
        var previous = catalog.Children("model").LastOrDefault(model => string.Equals((string?)model.Property("source"), relative, StringComparison.OrdinalIgnoreCase));
        var controllerPrefab = previous?.Property("controllerPrefab") is { } controller ? new AssetProperty(controller) : null;
        var nativeRotation = previous?.Property("nativeRotation") is { } orientation ? new AssetProperty(orientation) : null;
        catalog.Children("model").Where(model => string.Equals((string?)model.Property("source"), relative, StringComparison.OrdinalIgnoreCase)).Remove();
        catalog.Add(new AssetNode("model", new AssetProperty("name", name), new AssetProperty("source", relative), new AssetProperty("prefab", prefabId),
            new AssetProperty("fingerprint", fingerprint), new AssetProperty("sourceHash", SourceHash(fullSource)), nativeRotation, controllerPrefab));
        var temporary = catalogPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            catalog.Save(temporary);
            File.Move(temporary, catalogPath, true);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }

    private static string? SourceRelativePath(GameAssetCatalog assets, string sourcePath)
    {
        var fullSource = Path.GetFullPath(sourcePath);
        var relative = Path.GetRelativePath(assets.Root, fullSource).Replace('\\', '/');
        if (Path.IsPathRooted(relative) || relative.Split('/').Any(part => part is "." or ".."))
            return null;
        if (!relative.StartsWith("SourceModels/", StringComparison.OrdinalIgnoreCase)
            && !((relative.StartsWith("Enemies/", StringComparison.OrdinalIgnoreCase) || relative.StartsWith("Weapons/", StringComparison.OrdinalIgnoreCase)) && relative.Contains("/SourceModels/", StringComparison.OrdinalIgnoreCase)))
            return null;
        return relative;
    }

    private static string SourceHash(string sourcePath)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var directory = Path.GetDirectoryName(Path.GetFullPath(sourcePath))!;
        foreach (var path in Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories).Order(StringComparer.OrdinalIgnoreCase))
        {
            hash.AppendData(System.Text.Encoding.UTF8.GetBytes(Path.GetRelativePath(directory, path).Replace('\\', '/')));
            hash.AppendData(File.ReadAllBytes(path));
        }
        return Convert.ToHexStringLower(hash.GetHashAndReset());
    }
}
