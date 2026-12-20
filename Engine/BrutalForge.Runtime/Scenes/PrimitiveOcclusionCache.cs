using System.Runtime.InteropServices;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;

namespace BrutalForge.Runtime.Scenes;

/// <summary>Content-addressed static vertex lighting artifacts generated during authoring, reusable by the player.</summary>
internal static class PrimitiveOcclusionCache
{
    internal static string PathFor(string root, string signature) => Path.Combine(root, "Rendering", "BakedOcclusion",
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes("bfao-v1:" + signature))) + ".bfao");
    internal static PrimitiveSceneGeometry.Geometry? Read(string path, string[] textures)
    {
        if (!File.Exists(path)) return null;
        try
        {
            using var file = File.OpenRead(path);
            var compressed = file.ReadByte() == 0x1f && file.ReadByte() == 0x8b;
            file.Position = 0;
            using var stream = compressed ? (Stream)new GZipStream(file, CompressionMode.Decompress) : file;
            using var reader = new BinaryReader(stream);
            if (reader.ReadInt32() != (textures.Length == 0 ? 0x314F4142 : 0x324F4142)) return null;
            var count = reader.ReadInt32();
            if (count < 0 || count > MaxVertices) return null;
            var bytes = reader.ReadBytes(checked(count * Marshal.SizeOf<PrimitiveSceneGeometry.Vertex>()));
            if (bytes.Length != count * Marshal.SizeOf<PrimitiveSceneGeometry.Vertex>()) return null;
            var vertices = MemoryMarshal.Cast<byte, PrimitiveSceneGeometry.Vertex>(bytes).ToArray();
            var opaque = reader.ReadInt32(); var rangeCount = reader.ReadInt32();
            if (rangeCount < 0 || rangeCount > 100_000) return null;
            var ranges = new PrimitiveSceneGeometry.DrawRange[rangeCount];
            for (var i = 0; i < ranges.Length; i++)
            {
                var first = reader.ReadInt32(); var size = reader.ReadInt32(); var transparent = reader.ReadBoolean();
                if (first < 0 || size < 0 || (long)first + size > count) return null;
                // Save a texture slot, never a machine-specific path. The signature binds the slot order.
                var slot = textures.Length == 0 ? -1 : reader.ReadInt32();
                if (slot < -1 || slot >= textures.Length) return null;
                ranges[i] = new(first, size, slot == -1 ? null : textures[slot], transparent, true);
            }
            return new(vertices, opaque, ranges);
        }
        catch (Exception e) when (e is IOException or OverflowException) { return null; }
    }
    /// <summary>Most vertices a cache file holds; <see cref="Read"/> rejects larger files.</summary>
    internal const int MaxVertices = 20_000_000;
    internal static void Write(string path, PrimitiveSceneGeometry.Geometry geometry, string[] textures)
    {
        // Too large to cache (and to read back): the bake stays in memory only.
        if (geometry.Vertices.Length > MaxVertices) return;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var writer = new BinaryWriter(new GZipStream(File.Create(temporary), CompressionLevel.Fastest)))
            {
                writer.Write(textures.Length == 0 ? 0x314F4142 : 0x324F4142); writer.Write(geometry.Vertices.Length);
                writer.Write(MemoryMarshal.AsBytes(geometry.Vertices.AsSpan()));
                writer.Write(geometry.OpaqueVertexCount); writer.Write(geometry.Ranges.Length);
                foreach (var range in geometry.Ranges)
                {
                    writer.Write(range.First); writer.Write(range.Count); writer.Write(range.Transparent);
                    if (textures.Length > 0) writer.Write(Array.IndexOf(textures, range.Texture));
                }
            }
            File.Move(temporary, path, true);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }
}
