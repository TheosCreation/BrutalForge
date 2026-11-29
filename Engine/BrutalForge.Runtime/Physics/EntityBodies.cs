using Brutal.Numerics;
using BrutalForge.Runtime.Assets;
using BrutalForge.Runtime.Documents;
using BrutalForge.Runtime.Physics;
using BrutalForge.Runtime.Rendering;
using BrutalForge.Runtime.Scenes;

namespace BrutalForge.Runtime.Physics;

/// <summary>
/// A loaded scene's own bodies: colliders of moving parts, rigidbodies and their hinges. Keeps the scene's transforms in step
/// with the simulation, carries props through portals, and answers rays against the moving parts.
/// </summary>
internal sealed class EntityBodies : IDisposable, IRigidbodySource, IHingeJointSource
{
    private readonly SceneSimulation world;
    private readonly SceneGeometry scene;
    private sealed record RuntimeBody(uint Id, TriangleBvh Rays, bool Dynamic, float3 Scale, SourceBillboard? Billboard = null, float4x4 BillboardOrigin = default, float3 LocalCenter = default, float3 LocalSize = default);
    private sealed record PendingRigidbody(AssetNode Entity, DynamicColliderGeometry[] Colliders, bool PreserveRuntimePose);
    private readonly Dictionary<string, RuntimeBody> bodies = [];
    private readonly Dictionary<string, PendingRigidbody> pendingRigidbodies = [];
    private readonly Dictionary<uint, string> dynamicOwners = [];
    private readonly List<IDisposable> joints = [];
    private readonly Dictionary<uint, HingeJoint> playerDoors = [];
    private readonly HashSet<string> disabled = [];
    private readonly List<(string Entity, RuntimeBody Body)> orderedBodies = [];
    private readonly Dictionary<uint, int> bodyOrder = [];
    private readonly List<int> queryCandidates = [];
    private int[] candidateMarks = [];
    private int queryGeneration;
    private const float QuerySpacing = 32;
    private const float MaximumIndexedRayLength = 65536;
    internal int LastRayCandidates => queryCandidates.Count;
    public EntityBodies(SceneSimulation world, SceneGeometry scene, IEnumerable<DynamicColliderGeometry>? dynamicColliderSource = null)
    {
        this.world = world;
        this.scene = scene;
        try
        {
            var preserveRuntimePose = dynamicColliderSource is not null;
            var dynamicColliders = (dynamicColliderSource ?? scene.DynamicColliders).GroupBy(c => c.Owner, StringComparer.Ordinal).ToArray();
            var dynamicOwners = dynamicColliders.Select(group => group.Key).ToHashSet(StringComparer.Ordinal);
            foreach (var (entity, triangles) in scene.EntityCollision)
            {
                if (triangles.Count == 0 || dynamicOwners.Contains(entity))
                    continue;
                var billboard = scene.RuntimeState?.Resolve(entity) is { } source ? SourceBillboard.From(source) : null;
                if (billboard is not null)
                {
                    if (!float4x4.Decompose(billboard.Frame, out _, out var rotation, out var position))
                        throw new InvalidDataException($"Billboard collider '{entity}' has an invalid source transform.");
                    var origin = float4x4.CreateFromQuaternion(rotation) * float4x4.CreateTranslation(position);
                    if (!float4x4.Invert(origin, out var inverseOrigin))
                        throw new InvalidDataException($"Billboard collider '{entity}' has a singular source transform.");
                    var localTriangles = triangles.Select(t => new CollisionTriangle(
                        float3.Transform(t.A, inverseOrigin), float3.Transform(t.B, inverseOrigin), float3.Transform(t.C, inverseOrigin)) { Entity = t.Entity }).ToArray();
                    var billboardIds = world.CreateKinematicGeometry(localTriangles, position, rotation);
                    if (billboardIds.Length != 1)
                        throw new InvalidDataException($"Billboard collider '{entity}' exceeds one physics geometry chunk.");
                    AddBody(entity, new(billboardIds[0], new(localTriangles), false, float3.One, billboard, origin));
                    continue;
                }
                var ids = world.CreateStaticGeometry(triangles);
                if (ids.Length != 1)
                    throw new InvalidDataException($"Entity collider '{entity}' exceeds one physics geometry chunk.");
                AddBody(entity, new(ids[0], new(triangles), false, float3.One));
            }
            foreach (var group in dynamicColliders)
            {
                if (scene.RuntimeState?.Resolve(group.Key) is not { } entity)
                    throw new InvalidDataException($"Dynamic body '{group.Key}' has no source entity.");
                if (GameComponentData.Find(entity, "Engine.Rigidbody") == null)
                    throw new InvalidDataException($"Dynamic body '{(string?)entity.Property("name") ?? group.Key}' has no Rigidbody component.");
                pendingRigidbodies.Add(group.Key, new(entity, [.. group], preserveRuntimePose));
            }
        }
        catch { Dispose(); throw; }
    }
    public IRigidbodyBody Attach(Rigidbody component)
    {
        if (!bodies.ContainsKey(component.Id) && pendingRigidbodies.Remove(component.Id, out var pending))
            CreateDynamic(component, pending);
        return new RigidbodyBody(world, component.Id);
    }
    public IDisposable Attach(HingeJoint joint)
    {
        if (!bodies.TryGetValue(joint.Id, out var body))
            throw new InvalidDataException("Hinge requires a Rigidbody with collider geometry: " + joint.Id);
        var connected = joint.ConnectedBody != null && bodies.TryGetValue(joint.ConnectedBody.Id, out var other)
            ? world.BackendBody(other.Id) : default;
        var transform = SceneRuntimeState.NativeWorld(joint.Entity);
        var axis = float3.TransformNormal(joint.Axis, transform);
        if (axis.LengthSquared() < .000001f)
            throw new InvalidDataException("Hinge axis must be nonzero: " + joint.Id);
        var mass = Math.Max(.01f, joint.GetComponent<Rigidbody>()?.Mass ?? 1);
        var pose = world.GetBodyState(body.Id);
        var localAxis = float3.Transform(float3.Normalize(axis), floatQuat.Inverse(pose.Rotation));
        var localAnchor = float3.Transform(float3.Transform(joint.Anchor, transform) - pose.Position, floatQuat.Inverse(pose.Rotation));
        var size = body.LocalSize;
        var inertia = mass * ((localAxis.X * localAxis.X * (size.Y * size.Y + size.Z * size.Z)
            + localAxis.Y * localAxis.Y * (size.X * size.X + size.Z * size.Z)
            + localAxis.Z * localAxis.Z * (size.X * size.X + size.Y * size.Y)) / 12
            + float3.Cross(body.LocalCenter - localAnchor, localAxis).LengthSquared());
        inertia = Math.Max(.01f, inertia);
        var stiffness = Math.Max(0, joint.Spring);
        var frequency = MathF.Sqrt(stiffness / inertia) / (2 * MathF.PI);
        var damping = stiffness > 0 ? Math.Max(0, joint.Damper) / (2 * MathF.Sqrt(stiffness * inertia)) : 1;
        var constraint = world.CreateHinge(new(world.BackendBody(body.Id), connected, float3.Transform(joint.Anchor, transform),
            float3.Normalize(axis), joint.UseLimits, joint.MinimumAngle * MathF.PI / 180, joint.MaximumAngle * MathF.PI / 180,
            joint.UseSpring && stiffness > 0, frequency, damping, joint.TargetPosition * MathF.PI / 180));
        joints.Add(constraint);
        playerDoors[body.Id] = joint;
        return constraint;
    }
    private uint? anticipatedDoor;
    internal void PushDoorAheadOfPlayer(float3 position, float3 velocity, float radius, float minimumSpeed)
    {
        var horizontal = velocity with { Y = 0 };
        var speed = horizontal.Length();
        if (speed < minimumSpeed) { anticipatedDoor = null; return; }
        var direction = horizontal / speed;
        // Start transferring momentum just before contact, leaving the solid leaf time to swing clear.
        if (!world.Raycast(position, direction * (radius + speed * .12f),
                out var hit, includeSensors: false) || hit.Body.Value > uint.MaxValue)
        { anticipatedDoor = null; return; }
        var body = (uint)hit.Body.Value;
        if (!playerDoors.TryGetValue(body, out var hinge) || !hinge.IsActiveAndEnabled
            || hinge.UseLimits && hinge.MaximumAngle - hinge.MinimumAngle < .001f)
        { anticipatedDoor = null; return; }
        if (anticipatedDoor == body) return;
        anticipatedDoor = body;
        world.ApplyImpulseAtPoint(body, direction * Math.Clamp(speed * 1.2f, 6, 30), hit.Point);
    }
    private void CreateDynamic(Rigidbody rigidbody, PendingRigidbody pending)
    {
        var sourceWorld = pending.PreserveRuntimePose ? scene.RuntimeState!.RuntimeWorld(rigidbody.Id) : SceneRuntimeState.NativeWorld(pending.Entity);
        if (!float4x4.Decompose(sourceWorld, out var scale, out var rotation, out var position))
            throw new InvalidDataException($"Dynamic body '{(string?)pending.Entity.Property("name") ?? rigidbody.Id}' has an invalid transform.");
        var pose = float4x4.CreateFromQuaternion(rotation) * float4x4.CreateTranslation(position);
        if (!float4x4.Invert(pose, out var inversePose))
            throw new InvalidDataException($"Dynamic body '{(string?)pending.Entity.Property("name") ?? rigidbody.Id}' has a singular transform.");
        var triangles = pending.Colliders.SelectMany(c => c.Triangles)
            .Select(t => new CollisionTriangle(float3.Transform(t.A, inversePose), float3.Transform(t.B, inversePose), float3.Transform(t.C, inversePose)) { Entity = t.Entity, Layer = t.Layer }).ToArray();
        var hulls = new List<IReadOnlyCollection<float3>>();
        foreach (var collider in pending.Colliders)
        {
            var points = new HashSet<float3>();
            foreach (var triangle in collider.Triangles)
            {
                points.Add(float3.Transform(triangle.A, inversePose));
                points.Add(float3.Transform(triangle.B, inversePose));
                points.Add(float3.Transform(triangle.C, inversePose));
            }
            if (points.Count < 4)
                throw new InvalidDataException($"Dynamic collider on '{(string?)pending.Entity.Property("name") ?? rigidbody.Id}' does not enclose a volume.");
            hulls.Add(points.ToArray());
        }
        var definition = new PhysicsDynamicGeometryDefinition3D(position, rotation, Math.Max(.01f, rigidbody.Mass), .7f,
            Math.Max(0, rigidbody.LinearDamping), Math.Max(0, rigidbody.AngularDamping), rigidbody.UseGravity ? 1 : 0,
            rigidbody.Layer >= 0 ? rigidbody.Layer : triangles.FirstOrDefault().Layer);
        var id = world.CreateDynamicGeometry(hulls, definition);
        var pointsForCenter = hulls.SelectMany(hull => hull).ToArray();
        var min = pointsForCenter.Aggregate(new float3(float.MaxValue), float3.Min);
        var max = pointsForCenter.Aggregate(new float3(float.MinValue), float3.Max);
        AddBody(rigidbody.Id, new(id, new(triangles), true, scale, LocalCenter: (min + max) * .5f, LocalSize: max - min));
        dynamicOwners.Add(id, rigidbody.Id);
    }

    private void AddBody(string entity, RuntimeBody body)
    {
        bodies.Add(entity, body);
        var order = orderedBodies.Count;
        orderedBodies.Add((entity, body));
        bodyOrder.Add(body.Id, order);
        if (candidateMarks.Length < orderedBodies.Count)
            Array.Resize(ref candidateMarks, Math.Max(4, orderedBodies.Count * 2));
    }
    private sealed class RigidbodyBody(SceneSimulation world, string id) : IRigidbodyBody
    {
        public bool Enabled
        {
            set => world.SourceBodies?.SetColliderEnabled(id, value);
        }
    }
    public void Disable(string id)
    {
        scene.HiddenEntities.Add(id);
        if (!disabled.Add(id))
            return;
        if (bodies.TryGetValue(id, out var body))
            world.SetBodyEnabled(body.Id, false);
    }
    internal bool TryGetBody(string entity, out uint id)
    {
        if (bodies.TryGetValue(entity, out var body))
        {
            id = body.Id;
            return true;
        }
        id = 0;
        return false;
    }
    internal void SetColliderEnabled(string id, bool enabled)
    {
        if (!bodies.TryGetValue(id, out var body))
            return;
        if (enabled && disabled.Remove(id))
            world.SetBodyEnabled(body.Id, true, body.Dynamic || body.Billboard is not null);
        else if (!enabled && disabled.Add(id))
            world.SetBodyEnabled(body.Id, false);
    }
    public void Cast(float3 origin, float3 direction, ref float limit, string? ignoredEntity = null)
    {
        string? entity = null;
        Cast(origin, direction, ref limit, ref entity, ignoredEntity);
    }
    internal void Cast(float3 origin, float3 direction, ref float limit, ref string? entity, string? ignoredEntity = null)
    {
        GatherCandidates(origin, direction, limit);
        foreach (var index in queryCandidates)
        {
            var (id, body) = orderedBodies[index];
            if (disabled.Contains(id) || id == ignoredEntity)
                continue;
            if (!body.Dynamic && body.Billboard is null)
            {
                if (body.Rays.Cast(origin, direction, ref limit, out var hitEntity)) entity = hitEntity ?? id;
                continue;
            }
            var (localOrigin, localDirection, _) = LocalRay(body, origin, direction);
            if (body.Rays.Cast(localOrigin, localDirection, ref limit, out var localEntity)) entity = localEntity ?? id;
        }
    }
    public void CastParticleSurface(float3 origin, float3 direction, ref float limit, ref float3 normal)
    {
        GatherCandidates(origin, direction, limit);
        foreach (var index in queryCandidates)
        {
            var (id, body) = orderedBodies[index];
            if (disabled.Contains(id))
                continue;
            if (!body.Dynamic && body.Billboard is null)
            {
                body.Rays.CastSurface(origin, direction, ref limit, ref normal);
                continue;
            }
            var (localOrigin, localDirection, rotation) = LocalRay(body, origin, direction);
            var distance = limit;
            var localNormal = float3.Zero;
            body.Rays.CastSurface(localOrigin, localDirection, ref distance, ref localNormal);
            if (distance >= limit)
                continue;
            limit = distance;
            normal = float3.Normalize(float3.Transform(localNormal, rotation));
        }
    }

    private void GatherCandidates(float3 origin, float3 direction, float limit)
    {
        queryCandidates.Clear();
        if (orderedBodies.Count == 0 || limit <= 0)
            return;
        if (orderedBodies.Count <= 16)
        {
            for (var i = 0; i < orderedBodies.Count; i++)
                queryCandidates.Add(i);
            return;
        }

        float directionLength = direction.Length();
        float rayLength = directionLength * limit;
        if (!float.IsFinite(directionLength) || directionLength <= 1e-8f
            || !float.IsFinite(rayLength) || rayLength > MaximumIndexedRayLength)
        {
            for (var i = 0; i < orderedBodies.Count; i++)
                queryCandidates.Add(i);
            return;
        }

        var segments = Math.Max(1, (int)MathF.Ceiling(rayLength / QuerySpacing));
        var spacing = rayLength / segments;
        var radius = spacing * .5f + .02f;
        if (++queryGeneration == 0)
        {
            Array.Clear(candidateMarks);
            queryGeneration = 1;
        }
        for (var segment = 0; segment <= segments; segment++)
        {
            var distance = Math.Min(rayLength, segment * spacing);
            var center = origin + direction * (distance / directionLength);
            foreach (var body in world.OverlapSphere(center, radius))
                if (bodyOrder.TryGetValue(body, out var index) && candidateMarks[index] != queryGeneration)
                {
                    candidateMarks[index] = queryGeneration;
                    queryCandidates.Add(index);
                }
        }
        queryCandidates.Sort();
    }
    public void SetEnabled(string id, bool value)
    {
        if (value)
            scene.HiddenEntities.Remove(id);
        else
            scene.HiddenEntities.Add(id);
        if (!bodies.TryGetValue(id, out var body))
            return;
        if (!value && disabled.Add(id))
            world.SetBodyEnabled(body.Id, false);
        else if (value && disabled.Remove(id))
            world.SetBodyEnabled(body.Id, true, body.Dynamic || body.Billboard is not null);
    }
    internal void SyncBillboardBodies(float3 eye, float3 forward)
    {
        foreach (var (entity, body) in bodies)
        {
            if (disabled.Contains(entity) || body.Billboard is not { } billboard)
                continue;
            var pose = body.BillboardOrigin * billboard.Transform(eye, forward);
            if (!float4x4.Decompose(pose, out _, out var rotation, out var position))
                throw new InvalidDataException($"Billboard collider '{entity}' has an invalid camera transform.");
            world.SetBodyPose(body.Id, position, rotation);
        }
    }
    /// <summary>Each enabled dynamic prop's body, centre of its collision box, velocity and box diagonal (its size).</summary>
    internal IEnumerable<(uint Id, float3 Center, float3 Velocity, float Size)> DynamicBodies()
    {
        foreach (var (id, entity) in dynamicOwners)
        {
            if (disabled.Contains(entity) || !bodies.TryGetValue(entity, out var body))
                continue;
            var pose = world.GetBodyState(id);
            yield return (id, pose.Position + float3.Transform(body.LocalCenter, pose.Rotation), pose.LinearVelocity, body.LocalSize.Length());
        }
    }
    internal void SyncDynamicBodies()
    {
        if (scene.RuntimeState is not { } state)
            return;
        foreach (var (id, body) in bodies)
        {
            if (!body.Dynamic)
                continue;
            var bodyState = world.GetBodyState(body.Id);
            var worldTransform = float4x4.CreateScale(body.Scale) * float4x4.CreateFromQuaternion(bodyState.Rotation) * float4x4.CreateTranslation(bodyState.Position);
            state.SetRuntimeWorld(id, worldTransform);
        }
    }
    private readonly Dictionary<uint, float3> riftCenters = [];
    private readonly Dictionary<uint, string> riftExits = [];
    internal int RiftTransfers { get; private set; }
    /// <summary>Moves dynamic props through open, paired rifts: crossing the opening, or pressing into its trigger (rifts on walls).</summary>
    internal void TransferThroughRifts(SceneRuntimeState state)
    {
        var portals = state.Portals;
        if (portals.Count == 0)
            return;
        foreach (var (id, entity) in dynamicOwners)
        {
            if (disabled.Contains(entity) || playerDoors.ContainsKey(id))
                continue;
            var body = bodies[entity];
            var pose = world.GetBodyState(id);
            float3 center = pose.Position + float3.Transform(body.LocalCenter, pose.Rotation);
            var previous = riftCenters.TryGetValue(id, out var last) ? last : center;
            riftCenters[id] = center;
            float3 half = body.LocalSize * .5f;
            float Extent(float3 normal) => Math.Abs(float3.Dot(float3.Transform(float3.UnitX, pose.Rotation), normal)) * half.X
                + Math.Abs(float3.Dot(float3.Transform(float3.UnitY, pose.Rotation), normal)) * half.Y
                + Math.Abs(float3.Dot(float3.Transform(float3.UnitZ, pose.Rotation), normal)) * half.Z;
            for (var index = 0; index < portals.Count; index++)
            {
                var rift = portals[index];
                if (!rift.Open || rift.Pair is not { } pair || !state.Visible(rift.Id))
                    continue;
                var extent = Extent(rift.Forward);
                var touching = rift.TouchesBody(center, extent);
                if (riftExits.TryGetValue(id, out var exited) && exited == rift.Id)
                {
                    if (!touching)
                        riftExits.Remove(id);
                    continue;
                }
                var along = float3.Dot(rift.Forward, pose.LinearVelocity);
                var side = along < -.01f ? 1 : along > .01f ? -1 : 0;
                if (side == 0 || side < 0 && rift.RequireFrontEntry)
                    continue;
                var before = float3.Dot(previous - rift.Position, rift.Forward);
                var now = float3.Dot(center - rift.Position, rift.Forward);
                var crossed = before * now < 0 && rift.ContainsPoint(float3.Lerp(previous, center, before / (before - now)));
                if (!crossed && !touching)
                    continue;
                float4x4 map = rift.ToPair;
                float4x4 mapped = float4x4.CreateFromQuaternion(pose.Rotation) * float4x4.CreateTranslation(pose.Position) * map;
                if (!float4x4.Decompose(mapped, out _, out floatQuat rotation, out float3 position))
                    continue;
                float3 velocity = float3.TransformNormal(pose.LinearVelocity, map);
                float3 n = pair.Forward * (rift.TwoSided ? side : 1);
                float3 exitCenter = position + float3.Transform(body.LocalCenter, rotation);
                // Rigid mapping: the extent along the entry normal equals the extent along the exit normal.
                var clearance = extent + rift.ExitOffset + rift.ExitExtraNudge;
                var push = Math.Max(0, clearance - float3.Dot(n, exitCenter - pair.Position));
                position += n * push;
                var inward = float3.Dot(velocity, n);
                if (inward < 0)
                    velocity -= n * inward;
                world.SetBodyPose(id, position, rotation);
                world.SetBodyLinearVelocity(id, velocity);
                riftCenters[id] = exitCenter + n * push;
                riftExits[id] = pair.Id;
                RiftTransfers++;
                break;
            }
        }
    }
    internal void PushFromPlayer(uint id, float3 playerVelocity, float3 contactPoint, float deltaTime)
    {
        if (!dynamicOwners.ContainsKey(id))
            return;
        // Push along walking intent, not toward the body's origin (a door's origin is its hinge).
        float3 direction = playerVelocity;
        direction.Y = 0;
        if (direction.LengthSquared() < 1e-8f)
            return;
        direction = float3.Normalize(direction);
        var speed = Math.Max(0, float3.Dot(playerVelocity, direction));
        if (speed <= 0)
            return;
        var impulse = Math.Clamp(speed * 80 * deltaTime, 0, 8f);
        world.ApplyImpulseAtPoint(id, direction * impulse, contactPoint);
    }
    internal void ApplyExplosionImpulse(float3 origin, float radius, float force, float minDistance)
    {
        if (radius <= 0 || force <= 0)
            return;
        foreach (var (id, entity) in dynamicOwners)
        {
            if (disabled.Contains(entity))
                continue;
            var body = bodies[entity];
            var pose = world.GetBodyState(id);
            var bodyPosition = pose.Position + float3.Transform(body.LocalCenter, pose.Rotation);
            float3 offset = bodyPosition - origin;
            var distance = offset.Length();
            if (distance <= 1e-5f)
                continue;
            var direction = offset / distance;
            var local = LocalRay(body, origin, direction);
            var surfaceDistance = distance;
            body.Rays.Cast(local.Origin, local.Direction, ref surfaceDistance);
            var point = origin + direction * surfaceDistance;
            distance = surfaceDistance;
            if (distance >= radius || !(world.HasSight(origin, point, entity) || world.HasSight(origin, pose.Position, entity))) continue;
            var falloff = distance <= minDistance ? 1 : 1 - (distance - minDistance) / Math.Max(.001f, radius - minDistance);
            var impulse = direction * (Math.Clamp(falloff, 0, 1) * force);
            world.ApplyImpulseAtPoint(id, impulse, point);
        }
    }
    private (float3 Origin, float3 Direction, floatQuat Rotation) LocalRay(RuntimeBody body, float3 origin, float3 direction)
    {
        var state = world.GetBodyState(body.Id);
        var inverse = floatQuat.Conjugate(state.Rotation);
        return (float3.Transform(origin - state.Position, inverse), float3.Transform(direction, inverse), state.Rotation);
    }
    public void Dispose()
    {
        foreach (var joint in joints) joint.Dispose();
        joints.Clear();
        playerDoors.Clear();
        foreach (var body in bodies.Values)
            world.DestroyBody(body.Id);
        bodies.Clear();
        orderedBodies.Clear();
        bodyOrder.Clear();
        queryCandidates.Clear();
        pendingRigidbodies.Clear();
        dynamicOwners.Clear();
        riftCenters.Clear();
        riftExits.Clear();
        disabled.Clear();
    }
}
