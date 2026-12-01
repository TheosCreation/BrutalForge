using Brutal.Numerics;
using BrutalForge.Runtime.Scenes;

namespace BrutalForge.Runtime.Rendering;

public sealed partial class SceneRenderer
{
    internal void BeginGameView(IRenderWorld world, float alpha, bool frame)
    {
        foreach (var feature in features)
            feature.BeginView(world, alpha, frame);
    }

    internal void DrawGameFrameWorld(IRenderWorld world, float alpha)
    {
        foreach (var feature in features)
            feature.DrawFrameWorld(world, alpha);
    }

    internal void DrawGameFrameOverlay(IRenderWorld world, RenderCamera camera, int2 size)
    {
        foreach (var feature in features)
            feature.DrawFrameOverlay(world, camera, size);
    }

    internal void DrawGameViewShadow(IRenderWorld world, float alpha)
    {
        foreach (var feature in features)
            feature.DrawViewShadow(world, alpha);
    }

    internal void DrawGameViewActors(IRenderWorld world, RenderCamera camera, int2 size)
    {
        foreach (var feature in features)
            feature.DrawViewActors(world, camera, size);
    }

    /// <summary>The running scene's objects: boxes, the features' actors, what behaviours draw, effects and the player's body.</summary>
    internal void DrawSceneObjects(in SceneView view, ViewFrustum? frustum)
    {
        var boxes = view.World.Boxes;
        for (var i = 0; i < boxes.Count; i++)
        {
            var box = boxes[i];
            var pose = float4x4.CreateScale(box.HalfSize) * float4x4.CreateFromQuaternion(box.Rotation) * float4x4.CreateTranslation(box.Position);
            if (frustum is { } visible && FrustumCulling && !visible.Intersects(-float3.One, float3.One, pose))
                continue;
            Matrix("uModel", pose);
            WorldUniform(Uniform("uTint"), box.Color);
            DrawMesh(cube, box.Dynamic ? 0 : checker);
        }
        foreach (var feature in features)
            feature.DrawOpaque(view);
        DrawSceneVisuals(view.World, view.Eye, view.BillboardEye, view.BillboardForward, view.Alpha, view.Clip, view.ViewProjection);
        foreach (var feature in features)
            feature.DrawEffects(view);
        foreach (var feature in features)
            feature.DrawActors(view);
    }

    internal void DrawGameOpaque(IRenderWorld world, float3 eye, float3 forward, float3 up, float alpha, float4 clip,
        float4x4 viewProjection, float3 billboardEye, float3 billboardForward, int2 size)
        => DrawSceneObjects(new(world, eye, forward, up, alpha, clip, viewProjection, billboardEye, billboardForward, size), null);

    internal void DrawGameShadowCasters(IRenderWorld world, float3 eye, float3 forward, float alpha, float4x4 lightSpace, int2 size, ViewFrustum frustum)
        => DrawSceneObjects(new(world, eye, forward, float3.UnitY, alpha, float4.Zero, lightSpace, eye, forward, size), frustum);

    /// <summary>The transparent pass: the features' first, blended surfaces sorted with particles, then the features' last.</summary>
    internal void DrawGameTransparent(IRenderWorld world, float3 eye, float3 forward, float alpha, float4 clip,
        float4x4 viewProjection, float3 billboardEye, float3 billboardForward, ViewFrustum frustum)
    {
        foreach (var feature in features)
            feature.BeginTransparent(world, eye, clip, viewProjection);
        DrawTransparentScene(world, alpha, billboardEye, billboardForward, frustum);
        foreach (var feature in features)
            feature.DrawTransparent(world, eye, forward);
    }

    internal void ApplyGameLighting(IRenderWorld world)
    {
        foreach (var feature in features)
            feature.ApplyLighting(world);
    }
    internal void BeginGameSurfaces(IRenderWorld world)
    {
        foreach (var feature in features)
            feature.BeginSurfaces(world);
    }
    internal void EndGameSurfaces(IRenderWorld world)
    {
        foreach (var feature in features)
            feature.EndSurfaces(world);
    }
    internal void ShadersReloaded()
    {
        ResetParticleCompute();
        // The first compile runs before the features exist.
        foreach (var feature in features ?? [])
            feature.ShadersReloaded();
    }

    internal void SceneEnvironmentChanged(SceneGeometry? scene)
    {
        foreach (var feature in features)
            feature.SceneChanged(scene);
    }

    internal void PrepareGameVisuals(SceneGeometry? scene, bool prepareActors)
    {
        if (scene == null)
            return;
        foreach (var feature in features)
            feature.Prepare(scene, prepareActors);
    }

    internal void SceneUnloading()
    {
        ClearAuthoredCompute();
        ClearSimpleCompute();
    }

    internal void ClearGameVisuals()
    {
        ClearBulletTrails();
        ClearAuthoredParticles();
        ClearRibbons();
        foreach (var feature in features)
            feature.ClearVisuals();
    }
}
