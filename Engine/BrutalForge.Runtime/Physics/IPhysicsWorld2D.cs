using Brutal.Numerics;

namespace BrutalForge.Runtime.Physics;

public enum PhysicsBackend2D
{
    Box2D
}

[Flags]
public enum PhysicsWorldCapabilities2D
{
    None = 0,
    RigidBodies = 1 << 0,
    SceneContacts = 1 << 1,
    TriggerContacts = 1 << 2,
    ShapeQueries = 1 << 3
}

/// <summary>Identifies a 2D physics body independently from 3D backend body IDs.</summary>
public readonly record struct PhysicsBodyId2D(PhysicsBackend2D Backend, ulong Value);

/// <summary>The independent backend-neutral 2D simulation and scene-contact boundary.</summary>
public interface IPhysicsWorld2D : IDisposable
{
    PhysicsBackend2D Backend
    {
        get;
    }
    PhysicsWorldCapabilities2D Capabilities
    {
        get;
    }
    event Action<PhysicsWorldContact2D>? ContactChanged;

    void StepSimulation(float deltaTime);
    void RegisterContactBody(PhysicsBodyId2D bodyId, bool isTrigger = false);
    void UnregisterContactBody(PhysicsBodyId2D bodyId);
}
