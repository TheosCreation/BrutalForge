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
    internal bool computeUnavailable;
    internal string ComputeParticleStatus { get; set; } = "Compute particles not initialized.";
    internal void ResetParticleCompute()
    {
        ClearAuthoredCompute();
        ClearSimpleCompute();
        computeUnavailable = false;
        ComputeParticleStatus = "Compute particles not initialized.";
    }
    internal void ClearAuthoredCompute()
    {
        ReleaseAuthoredCompute();
        foreach (var source in authoredCompute.Values)
        foreach (var pool in source.Pools.Values)
            pool.Dispose();
        authoredCompute.Clear();
    }
    internal void ClearAuthoredCompute(ParticlePlayback playback)
    {
        if (!authoredCompute.Remove(playback, out var source))
            return;
        foreach (var p in source.Owned)
        if (p.GpuOwner is { } owner && source.Pools.Values.Any(pool => ReferenceEquals(pool, owner)))
            p.ReleaseGpu(owner);
        foreach (var pool in source.Pools.Values)
            pool.Dispose();
        if (currentAuthoredCompute == source)
            currentAuthoredCompute = null;
    }
    internal void ClearSimpleCompute()
    {
        if (simpleCompute != null)
        foreach (var p in simpleComputeOwned)
            p.ReleaseGpu(simpleCompute);
        simpleComputeOwned.Clear();
        simpleComputeSeen.Clear();
        simpleComputeRemoved.Clear();
        simpleComputeSource = null;
        simpleCompute?.Dispose();
        simpleCompute = null;
    }
    internal void ClearAuthoredParticles()
    {
        ClearParticleInstances();
        ClearAuthoredCompute();
        ClearSimpleCompute();
        pairedParticleMaterials.Clear();
        foreach (var p in particleVisuals.Values)
        {
            p.Quad.Dispose();
            DeleteTextures([new GpuTexture(p.Texture), new GpuTexture(p.TrailTexture), new GpuTexture(p.Gradient)]);
        }
        particleVisuals.Clear();
        foreach (var trail in particleTrailVisuals.Values)
            trail.Mesh.Dispose();
        particleTrailVisuals.Clear();
    }
    internal void ClearBulletTrails()
    {
        foreach (var trail in bulletTrails.Values)
        {
            trail.Mesh.Dispose();
            DeleteTextures([new GpuTexture(trail.Texture), new GpuTexture(trail.Gradient)]);
        }
        bulletTrails.Clear();
    }

    internal void ClearRibbons()
    {
        ClearTubes();
        foreach (var visual in ribbonMeshes.Values)
        {
            visual.Mesh.Dispose();
            if (visual.Texture != 0)
                DeleteTextures([new GpuTexture(visual.Texture)]);
        }
        ribbonMeshes.Clear();
    }
}
