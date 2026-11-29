using Brutal.Numerics;
using BrutalForge.Runtime.Assets;
using BrutalForge.Runtime.Documents;
using BrutalForge.Runtime.Rendering;
using BrutalForge.Runtime.Scenes;

namespace BrutalForge.Editor;

internal static class ColliderRendererFit
{
    internal static bool Fit(AssetNode collider, Func<string, GameMesh> loadMesh)
    {
        var owner = collider.Ancestors("entity").FirstOrDefault();
        if (owner == null) return false;
        var type = (string?)collider.Property("type");
        if (!float4x4.Invert(ColliderGizmos.World(owner, collider, float4x4.Identity), out var inverse)) return false;
        if (type == "MeshCollider")
        {
            var render = owner.Children("render").FirstOrDefault(r => (bool?)r.Property("enabled") != false && r.Property("mesh") is { Value.Length: > 0 });
            if (render == null || ColliderGizmos.World(owner, collider, float4x4.Identity) != SceneDocument.World(owner)) return false;
            collider.SetProperty("mesh", (string)render.Property("mesh")!);
            return true;
        }
        if (!ColliderGizmos.Supported(collider)) return false;
        var points = new List<float3>();
        var meshes = new Dictionary<string, GameMesh>();
        foreach (var entity in owner.DescendantsAndSelf("entity"))
        {
            if (entity.AncestorsAndSelf("entity").Any(a => (bool?)a.Property("active") == false)) continue;
            var local = SceneDocument.World(entity) * inverse;
            foreach (var render in entity.Children("render").Where(r => (bool?)r.Property("enabled") != false))
            {
                var meshId = (string?)render.Property("mesh") ?? "";
                if (meshId.Length == 0) continue;
                if (!meshes.TryGetValue(meshId, out var mesh)) meshes[meshId] = mesh = loadMesh(meshId);
                foreach (var index in mesh.Parts.SelectMany(part => part).Distinct())
                    points.Add(float3.Transform(mesh.Vertices[index].Position, local));
            }
            if (entity.Children("component").Any(c => (string?)c.Property("type") is "Engine.Mesh" or "Engine.PrimitiveMesh" && (bool?)c.Property("enabled") != false))
                for (var i = 0; i < 8; i++)
                    points.Add(float3.Transform(new float3((i & 1) == 0 ? -.5f : .5f, (i & 2) == 0 ? -.5f : .5f, (i & 4) == 0 ? -.5f : .5f), local));
        }
        if (points.Count == 0) return false;
        var min = points.Aggregate(float3.Min);
        var max = points.Aggregate(float3.Max);
        var center = (min + max) * .5f;
        var values = ColliderGizmos.Read(collider) with { Center = center, Size = float3.Max(max - min, new(.001f)) };
        if (type == "SphereCollider")
            values = values with { Radius = Math.Max(.0005f, points.Max(p => float3.Distance(p, center))) };
        if (type == "CapsuleCollider")
        {
            var axis = values.Axis;
            var a = (axis + 1) % 3;
            var b = (axis + 2) % 3;
            var radius = Math.Max(.0005f, points.Max(p => { var d = p - center; return MathF.Sqrt(d[a] * d[a] + d[b] * d[b]); }));
            var halfHeight = points.Max(p =>
            {
                var d = p - center;
                return Math.Abs(d[axis]) + radius - MathF.Sqrt(Math.Max(0, radius * radius - d[a] * d[a] - d[b] * d[b]));
            });
            values = values with { Radius = radius, Height = Math.Max(2 * radius, 2 * halfHeight) };
        }
        ColliderGizmos.Write(collider, type!, values);
        return true;
    }
}
