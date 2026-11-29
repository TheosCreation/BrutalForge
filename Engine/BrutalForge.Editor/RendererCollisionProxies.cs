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
            var id = (string?)render.Property("mesh") ?? "";
            if (!materials.Catalog.Assets.ContainsKey(id)) continue;
            var path = materials.Catalog.PathFor(id);
            try
            {
                var modified = File.GetLastWriteTimeUtc(path);
                if (!cache.TryGetValue(path, out var entry) || entry.Modified != modified)
                {
                    var boxes = RendererColliderGeneration.Boxes(GameMesh.Load(path)).Select(c =>
                    {
                        var center = SceneDocument.Vector((string?)c.Property("center"));
                        var half = SceneDocument.Vector((string?)c.Property("size")) * .5f;
                        return (center - half, center + half);
                    }).ToArray();
                    cache[path] = entry = (modified, boxes);
                }
                result.AddRange(entry.Boxes);
            }
            catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException)
            {
                return null;
            }
        }
        return result.ToArray();
    }
}
