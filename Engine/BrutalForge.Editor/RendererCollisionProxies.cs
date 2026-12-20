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
