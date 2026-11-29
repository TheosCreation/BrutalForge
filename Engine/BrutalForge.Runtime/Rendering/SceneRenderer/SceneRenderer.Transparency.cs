using Brutal.Numerics;
using BrutalForge.Runtime.Assets;
using Brutal.OpenGlApi;
using BrutalForge.Runtime.Rendering;
using static Brutal.OpenGlApi.OpenGl;

namespace BrutalForge.Runtime.Rendering;

public sealed partial class SceneRenderer
{
    internal readonly List<(GpuMesh Mesh, float4x4 Pose, float Distance, int Order)> transparentMeshes = [];
    internal int transparentMeshIndex;
    internal bool interleaveTransparentMeshes;


    internal bool HasTransparentMeshBefore(float distance) => interleaveTransparentMeshes
        && transparentMeshIndex < transparentMeshes.Count && transparentMeshes[transparentMeshIndex].Distance >= distance;

    internal void DrawTransparentMeshesBefore(float distance)
    {
        while (HasTransparentMeshBefore(distance))
        {
            var (mesh, pose, _, _) = transparentMeshes[transparentMeshIndex++];
            WorldUniform(Uniform("uParticleMode"), 0);
            WorldUniform(Uniform("uParticlePairedTextures"), 0);
            WorldUniform(Uniform("uTrail"), 0);
            WorldUniform(Uniform("uTint"), float3.One);
            // 1: alpha-blended, lit like opaque surfaces. 2: additive glow, unlit (world.glsl).
            var additive = gameMaterials.GetValueOrDefault(mesh.Material, defaultMaterial).Additive;
            WorldUniform(Uniform("uBlendMode"), additive ? 2 : 1);
            Enable(GlCapability.Blend);
            DepthMask(false);
            BlendFunc(GL_SRC_ALPHA, additive ? GL_ONE : GL_ONE_MINUS_SRC_ALPHA);
            Matrix("uModel", pose);
            DrawSceneMesh(mesh, textures.GetValueOrDefault(mesh.Material));
        }
        WorldUniform(Uniform("uBlendMode"), 0);
    }
}
