using System.Security.Cryptography;
using System.Text;
using BrutalForge.Runtime.Documents;
using BrutalForge.Runtime.Rendering;

namespace BrutalForge.Runtime.Assets;

/// <summary>Build-generated prefab previews are ordinary catalog textures, reusable by any UI.</summary>
public static class PrefabPreviewAssets
{
    public static string TextureId(string prefabId) => "asset-preview:" + prefabId;
    public static string TexturePath(string prefabId) => "Imported/PrefabPreviews/" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(prefabId))) + ".tga";
    public static GameAsset? Find(GameAssetCatalog assets, string prefabId) => assets.Assets.GetValueOrDefault(TextureId(prefabId));
    public static TextureImage? Load(GameAssetCatalog assets, string prefabId) => Find(assets, prefabId) is { } texture
        ? TextureImage.Decode(File.ReadAllBytes(assets.PathFor(texture.Id))) : null;

    public static GameAsset SaveTexture(string assetRoot, GameAsset prefab, TextureImage image)
    {
        if (image.IsCompressed || image.Width is < 1 or > 8192 || image.Height is < 1 or > 8192 || image.Pixels.Length != image.Width * image.Height * 4) throw new ArgumentException("Preview must be an RGBA image.");
        var relative = TexturePath(prefab.Id);
        var path = Path.Combine(assetRoot, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        // Uncompressed 32-bit TGA, top-left origin. The engine texture loader supports this directly.
        var bytes = new byte[18 + image.Width * image.Height * 4];
        bytes[2] = 2; bytes[12] = (byte)image.Width; bytes[13] = (byte)(image.Width >> 8);
        bytes[14] = (byte)image.Height; bytes[15] = (byte)(image.Height >> 8); bytes[16] = 32; bytes[17] = 0x28;
        for (var i = 0; i < image.Pixels.Length; i += 4)
        { bytes[18 + i] = image.Pixels[i + 2]; bytes[19 + i] = image.Pixels[i + 1]; bytes[20 + i] = image.Pixels[i]; bytes[21 + i] = image.Pixels[i + 3]; }
        File.WriteAllBytes(path, bytes);
        return new(TextureId(prefab.Id), prefab.Name + " preview", "Engine.Texture2D", relative, "");
    }
    public static void SaveCatalog(string assetRoot, IEnumerable<GameAsset> textures)
    {
        var folder = Path.Combine(assetRoot, "Imported", "PrefabPreviews");
        Directory.CreateDirectory(folder);
        var catalog = new AssetNode("assets", new AssetProperty("version", 1), textures.Select(texture => new AssetNode("asset",
            new AssetProperty("id", texture.Id), new AssetProperty("name", texture.Name), new AssetProperty("type", texture.Type), new AssetProperty("path", texture.Path))));
        var import = new AssetNode("import", new AssetProperty("version", 1));
        AssetDocument.AtomicWrite(Path.Combine(folder, "assets.json.bfbin"), AssetDocument.Compile(catalog, Convert.ToHexString(SHA256.HashData(AssetDocument.Serialize(catalog)))));
        AssetDocument.AtomicWrite(Path.Combine(folder, "import.json.bfbin"), AssetDocument.Compile(import, Convert.ToHexString(SHA256.HashData(AssetDocument.Serialize(import)))));
    }
}
