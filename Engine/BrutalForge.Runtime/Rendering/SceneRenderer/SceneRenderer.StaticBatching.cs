using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Brutal.GlfwApi;
using Brutal.TextureApi;
using BrutalForge.Runtime.Diagnostics;
using BrutalForge.Runtime.Logging;
using BrutalForge.Runtime.Physics;
using BrutalForge.Runtime.Scenes;
using BrutalForge.Runtime.Text;
using Brutal.Numerics;
using BrutalForge.Graphics;
using BrutalForge.Runtime.Assets;
using BrutalForge.Runtime.Documents;
using BrutalForge.Runtime.Rendering;
using static BrutalForge.Graphics.Gpu;
namespace BrutalForge.Runtime.Rendering;

public sealed partial class SceneRenderer
{
    internal bool StaticBatching { get; set; } = true;
    internal int StaticBatchCount => mapMeshes.Count(mesh => mesh.BatchEntities is { Length: > 1 });
    internal int StaticBatchedObjects => mapMeshes.Sum(mesh => mesh.BatchEntities?.Length ?? 0);
    // Opaque map draws grouped by material so consecutive draws hit the WorldUniform cache and
    // rebind the same textures. mapMeshes keeps its order: transparent tie-breaks and
    // vertex-opacity blending depend on it. Mark dirty whenever mapMeshes changes.
    internal readonly List<GpuMesh> opaqueDrawOrder = [];
    internal readonly List<GpuMesh> transparentMapMeshes = [];
    internal readonly List<GpuMesh> vertexOpacityMeshes = [];
    internal readonly List<GpuMesh> blendedShadowCasters = [];
    internal bool opaqueDrawOrderDirty = true;
    /// <summary>
    /// Static alpha-blended shadow casters merged per material and 64-unit cell, with the meshes each one replaces.
    /// A shadow map only writes depth, so draw order does not matter there: a forest of cut-out leaf planes casts in a few
    /// draws per cascade instead of one per plane. The view still draws each plane on its own, sorted.
    /// </summary>
    internal readonly List<(GpuMesh Mesh, GpuMesh[] Sources)> shadowCasterBatches = [];
    /// <summary>Blended shadow casters not in <see cref="shadowCasterBatches"/>, drawn one by one.</summary>
    internal readonly List<GpuMesh> unbatchedShadowCasters = [];
    /// <summary>Set when map surfaces change in place (editor edits): the merged casters are rebuilt from them.</summary>
    internal bool shadowCasterBatchesDirty = true;
    internal void UpdateMapDrawLists()
    {
        if (opaqueDrawOrderDirty)
        {
            BuildMapDrawLists();
            shadowCasterBatchesDirty = true;
            staticPoolDirty = true;
        }
        if (staticPoolDirty || staticPoolBuiltEnabled != Pipeline.GpuDrivenRendering)
            BuildStaticPool();
        if (shadowCasterBatchesDirty)
        {
            BuildShadowCasterBatches();
            BuildBillboardLodCells();
        }
    }
    private void BuildMapDrawLists()
    {
        opaqueDrawOrder.Clear();
        transparentMapMeshes.Clear();
        vertexOpacityMeshes.Clear();
        blendedShadowCasters.Clear();
        // OrderBy is stable, so meshes sharing a material keep their load order.
        opaqueDrawOrder.AddRange(mapMeshes.Where(mesh => !mesh.VertexOpacity && materialBlends.GetValueOrDefault(mesh.Material) == MaterialBlend.Opaque)
            .OrderBy(mesh => mesh.Material, StringComparer.OrdinalIgnoreCase));
        foreach (var mesh in mapMeshes)
        {
            if (materialBlends.GetValueOrDefault(mesh.Material) == MaterialBlend.Opaque)
            {
                if (mesh.VertexOpacity)
                    vertexOpacityMeshes.Add(mesh);
                continue;
            }
            transparentMapMeshes.Add(mesh);
            if (!mesh.VertexOpacity && mesh.CastShadows != RendererShadowCasting.Off && !gameMaterials.GetValueOrDefault(mesh.Material, defaultMaterial).Additive)
                blendedShadowCasters.Add(mesh);
        }
        opaqueDrawOrderDirty = false;
    }
    private void BuildShadowCasterBatches()
    {
        shadowCasterBatchesDirty = false;
        DisposeShadowCasterBatches();
        unbatchedShadowCasters.Clear();
        var state = selectionMap?.RuntimeState;
        var statics = new Dictionary<string, bool>(StringComparer.Ordinal);
        var groups = new Dictionary<(string Material, bool Clockwise, bool DoubleSided, int X, int Y, int Z), List<GpuMesh>>();
        foreach (var mesh in blendedShadowCasters)
        {
            // Per-entity meshes only: billboards, morphs and chunked surfaces move or change per view, and surfaces with a
            // game's shader may be hidden per entity by render features (see DrawMesh).
            if (StaticBatching && state != null && mesh is { Entity: { } id, Billboard: null, MorphDeltas: null, Source: null, BatchEntities: null, Unbatched: null }
                && CustomShader(gameMaterials.GetValueOrDefault(mesh.Material, defaultMaterial)) == null)
            {
                if (!statics.TryGetValue(id, out var isStatic))
                    statics.Add(id, isStatic = state.Resolve(id) is { } entity && StaticEntity(entity) && state.SurfaceMorph(id) == null);
                if (isStatic)
                {
                    var center = mesh.Center;
                    var key = (mesh.Material, mesh.Clockwise, mesh.DoubleSided,
                        (int)MathF.Floor(center.X / 64), (int)MathF.Floor(center.Y / 64), (int)MathF.Floor(center.Z / 64));
                    if (!groups.TryGetValue(key, out var members))
                        groups.Add(key, members = []);
                    members.Add(mesh);
                    continue;
                }
            }
            unbatchedShadowCasters.Add(mesh);
        }
        if (groups.Count == 0)
            return;
        var surfaces = new Dictionary<string, List<MapSurface>>(StringComparer.Ordinal);
        foreach (var surface in selectionMap!.Surfaces)
            if (surface.Chunks == null && surface.Entity is { } entity)
            {
                if (!surfaces.TryGetValue(entity, out var list))
                    surfaces.Add(entity, list = []);
                list.Add(surface);
            }
        foreach (var (key, members) in groups)
        {
            if (members.Count < 2)
            {
                unbatchedShadowCasters.AddRange(members);
                continue;
            }
            var parts = members.SelectMany(mesh => surfaces.GetValueOrDefault(mesh.Entity!) ?? [])
                .Where(s => s.Material.Equals(key.Material, StringComparison.OrdinalIgnoreCase) && s.Clockwise == key.Clockwise && s.DoubleSided == key.DoubleSided)
                .ToArray();
            var vertices = Flatten(parts);
            // The surfaces must be exactly what the members draw; otherwise keep drawing the members.
            if (vertices.Length != members.Sum(mesh => mesh.InputVertexCount))
            {
                unbatchedShadowCasters.AddRange(members);
                continue;
            }
            shadowCasterBatches.Add((new(this, vertices, key.Material)
            {
                Clockwise = key.Clockwise,
                DoubleSided = key.DoubleSided,
                BatchEntities = members.Select(mesh => mesh.Entity!).ToArray()
            }, members.ToArray()));
        }
    }
    internal void DisposeShadowCasterBatches()
    {
        foreach (var batch in shadowCasterBatches)
            batch.Mesh.Dispose();
        shadowCasterBatches.Clear();
    }
    /// <summary>Draws the static blended shadow casters: merged where none of a batch's entities is hidden, moved or re-materialed.</summary>
    internal void DrawBlendedShadowCasters(IRenderWorld world, float alpha, float3 eye, float3 forward, ViewFrustum frustum)
    {
        // A billboard casts through its shadow group when that is active, else through its far LOD cell, else on its own.
        foreach (var mesh in unbatchedShadowCasters)
            if (mesh.ShadowGroup is not { Far: true } && mesh.LodCell is not { Far: true })
                DrawOpaqueMapMesh(mesh, world, alpha, eye, forward, frustum);
        foreach (var group in billboardShadowGroups)
            if (group.Far)
                DrawOpaqueMapMesh(group.Mesh, world, alpha, eye, forward, frustum);
        foreach (var cell in billboardLodCells)
            if (cell.Far && cell.Members[0].ShadowGroup is not { Far: true } && !gameMaterials.GetValueOrDefault(cell.Mesh.Material, defaultMaterial).Additive)
                DrawOpaqueMapMesh(cell.Mesh, world, alpha, eye, forward, frustum);
        foreach (var (batch, sources) in shadowCasterBatches)
        {
            if (BatchUnchanged(batch, world))
            {
                DrawOpaqueMapMesh(batch, world, alpha, eye, forward, frustum);
                continue;
            }
            foreach (var mesh in sources)
                DrawOpaqueMapMesh(mesh, world, alpha, eye, forward, frustum);
        }
    }
    // Replaced, never changed in place (RegisterStaticComponent), so readers need no lock.
    internal static HashSet<string> PassiveComponents { get; private set; } = new(StringComparer.Ordinal) {
        "Engine.Transform","Engine.Renderer","Engine.MeshFilter","Engine.Mesh",
        "Engine.MeshCollider","Engine.BoxCollider","Engine.SphereCollider","Engine.CapsuleCollider",
        "CustomGroundProperties","ShinySSRR.Reflections","ShinySSRR.ExcludeReflections"
    };
    private static readonly object passiveComponentsGate = new();

    /// <summary>
    /// Declares that components of <paramref name="type"/> (the component's scene type name) never move, hide, re-material
    /// or animate the entity they are on or its children. Level geometry carrying one then still counts as static: it is
    /// static-batched and takes part in the lighting bake (<see cref="StaticLighting"/>), receiving baked light and casting
    /// baked shadows. Any other component makes its entity and children dynamic. Register before levels load, for example
    /// from a plugin's or game's module initializer.
    /// </summary>
    public static void RegisterStaticComponent(string type)
    {
        ArgumentException.ThrowIfNullOrEmpty(type);
        lock (passiveComponentsGate)
            if (!PassiveComponents.Contains(type))
                PassiveComponents = new HashSet<string>(PassiveComponents, StringComparer.Ordinal) { type };
    }
    internal static bool StaticEntity(AssetNode entity)
    {
        foreach (var ancestor in entity.AncestorsAndSelf("entity"))
        {
            if ((bool?)ancestor.Property("static") == false)
                return false;
            foreach (var component in ancestor.Children("component"))
            {
                var type = (string?)component.Property("type") ?? "";
                if ((bool?)component.Property("enabled") == false)
                    continue;
                if (!PassiveComponents.Contains(type) && !type.StartsWith("Engine.ProBuilder.", StringComparison.Ordinal))
                    return false;
            }
            if (ancestor.Children("render").Any(render => (bool?)render.Property("skinned") == true))
                return false;
        }
        return true;
    }
    internal static (int X, int Y, int Z) BatchCell(MapSurface surface)
    {
        float3 min = new float3(float.PositiveInfinity);
        float3 max = new float3(float.NegativeInfinity);
        foreach (var index in surface.Indices)
        {
            float3 p = surface.Vertices[index].Position;
            min = float3.Min(min, p);
            max = float3.Max(max, p);
        }
        float3 center = (min + max) * .5f;
        return ((int)MathF.Floor(center.X / 64), (int)MathF.Floor(center.Y / 64), (int)MathF.Floor(center.Z / 64));
    }
    internal bool BatchEligible(SceneGeometry scene, MapSurface surface, Dictionary<string, bool> entities)
    {
        var material = scene.Materials.GetValueOrDefault(surface.Material);
        if (!StaticBatching || surface.Chunks != null || surface.Billboard != null || surface.Morph != null || material?.ObjectCubemap == true || material?.Transparent == true)
            return false;
        if (surface.Entity is not { } id)
            return false;
        if (!entities.TryGetValue(id, out var result))
        {
            result = scene.RuntimeState?.Resolve(id) is { } entity && StaticEntity(entity) && scene.RuntimeState.SurfaceMorph(id) == null;
            entities.Add(id, result);
        }
        return result;
    }
    /// <summary>Advanced by each <see cref="DrawScene"/>: the changed entities are collected once per scene draw.</summary>
    internal int batchStateStamp;
    /// <summary>
    /// Entities drawn differently from their static, authored selves this scene draw (hidden, inactive, moved,
    /// re-materialed, fading or sprite-animated); see <see cref="SceneRuntimeState.CollectChangedEntities"/>.
    /// </summary>
    private HashSet<string> changedEntities = new(StringComparer.Ordinal), previousChangedEntities = new(StringComparer.Ordinal);
    private int changedEntitiesStamp = -1;
    /// <summary>Advanced whenever <see cref="changedEntities"/> differs from the previous scene draw's.</summary>
    internal int changedEntitiesVersion;
    private SceneGeometry? changedEntitiesScene;

    private void UpdateChangedEntities(IRenderWorld world)
    {
        if (changedEntitiesStamp == batchStateStamp)
            return;
        changedEntitiesStamp = batchStateStamp;
        (previousChangedEntities, changedEntities) = (changedEntities, previousChangedEntities);
        changedEntities.Clear();
        var scene = world.Scene;
        if (scene?.RuntimeState is { } state)
            state.CollectChangedEntities(changedEntities);
        else if (scene != null)
            changedEntities.UnionWith(scene.HiddenEntities);
        foreach (var entity in sceneSpriteControllers.Keys)
            changedEntities.Add(entity);
        if (!ReferenceEquals(scene, changedEntitiesScene) || !changedEntities.SetEquals(previousChangedEntities))
        {
            changedEntitiesVersion++;
            changedEntitiesScene = scene;
        }
    }

    /// <summary>Whether none of a static batch's entities changed (hidden, moved, re-materialed, fading), so it can draw as one.</summary>
    internal bool BatchUnchanged(GpuMesh mesh, IRenderWorld world)
    {
        if (mesh.BatchEntities == null)
            return true;
        UpdateChangedEntities(world);
        if (mesh.UnchangedVersion == changedEntitiesVersion)
            return mesh.Unchanged;
        mesh.UnchangedVersion = changedEntitiesVersion;
        return mesh.Unchanged = !AnyChanged(mesh.BatchEntities);
    }
    private bool MembersUnchanged(string[] entities, IRenderWorld world)
    {
        UpdateChangedEntities(world);
        return !AnyChanged(entities);
    }
    private bool AnyChanged(string[] entities)
    {
        if (changedEntities.Count == 0)
            return false;
        foreach (var entity in entities)
            if (changedEntities.Contains(entity))
                return true;
        return false;
    }
    internal GpuMesh[] Unbatch(GpuMesh mesh, SceneGeometry scene)
        => mesh.Unbatched ?? BuildUnbatched(mesh, scene);

    private GpuMesh[] BuildUnbatched(GpuMesh mesh, SceneGeometry scene)
    {
        var entities = mesh.BatchEntities!.ToHashSet(StringComparer.Ordinal);
        var result = new List<GpuMesh>();
        try
        {
            foreach (var group in scene.Surfaces.Where(s => s.Entity != null && entities.Contains(s.Entity)
                && s.Material.Equals(mesh.Material, StringComparison.OrdinalIgnoreCase) && s.Clockwise == mesh.Clockwise && s.CastShadows == mesh.CastShadows
                && (!scene.BakedLighting || scene.LightmapLit(s) == mesh.BakedLighting)).GroupBy(s => s.Entity))
            {
                var vertices = group.SelectMany(s => s.Indices.Select(i => s.Vertices[i])).ToArray();
                result.Add(new(this, vertices, mesh.Material)
                {
                    Entity = group.Key,
                    Clockwise = mesh.Clockwise,
                    DoubleSided = mesh.DoubleSided,
                    BakedLighting = mesh.BakedLighting,
                    CastShadows = mesh.CastShadows
                });
            }
            mesh.Unbatched = result.ToArray();
            // The static pool hides a batch once it is split; make it re-upload which batches it draws.
            if (staticPool is { } pool)
                pool.BatchesUploaded = false;
            return mesh.Unbatched;
        }
        catch { foreach (var child in result) child.Dispose(); throw; }
    }
    /// <summary>
    /// Overlays with per-vertex opacity (painted terrain layers), in surface order, over the opaque surfaces they share
    /// geometry with: equal depth passes, depth is not written and the target's alpha is kept.
    /// </summary>
    internal unsafe void DrawVertexOpacityMeshes(IRenderWorld world, float alpha, float3 eye, float3 forward, ViewFrustum frustum)
    {
        var started = false;
        foreach (var mesh in vertexOpacityMeshes)
        {
            if (!started)
            {
                started = true;
                Enable(Capability.Blend);
                BlendFuncSeparate(BlendFactor.SrcAlpha, BlendFactor.OneMinusSrcAlpha, BlendFactor.Zero, BlendFactor.One);
                DepthMask(false);
                DepthFunc(CompareFunc.LessEqual);
            }
            DrawOpaqueMapMesh(mesh, world, alpha, eye, forward, frustum);
        }
        if (!started)
            return;
        DepthFunc(CompareFunc.Less);
        DepthMask(true);
        BlendFunc(BlendFactor.SrcAlpha, BlendFactor.OneMinusSrcAlpha);
        Disable(Capability.Blend);
    }
    internal void DrawOpaqueMapMesh(GpuMesh mesh, IRenderWorld world, float alpha, float3 eye, float3 forward, ViewFrustum frustum)
    {
        if (mesh.Unbatched != null || !BatchUnchanged(mesh, world))
        {
            if (world.Scene is { } map)
            foreach (var child in Unbatch(mesh, map))
                DrawOpaqueMapMesh(child, world, alpha, eye, forward, frustum);
            return;
        }
        if (mesh.Entity is { } entity && (world.Scene?.RuntimeState?.Visible(entity) == false || world.Scene?.HiddenEntities.Contains(entity) == true))
            return;
        // A faded entity (EntityOpacity below 1, e.g. an owned weapon pickup) is see-through: drawn in the opaque pass it
        // would write the G-buffer without depth and be lit as whatever is behind it. It joins the transparent pass,
        // sorted with the other blended surfaces; shadows still draw it here.
        if (!renderingShadowMap && Faded(mesh))
        {
            fadedMapMeshes.Add(mesh);
            return;
        }
        float4x4 pose = CameraFacingMeshTransform(mesh, world, alpha, eye, forward);
        if (FrustumCulling && !mesh.InView(frustum, pose))
            return;
        mesh.SelectChunks(chunkLodView, FrustumCulling ? frustum : null, pose);
        if (mesh.PendingDraws == 0)
            return;
        Matrix("uModel", pose);
        DrawSceneMesh(mesh, textures.GetValueOrDefault(mesh.Material));
    }

    /// <summary>Opaque map meshes set aside this view for the transparent pass because their entity is faded.</summary>
    private readonly HashSet<GpuMesh> fadedMapMeshes = [];

    private bool Faded(GpuMesh mesh)
        => mesh.Entity is { } entity && selectionMap?.RuntimeState?.EntityOpacity.TryGetValue(entity, out var opacity) == true && opacity < 1;
}
