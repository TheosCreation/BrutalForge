using Brutal.Numerics;
using BrutalForge.Runtime.Scenes;

namespace BrutalForge.Runtime.Physics;

/// <summary>
/// A scene's 3D physics: the backend's bodies under stable game IDs, queries, character controllers and trigger
/// dispatch to scene behaviours. <see cref="SceneSimulation"/> runs a scene on it.
/// </summary>
public abstract class PhysicsWorld : IPhysicsWorld3D
{
    internal const PhysicsWorldCapabilities3D RequiredCapabilities =
        PhysicsWorldCapabilities3D.RigidBodies
        | PhysicsWorldCapabilities3D.StaticGeometry
        | PhysicsWorldCapabilities3D.SceneContacts
        | PhysicsWorldCapabilities3D.TriggerContacts
        | PhysicsWorldCapabilities3D.ShapeQueries
        | PhysicsWorldCapabilities3D.CharacterControllers;

    internal readonly IPhysicsWorld3D simulation;
    internal readonly IPhysicsWorld3DBodies bodies;
    internal readonly IPhysicsWorld3DQueries queries;
    internal readonly IPhysicsWorld3DCharacters characters;
    internal readonly Dictionary<uint, PhysicsBodyId3D> backendBodies = [];
    internal readonly Dictionary<PhysicsBodyId3D, uint> gameBodies = [];
    internal uint nextGameBodyId;
    internal PhysicsCharacterId3D playerCharacter;
    public PhysicsBackend3D Backend => simulation.Backend;
    public PhysicsWorldCapabilities3D Capabilities => simulation.Capabilities;
    public event Action<PhysicsWorldContact3D>? ContactChanged
    {
        add => simulation.ContactChanged += value;
        remove => simulation.ContactChanged -= value;
    }

    internal sealed record CharacterBody(ISceneBehaviour Target, bool Trigger, bool Owned, Action<bool>? Enable);
    internal readonly Dictionary<uint, CharacterBody> characterTriggers = [];
    internal readonly HashSet<uint> disabledCharacterTriggers = [];
    internal readonly Queue<SceneContact> pendingCharacterTriggerEntries = [];
    internal readonly HashSet<(uint Body, PhysicsContactPhase Phase)> queuedCharacterTriggerEntries = [];

    internal TriggerRegistration RegisterTriggerBody(uint id, ISceneBehaviour target)
        => RegisterCharacterBody(id, target, true, true);
    internal TriggerRegistration RegisterCharacterBody(uint id, ISceneBehaviour target, bool trigger, bool owned, Action<bool>? enable = null)
    {
        characterTriggers.Add(id, new(target, trigger, owned, enable));
        return new(this, id);
    }

    internal void QueueCharacterContact(PhysicsContactPhase phase, uint bodyId, float3 point = default, float3 normal = default, float penetrationDepth = 0)
    {
        if (!characterTriggers.ContainsKey(bodyId) || !queuedCharacterTriggerEntries.Add((bodyId, phase)))
            return;
        pendingCharacterTriggerEntries.Enqueue(new(phase, bodyId, 0, null, point, normal, penetrationDepth));
    }

    internal void DispatchCharacterTriggerEntries()
    {
        while (pendingCharacterTriggerEntries.TryDequeue(out var contact))
        {
            queuedCharacterTriggerEntries.Remove((contact.SelfBody, contact.Phase));
            if (!disabledCharacterTriggers.Contains(contact.SelfBody) && characterTriggers.TryGetValue(contact.SelfBody, out var target))
                switch (contact.Phase)
                {
                    case PhysicsContactPhase.Enter:
                        if (target.Trigger)
                            target.Target.OnTriggerEnter(contact);
                        else
                            target.Target.OnCollisionEnter(contact);
                        break;
                    case PhysicsContactPhase.Stay:
                        if (target.Trigger)
                            target.Target.OnTriggerStay(contact);
                        else
                            target.Target.OnCollisionStay(contact);
                        break;
                    case PhysicsContactPhase.Exit:
                        if (target.Trigger)
                            target.Target.OnTriggerExit(contact);
                        else
                            target.Target.OnCollisionExit(contact);
                        break;
                }
        }
    }

    internal void RemoveCharacterTrigger(uint id)
    {
        if (!characterTriggers.Remove(id, out var body))
            return;
        var wasDisabled = disabledCharacterTriggers.Remove(id);
        queuedCharacterTriggerEntries.RemoveWhere(pair => pair.Body == id);
        if (!body.Owned)
        {
            if (wasDisabled)
                body.Enable?.Invoke(true);
            return;
        }
        DestroyBody(id);
    }

    internal void SetCharacterTriggerEnabled(uint id, bool enabled)
    {
        if (!characterTriggers.TryGetValue(id, out var body))
            return;
        if (enabled && disabledCharacterTriggers.Remove(id))
        {
            if (body.Enable != null)
                body.Enable(true);
            else
                SetBodyEnabled(id, true, false);
        }
        else if (!enabled && disabledCharacterTriggers.Add(id))
        {
            queuedCharacterTriggerEntries.RemoveWhere(pair => pair.Body == id);
            if (body.Enable != null)
                body.Enable(false);
            else
                SetBodyEnabled(id, false);
        }
    }

    internal sealed class TriggerRegistration(PhysicsWorld world, uint id) : IDisposable
    {
        internal PhysicsWorld? owner = world;
        internal void SetEnabled(bool enabled) => owner?.SetCharacterTriggerEnabled(id, enabled);
        public void Dispose() => Interlocked.Exchange(ref owner, null)?.RemoveCharacterTrigger(id);
    }


    public void StepSimulation(float deltaTime) => simulation.StepSimulation(deltaTime);
    /// <summary>Simulated vehicle on a body; null when the backend has no vehicle support (Box3D).</summary>
    internal IPhysicsVehicle3D? CreateVehicle(PhysicsVehicleDefinition3D definition) =>
        (simulation as IPhysicsWorld3DVehicles)?.CreateVehicle(definition);

    internal IDisposable CreateHinge(PhysicsHingeDefinition3D definition) =>
        (simulation as IPhysicsWorld3DJoints ?? throw new NotSupportedException("Physics backend does not support hinges.")).CreateHinge(definition);
    public void RegisterContactBody(PhysicsBodyId3D bodyId, bool isTrigger = false) => simulation.RegisterContactBody(bodyId, isTrigger);
    public void UnregisterContactBody(PhysicsBodyId3D bodyId) => simulation.UnregisterContactBody(bodyId);

    internal PhysicsBodyId3D BackendBody(uint id)
    {
        if (!backendBodies.TryGetValue(id, out var bodyId))
            throw new ArgumentException($"Game physics body {id} is not valid in this world.", nameof(id));
        return bodyId;
    }

    internal uint GameBody(PhysicsBodyId3D bodyId)
    {
        if (bodyId.Backend != Backend)
            throw new ArgumentException("The body ID belongs to a different physics backend.", nameof(bodyId));
        if (gameBodies.TryGetValue(bodyId, out var id))
            return id;
        id = checked(++nextGameBodyId);
        backendBodies.Add(id, bodyId);
        gameBodies.Add(bodyId, id);
        return id;
    }

    internal bool TryGameBody(PhysicsBodyId3D bodyId, out uint id) => gameBodies.TryGetValue(bodyId, out id);

    internal uint CreateBody(PhysicsBodyDefinition3D definition) => GameBody(bodies.CreateBody(definition));
    internal uint[] CreateStaticGeometry(IEnumerable<CollisionTriangle> triangles)
        => bodies.CreateStaticGeometry3D(triangles).Select(GameBody).ToArray();
    internal uint[] CreateKinematicGeometry(IEnumerable<CollisionTriangle> triangles, float3 position, floatQuat rotation)
        => bodies.CreateKinematicGeometry3D(triangles, position, rotation).Select(GameBody).ToArray();
    internal uint CreateDynamicGeometry(IEnumerable<IReadOnlyCollection<float3>> convexHulls, PhysicsDynamicGeometryDefinition3D definition)
        => GameBody(bodies.CreateDynamicGeometry3D(convexHulls, definition));
    internal uint CreateStaticBox(float3 position, float3 halfExtents, floatQuat rotation = default, bool sensor = false)
        => CreateBody(new(PhysicsMotionType3D.Static, position, rotation == default ? floatQuat.Identity : rotation, new(PhysicsShapeType3D.Box, halfExtents, 0, 0, sensor, 1, .7f)));
    internal uint CreateStaticSphere(float3 position, float radius, bool sensor = false)
        => CreateBody(new(PhysicsMotionType3D.Static, position, floatQuat.Identity, new(PhysicsShapeType3D.Sphere, float3.Zero, radius, 0, sensor)));
    internal uint CreateStaticCapsule(float3 position, float radius, float height, floatQuat rotation, int axis, bool sensor = false, int layer = PhysicsLayerSettings.Default)
    {
        var orientation = rotation;
        if (axis == 0)
            orientation = floatQuat.Normalize(rotation * floatQuat.CreateFromAxisAngle(float3.UnitZ, MathF.PI * .5f));
        else if (axis == 2)
            orientation = floatQuat.Normalize(rotation * floatQuat.CreateFromAxisAngle(float3.UnitX, MathF.PI * .5f));
        return CreateBody(new(PhysicsMotionType3D.Static, position, orientation, new(PhysicsShapeType3D.Capsule, float3.Zero, radius, height, sensor), Layer: layer));
    }
    internal uint CreateQueryBox(float3 center, float3 halfExtents)
        => CreateBody(new(PhysicsMotionType3D.Static, center, floatQuat.Identity, new(PhysicsShapeType3D.Box, halfExtents, 0, 0, true, 0, 0), true));
    internal PhysicsBodyState3D GetBodyState(uint id) => bodies.GetBodyState(BackendBody(id));
    internal bool TryGetBodyState(uint id, out PhysicsBodyState3D state)
    {
        if (backendBodies.TryGetValue(id, out var body)) { state = bodies.GetBodyState(body); return true; }
        state = default; return false;
    }
    internal void SetBodyLinearVelocity(uint id, float3 velocity) => bodies.SetBodyLinearVelocity(BackendBody(id), velocity);
    internal void SetBodyPose(uint id, float3 position, floatQuat rotation, bool activate = true) => bodies.SetBodyPose(BackendBody(id), position, rotation, activate);
    internal void MoveKinematicBody(uint id, float3 position, floatQuat rotation, float deltaTime) => bodies.MoveKinematicBody(BackendBody(id), position, rotation, deltaTime);
    internal void SetBodyEnabled(uint id, bool enabled, bool activate = true) => bodies.SetBodyEnabled(BackendBody(id), enabled, activate);
    internal void SetBodyShape(uint id, PhysicsShapeDefinition3D shape, bool activate = true) => bodies.SetBodyShape(BackendBody(id), shape, activate);
    internal PhysicsMotionType3D GetBodyMotionType(uint id) => bodies.GetBodyMotionType(BackendBody(id));
    internal bool IsSensor(uint id) => bodies.IsSensor(BackendBody(id));
    internal int GetBodyLayer(uint id) => bodies.GetBodyLayer(BackendBody(id));
    /// <summary>Physics layer of a query hit's body, whether the hit reports a game or a backend id.</summary>
    internal int HitLayer(PhysicsQueryHit3D hit) => hit.Body.Value <= uint.MaxValue && backendBodies.TryGetValue((uint)hit.Body.Value, out var body)
        ? bodies.GetBodyLayer(body) : bodies.GetBodyLayer(hit.Body);
    internal void ApplyImpulse(uint id, float3 impulse) => bodies.ApplyImpulse(BackendBody(id), impulse);
    internal void ApplyImpulseAtPoint(uint id, float3 impulse, float3 point) => bodies.ApplyImpulseAtPoint(BackendBody(id), impulse, point);
    internal void DestroyBody(uint id)
    {
        if (!backendBodies.Remove(id, out var bodyId))
            return;
        gameBodies.Remove(bodyId);
        bodies.DestroyBody(bodyId);
    }
    internal bool Raycast(float3 origin, float3 translation, out PhysicsQueryHit3D hit, uint? ignoredBody = null, bool includeSensors = true, bool queryOnlyOnly = false, uint? layerMask = null)
    {
        var ignored = ignoredBody is { } id ? BackendBody(id) : default;
        if (!queries.Raycast(new(origin, translation), out hit, ignored, includeSensors, queryOnlyOnly, layerMask))
            return false;
        if (TryGameBody(hit.Body, out var gameId))
            hit = hit with
            {
                Body = new(Backend, (ulong)gameId)
            };
        return true;
    }
    internal PhysicsQueryHit3D[] RaycastAll(float3 origin, float3 translation, uint? ignoredBody = null, bool includeSensors = true, bool queryOnlyOnly = false, uint? layerMask = null)
    {
        var ignored = ignoredBody is { } id ? BackendBody(id) : default;
        var hits = queries.RaycastAll(new(origin, translation), ignored, includeSensors, queryOnlyOnly, layerMask);
        for (var index = 0; index < hits.Length; index++)
            if (TryGameBody(hits[index].Body, out var gameId))
                hits[index] = hits[index] with
                {
                    Body = new(Backend, (ulong)gameId)
                };
        return hits;
    }
    internal bool CapsuleCast(float3 origin, float radius, float height, float3 translation, out PhysicsQueryHit3D hit, uint? ignoredBody = null, bool includeSensors = true, bool queryOnlyOnly = false, uint? layerMask = null)
    {
        var ignored = ignoredBody is { } id ? BackendBody(id) : default;
        if (!queries.CapsuleCast(origin, radius, height, translation, out hit, ignored, includeSensors, queryOnlyOnly, layerMask))
            return false;
        if (TryGameBody(hit.Body, out var gameId))
            hit = hit with
            {
                Body = new(Backend, (ulong)gameId)
            };
        return true;
    }
    internal bool SphereCast(float3 origin, float radius, float3 translation, out PhysicsQueryHit3D hit, uint? ignoredBody = null, bool includeSensors = true, bool queryOnlyOnly = false, uint? layerMask = null)
    {
        var ignored = ignoredBody is { } id ? BackendBody(id) : default;
        if (!queries.SphereCast(origin, radius, translation, out hit, ignored, includeSensors, queryOnlyOnly, layerMask))
            return false;
        if (TryGameBody(hit.Body, out var gameId))
            hit = hit with
            {
                Body = new(Backend, (ulong)gameId)
            };
        return true;
    }
    internal uint[] OverlapSphere(float3 center, float radius, bool includeSensors = true, bool queryOnlyOnly = false, uint? layerMask = null)
    {
        Span<uint> buffer = stackalloc uint[32];
        var count = OverlapSphere(center, radius, buffer, includeSensors, queryOnlyOnly, layerMask);
        if (count <= buffer.Length)
            return count == 0 ? [] : buffer[..count].ToArray();
        var result = new uint[count];
        return result[..OverlapSphere(center, radius, result, includeSensors, queryOnlyOnly, layerMask)];
    }

    /// <summary>
    /// Game bodies overlapping a sphere, written to <paramref name="destination"/> without allocating (sight checks and
    /// candidate gathering run every tick). Returns how many there are; past the destination's length, call again larger.
    /// </summary>
    internal int OverlapSphere(float3 center, float radius, Span<uint> destination, bool includeSensors = true, bool queryOnlyOnly = false, uint? layerMask = null)
    {
        Span<PhysicsBodyId3D> hits = stackalloc PhysicsBodyId3D[64];
        var count = queries.OverlapSphere(center, radius, hits, includeSensors, queryOnlyOnly, layerMask);
        if (count > hits.Length)
        {
            hits = new PhysicsBodyId3D[count];
            count = Math.Min(count, queries.OverlapSphere(center, radius, hits, includeSensors, queryOnlyOnly, layerMask));
        }
        var written = 0;
        foreach (var bodyId in hits[..count])
            if (TryGameBody(bodyId, out var id))
            {
                if (written < destination.Length)
                    destination[written] = id;
                written++;
            }
        return written;
    }

    internal PhysicsCharacterId3D CreateCharacter(PhysicsCharacterSettings3D settings, float3 position) => characters.CreateCharacter(settings, position);
    internal PhysicsCharacterState3D GetCharacterState(PhysicsCharacterId3D id) => characters.GetCharacterState(id);
    internal float3 playerPushVelocity;
    internal PhysicsCharacterState3D MoveCharacter(PhysicsCharacterId3D id, float3 velocity, float deltaTime, float3 gravity, float stepHeight, float groundSnapDistance, bool integrateGravity = true)
    {
        if (id == playerCharacter)
        {
            playerPushVelocity = velocity;
            PlayerMoving(characters.GetCharacterState(id).Position, velocity);
        }
        return characters.MoveCharacter(id, velocity, deltaTime, gravity, stepHeight, groundSnapDistance, integrateGravity);
    }
    internal void SetCharacterPosition(PhysicsCharacterId3D id, float3 position, bool refreshContacts = true) => characters.SetCharacterPosition(id, position, refreshContacts);
    internal void SetCharacterVelocity(PhysicsCharacterId3D id, float3 velocity) => characters.SetCharacterVelocity(id, velocity);
    internal bool SetCharacterShape(PhysicsCharacterId3D id, float radius, float height, float minimumPenetrationDepth = .02f)
        => characters.SetCharacterShape(id, radius, height, minimumPenetrationDepth);
    internal void DestroyCharacter(PhysicsCharacterId3D id) => characters.DestroyCharacter(id);

    internal void SetPlayerCharacter(PhysicsCharacterId3D id) => playerCharacter = id;
    internal void ClearPlayerCharacter(PhysicsCharacterId3D id)
    {
        if (playerCharacter == id)
            playerCharacter = default;
    }

    internal void OptimizeBroadPhase()
    {
    }

    public List<PhysicsBox> Boxes { get; } = [];
    internal readonly List<uint> mapBodies = [];
    internal TriangleBvh? mapRays;
    private StagedCollision? brushPreviewCollision;
    internal bool SurfaceHit(float3 origin, float3 direction, float range, out float3 point, out float3 normal, out string? entity)
    {
        var found = StaticSurfaceHit(origin, direction, range, out point, out normal, out entity);
        var nearest = found ? float3.Distance(origin, point) : range;
        if (Raycast(origin, direction * range, out var hit, includeSensors: false)
            && (!found || hit.Fraction * range < nearest - .001f))
        {
            point = hit.Point;
            normal = hit.Normal;
            var body = hit.Body.Value <= uint.MaxValue ? BackendBody((uint)hit.Body.Value) : hit.Body;
            entity = EntityForBody(body);
            found = true;
        }
        return found;
    }
    internal bool StaticSurfaceHit(float3 origin, float3 direction, float range, out float3 point, out float3 normal, out string? entity, uint? layerMask = null)
    {
        point = normal = float3.Zero;
        entity = null;
        var hit = mapRays?.SurfaceHit(origin, direction, range, out point, out normal, out entity, layerMask) == true;
        if (brushPreviewCollision is not { } brushes)
            return hit;
        if (hit)
            range = float3.Dot(point - origin, direction) / direction.LengthSquared();
        if (brushes.Rays.SurfaceHit(origin, direction, range, out var brushPoint, out var brushNormal, out var brushEntity, layerMask))
        {
            (point, normal, entity) = (brushPoint, brushNormal, brushEntity);
            return true;
        }
        return hit;
    }
    public float3 StaticSurfaceNormal(float3 origin, float3 direction, float range)
        => StaticSurfaceHit(origin, direction, range, out _, out var normal, out _) ? normal : float3.Zero;
    public bool StaticSurfaceHit(float3 origin, float3 direction, float range, out float3 point, out float3 normal)
        => StaticSurfaceHit(origin, direction, range, out point, out normal, out _);
    public PhysicsBox AddBox(float3 position, float3 halfSize, float3 color, bool dynamic = false, floatQuat? rotation = null, bool sensor = false)
    {
        floatQuat orientation = rotation ?? floatQuat.Identity;
        var id = CreateBody(new(dynamic ? PhysicsMotionType3D.Dynamic : PhysicsMotionType3D.Static, position, orientation,
            new(PhysicsShapeType3D.Box, halfSize, 0, 0, sensor, dynamic ? 30 : 1, .7f)));
        var box = new PhysicsBox(id, position, halfSize, orientation, color, dynamic);
        Boxes.Add(box);
        return box;
    }
    public float TraceBlockers(float3 origin, float3 direction, float range, string? ignoredEntity = null)
        => TraceBlockers(origin, direction, range, out _, ignoredEntity);
    internal float TraceBlockers(float3 origin, float3 direction, float range, out string? entity, string? ignoredEntity = null)
    {
        entity = null;
        var nearest = range;
        if (mapRays != null) mapRays.Cast(origin, direction, ref nearest, out entity);
        if (brushPreviewCollision?.Rays.Cast(origin, direction, ref nearest, out var brushEntity) == true)
            entity = brushEntity;
        CastSceneBodies(origin, direction, ref nearest, ref entity, ignoredEntity);
        foreach (var box in Boxes)
        {
            floatQuat inverse = floatQuat.Conjugate(box.Rotation);
            if (RayBox(float3.Transform(origin - box.Position, inverse), float3.Transform(direction, inverse), box.HalfSize, out var distance))
            {
                if (distance < nearest) { nearest = distance; entity = null; }
            }
        }
        return nearest;
    }
    internal static float3 BoxSurfaceNormal(float3 point, float3 halfSize)
    {
        float3 edge = float3.Abs(float3.Abs(point) - halfSize);
        var axis = edge.X < edge.Y ? 0 : 1;
        if (edge.Z < edge[axis])
            axis = 2;
        float3 normal = float3.Zero;
        normal[axis] = point[axis] >= 0 ? 1 : -1;
        return normal;
    }
    public bool TraceParticleSurface(float3 from, float3 to, out float3 point, out float3 normal)
    {
        point = from;
        normal = float3.Zero;
        float3 delta = to - from;
        var length = delta.Length();
        if (length < 1e-7f)
            return false;
        float3 direction = delta / length;
        var limit = length + 0.0001f;
        mapRays?.CastSurface(from, direction, ref limit, ref normal);
        brushPreviewCollision?.Rays.CastSurface(from, direction, ref limit, ref normal);
        CastSceneBodySurfaces(from, direction, ref limit, ref normal);
        foreach (var box in Boxes)
        {
            floatQuat inverse = floatQuat.Conjugate(box.Rotation);
            float3 local = float3.Transform(from - box.Position, inverse);
            float3 ray = float3.Transform(direction, inverse);
            if (RayBox(local, ray, box.HalfSize, out var distance) && distance < limit)
            {
                limit = distance;
                normal = float3.Transform(BoxSurfaceNormal(local + ray * distance, box.HalfSize), box.Rotation);
            }
        }
        if (normal == float3.Zero)
            return false;
        if (float3.Dot(normal, direction) > 0)
            normal = -normal;
        point = from + direction * limit;
        return true;
    }
    public bool HasSight(float3 from, float3 to, string? ignoredEntity = null)
    {
        float3 delta = to - from;
        var distance = delta.Length();
        return distance < 0.02f || TraceBlockers(from, delta / distance, distance, ignoredEntity) >= distance - 0.02f;
    }
    internal static bool RayBox(float3 origin, float3 direction, float3 halfSize, out float distance)
    {
        var near = 0f;
        var far = 150f;
        for (var axis = 0; axis < 3; axis++)
        {
            if (Math.Abs(direction[axis]) < 0.000001f)
            {
                if (Math.Abs(origin[axis]) > halfSize[axis])
                {
                    distance = 0;
                    return false;
                }
                continue;
            }
            var a = (-halfSize[axis] - origin[axis]) / direction[axis];
            var b = (halfSize[axis] - origin[axis]) / direction[axis];
            near = Math.Max(near, Math.Min(a, b));
            far = Math.Min(far, Math.Max(a, b));
            if (near > far)
            {
                distance = 0;
                return false;
            }
        }
        distance = near;
        return true;
    }

    /// <summary>The scene entity owning a backend body, for surface hits; null when unknown.</summary>
    internal virtual string? EntityForBody(PhysicsBodyId3D body) => null;
    /// <summary>Shortens <paramref name="nearest"/> to the game's own collidable bodies (moving scene parts) along a ray.</summary>
    internal virtual void CastSceneBodies(float3 origin, float3 direction, ref float nearest, ref string? entity, string? ignoredEntity)
    {
    }
    /// <summary>As <see cref="CastSceneBodies"/>, for particle collision: also reports the surface normal.</summary>
    internal virtual void CastSceneBodySurfaces(float3 origin, float3 direction, ref float limit, ref float3 normal)
    {
    }

    /// <summary>Static collision built for a scene but not yet in use, so a failed load leaves the current level intact.</summary>
    internal sealed record StagedCollision(uint[] Bodies, TriangleBvh Rays);

    /// <summary>Creates the static bodies and ray tree for <paramref name="triangles"/>; destroys what it made if creation fails.</summary>
    internal StagedCollision StageStaticCollision(IReadOnlyCollection<CollisionTriangle> triangles)
    {
        var rays = new TriangleBvh(triangles);
        var created = new List<uint>();
        try
        {
            created.AddRange(CreateStaticGeometry(triangles));
        }
        catch
        {
            foreach (var id in created)
                DestroyBody(id);
            throw;
        }
        return new(created.ToArray(), rays);
    }

    internal void DiscardStaged(StagedCollision staged)
    {
        foreach (var id in staged.Bodies)
            DestroyBody(id);
    }

    /// <summary>Replaces the level's static collision with <paramref name="staged"/>.</summary>
    internal void CommitStaticCollision(StagedCollision staged)
    {
        foreach (var id in mapBodies)
            DestroyBody(id);
        mapBodies.Clear();
        mapBodies.AddRange(staged.Bodies);
        mapRays = staged.Rays;
    }

    internal void CommitBrushPreviewCollision(StagedCollision? staged)
    {
        if (brushPreviewCollision is { } previous)
            DiscardStaged(previous);
        brushPreviewCollision = staged;
    }

    /// <summary>Static ray tests only (no bodies): editor views and thumbnails.</summary>
    internal void SetStaticRays(IReadOnlyCollection<CollisionTriangle>? triangles) => mapRays = triangles == null ? null : new TriangleBvh(triangles);

    /// <summary>Releases the level's physics: trigger registrations, boxes and static collision.</summary>
    internal void ClearLevelPhysics()
    {
        foreach (var id in characterTriggers.Keys.ToArray())
            RemoveCharacterTrigger(id);
        foreach (var box in Boxes)
            DestroyBody(box.Id);
        foreach (var id in mapBodies)
            DestroyBody(id);
        Boxes.Clear();
        mapBodies.Clear();
        mapRays = null;
        CommitBrushPreviewCollision(null);
    }

    /// <summary>
    /// <paramref name="scene"/>'s collision with each entity's current runtime transform applied and hidden entities left out:
    /// level triangles, triangles grouped by the entity that owns them (moving parts) and dynamic colliders.
    /// </summary>
    internal static (List<CollisionTriangle> Static, Dictionary<string, List<CollisionTriangle>> Owned, DynamicColliderGeometry[] Dynamic) PosedCollision(SceneGeometry scene)
    {
        var state = scene.RuntimeState;
        static CollisionTriangle Pose(CollisionTriangle t, float4x4 transform, string? entity)
            => new(float3.Transform(t.A, transform), float3.Transform(t.B, transform), float3.Transform(t.C, transform)) { Entity = entity };
        var triangles = new List<CollisionTriangle>();
        var owned = new Dictionary<string, List<CollisionTriangle>>();
        foreach (var origin in scene.CollisionOrigins)
        {
            if (state?.Visible(origin.Entity) == false)
                continue;
            var next = Pose(origin.Triangle, state?.RenderTransform(origin.Entity) ?? float4x4.Identity, origin.Entity);
            if (origin.Owner == null)
                triangles.Add(next);
            else
            {
                if (!owned.TryGetValue(origin.Owner, out var list))
                    owned[origin.Owner] = list = [];
                list.Add(next);
            }
        }
        var dynamic = scene.DynamicColliders.Select(c =>
        {
            var transform = state?.RenderTransform(c.Entity) ?? float4x4.Identity;
            return c with { Triangles = c.Triangles.Select(t => Pose(t, transform, t.Entity)).ToArray() };
        }).ToArray();
        return (triangles, owned, dynamic);
    }

    /// <summary>The gravity this world was created with; characters fall at it too.</summary>
    public float3 Gravity { get; }

    protected PhysicsWorld(string backendId, float3 gravity)
    {
        Gravity = gravity;
        simulation = PhysicsBackends.Create3D(backendId, gravity, RequiredCapabilities);
        bodies = simulation as IPhysicsWorld3DBodies ?? throw new NotSupportedException($"The {backendId} backend has no 3D body API.");
        queries = simulation as IPhysicsWorld3DQueries ?? throw new NotSupportedException($"The {backendId} backend has no 3D query API.");
        characters = simulation as IPhysicsWorld3DCharacters ?? throw new NotSupportedException($"The {backendId} backend has no character-controller API.");
        characters.CharacterContactChanged += OnCharacterContact;
    }

    private void OnCharacterContact(PhysicsCharacterContact3D contact)
    {
        if (contact.Character != playerCharacter || playerCharacter == default || !TryGameBody(contact.Body, out var bodyId))
            return;
        QueueCharacterContact(contact.Phase, bodyId, contact.Point, contact.Normal, contact.PenetrationDepth);
        PlayerTouched(contact, bodyId);
    }

    /// <summary>The player's character is about to move from <paramref name="position"/> at <paramref name="velocity"/> (doors open ahead of it).</summary>
    internal virtual void PlayerMoving(float3 position, float3 velocity)
    {
    }

    /// <summary>The player's character touched body <paramref name="bodyId"/> (already queued for its trigger or collision callbacks).</summary>
    internal virtual void PlayerTouched(PhysicsCharacterContact3D contact, uint bodyId)
    {
    }

    public virtual void Dispose()
    {
        characters.CharacterContactChanged -= OnCharacterContact;
        simulation.Dispose();
        backendBodies.Clear();
        gameBodies.Clear();
    }
}

/// <summary>A box body with a debug colour, for test and prototype geometry.</summary>
public sealed class PhysicsBox(uint id, float3 position, float3 halfSize, floatQuat rotation, float3 color, bool dynamic)
{
    public uint Id { get; } = id;
    public float3 Position { get; set; } = position;
    public float3 HalfSize { get; } = halfSize;
    public floatQuat Rotation { get; set; } = rotation;
    public float3 Color { get; } = color;
    public bool Dynamic { get; } = dynamic;
}
