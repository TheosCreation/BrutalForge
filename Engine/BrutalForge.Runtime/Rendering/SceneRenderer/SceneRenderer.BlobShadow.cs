using System.Runtime.InteropServices;
using Brutal.GlfwApi;
using Brutal.Numerics;
using BrutalForge.Graphics;
using BrutalForge.Runtime.Assets;
using BrutalForge.Runtime.Documents;
using BrutalForge.Runtime.Physics;
using BrutalForge.Runtime.Scenes;
using static BrutalForge.Graphics.Gpu;
namespace BrutalForge.Runtime.Rendering;

public sealed partial class SceneRenderer
{
    internal const float FakeShadowSurfaceOffset = .05f;
    /// <summary>A soft round shadow on the ground below a point, fading with height.</summary>
    internal void DrawBlobShadow(IRenderWorld world, float3 position)
    {
        if (fakeShadowMesh is null || fakeShadowTexture == 0 || !UseTextures)
            return;
        float3 from = position + float3.UnitY * .05f;
        float3 to = from - float3.UnitY * fakeShadowMaxDistance;
        if (!world.TraceParticleSurface(from, to, out float3 point, out float3 normal) || normal.Y < .15f)
            return;
        var distance = float3.Distance(position, point);
        var fade = distance <= fakeShadowStartFalloffDistance ? 1 :
            1 - Math.Clamp((distance - fakeShadowStartFalloffDistance) / Math.Max(fakeShadowMaxDistance - fakeShadowStartFalloffDistance, 1e-6f), 0, 1);
        if (fade <= 0)
            return;
        fakeShadowMesh.UpdatePose(ShadowVertices(point + normal * FakeShadowSurfaceOffset, normal));
        worldProgram.Use();
        WorldUniform(Uniform("uBlendMode"), 0);
        WorldUniform(Uniform("uTint"), new float3(1));
        Matrix("uModel", float4x4.Identity);
        Enable(Capability.Blend);
        BlendFunc(BlendFactor.SrcAlpha, BlendFactor.OneMinusSrcAlpha);
        DepthMask(false);
        DrawMesh(fakeShadowMesh, fakeShadowTexture, new(1, 1, 1, fakeShadowAlpha * fade));
        DepthMask(true);
        Disable(Capability.Blend);
    }
}
