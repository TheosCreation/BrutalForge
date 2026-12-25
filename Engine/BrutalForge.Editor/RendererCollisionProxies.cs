using Brutal.Numerics;
using BrutalForge.Runtime.Assets;
using BrutalForge.Runtime.Documents;
using BrutalForge.Runtime.Scenes;

namespace BrutalForge.Editor;

/// <summary>Mesh-local drag proxies, refreshed when the source mesh changes.</summary>
internal sealed class RendererCollisionProxies
{
    private readonly Dictionary<string, (DateTime Modified, (float3 Min, float3 Max)[] Boxes)> cache = new();

    internal (float3 Min, float3 Max)[]? Boxes(AssetNode node, PrimitiveMaterialLibrary? materials)
    {
        if (materials == null) return null;
        var renders = node.Children("render").ToArray();
        if (renders.Length == 0) return null;
        var result = new List<(float3, float3)>();
        foreach (var render in renders.Where(r => (bool?)r.Property("enabled") != false))
        {
            if (!TryMeshBoxes((string?)render.Property("mesh"), materials, out var boxes)) return null;
            if (boxes != null) result.AddRange(boxes);
        }
        return result.ToArray();
    }

    /// <summary>Fitted boxes of one mesh asset, in mesh space; null when the mesh is unknown or unreadable.</summary>
    internal (float3 Min, float3 Max)[]? MeshBoxes(string? id, PrimitiveMaterialLibrary? materials) =>
        materials != null && TryMeshBoxes(id, materials, out var boxes) ? boxes : null;

    private readonly Dictionary<(string Path, bool Convex), (DateTime Modified, float3[] Triangles)> triangles = new();
    /// <summary>
    /// A mesh collider's collision triangles in mesh space, three points each: its convex hull when the collider is
    /// Convex, otherwise the mesh's own triangles. Null when the mesh is unknown or unreadable.
    /// </summary>
    internal float3[]? ColliderTriangles(AssetNode collider, PrimitiveMaterialLibrary? materials)
    {
        if (materials == null || (string?)collider.Property("mesh") is not { Length: > 0 } id || !materials.Catalog.Assets.ContainsKey(id)) return null;
        var convex = BrutalForge.Runtime.Physics.CollisionHulls.ShapeOf((string?)collider.Property("shape"), (bool?)collider.Property("convex"))
            == BrutalForge.Runtime.Physics.MeshColliderShape.Convex;
        var path = materials.Catalog.PathFor(id);
        try
        {
            var modified = File.GetLastWriteTimeUtc(path);
            if (triangles.TryGetValue((path, convex), out var entry) && entry.Modified == modified) return entry.Triangles;
            var mesh = GameMesh.Load(path);
            var result = new List<float3>();
            if (convex && BrutalForge.Runtime.Physics.CollisionHulls.Convex(mesh.Vertices.Select(v => v.Position)) is { } hull)
                foreach (var (a, b, c) in hull.Triangles()) { result.Add(a); result.Add(b); result.Add(c); }
            else
                foreach (var part in mesh.Parts)
                for (var i = 0; i + 2 < part.Length; i += 3)
                {
                    result.Add(mesh.Vertices[part[i]].Position);
                    result.Add(mesh.Vertices[part[i + 1]].Position);
                    result.Add(mesh.Vertices[part[i + 2]].Position);
                }
            triangles[(path, convex)] = (modified, result.ToArray());
            return triangles[(path, convex)].Triangles;
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <returns>False when the mesh file cannot be read; true with null boxes when the id is not a catalog mesh.</returns>
    private bool TryMeshBoxes(string? id, PrimitiveMaterialLibrary materials, out (float3 Min, float3 Max)[]? boxes)
    {
        boxes = null;
        if (id == null || !materials.Catalog.Assets.ContainsKey(id)) return true;
        var path = materials.Catalog.PathFor(id);
        try
        {
            var modified = File.GetLastWriteTimeUtc(path);
            if (!cache.TryGetValue(path, out var entry) || entry.Modified != modified)
            {
                var fitted = RendererColliderGeneration.Boxes(GameMesh.Load(path)).Select(c =>
                {
                    var center = SceneDocument.Vector((string?)c.Property("center"));
                    var half = SceneDocument.Vector((string?)c.Property("size")) * .5f;
                    return (center - half, center + half);
                }).ToArray();
                cache[path] = entry = (modified, fitted);
            }
            boxes = entry.Boxes;
            return true;
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}
