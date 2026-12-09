using Brutal.Numerics;
using BrutalForge.Runtime.Assets;
using BrutalForge.Graphics;
using BrutalForge.Runtime.Rendering;
using static BrutalForge.Graphics.Gpu;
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
            Enable(Capability.Blend);
            DepthMask(false);
            BlendFunc(BlendFactor.SrcAlpha, additive ? BlendFactor.One : BlendFactor.OneMinusSrcAlpha);
            Matrix("uModel", pose);
            DrawSceneMesh(mesh, textures.GetValueOrDefault(mesh.Material));
            // A faded opaque mesh restores opaque state after its draw (DrawMesh); this pass stays blended without depth writes.
            Enable(Capability.Blend);
            DepthMask(false);
        }
        WorldUniform(Uniform("uBlendMode"), 0);
    }
}
