using Brutal.Numerics;
using BrutalForge.Runtime.Documents;
using BrutalForge.Runtime.Rendering;
using BrutalForge.Runtime.Scenes;

namespace BrutalForge.Editor;

internal static class SceneRectBounds
{
    internal static (float3 Min, float3 Max) Fallback(AssetNode root, float4x4 reflection)
    {
        float3 min = new float3(float.PositiveInfinity);
        float3 max = new float3(float.NegativeInfinity);
        if (!float4x4.Invert(reflection * SceneDocument.World(root) * reflection, out float4x4 inverse))
            return (new(-.5f), new(.5f));
        foreach (var entity in root.DescendantsAndSelf("entity"))
        {
            if (entity.AncestorsAndSelf("entity").Any(e => (bool?)e.Property("active") == false))
                continue;
            float4x4 relative = SceneDocument.World(entity) * reflection * inverse;
            foreach (var collider in entity.Children("collider").Where(c => (bool?)c.Property("enabled") != false))
            {
                float3 center = SceneDocument.Vector((string?)collider.Property("center"), float3.Zero);
                float3 half = new float3(.5f);
                if ((string?)collider.Property("type") == "BoxCollider")
                    half = SceneDocument.Vector((string?)collider.Property("size"), float3.One) * .5f;
                else if ((string?)collider.Property("type") is "SphereCollider" or "CapsuleCollider")
                {
                    half = new((float?)collider.Property("radius") ?? .5f);
                    if ((string?)collider.Property("type") == "CapsuleCollider")
                        half[Math.Clamp((int?)collider.Property("axis") ?? 1, 0, 2)] = Math.Max(half.X, ((float?)collider.Property("height") ?? 2) * .5f);
                }
                else
                    continue;
                for (var i = 0; i < 8; i++)
                    Include(center + half * new float3((i & 1) == 0 ? -1 : 1, (i & 2) == 0 ? -1 : 1, (i & 4) == 0 ? -1 : 1), relative);
            }
            foreach (var component in entity.Children("component").Where(c => (bool?)c.Property("enabled") != false))
            foreach (var provider in SceneGeometryExtensions.Providers)
            {
                if (provider.Bounds(component) is not { } bounds) continue;
                for (var i=0;i<8;i++)
                    Include(new float3((i&1)==0 ? bounds.Min.X : bounds.Max.X,(i&2)==0 ? bounds.Min.Y : bounds.Max.Y,(i&4)==0 ? bounds.Min.Z : bounds.Max.Z),relative);
            }
            var mesh = entity.Children("component").FirstOrDefault(c => (string?)c.Property("type") is "Engine.Mesh" or "Engine.PrimitiveMesh" && (bool?)c.Property("enabled") != false);
            if (mesh != null)
            foreach (var vertex in PrimitiveMeshes.Create(mesh.Children().FirstOrDefault(f => (string?)f.Property("name") == "primitive")?.Value ?? "Cube"))
                Include(vertex.Position, relative);
        }
        return Valid(min, max) ? Expand(min, max) : (new(-.5f), new(.5f));
        void Include(float3 point, float4x4 relative)
        {
            float3 p = float3.Transform(point, relative);
            min = float3.Min(min, p);
            max = float3.Max(max, p);
        }
    }
    internal static bool Valid(float3 min, float3 max) => float.IsFinite(min.X) && float.IsFinite(min.Y) && float.IsFinite(min.Z)
        && float.IsFinite(max.X) && float.IsFinite(max.Y) && float.IsFinite(max.Z) && min.X <= max.X && min.Y <= max.Y && min.Z <= max.Z;
    internal static (float3 Min, float3 Max) Expand(float3 min, float3 max)
    {
        float3 center = (min + max) * .5f;
        float3 half = float3.Max((max - min) * .5f, new(.0005f));
        return (center - half, center + half);
    }
}
