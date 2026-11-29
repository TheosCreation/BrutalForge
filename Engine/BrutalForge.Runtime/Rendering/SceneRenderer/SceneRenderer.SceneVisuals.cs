using Brutal.Numerics;
using BrutalForge.Runtime.Rendering;

namespace BrutalForge.Runtime.Rendering;

public sealed partial class SceneRenderer
{

    internal void DrawSceneVisuals(IRenderWorld world, float3 eye, float3 billboardEye, float3 billboardForward, float alpha, float4 clip, float4x4 viewProjection)
    {
        sceneVisualFrame.Clear(eye, alpha, world.Time);
        world.CollectVisuals(sceneVisualFrame);
        if (gameAssets == null)
            return;
        foreach (var ribbon in sceneVisualFrame.Ribbons)
            DrawRibbon(ribbon, eye);
        foreach (var tube in sceneVisualFrame.Tubes)
            DrawTube(tube);
        foreach (var item in sceneVisualFrame.Prefabs)
        {
            if (float3.DistanceSquared(eye, item.Pose.Translation) >= item.MaxDistance * item.MaxDistance)
                continue;
            var visual = SourceModel(item.Prefab);
            // Shared models may also be used by animated actors; restore only after another draw changed their pose.
            var restorePose = !visual.AtRest;
            if (restorePose)
                visual.Model.Sample(null, 0);
            var pose = item.Pose;
            if (item.NormalizeRoot)
            {
                float4x4.Invert(visual.Model.RootTransform, out float4x4 inverse);
                pose = float4x4.CreateScale(visual.Model.RootScale) * pose;
                if (item.Billboard is { } billboard)
                    pose *= new SourceBillboard(pose, billboard).Transform(billboardEye, billboardForward);
                pose = inverse * pose;
            }
            float4x4.Invert(pose, out float4x4 fabricationSpace);
            Matrix("uModel", pose);
            Matrix("uFabricationSpace", fabricationSpace * float4x4.CreateScale(2));
            WorldUniform(Uniform("uFabricationProgress"), item.Fabrication);
            WorldUniform(Uniform("uPickupHologram"), item.Hologram ? 1f : 0f);
            WorldUniform(Uniform("uTint"), new float3(1));
            // Pixel outlines on solid scene props (pickups); not on camera-facing sprites, holograms or props still forming.
            if (item.Billboard == null && !item.Hologram && item.Fabrication >= 1)
                BeginWorldOutlineScope();
            try
            {
                DrawSourceVisual(visual, updatePose: restorePose, materialOverride: item.Material == null ? null : RuntimeMaterial(item.Material));
            }
            finally
            {
                EndOutlineScope();
                visual.AtRest = true;
                WorldUniform(Uniform("uFabricationProgress"), 1f);
                WorldUniform(Uniform("uPickupHologram"), 0f);
            }
        }
    }
}
