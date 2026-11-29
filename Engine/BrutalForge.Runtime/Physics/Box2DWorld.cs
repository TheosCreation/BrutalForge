using Brutal.Box2DApi;
using Brutal.Numerics;

namespace BrutalForge.Runtime.Physics;

/// <summary>Owns a Box2D native world and exposes its basic simulation lifecycle.</summary>
public sealed class Box2DWorld : IPhysicsWorld2D
{
    private readonly HashSet<PhysicsBodyId2D> contactBodies = [];
    private B2World world;
    private Action<PhysicsWorldContact2D>? contactChanged;
    private bool disposed;

    public PhysicsBackend2D Backend => PhysicsBackend2D.Box2D;
    public PhysicsWorldCapabilities2D Capabilities => PhysicsWorldCapabilities2D.None;
    public event Action<PhysicsWorldContact2D>? ContactChanged
    {
        add => contactChanged += value;
        remove => contactChanged -= value;
    }

    public Box2DWorld(float2 gravity)
    {
        var definition = new B2WorldDef { Gravity = gravity };
        world = Box2D.CreateWorld(in definition);
        if (!world.IsValid())
        {
            throw new InvalidOperationException("Box2D failed to create a valid 2D world.");
        }
    }

    public void StepSimulation(float deltaTime)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (!float.IsFinite(deltaTime) || deltaTime <= 0)
            throw new ArgumentOutOfRangeException(nameof(deltaTime));
        world.Step(deltaTime, 4);
    }

    public void RegisterContactBody(PhysicsBodyId2D bodyId, bool isTrigger = false)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (bodyId.Backend != Backend)
            throw new ArgumentException("The body ID belongs to a different 2D physics backend.", nameof(bodyId));
        if (!contactBodies.Add(bodyId))
            throw new ArgumentException($"Physics body {bodyId} is already registered for contact events.", nameof(bodyId));
    }

    public void UnregisterContactBody(PhysicsBodyId2D bodyId)
    {
        if (disposed || bodyId.Backend != Backend)
            return;
        contactBodies.Remove(bodyId);
    }

    public void Dispose()
    {
        if (disposed)
            return;
        disposed = true;
        world.Dispose();
        contactBodies.Clear();
        contactChanged = null;
    }
}
