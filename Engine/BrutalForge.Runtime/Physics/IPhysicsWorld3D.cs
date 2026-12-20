using Brutal.Numerics;

namespace BrutalForge.Runtime.Physics;

public enum PhysicsBackend3D
{
    Jolt,
    Box3D
}

[Flags]
public enum PhysicsWorldCapabilities3D
{
    None = 0,
    RigidBodies = 1 << 0,
    StaticGeometry = 1 << 1,
    SceneContacts = 1 << 2,
    TriggerContacts = 1 << 3,
    ShapeQueries = 1 << 4,
    CharacterControllers = 1 << 5
}

/// <summary>Identifies a 3D physics body without conflating IDs from different backends.</summary>
public readonly record struct PhysicsBodyId3D(PhysicsBackend3D Backend, ulong Value);

public enum PhysicsMotionType3D
{
    Static,
    Kinematic,
    Dynamic
}

public enum PhysicsShapeType3D
{
    Box,
    Sphere,
    Capsule
}

public readonly record struct PhysicsShapeDefinition3D(
    PhysicsShapeType3D Type,
    float3 HalfExtents,
    float Radius,
    float Height,
    bool IsSensor = false,
    float Density = 1,
    float Friction = .6f,
    float Restitution = 0);

public readonly record struct PhysicsBodyDefinition3D(
    PhysicsMotionType3D MotionType,
    float3 Position,
    floatQuat Rotation,
    PhysicsShapeDefinition3D Shape,
    bool QueryOnly = false,
    int Layer = PhysicsLayerSettings.Default);

public readonly record struct PhysicsDynamicGeometryDefinition3D(
    float3 Position,
    floatQuat Rotation,
    float Mass = 1,
    float Friction = .7f,
    float LinearDamping = 0,
    float AngularDamping = 0,
    float GravityFactor = 1,
    int Layer = PhysicsLayerSettings.Default);

public readonly record struct PhysicsBodyState3D(
    float3 Position,
    floatQuat Rotation,
    float3 LinearVelocity);

public readonly record struct PhysicsRay3D(float3 Origin, float3 Translation);

public readonly record struct PhysicsQueryHit3D(
    PhysicsBodyId3D Body,
    float3 Point,
    float3 Normal,
    float Fraction);

public readonly record struct PhysicsCharacterId3D(PhysicsBackend3D Backend, ulong Value);

public readonly record struct PhysicsCharacterSettings3D(
    float Radius,
    float Height,
    float StepHeight,
    float MaximumSlopeAngle,
    float GroundSnapDistance = .08f,
    float SkinWidth = .01f,
    float StairSlopeAngle = 1.3089969f,
    int Layer = PhysicsLayerSettings.Default);

public readonly record struct PhysicsCharacterState3D(
    float3 Position,
    float3 Velocity,
    bool IsGrounded,
    float3 GroundNormal,
    PhysicsBodyId3D GroundBody,
    float3 GroundVelocity = default);

public readonly record struct PhysicsCharacterContact3D(
    PhysicsCharacterId3D Character,
    PhysicsBodyId3D Body,
    PhysicsContactPhase Phase,
    bool IsTrigger,
    float3 Point,
    float3 Normal,
    float PenetrationDepth);

/// <summary>Backend-neutral rigid-body creation, state, and lifetime operations.</summary>
public interface IPhysicsWorld3DBodies
{
    PhysicsBodyId3D CreateBody(PhysicsBodyDefinition3D definition);
    PhysicsBodyId3D[] CreateStaticGeometry3D(IEnumerable<CollisionTriangle> triangles);
    PhysicsBodyId3D[] CreateKinematicGeometry3D(IEnumerable<CollisionTriangle> triangles, float3 position, floatQuat rotation);
    PhysicsBodyId3D CreateDynamicGeometry3D(IEnumerable<IReadOnlyCollection<float3>> convexHulls, PhysicsDynamicGeometryDefinition3D definition);
    PhysicsBodyState3D GetBodyState(PhysicsBodyId3D bodyId);
    void SetBodyLinearVelocity(PhysicsBodyId3D bodyId, float3 velocity);
    void SetBodyPose(PhysicsBodyId3D bodyId, float3 position, floatQuat rotation, bool activate = true);
    void MoveKinematicBody(PhysicsBodyId3D bodyId, float3 position, floatQuat rotation, float deltaTime);
    void SetBodyEnabled(PhysicsBodyId3D bodyId, bool enabled, bool activate = true);
    void SetBodyShape(PhysicsBodyId3D bodyId, PhysicsShapeDefinition3D shape, bool activate = true);
    PhysicsMotionType3D GetBodyMotionType(PhysicsBodyId3D bodyId);
    bool IsSensor(PhysicsBodyId3D bodyId);
    /// <summary>The body's physics layer (see <see cref="PhysicsLayerSettings"/>).</summary>
    int GetBodyLayer(PhysicsBodyId3D bodyId);
    void ApplyImpulse(PhysicsBodyId3D bodyId, float3 impulse);
    void ApplyImpulseAtPoint(PhysicsBodyId3D bodyId, float3 impulse, float3 point);
    void DestroyBody(PhysicsBodyId3D bodyId);
}

/// <summary>Backend-neutral spatial queries against a 3D physics world.</summary>
public interface IPhysicsWorld3DQueries
{
    bool Raycast(PhysicsRay3D ray, out PhysicsQueryHit3D hit, PhysicsBodyId3D ignoredBody = default, bool includeSensors = true, bool queryOnlyOnly = false, uint? layerMask = null);
    PhysicsQueryHit3D[] RaycastAll(PhysicsRay3D ray, PhysicsBodyId3D ignoredBody = default, bool includeSensors = true, bool queryOnlyOnly = false, uint? layerMask = null);
    bool CapsuleCast(float3 origin, float radius, float height, float3 translation, out PhysicsQueryHit3D hit, PhysicsBodyId3D ignoredBody = default, bool includeSensors = true, bool queryOnlyOnly = false, uint? layerMask = null);
    bool SphereCast(float3 origin, float radius, float3 translation, out PhysicsQueryHit3D hit, PhysicsBodyId3D ignoredBody = default, bool includeSensors = true, bool queryOnlyOnly = false, uint? layerMask = null);
    PhysicsBodyId3D[] OverlapSphere(float3 center, float radius, bool includeSensors = true, bool queryOnlyOnly = false, uint? layerMask = null);

    /// <summary>
    /// Writes the distinct bodies overlapping a sphere to <paramref name="destination"/> without allocating, for queries that
    /// run every frame. Returns how many bodies overlap; when that exceeds the destination's length, only the first ones
    /// were written, so call again with a larger destination.
    /// </summary>
    int OverlapSphere(float3 center, float radius, Span<PhysicsBodyId3D> destination, bool includeSensors = true, bool queryOnlyOnly = false, uint? layerMask = null)
    {
        var bodies = OverlapSphere(center, radius, includeSensors, queryOnlyOnly, layerMask);
        bodies.AsSpan(0, Math.Min(bodies.Length, destination.Length)).CopyTo(destination);
        return bodies.Length;
    }
}

/// <summary>Backend-neutral kinematic capsule-character operations.</summary>
public interface IPhysicsWorld3DCharacters
{
    event Action<PhysicsCharacterContact3D>? CharacterContactChanged;
    PhysicsCharacterId3D CreateCharacter(PhysicsCharacterSettings3D settings, float3 position);
    PhysicsCharacterState3D GetCharacterState(PhysicsCharacterId3D characterId);
    PhysicsCharacterState3D MoveCharacter(PhysicsCharacterId3D characterId, float3 desiredVelocity, float deltaTime);
    PhysicsCharacterState3D MoveCharacter(PhysicsCharacterId3D characterId, float3 desiredVelocity, float deltaTime, float3 gravity, float stepHeight, float groundSnapDistance, bool integrateGravity = true);
    void SetCharacterPosition(PhysicsCharacterId3D characterId, float3 position, bool refreshContacts = true);
    void SetCharacterVelocity(PhysicsCharacterId3D characterId, float3 velocity);
    bool SetCharacterShape(PhysicsCharacterId3D characterId, float radius, float height, float minimumPenetrationDepth = 0.02f);
    void DestroyCharacter(PhysicsCharacterId3D characterId);
}

/// <summary>The backend-neutral 3D simulation and scene-contact boundary.</summary>
public interface IPhysicsWorld3D : IDisposable
{
    PhysicsBackend3D Backend
    {
        get;
    }
    PhysicsWorldCapabilities3D Capabilities
    {
        get;
    }
    event Action<PhysicsWorldContact3D>? ContactChanged;

    void StepSimulation(float deltaTime);
    void RegisterContactBody(PhysicsBodyId3D bodyId, bool isTrigger = false);
    void UnregisterContactBody(PhysicsBodyId3D bodyId);
}
