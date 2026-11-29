using Brutal.Numerics;
using System.Text;
using BrutalForge.Runtime.Rendering;

namespace BrutalForge.Runtime.Assets
{
    /// <summary>Weapon Model.</summary>
    /// <remarks>Full reference: <seealso href="file:///C:/Users/Theo/RiderProjects/HelloBrutal/.build/ScriptReference/BrutalForge.Runtime.Assets.WeaponModel.html">Open in Script Reference</seealso>.</remarks>
    public static class WeaponModel
    {
        public static WeaponPart[] Load(string path)
        {
            using var reader = new BinaryReader(File.OpenRead(path), Encoding.UTF8);
            if (!reader.ReadBytes(4).AsSpan().SequenceEqual("BVM1"u8))
                throw new InvalidDataException("Invalid weapon model.");
            var count = reader.ReadInt32();
            if (count is < 1 or > 64)
                throw new InvalidDataException("Invalid weapon material count.");
            string Text()
            {
                var length = reader.ReadInt32();
                if (length is < 1 or > 1024)
                    throw new InvalidDataException("Invalid weapon material name.");
                return Encoding.UTF8.GetString(reader.ReadBytes(length));
            }
            float3 Vector() => new(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());
            var parts = new WeaponPart[count];
            for (var i = 0; i < count; i++)
            {
                var material = Text();
                var texture = Text();
                if (Path.GetFileName(texture) != texture)
                    throw new InvalidDataException("Weapon texture must be a local filename.");
                var length = reader.ReadInt32();
                if (length is < 3 or > 1_000_000 || length % 3 != 0)
                    throw new InvalidDataException("Invalid weapon triangles.");
                var vertices = new SceneVertex[length];
                for (var v = 0; v < length; v++)
                    vertices[v] = new(Vector(), Vector(), new(reader.ReadSingle(), reader.ReadSingle()), Vector());
                parts[i] = new(material, texture, vertices);
            }
            if (reader.BaseStream.Position != reader.BaseStream.Length)
                throw new InvalidDataException("Unexpected weapon model data.");
            return parts;
        }
    }

    /// <summary>Weapon Part.</summary>
    /// <remarks>Full reference: <seealso href="file:///C:/Users/Theo/RiderProjects/HelloBrutal/.build/ScriptReference/BrutalForge.Runtime.Assets.WeaponPart.html">Open in Script Reference</seealso>.</remarks>
    public sealed record WeaponPart(string Material, string Texture, SceneVertex[] Vertices);
}
