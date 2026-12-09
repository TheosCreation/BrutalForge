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
    internal readonly List<AuthoredParticle> transparentParticles = [];
    internal GameAssetCatalog? particlePreviewAssets;
    internal ParticlePlayback? particlePreview;
    internal void SetParticlePreview(ParticlePlayback? playback, GameAssetCatalog? assets)
    {
        if (particlePreview != null && particlePreview != playback)
            ClearAuthoredCompute(particlePreview);
        particlePreview = playback;
        particlePreviewAssets = assets;
    }
    internal void DrawTransparentScene(IRenderWorld world, float alpha, float3 eye, float3 forward, ViewFrustum frustum)
    {
        transparentMeshes.Clear();
        transparentMeshIndex = 0;
        foreach (var mesh in transparentMapMeshes)
        {
            if (mesh.LodCell is { Far: true } || mesh.CastShadows == RendererShadowCasting.ShadowsOnly)
                continue;
            if (mesh.Entity is { } entity && (world.Scene?.RuntimeState?.Visible(entity) == false
                || world.Scene?.HiddenEntities.Contains(entity) == true))
                continue;
            if (!UseTextures && textures.GetValueOrDefault(mesh.Material) != 0)
                continue;
            var pose = CameraFacingMeshTransform(mesh, world, alpha, eye, forward);
            if (FrustumCulling && !mesh.InView(frustum, pose))
                continue;
            // Chunked meshes keep this view's selection until drawn later in the same pass.
            mesh.SelectChunks(chunkLodView, FrustumCulling ? frustum : null, pose);
            transparentMeshes.Add((mesh, pose, Math.Max(0, float3.Dot(float3.Transform(mesh.Center, pose) - particleEye, particleForward)), transparentMeshes.Count));
        }
        // Faded opaque entities the opaque pass set aside (see DrawOpaqueMapMesh).
        foreach (var mesh in fadedMapMeshes)
        {
            var pose = CameraFacingMeshTransform(mesh, world, alpha, eye, forward);
            if (FrustumCulling && !mesh.InView(frustum, pose))
                continue;
            mesh.SelectChunks(chunkLodView, FrustumCulling ? frustum : null, pose);
            transparentMeshes.Add((mesh, pose, Math.Max(0, float3.Dot(float3.Transform(mesh.Center, pose) - particleEye, particleForward)), transparentMeshes.Count));
        }
        fadedMapMeshes.Clear();
        foreach (var cell in billboardLodCells)
        {
            if (!cell.Far || !UseTextures && textures.GetValueOrDefault(cell.Mesh.Material) != 0)
                continue;
            if (FrustumCulling && !cell.Mesh.InView(frustum, float4x4.Identity))
                continue;
            transparentMeshes.Add((cell.Mesh, float4x4.Identity, Math.Max(0, float3.Dot(cell.Mesh.Center - particleEye, particleForward)), transparentMeshes.Count));
        }
        transparentMeshes.Sort((a, b) =>
        {
            var depth = b.Distance.CompareTo(a.Distance);
            return depth != 0 ? depth : a.Order.CompareTo(b.Order);
        });
        // Simple particles are opaque cubes and must populate depth before alpha surfaces.
        foreach (var feature in features)
            feature.DrawBeforeParticles(world, particleEye);
        if (world.Particles is { } scene)
            DrawSimpleParticles(scene);
        interleaveTransparentMeshes = transparentMeshes.Count > 0;
        try
        {
            if (interleaveTransparentMeshes)
            {
                // GPU additive pools cannot move across alpha surfaces. Keep their particles
                // in the same sorted CPU stream while retaining instanced drawing.
                ReleaseAuthoredCompute();
                transparentParticles.Clear();
                if (particlePreview != null)
                    transparentParticles.AddRange(particlePreview.Particles);
                if (world.Particles is { } source)
                    transparentParticles.AddRange(source.Authored.Particles);
                var playback = particlePreview ?? world.Particles?.Authored;
                if (playback != null)
                    DrawAuthoredParticles(playback, transparentParticles);
                DrawTransparentMeshesBefore(float.NegativeInfinity);
            }
            else
            {
                if (particlePreview != null)
                    DrawAuthoredParticles(particlePreview);
                if (world.Particles is { } source)
                    DrawAuthoredParticles(source.Authored);
            }
        }
        finally
        {
            interleaveTransparentMeshes = false;
            transparentParticles.Clear();
            transparentMeshes.Clear();
            DepthMask(true);
            Disable(Capability.Blend);
        }
    }
}
