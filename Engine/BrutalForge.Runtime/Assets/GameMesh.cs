using Brutal.Numerics;
using System.Text;
using BrutalForge.Runtime.Assets;
using BrutalForge.Runtime.Rendering;

namespace BrutalForge.Runtime.Assets;

/// <summary>Game Mesh.</summary>
/// <remarks>Full reference: <seealso href="https://deviousdevs.co.nz/brutalforge/docs/api/BrutalForge.Runtime.Assets.GameMesh.html">Open in Script Reference</seealso>.</remarks>
public sealed record GameMesh(SceneVertex[] Vertices, uint[][] Parts)
{
    public float4x4[] BindPoses { get; init; } = [];
    public (int Bone, float Weight)[][] Weights { get; init; } = [];
    public Dictionary<string, float3[]> BlendShapes { get; init; } = [];
    public static GameMesh Load(string path)
    {
        using var r = new BinaryReader(File.OpenRead(path));
        if (Encoding.ASCII.GetString(r.ReadBytes(4)) != "BGM1")
            throw new InvalidDataException("Unsupported game mesh: " + path);
        var count = r.ReadInt32();
        var partCount = r.ReadInt32();
        if (count < 0 || count > 4_000_000 || partCount < 0 || partCount > 4096)
            throw new InvalidDataException("Invalid mesh sizes.");
        var vertices = new SceneVertex[count];
        float3 V() => new(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
        for (var i = 0; i < count; i++)
        {
            float3 position = V();
            float3 normal = V();
            float2 uv = new float2(r.ReadSingle(), r.ReadSingle());
            float3 color = V();
            float2 light = new float2(r.ReadSingle(), r.ReadSingle());
            if (!float.IsFinite(position.LengthSquared()) || !float.IsFinite(normal.LengthSquared()) || !float.IsFinite(uv.LengthSquared()))
                throw new InvalidDataException("Nonfinite mesh vertex.");
            vertices[i] = new(position, normal, uv, color)
            {
                LightUV = light
            };
        }
        var parts = new uint[partCount][];
        for (var p = 0; p < partCount; p++)
        {
            var topology = r.ReadInt32();
            var size = r.ReadInt32();
            if (size < 0 || size > 24_000_000)
                throw new InvalidDataException("Invalid mesh index count.");
            var indices = new uint[size];
            for (var i = 0; i < size; i++)
            {
                indices[i] = r.ReadUInt32();
                if (indices[i] >= count)
                    throw new InvalidDataException("Mesh index out of bounds.");
            }
            if (topology == 0 && size % 3 != 0)
                throw new InvalidDataException("Incomplete mesh triangle.");
            parts[p] = topology == 0 ? indices : [];
        }
        var bindCount = r.ReadInt32();
        if (bindCount < 0 || bindCount > 2048)
            throw new InvalidDataException("Invalid bind pose count.");
        var binds = new float4x4[bindCount];
        for (var b = 0; b < bindCount; b++)
            binds[b] = new(r.ReadSingle(), r.ReadSingle(), r.ReadSingle(), r.ReadSingle(), r.ReadSingle(), r.ReadSingle(), r.ReadSingle(), r.ReadSingle(), r.ReadSingle(), r.ReadSingle(), r.ReadSingle(), r.ReadSingle(), r.ReadSingle(), r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
        var weightCount = r.ReadInt32();
        if (weightCount != 0 && weightCount != count)
            throw new InvalidDataException("Invalid skin weight count.");
        var weights = new (int Bone, float Weight)[weightCount][];
        for (var i = 0; i < weightCount; i++)
        {
            weights[i] = new (int, float)[4];
            for (var j = 0; j < 4; j++)
            {
                var bone = r.ReadInt32();
                var weight = r.ReadSingle();
                if (!float.IsFinite(weight) || weight < 0 || weight > 0 && (bone < 0 || bone >= bindCount))
                    throw new InvalidDataException("Invalid skin influence.");
                weights[i][j] = (bone, weight);
            }
        }
        var morphs = new Dictionary<string, float3[]>();
        if (r.BaseStream.Position < r.BaseStream.Length)
        {
            var shapeCount = r.ReadInt32();
            if (shapeCount < 0 || shapeCount > 4096)
                throw new InvalidDataException("Invalid blend shape count.");
            for (var s = 0; s < shapeCount; s++)
            {
                var name = r.ReadString();
                var frames = r.ReadInt32();
                if (frames < 0 || frames > 4096)
                    throw new InvalidDataException("Invalid blend shape frames.");
                for (var f = 0; f < frames; f++)
                {
                    var weight = r.ReadSingle();
                    var deltas = new float3[count];
                    for (var i = 0; i < count; i++)
                    {
                        deltas[i] = V();
                        V();
                    }
                    // Surface morphs (SurfaceMorphs) use a single 100% target; retain that authored pose.
                    if (Math.Abs(weight - 100) < .001f)
                        morphs[name] = deltas;
                }
            }
        }
        OutlineHulls.Mark(vertices, parts);
        return new(vertices, parts)
        {
            BindPoses = binds,
            Weights = weights,
            BlendShapes = morphs
        };
    }
    /// <summary>Writes this mesh in the binary <c>BGM1</c> format understood by <see cref="Load"/>.</summary>
    public void Save(string path)
    {
        var full = Path.GetFullPath(path);
        var directory = Path.GetDirectoryName(full);
        if (!string.IsNullOrEmpty(directory))
            Directory.CreateDirectory(directory);
        using var stream = File.Create(full);
        using var writer = new BinaryWriter(stream, Encoding.ASCII);
        writer.Write("BGM1"u8);
        writer.Write(Vertices.Length);
        writer.Write(Parts.Length);
        foreach (var vertex in Vertices)
        {
            writer.Write(vertex.Position.X);
            writer.Write(vertex.Position.Y);
            writer.Write(vertex.Position.Z);
            writer.Write(vertex.Normal.X);
            writer.Write(vertex.Normal.Y);
            writer.Write(vertex.Normal.Z);
            writer.Write(vertex.UV.X);
            writer.Write(vertex.UV.Y);
            writer.Write(vertex.Color.X);
            writer.Write(vertex.Color.Y);
            writer.Write(vertex.Color.Z);
            writer.Write(vertex.LightUV.X);
            writer.Write(vertex.LightUV.Y);
        }
        foreach (var part in Parts)
        {
            writer.Write(0);
            writer.Write(part.Length);
            foreach (var index in part)
                writer.Write(index);
        }
        writer.Write(BindPoses.Length);
        foreach (var pose in BindPoses)
        {
            writer.Write(pose.M11); writer.Write(pose.M12); writer.Write(pose.M13); writer.Write(pose.M14);
            writer.Write(pose.M21); writer.Write(pose.M22); writer.Write(pose.M23); writer.Write(pose.M24);
            writer.Write(pose.M31); writer.Write(pose.M32); writer.Write(pose.M33); writer.Write(pose.M34);
            writer.Write(pose.M41); writer.Write(pose.M42); writer.Write(pose.M43); writer.Write(pose.M44);
        }
        writer.Write(Weights.Length);
        foreach (var influences in Weights)
        for (var i = 0; i < 4; i++)
        {
            writer.Write(influences[i].Bone);
            writer.Write(influences[i].Weight);
        }
        if (BlendShapes.Count > 0)
        {
            writer.Write(BlendShapes.Count);
            foreach (var (name, deltas) in BlendShapes)
            {
                writer.Write(name);
                writer.Write(1);
                writer.Write(100f);
                for (var i = 0; i < deltas.Length; i++)
                {
                    writer.Write(deltas[i].X);
                    writer.Write(deltas[i].Y);
                    writer.Write(deltas[i].Z);
                    writer.Write(0f);
                    writer.Write(0f);
                    writer.Write(0f);
                }
            }
        }
    }
}
