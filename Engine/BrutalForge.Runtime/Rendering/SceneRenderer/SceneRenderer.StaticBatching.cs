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
using Brutal.OpenGlApi;
using BrutalForge.Runtime.Assets;
using BrutalForge.Runtime.Documents;
using BrutalForge.Runtime.Rendering;
using static Brutal.OpenGlApi.OpenGl;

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
    internal void UpdateMapDrawLists()
    {
        if (!opaqueDrawOrderDirty)
            return;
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
            if (!mesh.VertexOpacity && !gameMaterials.GetValueOrDefault(mesh.Material, defaultMaterial).Additive)
                blendedShadowCasters.Add(mesh);
        }
        opaqueDrawOrderDirty = false;
    }
    internal static readonly HashSet<string> PassiveComponents = new(StringComparer.Ordinal) {
        "Engine.Transform","Engine.Renderer","Engine.MeshFilter","Engine.Mesh",
        "Engine.MeshCollider","Engine.BoxCollider","Engine.SphereCollider","Engine.CapsuleCollider",
        "CustomGroundProperties","ShinySSRR.Reflections","ShinySSRR.ExcludeReflections"
    };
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
    internal bool BatchUnchanged(GpuMesh mesh, IRenderWorld world)
    {
        if (mesh.BatchEntities == null)
            return true;
        foreach (var entity in mesh.BatchEntities)
        {
            if (world.Scene?.HiddenEntities.Contains(entity) == true || sceneSpriteControllers.ContainsKey(entity))
                return false;
            if (world.Scene?.RuntimeState is { } state && (!state.Visible(entity) || state.RenderTransform(entity) != float4x4.Identity
                || state.MaterialOverrides.ContainsKey(entity)))
                return false;
        }
        return true;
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
                && s.Material.Equals(mesh.Material, StringComparison.OrdinalIgnoreCase) && s.Clockwise == mesh.Clockwise).GroupBy(s => s.Entity))
            {
                var vertices = group.SelectMany(s => s.Indices.Select(i => s.Vertices[i])).ToArray();
                result.Add(new(this, vertices, mesh.Material)
                {
                    Entity = group.Key,
                    Clockwise = mesh.Clockwise,
                    DoubleSided = mesh.DoubleSided,
                    BakedLighting = mesh.BakedLighting
                });
            }
            return mesh.Unbatched = result.ToArray();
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
                Enable(GlCapability.Blend);
                Native.glBlendFuncSeparate(GL_SRC_ALPHA, GL_ONE_MINUS_SRC_ALPHA, GL_ZERO, GL_ONE);
                DepthMask(false);
                DepthFunc(GlFunc.LessEqual);
            }
            DrawOpaqueMapMesh(mesh, world, alpha, eye, forward, frustum);
        }
        if (!started)
            return;
        DepthFunc(GlFunc.Less);
        DepthMask(true);
        BlendFunc(GL_SRC_ALPHA, GL_ONE_MINUS_SRC_ALPHA);
        Disable(GlCapability.Blend);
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
        float4x4 pose = CameraFacingMeshTransform(mesh, world, alpha, eye, forward);
        if (FrustumCulling && !mesh.InView(frustum, pose))
            return;
        mesh.SelectChunks(chunkLodView, FrustumCulling ? frustum : null, pose);
        if (mesh.PendingDraws == 0)
            return;
        Matrix("uModel", pose);
        DrawSceneMesh(mesh, textures.GetValueOrDefault(mesh.Material));
    }
}
