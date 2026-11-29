using System.Runtime.InteropServices;
using Brutal.Numerics;
using Brutal.OpenGlApi;
using BrutalForge.Runtime.Assets;
using BrutalForge.Runtime.Scenes;
using static Brutal.OpenGlApi.OpenGl;

namespace BrutalForge.Runtime.Rendering;

public sealed partial class SceneRenderer
{
    internal readonly Dictionary<string, (float3[] Vertices, (uint A, uint B)[] Edges)> colliderMeshWireframes = new(StringComparer.OrdinalIgnoreCase);
    internal void DrawSelectedColliders(IRenderWorld world, string entityId, RenderCamera camera, float4x4 projection)
    {
        var entity = world.Scene?.GameData?.Descendants("entity").FirstOrDefault(e => (string?)e.Property("id") == entityId);
        if (entity == null || entity.AncestorsAndSelf("entity").Any(e => (bool?)e.Property("active") == false))
            return;
        float4x4 viewProjection = float4x4.CreateLookAt(camera.Eye, camera.Eye + camera.Forward, camera.Up) * projection;
        float4x4 preview = world.Scene?.RuntimeState?.RenderTransform(entityId) ?? float4x4.Identity;
        var vertices = new List<HudVertex>();
        float3 color = new float3(.25f, 1, .4f);
        var sourceSpace = true;
        void Line(float3 a, float3 b)
        {
            if (sourceSpace)
            {
                a.Z = -a.Z;
                b.Z = -b.Z;
            }
            a = float3.Transform(a, preview);
            b = float3.Transform(b, preview);
            vertices.Add(new(float4.Transform(new float4(a, 1), viewProjection), color));
            vertices.Add(new(float4.Transform(new float4(b, 1), viewProjection), color));
        }
        void Box(float4x4 transform, float3 center, float3 half)
        {
            var corners = new float3[8];
            for (var i = 0; i < 8; i++)
                corners[i] = float3.Transform(center + new float3((i & 1) == 0 ? -half.X : half.X, (i & 2) == 0 ? -half.Y : half.Y, (i & 4) == 0 ? -half.Z : half.Z), transform);
            for (var i = 0; i < 8; i++)
            for (var axis = 0; axis < 3; axis++)
            if ((i & (1 << axis)) == 0)
                Line(corners[i], corners[i | (1 << axis)]);
        }
        foreach (var collider in entity.Children("collider").Where(c => (bool?)c.Property("enabled") != false))
        {
            // Same spaces as physics (SceneColliders.CreateCollider): a native transform wins over any baked collider world.
            var native = (bool?)entity.Child("transform")?.Property("native") == true;
            sourceSpace = !native && collider.Property("world") != null;
            var transform = sourceSpace ? GameAssetCatalog.Matrix((string)collider.Property("world")!) : SceneRuntimeState.NativeWorld(entity);
            float3 center = collider.Property("center") is { } centerValue ? GameAssetCatalog.Vector(centerValue.Value) : float3.Zero;
            var type = (string?)collider.Property("type");
            if (type == "BoxCollider")
            {
                float3 size = collider.Property("size") is { } sizeValue ? GameAssetCatalog.Vector(sizeValue.Value) : float3.One;
                Box(transform, center, size * .5f);
            }
            else if (type is "SphereCollider" or "CapsuleCollider")
            {
                var radius = (float?)collider.Property("radius") ?? .5f;
                var height = type == "SphereCollider" ? radius * 2 : (float?)collider.Property("height") ?? radius * 2;
                var half = Math.Max(0, height * .5f - radius);
                var axis = (int?)collider.Property("axis") ?? 1;
                const int rings = 12, slices = 16;
                float3 Point(int ring, int slice)
                {
                    var latitude = ring * MathF.PI / rings;
                    var longitude = slice * MathF.Tau / slices;
                    var p = new float3(MathF.Sin(latitude) * MathF.Cos(longitude), MathF.Cos(latitude), MathF.Sin(latitude) * MathF.Sin(longitude)) * radius;
                    p.Y += ring <= rings / 2 ? half : -half;
                    p = axis switch
                    {
                        0 => new(p.Y, p.X, p.Z),
                        2 => new(p.X, p.Z, p.Y),
                        _ => p
                    };
                    return float3.Transform(center + p, transform);
                }
                for (var ring = 0; ring <= rings; ring++)
                for (var slice = 0; slice < slices; slice++)
                {
                    Line(Point(ring, slice), Point(ring, (slice + 1) % slices));
                    if (ring < rings)
                        Line(Point(ring, slice), Point(ring + 1, slice));
                }
            }
            else if (type == "MeshCollider" && collider.Property("mesh") is { Value.Length: > 0 } meshId && world.Scene?.GameAssets is { } assets)
            {
                if (!colliderMeshWireframes.TryGetValue(meshId.Value, out var wireframe))
                {
                    var mesh = GameMesh.Load(assets.PathFor(meshId.Value));
                    var edges = new HashSet<ulong>();
                    void AddEdge(uint a, uint b)
                    {
                        if (a > b)
                            (a, b) = (b, a);
                        edges.Add(((ulong)a << 32) | b);
                    }
                    foreach (var part in mesh.Parts)
                    for (var i = 0; i + 2 < part.Length; i += 3)
                    {
                        AddEdge(part[i], part[i + 1]);
                        AddEdge(part[i + 1], part[i + 2]);
                        AddEdge(part[i + 2], part[i]);
                    }
                    wireframe = colliderMeshWireframes[meshId.Value] = (mesh.Vertices.Select(v => v.Position).ToArray(), edges.Select(key => ((uint)(key >> 32), (uint)key)).ToArray());
                }
                foreach (var (a, b) in wireframe.Edges)
                    Line(float3.Transform(wireframe.Vertices[(int)a], transform), float3.Transform(wireframe.Vertices[(int)b], transform));
            }
        }
        if (vertices.Count == 0)
            return;
        Disable(GlCapability.Blend);
        Disable(GlCapability.DepthTest);
        DepthMask(false);
        hudProgram.Use();
        hudVao.Bind();
        hudBuffer.Bind(GlBindTarget.ArrayBuffer);
        BufferData<HudVertex>(GlBindTarget.ArrayBuffer, CollectionsMarshal.AsSpan(vertices), GlBufferUsage.StreamDraw);
        DrawArrays(GlTopology.Lines, vertices.Count);
        DepthMask(true);
        Enable(GlCapability.DepthTest);
    }
}
