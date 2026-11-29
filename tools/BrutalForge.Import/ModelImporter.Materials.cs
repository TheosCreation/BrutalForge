using static BrutalForge.Import.AssimpNumerics;
using System.Buffers.Binary;
using System.IO.Compression;
using Brutal.Numerics;
using System.Text;
using BrutalForge.Runtime.Documents;
using Assimp;
using BrutalForge.Runtime.Rendering;
using File = System.IO.File;

namespace BrutalForge.Import;

public sealed partial class ModelImporter
{
    private string? ReadMaterialTexture(Scene scene, Material material)
    {
        if (!material.GetMaterialTexture(TextureType.BaseColor, 0, out var reference) && !material.GetMaterialTexture(TextureType.Diffuse, 0, out reference))
            return null;
        var name = reference.FilePath;
        if (string.IsNullOrEmpty(name))
            return null;
        byte[] bytes;
        string extension;
        string original = name;
        if (name.StartsWith('*') && int.TryParse(name.AsSpan(1), out var index) && index >= 0 && index < scene.TextureCount)
        {
            var texture = scene.Textures[index];
            if (texture.Height == 0)
            {
                bytes = texture.CompressedData.ToArray();
                extension = bytes.AsSpan().StartsWith(new byte[] { 137, 80, 78, 71 }) ? ".png" : bytes.Length > 2 && bytes[0] == 255 && bytes[1] == 216 ? ".jpg" : ".bin";
            }
            else
            {
                var width = checked((int)texture.Width);
                var height = checked((int)texture.Height);
                if (width is < 1 or > 8192 || height is < 1 or > 8192)
                    throw new InvalidDataException("Embedded texture dimensions exceed native limits.");
                var pixels = new byte[checked(width * height * 4)];
                for (var i = 0; i < width * height; i++)
                {
                    var texel = texture.NonCompressedData[i];
                    pixels[i * 4] = texel.R;
                    pixels[i * 4 + 1] = texel.G;
                    pixels[i * 4 + 2] = texel.B;
                    pixels[i * 4 + 3] = texel.A;
                }
                bytes = Png(width, height, pixels);
                extension = ".png";
            }
        }
        else
        {
            var parent = Path.GetDirectoryName(source)!;
            var normalized = Uri.UnescapeDataString(name).Replace('\\', Path.DirectorySeparatorChar).Replace('/', Path.DirectorySeparatorChar);
            var full = Path.GetFullPath(Path.Combine(parent, normalized));
            if (!File.Exists(full))
                full = Path.Combine(parent, Path.GetFileName(normalized));
            if (!File.Exists(full))
                full = Path.Combine(parent, "Textures", Path.GetFileName(normalized));
            if (!File.Exists(full))
            {
                warnings.Add("Missing base-color texture: " + name + " (using material color).");
                return null;
            }
            original = full;
            bytes = File.ReadAllBytes(full);
            extension = Path.GetExtension(full).ToLowerInvariant();
        }
        // Validate image decoding at import time, including compressed formats.
        TextureImage.Decode(bytes);
        var key = "textures/" + Hash(bytes) + extension;
        textures[key] = bytes;
        textureSources[key] = original;
        return key;
    }
    private string WriteMaterial(Material material, int index, string? texture)
    {
        float4 color = material.GetProperty("$clr.base", TextureType.None, 0)?.GetVector4Value() is { } baseColor ? Native(baseColor) : material.HasColorDiffuse ? Native(material.ColorDiffuse) : float4.One;
        float4 emission = material.HasColorEmissive ? Native(material.ColorEmissive) : float4.Zero;
        float Number(string name, float fallback)
        {
            var property = material.GetProperty(name, TextureType.None, 0);
            return property?.PropertyType switch
            {
                PropertyType.Float => property.GetFloatValue(),
                PropertyType.Double => (float)property.GetDoubleValue(),
                PropertyType.Integer => property.GetIntegerValue(),
                // Assimp 6 emits boolean properties as one-byte buffers. The
                // managed IsTwoSided accessor only understands integer data.
                PropertyType.Buffer when property.ByteCount == 1 => property.RawData[0],
                _ => fallback
            };
        }
        color.W *= Number("$mat.opacity", 1);
        var xml = new AssetNode("material", new AssetProperty("shader", "Native/Lit"), Property("_Color", V4(color)), Property("_EmissionColor", V4(emission)), Property("_Cull", Number("$mat.twosided", 0) > .5f ? "0" : "2"));
        var alphaMode = material.GetProperty("$mat.gltf.alphaMode", TextureType.None, 0)?.GetStringValue();
        if (alphaMode == "MASK")
        {
            xml.Add(Property("_AlphaClip", "1"));
            xml.Add(Property("_Cutoff", F(Number("$mat.gltf.alphaCutoff", .5f))));
        }
        if (alphaMode == "BLEND" || color.W < .999f)
            xml.Add(Property("_Surface", "1"));
        if (texture != null)
        {
            var textureId = Id("texture-" + Path.GetFileNameWithoutExtension(texture));
            if (!entries.Any(e => e.Id == textureId))
                AddBytes("texture-" + Path.GetFileNameWithoutExtension(texture), Path.GetFileName(textureSources[texture]), "Engine.Texture2D", texture, textures[texture]);
            xml.Add(new AssetNode("property", new AssetProperty("name", "_MainTex"), new AssetProperty("ref", textureId), new AssetProperty("scale", "1 1"), new AssetProperty("offset", "0 0")));
        }
        var file = "materials/" + index + ".json";
        Xml(file, xml);
        return Add("material-" + index, string.IsNullOrWhiteSpace(material.Name) ? "Material " + index : material.Name, "Engine.Material", file);
    }
    private static AssetNode Property(string name, string value) => new("property", new AssetProperty("name", name), value);
    private static byte[] Png(int width, int height, byte[] pixels)
    {
        using var output = new MemoryStream();
        output.Write(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 });
        void Chunk(string name, byte[] data)
        {
            Span<byte> word = stackalloc byte[4];
            BinaryPrimitives.WriteInt32BigEndian(word, data.Length);
            output.Write(word);
            var type = Encoding.ASCII.GetBytes(name);
            output.Write(type);
            output.Write(data);
            uint crc = uint.MaxValue;
            foreach (var b in type.Concat(data))
            {
                crc ^= b;
                for (var bit = 0; bit < 8; bit++)
                    crc = (crc >> 1) ^ ((crc & 1) != 0 ? 0xedb88320u : 0);
            }
            BinaryPrimitives.WriteUInt32BigEndian(word, ~crc);
            output.Write(word);
        }
        var header = new byte[13];
        BinaryPrimitives.WriteInt32BigEndian(header, width);
        BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(4), height);
        header[8] = 8;
        header[9] = 6;
        Chunk("IHDR", header);
        using var compressed = new MemoryStream();
        using (var stream = new ZLibStream(compressed, CompressionLevel.Fastest, true))
            for (var y = 0; y < height; y++)
            {
                stream.WriteByte(0);
                stream.Write(pixels, y * width * 4, width * 4);
            }
        Chunk("IDAT", compressed.ToArray());
        Chunk("IEND", []);
        return output.ToArray();
    }
}
