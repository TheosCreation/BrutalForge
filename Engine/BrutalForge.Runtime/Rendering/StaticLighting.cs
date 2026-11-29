using Brutal.Numerics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using BrutalForge.Runtime.Assets;
using BrutalForge.Runtime.Physics;
using BrutalForge.Runtime.Scenes;

namespace BrutalForge.Runtime.Rendering;

// A portable, deliberately low-resolution vertex light bake suits the PS1 style.
// Visibility uses the actual triangle BVH, rather than treating every light as unoccluded.
/// <summary>Static Lighting.</summary>
/// <remarks>Full reference: <seealso href="file:///C:/Users/Theo/RiderProjects/HelloBrutal/.build/ScriptReference/BrutalForge.Runtime.Rendering.StaticLighting.html">Open in Script Reference</seealso>.</remarks>
public static class StaticLighting
{
    private readonly record struct Light(float3 Position, float3 Direction, float3 Color, float Range, bool Directional);
    public static void Bake(SceneGeometry map)
    {
        var lights = new List<Light>();
        foreach (var entity in map.GameData?.Descendants("entity") ?? [])
        {
            if ((bool?)entity.Property("activeInHierarchy") == false)
                continue;
            var data = GameComponentData.Find(entity, "Engine.Light");
            if (data == null || !data.Boolean("m_Enabled", true))
                continue;
            float4x4 world = GameAssetCatalog.Matrix((string?)entity.Child("transform")?.Property("world"));
            var n = GameAssetCatalog.Numbers(data.Text("m_Color", "1 1 1 1"), 4);
            float3 direction = float3.TransformNormal(float3.UnitZ, world);
            direction.Z = -direction.Z;
            lights.Add(new(BrutalForge.Runtime.Scenes.SceneCoordinates.NativePosition(float3.Zero, world), float3.Normalize(direction), new float3(n[0], n[1], n[2]) * data.Number("m_Intensity", 1), data.Number("m_Range", 10), data.Integer("m_Type") == 1));
        }
        var ambient = map.GameData is { } root ? SceneLighting.ReadAmbient(root) : new SceneLighting().AmbientColor;
        float3 ambientColor = float3.Max(new(ambient.R, ambient.G, ambient.B), float3.Zero);
        var rays = lights.Count > 0 && map.Collision.Count > 0 ? new TriangleBvh(map.Collision) : null;
        var layerMask = PhysicsLayerSettings.Current.DefaultQueryMask;
        const int verticesPerBatch = 256;
        var batches = new List<(SceneVertex[] Vertices, int Start, int Count)>();
        var baked = new MapSurface[map.Surfaces.Count];
        for (var part = 0; part < map.Surfaces.Count; part++)
        {
            var surface = map.Surfaces[part];
            baked[part] = surface;
            if (surface.Billboard != null)
                continue;
            var vertices = surface.Vertices.ToArray();
            baked[part] = surface with { Vertices = vertices };
            for (var start = 0; start < vertices.Length; start += verticesPerBatch)
                batches.Add((vertices, start, Math.Min(verticesPerBatch, vertices.Length - start)));
        }
        if (batches.Count == 1)
            BakeBatch(batches[0]);
        else if (batches.Count > 1)
            Parallel.ForEach(batches, BakeBatch);
        for (var part = 0; part < baked.Length; part++)
            map.Surfaces[part] = baked[part];
        map.BakedLighting = true;
        map.Lightmaps = null;

        void BakeBatch((SceneVertex[] Vertices, int Start, int Count) batch)
        {
            var (vertices, start, count) = batch;
            for (var i = start; i < start + count; i++)
            {
                var vertex = vertices[i];
                float3 illumination = ambientColor;
                if (lights.Count > 0)
                {
                    float3 normal = vertex.Normal.LengthSquared() > 1e-10f ? float3.Normalize(vertex.Normal) : float3.UnitY;
                    var origin = vertex.Position + normal * .025f;
                    foreach (var light in lights)
                    {
                        var delta = light.Directional ? -light.Direction : light.Position - origin;
                        var distance = delta.Length();
                        if (distance < .001f || !light.Directional && distance >= light.Range)
                            continue;
                        var direction = delta / distance;
                        var diffuse = Math.Max(0, float3.Dot(normal, direction));
                        if (diffuse <= 0)
                            continue;
                        var limit = light.Directional ? 5000 : distance - .04f;
                        if (rays?.Occludes(origin, direction, limit, layerMask) == true)
                            continue;
                        var attenuation = light.Directional ? 1 : MathF.Pow(Math.Clamp(1 - distance / light.Range, 0, 1), 2);
                        illumination += light.Color * diffuse * attenuation;
                    }
                }
                vertices[i] = vertex with
                {
                    Color = float3.Clamp(illumination, float3.Zero, new float3(4)) * .5f,
                    LightUV = new(-1)
                };
            }
        }
    }
    private static byte[] GeometryHash(SceneGeometry map)
    {
        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        sha.AppendData(Encoding.UTF8.GetBytes(map.GameData?.ToString() ?? ""));
        Span<float> vertexData = stackalloc float[6 * 128];
        foreach (var surface in map.Surfaces)
        {
            // Authored transforms are already covered by GameData. Runtime
            // sprite selection and camera-facing geometry are not static bake inputs.
            if (surface.Billboard != null)
                continue;
            var count = 0;
            foreach (var vertex in surface.Vertices)
            {
                vertexData[count++] = vertex.Position.X;
                vertexData[count++] = vertex.Position.Y;
                vertexData[count++] = vertex.Position.Z;
                vertexData[count++] = vertex.Normal.X;
                vertexData[count++] = vertex.Normal.Y;
                vertexData[count++] = vertex.Normal.Z;
                if (count != vertexData.Length)
                    continue;
                sha.AppendData(MemoryMarshal.AsBytes(vertexData));
                count = 0;
            }
            sha.AppendData(MemoryMarshal.AsBytes(vertexData[..count]));
            sha.AppendData(MemoryMarshal.AsBytes(surface.Indices.AsSpan()));
        }
        return sha.GetHashAndReset();
    }
    public static void Save(SceneGeometry map, string path)
    {
        if (!map.BakedLighting)
            throw new InvalidOperationException("Bake lighting before saving it.");
        using var w = new BinaryWriter(File.Create(path + ".pending"));
        w.Write("BVL1"u8);
        w.Write(GeometryHash(map));
        w.Write(map.Surfaces.Count);
        foreach (var surface in map.Surfaces)
        {
            w.Write(surface.Vertices.Length);
            foreach (var v in surface.Vertices)
            {
                w.Write(v.Color.X);
                w.Write(v.Color.Y);
                w.Write(v.Color.Z);
            }
        }
        w.Flush();
        w.Dispose();
        File.Move(path + ".pending", path, true);
    }
    public static bool TryLoad(SceneGeometry map, string path)
    {
        if (!File.Exists(path))
            return false;
        using var r = new BinaryReader(File.OpenRead(path));
        if (!r.ReadBytes(4).AsSpan().SequenceEqual("BVL1"u8) || !r.ReadBytes(32).AsSpan().SequenceEqual(GeometryHash(map)))
        {
            map.Warnings.Add("The lighting bake is stale; bake the edited geometry again.");
            return false;
        }
        if (r.ReadInt32() != map.Surfaces.Count)
            throw new InvalidDataException("Lighting surface count differs from level.");
        for (var p = 0; p < map.Surfaces.Count; p++)
        {
            var surface = map.Surfaces[p];
            var vertices = surface.Vertices.ToArray();
            if (r.ReadInt32() != vertices.Length)
                throw new InvalidDataException("Lighting vertex count differs from level.");
            for (var i = 0; i < vertices.Length; i++)
            {
                float3 color = new float3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
                if (!float.IsFinite(color.LengthSquared()))
                    throw new InvalidDataException("Invalid baked light.");
                vertices[i] = vertices[i] with
                {
                    Color = color
                };
            }
            map.Surfaces[p] = surface with
            {
                Vertices = vertices
            };
        }
        map.BakedLighting = true;
        return true;
    }
}
