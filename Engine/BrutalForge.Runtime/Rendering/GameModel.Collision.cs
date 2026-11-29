using Brutal.Numerics;
using BrutalForge.Runtime.Physics;

namespace BrutalForge.Runtime.Rendering;

/// <summary>Game Model.</summary>
/// <remarks>Full reference: <seealso href="file:///C:/Users/Theo/RiderProjects/HelloBrutal/.build/ScriptReference/BrutalForge.Runtime.Rendering.GameModel.html">Open in Script Reference</seealso>.</remarks>
public sealed partial class GameModel
{
    /// <summary>Builds immutable triangle trees once; rigid animated parts only update their transforms.</summary>
    public CollisionGeometry CreateCollisionGeometry(IEnumerable<int> parts) => new(this, parts);

    /// <summary>Collision Geometry.</summary>
    /// <remarks>Full reference: <seealso href="file:///C:/Users/Theo/RiderProjects/HelloBrutal/.build/ScriptReference/BrutalForge.Runtime.Rendering.CollisionGeometry.html">Open in Script Reference</seealso>.</remarks>
    public sealed class CollisionGeometry
    {
        private sealed record Entry(Binding Binding, SceneBounds LocalBounds, TriangleBvh? Triangles);
        private readonly GameModel model;
        private readonly Dictionary<int, Entry> entries = [];
        public bool RequiresSkinning
        {
            get;
        }

        internal CollisionGeometry(GameModel model, IEnumerable<int> parts)
        {
            this.model = model;
            foreach (var index in parts.Distinct())
            {
                var binding = model.bindings.First(b => b.Part == index);
                var mesh = binding.Mesh;
                var indices = mesh.Parts[binding.Submesh];
                var bounds = new SceneBounds();
                var triangles = new CollisionTriangle[indices.Length / 3];
                for (var i = 0; i < indices.Length; i++)
                    bounds.Include(mesh.Vertices[indices[i]].Position);
                for (var i = 0; i < triangles.Length; i++)
                    triangles[i] = new(mesh.Vertices[indices[i * 3]].Position,
                    mesh.Vertices[indices[i * 3 + 1]].Position, mesh.Vertices[indices[i * 3 + 2]].Position);
                var skinned = binding.Bones.Length > 0;
                RequiresSkinning |= skinned;
                entries.Add(index, new(binding, bounds, skinned ? null : new TriangleBvh(triangles)));
            }
        }
        public void Sample(string? clip, float time)
        {
            if (RequiresSkinning)
                model.Sample(clip, time);
            else
                model.SampleTransforms(clip, time);
        }
        private float4x4 Transform(Entry entry, float4x4 world) => entry.Triangles == null ? world
            : float4x4.CreateScale(entry.Binding.SpriteScale) * model.globals[entry.Binding.Node]
                * float4x4.CreateScale(1, 1, -1) * model.nativeRotation * world;

        public SceneBounds Bounds(IReadOnlyList<int> parts, float4x4 world)
        {
            var result = new SceneBounds();
            foreach (var part in parts)
            {
                var entry = entries[part];
                var bounds = entry.LocalBounds;
                if (entry.Triangles == null)
                {
                    bounds = new SceneBounds();
                    foreach (var vertex in model.Parts[part].Vertices)
                        bounds.Include(vertex.Position);
                }
                float4x4 transform = Transform(entry, world);
                for (var i = 0; i < 8; i++)
                    result.Include(float3.Transform(new float3(
                    (i & 1) == 0 ? bounds.Min.X : bounds.Max.X, (i & 2) == 0 ? bounds.Min.Y : bounds.Max.Y,
                    (i & 4) == 0 ? bounds.Min.Z : bounds.Max.Z), transform));
            }
            return result;
        }
        public bool Raycast(IReadOnlyList<int> parts, float4x4 world, float3 origin, float3 direction, ref float distance)
        {
            var found = false;
            foreach (var part in parts)
            {
                var entry = entries[part];
                if (!float4x4.Invert(Transform(entry, world), out float4x4 inverse))
                    continue;
                float3 localOrigin = float3.Transform(origin, inverse);
                // Keep the transformed direction unnormalized: the ray parameter remains a world distance.
                float3 localDirection = float3.TransformNormal(direction, inverse);
                if (entry.Triangles is { } tree)
                {
                    found |= tree.Cast(localOrigin, localDirection, ref distance);
                    continue;
                }
                var geometry = model.Parts[part];
                var indices = geometry.Indices;
                var vertices = geometry.Vertices;
                for (var i = 0; i + 2 < indices.Length; i += 3)
                {
                    float3 a = vertices[indices[i]].Position;
                    float3 e1 = vertices[indices[i + 1]].Position - a;
                    float3 e2 = vertices[indices[i + 2]].Position - a;
                    float3 p = float3.Cross(localDirection, e2);
                    var determinant = float3.Dot(e1, p);
                    if (Math.Abs(determinant) < 1e-8f)
                        continue;
                    float3 offset = localOrigin - a;
                    var u = float3.Dot(offset, p) / determinant;
                    if (u < 0 || u > 1)
                        continue;
                    float3 q = float3.Cross(offset, e1);
                    var v = float3.Dot(localDirection, q) / determinant;
                    if (v < 0 || u + v > 1)
                        continue;
                    var hit = float3.Dot(e2, q) / determinant;
                    if (hit < 0 || hit >= distance)
                        continue;
                    distance = hit;
                    found = true;
                }
            }
            return found;
        }
    }
}
