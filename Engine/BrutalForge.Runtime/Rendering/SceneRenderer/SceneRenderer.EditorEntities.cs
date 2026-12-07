using Brutal.TextureApi;
using BrutalForge.Runtime.Assets;
using BrutalForge.Runtime.Rendering;
using BrutalForge.Runtime.Scenes;

namespace BrutalForge.Runtime.Rendering;

/// <summary>
/// Editor incremental updates: replaces the GPU meshes of a few entities after their surfaces changed in the map (added,
/// removed or re-imported), instead of rebuilding every mesh and texture with <see cref="SetMap"/>.
/// </summary>
public sealed partial class SceneRenderer
{
    /// <summary>
    /// Rebuilds the meshes of <paramref name="entities"/> from <paramref name="scene"/>'s current surfaces. Static batches
    /// that held any of them are rebuilt without them; the entities get their own (unbatched) meshes until the next full load.
    /// </summary>
    public void ReplaceEditorEntities(SceneGeometry scene, AssetMounts? assets, IReadOnlySet<string> entities)
    {
        if (!ReferenceEquals(selectionMap, scene))
            throw new InvalidOperationException("Editor entity updates must target the loaded map.");
        InvalidateEditorGeometry();
        var added = new List<GpuMesh>();
        var replaced = new HashSet<GpuMesh>();
        // Re-bake the whole map's occlusion (neighbours of the change shade differently too); until it finishes the
        // changed entities draw without it and everything else keeps its current occlusion.
        StartAmbientOcclusionBake(scene, assets, keepCurrent: true);
        try
        {
            foreach (var mesh in mapMeshes)
            {
                if (mesh.BatchEntities is { } members && members.Any(entities.Contains))
                {
                    replaced.Add(mesh);
                    var keep = members.Where(member => !entities.Contains(member)).ToHashSet(StringComparer.Ordinal);
                    var remaining = scene.Surfaces.Where(s => s.Chunks == null && s.Entity != null && keep.Contains(s.Entity)
                        && s.Material.Equals(mesh.Material, StringComparison.OrdinalIgnoreCase) && s.Clockwise == mesh.Clockwise && s.DoubleSided == mesh.DoubleSided
                        && s.CastShadows == mesh.CastShadows).ToArray();
                    if (remaining.Length > 0)
                        added.Add(new(this, Flatten(remaining), mesh.Material, assets?.BlendFor(mesh.Material) is null or MaterialBlend.Opaque)
                        {
                            BakedLighting = mesh.BakedLighting,
                            Clockwise = mesh.Clockwise,
                            DoubleSided = mesh.DoubleSided,
                            CastShadows = mesh.CastShadows,
                            BatchEntities = remaining.Select(s => s.Entity!).Distinct(StringComparer.Ordinal).ToArray()
                        });
                }
                else if (mesh.Entity != null && entities.Contains(mesh.Entity))
                {
                    replaced.Add(mesh);
                }
            }
            var changedSurfaces = scene.Surfaces.Where(s => s.Entity != null && entities.Contains(s.Entity)).ToArray();
            foreach (var surface in changedSurfaces.Where(s => s.Chunks != null))
                added.Add(new(this, surface)
                {
                    BakedLighting = scene.LightmapLit(surface),
                    Entity = surface.Entity,
                    Clockwise = surface.Clockwise,
                    DoubleSided = surface.DoubleSided,
                    VertexOpacity = surface.VertexOpacity,
                    CastShadows = surface.CastShadows
                });
            foreach (var group in changedSurfaces.Where(s => s.Chunks == null && s.Indices.Length > 0)
                         .GroupBy(s => (Material: s.Material.ToLowerInvariant(), s.Entity, s.Clockwise, s.DoubleSided, s.CastShadows, BakedLight: scene.LightmapLit(s))))
                added.Add(new(this, Flatten(group.ToArray()), group.Key.Material, assets?.BlendFor(group.Key.Material) is null or MaterialBlend.Opaque)
                {
                    BakedLighting = scene.BakedLighting && group.Key.BakedLight && group.First().Billboard == null,
                    Entity = group.Key.Entity,
                    Billboard = group.First().Billboard,
                    Clockwise = group.Key.Clockwise,
                    DoubleSided = group.Key.DoubleSided,
                    CastShadows = group.Key.CastShadows
                });
        }
        catch
        {
            foreach (var mesh in added)
                mesh.Dispose();
            throw;
        }
        mapMeshes.RemoveAll(replaced.Contains);
        foreach (var mesh in replaced)
            mesh.Dispose();
        mapMeshes.AddRange(added);
        opaqueDrawOrderDirty = true;
        reflectionsDirty = true;
        foreach (var pair in scene.Materials)
            gameMaterials[pair.Key] = pair.Value;
        if (assets != null)
            foreach (var material in added.Select(mesh => mesh.Material).Distinct(StringComparer.OrdinalIgnoreCase))
            {
                materialBlends[material] = assets.BlendFor(material);
                alphaCutoffs[material] = assets.AlphaCutoffFor(material);
                if (textures.ContainsKey(material))
                    continue;
                try
                {
                    if (assets.Diffuse(material) is { } diffuse)
                    {
                        textures[material] = Upload(TextureImage.Decode(diffuse.Bytes));
                        TexturedMaterials++;
                    }
                    else if (!gameMaterials.TryGetValue(material, out var gameMaterial) || gameMaterial.Diffuse != null)
                        MissingMaterials.Add(material);
                }
                catch (Exception e) { MissingMaterials.Add(material); TextureErrors.Add(material + ": " + e.Message); }
            }
        SourceVertexCount = mapMeshes.Sum(m => m.InputVertexCount);
        UploadedVertexCount = mapMeshes.Sum(m => m.VertexCount);
    }

}
