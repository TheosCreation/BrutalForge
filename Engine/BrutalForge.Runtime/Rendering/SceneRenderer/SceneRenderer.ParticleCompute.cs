using Brutal.Numerics;
using BrutalForge.Graphics;
using BrutalForge.Runtime.Rendering;
using static BrutalForge.Graphics.Gpu;
namespace BrutalForge.Runtime.Rendering;

public sealed partial class SceneRenderer
{
    internal sealed class AuthoredComputeSource
    {
        internal readonly Dictionary<AuthoredParticleDefinition, GpuParticleSimulation> Pools = [];
        internal readonly HashSet<AuthoredParticle> Owned = [];
        internal readonly HashSet<AuthoredParticle> Seen = [];
        internal readonly List<AuthoredParticle> Removed = [];
        internal float LastTime;
        internal int Revision;
    }
    internal readonly Dictionary<ParticlePlayback, AuthoredComputeSource> authoredCompute = [];
    internal AuthoredComputeSource? currentAuthoredCompute;
    internal GpuParticleSimulation? simpleCompute;
    internal ISceneParticles? simpleComputeSource;
    internal readonly HashSet<SimpleParticle> simpleComputeOwned = [];
    internal readonly HashSet<SimpleParticle> simpleComputeSeen = [];
    internal readonly List<SimpleParticle> simpleComputeRemoved = [];
    internal bool ComputeParticles { get; set; } = true;
    internal bool ComputeParticlesActive => simpleCompute?.ActiveCount > 0 || authoredCompute.Values.Any(s => s.Pools.Values.Any(p => p.ActiveCount > 0));
    internal int ComputeParticleDispatches => (simpleCompute?.DispatchCount ?? 0) + authoredCompute.Values.Sum(s => s.Pools.Values.Sum(p => p.DispatchCount));
    internal int ComputeParticleSpawnUploads => (simpleCompute?.SpawnUploads ?? 0) + authoredCompute.Values.Sum(s => s.Pools.Values.Sum(p => p.SpawnUploads));
    internal int ComputeParticleReadbacks => (simpleCompute?.Readbacks ?? 0) + authoredCompute.Values.Sum(s => s.Pools.Values.Sum(p => p.Readbacks));
    internal int ComputeParticlePoolCount => (simpleCompute != null ? 1 : 0) + authoredCompute.Values.Sum(s => s.Pools.Count);

    internal GpuParticleSimulation? NewComputePool()
    {
        if (computeUnavailable)
            return null;
        var pool = GpuParticleSimulation.TryCreate(out var status);
        ComputeParticleStatus = status;
        if (pool == null)
            computeUnavailable = true;
        return pool;
    }
    internal void PrepareAuthoredCompute(ParticlePlayback playback)
    {
        currentAuthoredCompute = null;
        if (authoredCompute.TryGetValue(playback, out var previous) && previous.Revision != playback.Revision)
            ClearAuthoredCompute(playback);
        if (!ComputeParticles || !BatchParticles)
        {
            ReleaseAuthoredCompute();
            return;
        }
        // Additive sprites commute with one another, but moving them across an alpha-blended
        // primitive changes the result. Keep mixed playbacks in the original sorted CPU stream.
        static bool Additive(BrutalForge.Runtime.Assets.GameMaterial material) => material.Additive || material.Shader.Contains("Additive", StringComparison.OrdinalIgnoreCase);
        var mixed = playback.Particles.Any(p => (p.Color.W > 0 && p.Size > 0 && !Additive(p.Definition.Material))
            || p.Definition.Trails && p.Trail.Count > 1 && !Additive(p.Definition.TrailMaterial));
        if (mixed)
        {
            if (authoredCompute.TryGetValue(playback, out var mixedSource))
            {
                foreach (var p in mixedSource.Owned)
                if (p.GpuOwner is { } owner && mixedSource.Pools.Values.Any(pool => ReferenceEquals(pool, owner)))
                    p.ReleaseGpu(owner);
                mixedSource.Owned.Clear();
                mixedSource.Seen.Clear();
                foreach (var pool in mixedSource.Pools.Values)
                    pool.Clear();
            }
            return;
        }
        if (!authoredCompute.TryGetValue(playback, out var source))
            authoredCompute[playback] = source = new()
            {
                Revision = playback.Revision
            };
        if (playback.SimulationTime < source.LastTime)
        {
            foreach (var p in source.Owned)
            if (p.GpuOwner is { } owner)
                p.ReleaseGpu(owner);
            source.Owned.Clear();
            foreach (var pool in source.Pools.Values)
                pool.Clear();
        }
        source.LastTime = playback.SimulationTime;
        source.Seen.Clear();
        foreach (var pool in source.Pools.Values)
            pool.BeginFrame(playback.SimulationTime, playback.SimulationStepSquares);
        foreach (var p in playback.Particles)
        {
            var d = p.Definition;
            if (!d.ComputeEligible || p.SurfaceNormal.HasValue || p.Age >= p.Lifetime)
                continue;
            if (!source.Pools.TryGetValue(d, out var pool))
            {
                pool = NewComputePool();
                if (pool == null)
                    continue;
                source.Pools[d] = pool;
                pool.BeginFrame(playback.SimulationTime, playback.SimulationStepSquares);
            }
            if (p.GpuOwner != null && p.GpuOwner != pool)
                p.ReleaseGpu(p.GpuOwner);
            pool.Touch(p, new GpuParticleSpawn
            {
                PositionStart = new(p.Position, playback.SimulationTime),
                VelocityLifetime = new(p.Velocity, p.Lifetime),
                GravityRotation = new(-float3.UnitY * p.ComputeGravity, p.Rotation),
                SizeSeed = new(p.Size, p.Seed, p.ComputeSpin, 0),
                Color = p.Color,
                Timing = new(playback.SimulationStepSquares, p.Age, 1, 0)
            });
            p.BeginGpu(pool);
            source.Owned.Add(p);
            source.Seen.Add(p);
        }
        foreach (var pool in source.Pools.Values)
            pool.EndFrame(worldProgram);
        source.Removed.Clear();
        foreach (var p in source.Owned)
        if (!source.Seen.Contains(p))
            source.Removed.Add(p);
        foreach (var p in source.Removed)
        {
            if (p.GpuOwner is { } owner)
                p.ReleaseGpu(owner);
            source.Owned.Remove(p);
        }
        currentAuthoredCompute = source;
    }
    internal bool AuthoredComputeOwns(AuthoredParticle p) => currentAuthoredCompute?.Seen.Contains(p) == true;
    internal void DrawAuthoredCompute()
    {
        var assets = gameAssets ?? particlePreviewAssets;
        if (currentAuthoredCompute == null || assets == null)
            return;
        foreach (var (d, pool) in currentAuthoredCompute.Pools)
        {
            if (pool.ActiveCount == 0)
                continue;
            var visual = ParticleVisualFor(d, assets);
            ParticleMaterial(d.Material, visual.Texture, d.Material.Color);
            WorldUniform(Uniform("uParticleMode"), 2);
            WorldUniform(Uniform("uParticlePairedTextures"), 0);
            WorldUniform(Uniform("uParticleForward"), new float3(particleForward.X, particleForward.Y, particleForward.Z));
            QuadParticleInstances().DrawGpu(pool.InstanceBuffer, pool.SlotCount);
            drawCalls++;
            ParticleInstanceDrawCalls++;
            ParticleInstanceCount += pool.ActiveCount;
        }
    }
    internal void ReleaseAuthoredCompute()
    {
        foreach (var source in authoredCompute.Values)
        {
            foreach (var p in source.Owned)
            if (p.GpuOwner is { } owner && source.Pools.Values.Any(pool => ReferenceEquals(pool, owner)))
                p.ReleaseGpu(owner);
            source.Owned.Clear();
            source.Seen.Clear();
            foreach (var pool in source.Pools.Values)
                pool.Clear();
        }
        currentAuthoredCompute = null;
    }
    internal void DrawSimpleParticles(ISceneParticles particles)
    {
        if (simpleComputeSource != null && simpleComputeSource != particles)
            ClearSimpleCompute();
        if (!ComputeParticles || !BatchParticles)
            ClearSimpleCompute();
        if (ComputeParticles && BatchParticles && particles.Simple.Count > 0)
            simpleCompute ??= NewComputePool();
        if (simpleCompute != null)
        {
            simpleComputeSource = particles;
            simpleComputeSeen.Clear();
            simpleCompute.BeginFrame(particles.SimulationTime, particles.SimulationStepSquares);
            foreach (var p in particles.Simple)
            {
                if (p.GpuOwner != null && p.GpuOwner != simpleCompute)
                    p.ReleaseGpu(p.GpuOwner);
                simpleCompute.Touch(p, new GpuParticleSpawn
                {
                    PositionStart = new(p.Position, particles.SimulationTime),
                    VelocityLifetime = new(p.Velocity, p.Lifetime),
                    GravityRotation = new(-float3.UnitY * p.Gravity, p.Age * 8),
                    SizeSeed = new(p.Size, 0, 8, 1),
                    Color = new(p.Color, 1),
                    Timing = new(particles.SimulationStepSquares, p.Age, 1, 0)
                });
                p.BeginGpu(simpleCompute);
                simpleComputeOwned.Add(p);
                simpleComputeSeen.Add(p);
            }
            simpleCompute.EndFrame(worldProgram);
            simpleComputeRemoved.Clear();
            foreach (var p in simpleComputeOwned)
            if (!simpleComputeSeen.Contains(p))
                simpleComputeRemoved.Add(p);
            foreach (var p in simpleComputeRemoved)
            {
                p.ReleaseGpu(simpleCompute);
                simpleComputeOwned.Remove(p);
            }
        }
        if (particles.Simple.Count == 0)
            return;
        ApplyGameMaterial(new()
        {
            Unlit = true,
            CullMode = 0
        });
        WorldUniform(Uniform("uHasTexture"), 0);
        WorldUniform(Uniform("uBakedLighting"), 0);
        WorldUniform(Uniform("uAlphaCutoff"), -1f);
        WorldUniform(Uniform("uParticlePairedTextures"), 0);
        if (simpleCompute != null)
        {
            WorldUniform(Uniform("uTint"), new float3(1));
            WorldUniform(Uniform("uParticleMode"), 3);
            (particleCubeInstances ??= new(PrimitiveMeshes.Cube())).DrawGpu(simpleCompute.InstanceBuffer, simpleCompute.SlotCount);
            drawCalls++;
            ParticleInstanceDrawCalls++;
            ParticleInstanceCount += simpleCompute.ActiveCount;
        }
        else if (BatchParticles)
        {
            foreach (var p in particles.Simple)
                particleInstances.Add(new(float4x4.CreateScale(p.Size * (1 - p.Age / p.Lifetime)) * float4x4.CreateRotationZ(p.Age * 8) * float4x4.CreateTranslation(p.Position), new(p.Color, 1), float4.Zero));
            WorldUniform(Uniform("uTint"), new float3(1));
            WorldUniform(Uniform("uParticleMode"), 1);
            DrawParticleInstances(particleCubeInstances ??= new(PrimitiveMeshes.Cube()));
        }
        else
        {
            WorldUniform(Uniform("uParticleMode"), 0);
            foreach (var p in particles.Simple)
            {
                WorldUniform(Uniform("uTint"), new float3(p.Color.X, p.Color.Y, p.Color.Z));
                Matrix("uModel", float4x4.CreateScale(p.Size * (1 - p.Age / p.Lifetime)) * float4x4.CreateRotationZ(p.Age * 8) * float4x4.CreateTranslation(p.Position));
                cube.Draw();
            }
        }
        WorldUniform(Uniform("uParticleMode"), 0);
    }
}
