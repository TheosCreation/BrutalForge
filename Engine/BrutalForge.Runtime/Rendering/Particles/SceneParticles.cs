using Brutal.Numerics;

namespace BrutalForge.Runtime.Rendering;

/// <summary>The particles of a running scene, drawn by the <see cref="SceneRenderer"/>.</summary>
internal interface ISceneParticles
{
    IReadOnlyList<SimpleParticle> Simple { get; }
    ParticlePlayback Authored { get; }
    /// <summary>The time simple particles have simulated, and the sum of their squared steps (GPU particles replay it).</summary>
    float SimulationTime { get; }
    float SimulationStepSquares { get; }
}

/// <summary>A small tumbling cube: cheap sparks, blood and debris.</summary>
internal class SimpleParticle(float3 position, float3 velocity, float3 color, float size, float lifetime)
{
    public float3 Position = position, Velocity = velocity, Color = color;
    public float Size = size, Age, Lifetime = lifetime;
    public float Gravity = 20;
    internal object? GpuOwner
    {
        get; private set;
    }
    private float3 gpuStartPosition, gpuStartVelocity;
    private float gpuStartAge, gpuStepSquares;
    internal void BeginGpu(object owner)
    {
        if (GpuOwner == owner)
            return;
        if (GpuOwner != null)
            throw new InvalidOperationException("Particle already belongs to another GPU simulation.");
        GpuOwner = owner;
        gpuStartPosition = Position;
        gpuStartVelocity = Velocity;
        gpuStartAge = Age;
        gpuStepSquares = 0;
    }
    internal void ReleaseGpu(object owner)
    {
        if (GpuOwner != owner)
            return;
        var elapsed = Age - gpuStartAge;
        Position = gpuStartPosition + gpuStartVelocity * elapsed - float3.UnitY * (Gravity * .5f * (elapsed * elapsed + gpuStepSquares));
        Velocity = gpuStartVelocity - float3.UnitY * (Gravity * elapsed);
        GpuOwner = null;
    }
    internal void Step(float dt)
    {
        Age += dt;
        if (GpuOwner != null)
        {
            gpuStepSquares += dt * dt;
            return;
        }
        Velocity -= float3.UnitY * Gravity * dt;
        Position += Velocity * dt;
    }
}
