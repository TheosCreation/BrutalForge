using Brutal.Numerics;
using Brutal.JoltApi;

namespace BrutalForge.Runtime.Physics;

// Owns the native simulation and character query resources. Games own their bodies and behaviours.
/// <summary>Jolt World.</summary>
/// <remarks>Full reference: <seealso href="https://deviousdevs.co.nz/brutalforge/docs/api/BrutalForge.Runtime.Physics.JoltWorld.html">Open in Script Reference</seealso>.</remarks>
public partial class JoltWorld : IPhysicsWorld3D, IPhysicsWorld3DBodies, IPhysicsWorld3DQueries, IPhysicsWorld3DCharacters, IPhysicsWorld3DJoints, IPhysicsWorld3DVehicles
{
    private GroupFilterTable? hingeCollisionFilter;
    public IDisposable CreateHinge(PhysicsHingeDefinition3D definition)
    {
        using var settings = HingeConstraintSettings.Create();
        settings.SetPoint1(definition.Anchor);
        settings.SetPoint2(definition.Anchor);
        settings.SetHingeAxis1(definition.Axis);
        settings.SetHingeAxis2(definition.Axis);
        var normal = float3.Normalize(float3.Cross(definition.Axis, Math.Abs(definition.Axis.Y) < .9f ? float3.UnitY : float3.UnitX));
        settings.SetNormalAxis1(normal);
        settings.SetNormalAxis2(normal);
        if (definition.UseLimits)
        {
            settings.SetLimitsMin(definition.MinimumAngle);
            settings.SetLimitsMax(definition.MaximumAngle);
        }
        var moving = System.GetBodyLockInterfaceNoLock().TryGetBody((uint)definition.Body.Value);
        var connected = definition.ConnectedBody == default ? Body.GetFixedToWorld()
            : System.GetBodyLockInterfaceNoLock().TryGetBody((uint)definition.ConnectedBody.Value);
        if (definition.ConnectedBody != default)
        {
            if (hingeCollisionFilter == null)
            {
                var filter = GroupFilterTable.Create(2);
                filter.DisableCollision(0, 1);
                hingeCollisionFilter = filter;
            }
            using var frameGroup = CollisionGroup.Create(hingeCollisionFilter.Value, (uint)definition.ConnectedBody.Value, 0);
            using var leafGroup = CollisionGroup.Create(hingeCollisionFilter.Value, (uint)definition.ConnectedBody.Value, 1);
            Bodies.SetCollisionGroup((uint)definition.ConnectedBody.Value, frameGroup);
            Bodies.SetCollisionGroup((uint)definition.Body.Value, leafGroup);
        }
        var hinge = HingeConstraint.Create(connected, moving, settings);
        if (definition.UseSpring)
        {
            var motor = hinge.GetMotorSettings();
            using var spring = motor.GetSpringSettings();
            spring.SetFrequency(definition.SpringFrequency);
            spring.SetDamping(definition.SpringDamping);
            motor.SetSpringSettings(spring);
            hinge.SetTargetAngle(definition.TargetAngle);
            hinge.SetMotorState(MotorState.Position);
        }
        System.AddConstraint(hinge);
        return new PhysicsLease(() => { if (!disposed) System.RemoveConstraint(hinge); hinge.Dispose(); });
    }
    private sealed class PhysicsLease(Action release) : IDisposable
    {
        private Action? release = release;
        public void Dispose() => Interlocked.Exchange(ref release, null)?.Invoke();
    }
    private readonly record struct BodyPair(uint Body1, uint Body2);
    private readonly record struct SubShapePair(uint Shape1, uint Shape2);
    private readonly record struct ContactSnapshot(float3 Point, float3 Normal, float PenetrationDepth);
    public readonly PhysicsSystem System;
    public readonly TempAllocatorImpl Allocator;
    public readonly BodyInterface Bodies;
    public readonly DefaultBroadPhaseLayerFilter CharacterBroadPhase;
    public readonly DefaultObjectLayerFilter CharacterLayers;
    public readonly DefaultObjectLayerFilter QueryLayers;
    public readonly DefaultBroadPhaseLayerFilter QueryBroadPhase;
    public readonly DefaultObjectLayerFilter TriggerLayers;
    public readonly DefaultBroadPhaseLayerFilter TriggerBroadPhase;
    public readonly RayCastSettings QueryRaySettings;
    public readonly BodyFilter AllBodies;
    public readonly ShapeFilter AllShapes;
    public readonly CharacterVsCharacterCollisionSimple CharacterContacts;
    private readonly BroadPhaseLayerInterfaceTable broadPhase;
    private readonly ObjectLayerPairFilterTable layerPairs;
    private readonly ObjectLayerPairFilterTable queryLayerPairs;
    // Queries see bodies by category only; their layer masks filter results afterwards.
    private readonly ObjectVsBroadPhaseLayerFilterTable queryBroadPhaseFilter;
    private readonly DefaultObjectLayerFilter overlapLayers;
    private readonly DefaultBroadPhaseLayerFilter overlapBroadPhase;
    private readonly PhysicsLayerSettings layerSettings;
    private readonly Dictionary<int, (DefaultBroadPhaseLayerFilter BroadPhase, DefaultObjectLayerFilter Layers)> characterFilters = [];
    private readonly ObjectVsBroadPhaseLayerFilterTable broadPhaseFilter;
    private readonly JobSystemThreadPool jobs;
    private readonly ContactEventListener contactListener;
    private readonly Dictionary<uint, bool> contactBodies = [];
    private readonly Dictionary<BodyPair, HashSet<SubShapePair>> activeContacts = [];
    private readonly Dictionary<BodyPair, ContactSnapshot> contactSnapshots = [];
    private readonly Dictionary<BodyPair, List<ContactEvent>> contactsByBody = [];
    private readonly ContactEvent[] contactBuffer = new ContactEvent[1024];
    private readonly Stack<List<ContactEvent>> contactLists = [];
    private readonly Dictionary<PhysicsCharacterId3D, NeutralCharacter> neutralCharacters = [];
    private readonly Dictionary<uint, (PhysicsMotionType3D MotionType, PhysicsShapeDefinition3D Shape, bool QueryOnly)> neutralBodies = [];
    private readonly float3 worldGravity;
    private Action<PhysicsWorldContact3D>? backendContactChanged;
    private ulong nextNeutralCharacterId;
    private bool disposed;

    private sealed class NeutralCharacter(CharacterVirtual character, PhysicsCharacterSettings3D settings)
    {
        public readonly CharacterVirtual Character = character;
        public readonly NeutralCharacterContactListener ContactListener = new();
        public PhysicsCharacterSettings3D Settings = settings;
    }

    private sealed class NeutralCharacterContactListener : ManagedCharacterContactListener
    {
        private readonly Dictionary<uint, HashSet<uint>> touching = [];
        // Whether the latest contact with each (body, sub-shape) touched a face rather than an edge or a corner.
        private readonly Dictionary<(uint Body, uint SubShape), bool> faceContacts = [];
        public Action<uint, PhysicsContactPhase, float3, float3, float>? Changed;

        protected override bool OnContactValidate(CharacterVirtual character, in CharacterContact contact) => !GhostEdge(character, contact);

        protected override void OnContactAdded(CharacterVirtual character, in CharacterContact contact, ref CharacterContactSettings settings)
        {
            RememberFace(contact);
            if (!touching.TryGetValue(contact.BodyB, out var shapes))
                touching[contact.BodyB] = shapes = [];
            var phase = shapes.Count == 0 ? PhysicsContactPhase.Enter : PhysicsContactPhase.Stay;
            shapes.Add(contact.SubShapeIDB);
            Changed?.Invoke(contact.BodyB, phase, V(contact.Position), V(contact.ContactNormal), Math.Max(0, -contact.Distance));
        }

        protected override void OnContactPersisted(CharacterVirtual character, in CharacterContact contact, ref CharacterContactSettings settings)
        {
            RememberFace(contact);
            Changed?.Invoke(contact.BodyB, PhysicsContactPhase.Stay, V(contact.Position), V(contact.ContactNormal), Math.Max(0, -contact.Distance));
        }

        private void RememberFace(in CharacterContact contact)
            => faceContacts[(contact.BodyB, contact.SubShapeIDB)] = Dot(V(contact.SurfaceNormal), V(contact.ContactNormal)) > .999f;

        /// <summary>
        /// A ghost edge: a contact lying in the plane of the walkable ground the character stands on, away from where it
        /// stands. That is the edge of a separate body meeting the ground flush: a stair slope's top edge against the
        /// floor's front edge, or a seam between floor pieces. Jolt's internal edge removal only works within one body,
        /// so such an edge tilts the contact normal back at the character (the floor's edge reads as a wall at the top
        /// of a slope, and the slope's edge as a bump at the top of the floor). Anything real rises above the ground plane
        /// and still counts; the edge itself counts again once the character stands on it. Only standing on a face gives a
        /// ground plane: rounding an edge, the ground normal tilts with the character and says nothing about the surfaces.
        /// </summary>
        private bool GhostEdge(CharacterVirtual character, in CharacterContact contact)
        {
            // The ground body's own features are handled by its internal edge removal; a ghost edge is another body's.
            if (contact.IsSensorB || character.GetGroundState() != CharacterBase.GroundState.OnGround || contact.BodyB == character.GetGroundBodyID())
                return false;
            if (!faceContacts.TryGetValue((character.GetGroundBodyID(), character.GetGroundSubShapeID()), out var onFace) || !onFace)
                return false;
            float3 up = V(character.GetUp());
            float3 groundNormal = V(character.GetGroundNormal());
            if (Dot(groundNormal, up) < character.GetCosMaxSlopeAngle())
                return false;
            float3 offset = V(contact.Position) - V(character.GetGroundPosition());
            var aboveGround = Dot(offset, groundNormal);
            if (Math.Abs(aboveGround) >= .02f)
                return false;
            float3 along = offset - groundNormal * aboveGround;
            return Dot(along, along) > .05f * .05f && Dot(V(contact.ContactNormal), groundNormal) < .999f;
        }

        protected override void OnContactRemoved(CharacterVirtual character, uint bodyId, uint subShapeId)
        {
            faceContacts.Remove((bodyId, subShapeId));
            if (!touching.TryGetValue(bodyId, out var shapes))
                return;
            shapes.Remove(subShapeId);
            if (shapes.Count > 0)
                return;
            touching.Remove(bodyId);
            Changed?.Invoke(bodyId, PhysicsContactPhase.Exit, float3.Zero, float3.Zero, 0);
        }
    }
    /// <summary>
    /// Every body except sensors. <c>RefreshContacts</c> stores the contacts it finds as already active; an active sensor
    /// contact then skips Jolt's sensor handling (report and discard) and blocks the character like a wall. A character
    /// teleported into a trigger volume could not move deeper into it. Refreshing without sensors lets the next update find
    /// them as new contacts: reported (trigger events still fire) and never solved.
    /// </summary>
    private sealed class NonSensorBodies : ManagedBodyFilter
    {
        protected override bool ShouldCollideLocked(Body body) => !body.IsSensor();
    }
    private readonly NonSensorBodies nonSensorBodies = new();
    /// <summary>Body categories. A Jolt object layer is <c>category * 32 + physics layer</c>; see <see cref="ObjectLayer"/>.</summary>
    public const ushort StaticLayer = 0, MovingLayer = 1, QueryLayer = 2, TriggerLayer = 3;
    private const int Categories = 4, ObjectLayers = Categories * PhysicsLayerSettings.Count;
    /// <summary>Jolt object layer for a body category and a project physics layer.</summary>
    public static ushort ObjectLayer(ushort category, int layer) => (ushort)(category * PhysicsLayerSettings.Count + PhysicsLayerSettings.Clamp(layer));
    private static bool CategoriesCollide(int a, int b) => (Math.Min(a, b), Math.Max(a, b)) is
        (StaticLayer, MovingLayer) or (MovingLayer, MovingLayer) or (QueryLayer, QueryLayer)
        or (StaticLayer, TriggerLayer) or (MovingLayer, TriggerLayer) or (QueryLayer, TriggerLayer);
    public event Action<PhysicsContact>? ContactChanged;
    public event Action<PhysicsCharacterContact3D>? CharacterContactChanged;
    public PhysicsBackend3D Backend => PhysicsBackend3D.Jolt;
    public PhysicsWorldCapabilities3D Capabilities => PhysicsBackends.Capabilities(Backend);
    event Action<PhysicsWorldContact3D>? IPhysicsWorld3D.ContactChanged
    {
        add => backendContactChanged += value;
        remove => backendContactChanged -= value;
    }
    public uint DroppedContactEvents => contactListener.Dropped;

    public JoltWorld(float3 gravity)
    {
        worldGravity = gravity;
        Jolt.RegisterDefaultAllocator();
        Factory.Instance = Factory.Create();
        Jolt.RegisterTypes();
        Allocator = TempAllocatorImpl.Create(32 * 1024 * 1024);
        jobs = JobSystemThreadPool.Create(2048, 8, Math.Clamp(Environment.ProcessorCount - 1, 1, 8));
        layerSettings = PhysicsLayerSettings.Current.Clone();
        broadPhase = BroadPhaseLayerInterfaceTable.Create(ObjectLayers, 2);
        layerPairs = ObjectLayerPairFilterTable.Create(ObjectLayers);
        queryLayerPairs = ObjectLayerPairFilterTable.Create(ObjectLayers);
        for (var a = 0; a < ObjectLayers; a++)
        {
            broadPhase.MapObjectToBroadPhaseLayer((ushort)a, (byte)(a / PhysicsLayerSettings.Count == StaticLayer ? 0 : 1));
            for (var b = a; b < ObjectLayers; b++)
            {
                if (!CategoriesCollide(a / PhysicsLayerSettings.Count, b / PhysicsLayerSettings.Count))
                    continue;
                // Query bodies are visible to queries but never collide with simulation bodies.
                queryLayerPairs.EnableCollision((ushort)a, (ushort)b);
                if (layerSettings.Collides(a % PhysicsLayerSettings.Count, b % PhysicsLayerSettings.Count))
                    layerPairs.EnableCollision((ushort)a, (ushort)b);
            }
        }
        broadPhaseFilter = ObjectVsBroadPhaseLayerFilterTable.Create(broadPhase, numBroadPhaseLayers: 2, layerPairs, numObjectLayers: ObjectLayers);
        queryBroadPhaseFilter = ObjectVsBroadPhaseLayerFilterTable.Create(broadPhase, numBroadPhaseLayers: 2, queryLayerPairs, numObjectLayers: ObjectLayers);
        System = PhysicsSystem.Create();
        System.Init(16384, 0, 65536, 20480, broadPhase, broadPhaseFilter, layerPairs);
        System.SetGravity(B(gravity));
        contactListener = new ContactEventListener(65536, ContactEventMask.All);
        System.SetContactListener(contactListener.Handle);
        Bodies = System.GetBodyInterface(); // Borrowed from System.
        (CharacterBroadPhase, CharacterLayers) = CharacterFilters(PhysicsLayerSettings.Default);
        QueryLayers = DefaultObjectLayerFilter.Create(queryLayerPairs, ObjectLayer(QueryLayer, 0));
        QueryBroadPhase = DefaultBroadPhaseLayerFilter.Create(queryBroadPhaseFilter, ObjectLayer(QueryLayer, 0));
        TriggerLayers = DefaultObjectLayerFilter.Create(queryLayerPairs, ObjectLayer(TriggerLayer, 0));
        TriggerBroadPhase = DefaultBroadPhaseLayerFilter.Create(queryBroadPhaseFilter, ObjectLayer(TriggerLayer, 0));
        overlapLayers = DefaultObjectLayerFilter.Create(queryLayerPairs, ObjectLayer(MovingLayer, 0));
        overlapBroadPhase = DefaultBroadPhaseLayerFilter.Create(queryBroadPhaseFilter, ObjectLayer(MovingLayer, 0));
        QueryRaySettings = RayCastSettings.Create();
        QueryRaySettings.SetBackFaceModeTriangles(BackFaceMode.CollideWithBackFaces);
        AllBodies = BodyFilter.Create();
        AllShapes = ShapeFilter.Create();
        CharacterContacts = CharacterVsCharacterCollisionSimple.Create();

    }

    public PhysicsBodyId3D CreateBody(PhysicsBodyDefinition3D definition)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        ValidateNeutralShape(definition.Shape);
        ValidateNeutralVector(definition.Position, nameof(definition));
        var motion = definition.MotionType switch
        {
            PhysicsMotionType3D.Static => MotionType.Static,
            PhysicsMotionType3D.Kinematic => MotionType.Kinematic,
            PhysicsMotionType3D.Dynamic => MotionType.Dynamic,
            _ => throw new ArgumentOutOfRangeException(nameof(definition))
        };
        var layer = ObjectLayer(definition.QueryOnly ? QueryLayer : definition.Shape.IsSensor ? TriggerLayer
            : definition.MotionType == PhysicsMotionType3D.Static ? StaticLayer : MovingLayer, definition.Layer);
        uint bodyId;
        switch (definition.Shape.Type)
        {
            case PhysicsShapeType3D.Box:
                {
                    using var settings = BoxShapeSettings.Create(B(definition.Shape.HalfExtents), .01f, default);
                    using var shape = settings.CreateShape();
                    bodyId = CreateNeutralBody(shape, definition, motion, layer);
                    break;
                }
            case PhysicsShapeType3D.Sphere:
                {
                    using var settings = SphereShapeSettings.Create(definition.Shape.Radius, default);
                    using var shape = settings.CreateShape();
                    bodyId = CreateNeutralBody(shape, definition, motion, layer);
                    break;
                }
            case PhysicsShapeType3D.Capsule:
                {
                    using var settings = CapsuleShapeSettings.Create(Math.Max(.001f, definition.Shape.Height * .5f - definition.Shape.Radius), definition.Shape.Radius, default);
                    using var shape = settings.CreateShape();
                    bodyId = CreateNeutralBody(shape, definition, motion, layer);
                    break;
                }
            default:
                throw new ArgumentOutOfRangeException(nameof(definition), "Unknown 3D shape type.");
        }
        neutralBodies.Add(bodyId, (definition.MotionType, definition.Shape, definition.QueryOnly));
        return new(Backend, bodyId);
    }

    public PhysicsBodyId3D[] CreateStaticGeometry3D(IEnumerable<CollisionTriangle> triangles)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        var created = CreateStaticGeometry(triangles);
        foreach (var bodyId in created)
            neutralBodies.Add(bodyId, (PhysicsMotionType3D.Static, new(PhysicsShapeType3D.Box, float3.One, 0, 0), false));
        return created.Select(bodyId => new PhysicsBodyId3D(Backend, bodyId)).ToArray();
    }

    public PhysicsBodyId3D[] CreateKinematicGeometry3D(IEnumerable<CollisionTriangle> triangles, float3 position, floatQuat rotation)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        ArgumentNullException.ThrowIfNull(triangles);
        ValidateNeutralVector(position, nameof(position));
        var created = new List<PhysicsBodyId3D>();
        try
        {
            // One body per physics layer (and per 4096 triangles) so layer filtering follows each triangle's collider.
            foreach (var chunk in triangles.GroupBy(triangle => PhysicsLayerSettings.Clamp(triangle.Layer)).SelectMany(group => group.Chunk(4096)))
            {
                using var settings = StaticCompoundShapeSettings.Create();
                foreach (var triangle in chunk)
                {
                    using var shape = TriangleShapeSettings.Create(B(triangle.A), B(triangle.B), B(triangle.C));
                    settings.AddShape(default, floatQuat.Identity, shape);
                }
                using var compound = settings.CreateShape();
                var definition = new PhysicsBodyDefinition3D(PhysicsMotionType3D.Kinematic, position, rotation, new(PhysicsShapeType3D.Box, float3.One, 0, 0), Layer: chunk[0].Layer);
                var id = CreateNeutralBody(compound, definition, MotionType.Kinematic, ObjectLayer(MovingLayer, chunk[0].Layer));
                neutralBodies.Add(id, (PhysicsMotionType3D.Kinematic, definition.Shape, false));
                created.Add(new(Backend, id));
            }
            return created.ToArray();
        }
        catch
        {
            foreach (var body in created)
                DestroyBody(body);
            throw;
        }
    }

    public PhysicsBodyId3D CreateDynamicGeometry3D(IEnumerable<IReadOnlyCollection<float3>> convexHulls, PhysicsDynamicGeometryDefinition3D definition)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        ArgumentNullException.ThrowIfNull(convexHulls);
        ValidateNeutralVector(definition.Position, nameof(definition));
        if (!float.IsFinite(definition.Mass) || definition.Mass <= 0)
            throw new ArgumentOutOfRangeException(nameof(definition));
        using var compoundSettings = StaticCompoundShapeSettings.Create();
        foreach (var points in convexHulls)
        {
            if (points.Count < 4)
                throw new ArgumentException("A dynamic convex hull requires at least four points.", nameof(convexHulls));
            foreach (var point in points)
                ValidateNeutralVector(point, nameof(convexHulls));
            using var hull = ConvexHullShapeSettings.Create(points.ToArray(), .02f, default);
            compoundSettings.AddShape(default, floatQuat.Identity, hull);
        }
        using var compound = compoundSettings.CreateShape();
        using var settings = BodyCreationSettings.Create(compound, B(definition.Position), B(definition.Rotation), MotionType.Dynamic, ObjectLayer(MovingLayer, definition.Layer));
        settings.SetFriction(Math.Max(0, definition.Friction));
        settings.SetLinearDamping(Math.Max(0, definition.LinearDamping));
        settings.SetAngularDamping(Math.Max(0, definition.AngularDamping));
        settings.SetGravityFactor(definition.GravityFactor);
        var mass = settings.GetMassPropertiesOverride();
        mass.SetMass(definition.Mass);
        settings.SetMassPropertiesOverride(mass);
        settings.SetOverrideMassProperties(OverrideMassProperties.CalculateInertia);
        var id = Bodies.CreateAndAddBody(settings, Activation.Activate);
        var shapeDefinition = new PhysicsShapeDefinition3D(PhysicsShapeType3D.Box, float3.One, 0, 0, false, definition.Mass, definition.Friction);
        neutralBodies.Add(id, (PhysicsMotionType3D.Dynamic, shapeDefinition, false));
        return new(Backend, id);
    }

    public PhysicsBodyState3D GetBodyState(PhysicsBodyId3D bodyId)
    {
        var nativeId = NeutralBodyId(bodyId);
        return new(B(Bodies.GetPosition(nativeId)), B(Bodies.GetRotation(nativeId)), B(Bodies.GetLinearVelocity(nativeId)));
    }

    public void SetBodyLinearVelocity(PhysicsBodyId3D bodyId, float3 velocity)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        ValidateNeutralVector(velocity, nameof(velocity));
        Bodies.SetLinearVelocity(NeutralBodyId(bodyId), B(velocity));
    }

    public void SetBodyPose(PhysicsBodyId3D bodyId, float3 position, floatQuat rotation, bool activate = true)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        ValidateNeutralVector(position, nameof(position));
        Bodies.SetPositionAndRotation(NeutralBodyId(bodyId), B(position), B(rotation), activate ? Activation.Activate : Activation.DontActivate);
    }

    public void MoveKinematicBody(PhysicsBodyId3D bodyId, float3 position, floatQuat rotation, float deltaTime)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        ValidateNeutralVector(position, nameof(position));
        if (!float.IsFinite(deltaTime) || deltaTime <= 0)
            throw new ArgumentOutOfRangeException(nameof(deltaTime));
        var id = NeutralBodyId(bodyId);
        if (Bodies.GetMotionType(id) != MotionType.Kinematic)
            throw new InvalidOperationException("Only kinematic bodies can be moved through the kinematic operation.");
        Bodies.MoveKinematic(id, B(position), B(rotation), deltaTime);
    }

    public void SetBodyEnabled(PhysicsBodyId3D bodyId, bool enabled, bool activate = true)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        var id = NeutralBodyId(bodyId);
        if (Bodies.IsAdded(id) == enabled)
            return;
        if (enabled)
            Bodies.AddBody(id, activate ? Activation.Activate : Activation.DontActivate);
        else
            Bodies.RemoveBody(id);
    }

    public void SetBodyShape(PhysicsBodyId3D bodyId, PhysicsShapeDefinition3D shapeDefinition, bool activate = true)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        ValidateNeutralShape(shapeDefinition);
        var id = NeutralBodyId(bodyId);
        using var shape = CreateNeutralShape(shapeDefinition);
        Bodies.SetShape(id, shape, true, activate ? Activation.Activate : Activation.DontActivate);
        var previous = neutralBodies.GetValueOrDefault(id);
        neutralBodies[id] = (previous.MotionType, shapeDefinition, previous.QueryOnly);
    }

    public PhysicsMotionType3D GetBodyMotionType(PhysicsBodyId3D bodyId)
        => Bodies.GetMotionType(NeutralBodyId(bodyId)) switch
        {
            MotionType.Static => PhysicsMotionType3D.Static,
            MotionType.Kinematic => PhysicsMotionType3D.Kinematic,
            MotionType.Dynamic => PhysicsMotionType3D.Dynamic,
            _ => throw new InvalidOperationException("Jolt returned an unknown body motion type.")
        };

    public bool IsSensor(PhysicsBodyId3D bodyId) => Bodies.IsSensor(NeutralBodyId(bodyId));
    public int GetBodyLayer(PhysicsBodyId3D bodyId) => BodyLayer(NeutralBodyId(bodyId));
    private int BodyLayer(uint bodyId) => Bodies.GetObjectLayer(bodyId) % PhysicsLayerSettings.Count;
    private bool InMask(uint bodyId, uint? layerMask) => ((layerMask ?? layerSettings.DefaultQueryMask) & PhysicsLayerSettings.Bit(BodyLayer(bodyId))) != 0;

    /// <summary>Simulation filters for a character on <paramref name="layer"/>: it collides only with layers the matrix allows.</summary>
    private (DefaultBroadPhaseLayerFilter BroadPhase, DefaultObjectLayerFilter Layers) CharacterFilters(int layer)
    {
        layer = PhysicsLayerSettings.Clamp(layer);
        if (!characterFilters.TryGetValue(layer, out var filters))
            characterFilters.Add(layer, filters = (DefaultBroadPhaseLayerFilter.Create(broadPhaseFilter, ObjectLayer(MovingLayer, layer)),
                DefaultObjectLayerFilter.Create(layerPairs, ObjectLayer(MovingLayer, layer))));
        return filters;
    }

    public void ApplyImpulse(PhysicsBodyId3D bodyId, float3 impulse)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        ValidateNeutralVector(impulse, nameof(impulse));
        Bodies.AddImpulse(NeutralBodyId(bodyId), B(impulse));
    }

    public void ApplyImpulseAtPoint(PhysicsBodyId3D bodyId, float3 impulse, float3 point)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        ValidateNeutralVector(impulse, nameof(impulse));
        ValidateNeutralVector(point, nameof(point));
        Bodies.AddImpulse(NeutralBodyId(bodyId), B(impulse), B(point));
    }

    public void DestroyBody(PhysicsBodyId3D bodyId)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        var nativeId = NeutralBodyId(bodyId);
        UnregisterContactBody(nativeId);
        if (Bodies.IsAdded(nativeId))
            Bodies.RemoveBody(nativeId);
        Bodies.DestroyBody(nativeId);
        neutralBodies.Remove(nativeId);
    }

    public bool Raycast(PhysicsRay3D ray, out PhysicsQueryHit3D hit, PhysicsBodyId3D ignoredBody = default, bool includeSensors = true, bool queryOnlyOnly = false, uint? layerMask = null)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        ValidateNeutralVector(ray.Origin, nameof(ray));
        ValidateNeutralVector(ray.Translation, nameof(ray));
        ValidateNeutralIgnoredBody(ignoredBody);
        if (ray.Translation.LengthSquared() <= 1e-12f)
            throw new ArgumentOutOfRangeException(nameof(ray), "A ray translation must have non-zero length.");
        var cast = new RRayCast { Origin = B(ray.Origin), Direction = B(ray.Translation) };
        Span<RayCastResult> results = stackalloc RayCastResult[32];
        uint count;
        while (true)
        {
            System.GetNarrowPhaseQuery().CastRay(cast, QueryRaySettings, results, out count, queryOnlyOnly ? QueryBroadPhase : TriggerBroadPhase, queryOnlyOnly ? QueryLayers : TriggerLayers, AllBodies, AllShapes);
            if (count <= results.Length)
                break;
            results = new RayCastResult[checked((int)count)];
        }
        var found = false;
        hit = default;
        var best = float.MaxValue;
        var approximateNormal = Normalize(-ray.Translation);
        for (var index = 0; index < count; index++)
        {
            var result = results[index];
            if (ignoredBody.Value != 0 && result.BodyID == ignoredBody.Value || !includeSensors && Bodies.IsSensor(result.BodyID) || result.Fraction >= best || !InMask(result.BodyID, layerMask))
                continue;
            best = result.Fraction;
            hit = new(new(Backend, result.BodyID), ray.Origin + ray.Translation * result.Fraction, approximateNormal, result.Fraction);
            found = true;
        }
        return found;
    }

    public PhysicsQueryHit3D[] RaycastAll(PhysicsRay3D ray, PhysicsBodyId3D ignoredBody = default, bool includeSensors = true, bool queryOnlyOnly = false, uint? layerMask = null)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        ValidateNeutralVector(ray.Origin, nameof(ray));
        ValidateNeutralVector(ray.Translation, nameof(ray));
        ValidateNeutralIgnoredBody(ignoredBody);
        if (ray.Translation.LengthSquared() <= 1e-12f)
            throw new ArgumentOutOfRangeException(nameof(ray), "A ray translation must have non-zero length.");
        var cast = new RRayCast { Origin = B(ray.Origin), Direction = B(ray.Translation) };
        Span<RayCastResult> results = stackalloc RayCastResult[32];
        uint count;
        while (true)
        {
            System.GetNarrowPhaseQuery().CastRay(cast, QueryRaySettings, results, out count, queryOnlyOnly ? QueryBroadPhase : TriggerBroadPhase, queryOnlyOnly ? QueryLayers : TriggerLayers, AllBodies, AllShapes);
            if (count <= results.Length)
                break;
            results = new RayCastResult[checked((int)count)];
        }
        if (count == 0)
            return [];
        var normal = Normalize(-ray.Translation);
        var hits = new List<PhysicsQueryHit3D>(checked((int)count));
        for (var index = 0; index < count; index++)
        {
            var result = results[index];
            if (ignoredBody.Value != 0 && result.BodyID == ignoredBody.Value || !includeSensors && Bodies.IsSensor(result.BodyID) || !InMask(result.BodyID, layerMask))
                continue;
            hits.Add(new(new(Backend, result.BodyID), ray.Origin + ray.Translation * result.Fraction, normal, result.Fraction));
        }
        return hits.OrderBy(hit => hit.Fraction).ToArray();
    }

    public bool CapsuleCast(float3 origin, float radius, float height, float3 translation, out PhysicsQueryHit3D hit, PhysicsBodyId3D ignoredBody = default, bool includeSensors = true, bool queryOnlyOnly = false, uint? layerMask = null)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        ValidateNeutralVector(origin, nameof(origin));
        ValidateNeutralVector(translation, nameof(translation));
        ValidateNeutralIgnoredBody(ignoredBody);
        ValidateNeutralCapsule(radius, height);
        if (translation.LengthSquared() <= 1e-12f)
            throw new ArgumentOutOfRangeException(nameof(translation), "A capsule cast translation must have non-zero length.");
        using var capsuleSettings = CapsuleShapeSettings.Create(Math.Max(.001f, height * .5f - radius), radius, default);
        using var shape = capsuleSettings.CreateShape();
        using var castSettings = ShapeCastSettings.Create();
        castSettings.SetBackFaceMode(BackFaceMode.CollideWithBackFaces);
        var extents = new float3(radius, height * .5f, radius);
        var cast = new RShapeCast
        {
            Shape = shape,
            Scale = new float3(1),
            Direction = B(translation),
            CenterOfMassStart = float4x4.CreateTranslation(origin),
            ShapeWorldBounds = new AABox { Min = B(origin - extents), Max = B(origin + extents) }
        };
        Span<ShapeCastResult> results = stackalloc ShapeCastResult[32];
        uint count;
        while (true)
        {
            System.GetNarrowPhaseQuery().CastShape(cast, castSettings, default, results, out count, queryOnlyOnly ? QueryBroadPhase : TriggerBroadPhase, queryOnlyOnly ? QueryLayers : TriggerLayers, AllBodies, AllShapes);
            if (count <= results.Length)
                break;
            results = new ShapeCastResult[checked((int)count)];
        }
        hit = default;
        var found = false;
        var best = float.MaxValue;
        for (var index = 0; index < count; index++)
        {
            var result = results[index];
            if (ignoredBody.Value != 0 && result.BodyID2 == ignoredBody.Value || !includeSensors && Bodies.IsSensor(result.BodyID2) || result.Fraction >= best || !InMask(result.BodyID2, layerMask))
                continue;
            best = result.Fraction;
            hit = new(new(Backend, result.BodyID2), origin + translation * result.Fraction, -Normalize(B(result.PenetrationAxis)), result.Fraction);
            found = true;
        }
        return found;
    }

    public bool SphereCast(float3 origin, float radius, float3 translation, out PhysicsQueryHit3D hit, PhysicsBodyId3D ignoredBody = default, bool includeSensors = true, bool queryOnlyOnly = false, uint? layerMask = null)
    {
        return CapsuleCast(origin, radius, radius * 2, translation, out hit, ignoredBody, includeSensors, queryOnlyOnly, layerMask);
    }

    public PhysicsBodyId3D[] OverlapSphere(float3 center, float radius, bool includeSensors = true, bool queryOnlyOnly = false, uint? layerMask = null)
    {
        Span<PhysicsBodyId3D> buffer = stackalloc PhysicsBodyId3D[32];
        var count = OverlapSphere(center, radius, buffer, includeSensors, queryOnlyOnly, layerMask);
        if (count <= buffer.Length)
            return count == 0 ? [] : buffer[..count].ToArray();
        var hits = new PhysicsBodyId3D[count];
        return hits[..OverlapSphere(center, radius, hits, includeSensors, queryOnlyOnly, layerMask)];
    }

    public int OverlapSphere(float3 center, float radius, Span<PhysicsBodyId3D> destination, bool includeSensors = true, bool queryOnlyOnly = false, uint? layerMask = null)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        ValidateNeutralVector(center, nameof(center));
        if (!float.IsFinite(radius) || radius <= 0)
            throw new ArgumentOutOfRangeException(nameof(radius));
        Span<uint> results = stackalloc uint[32];
        uint count;
        while (true)
        {
            System.GetBroadPhaseQuery().CollideSphere(B(center), radius, results, out count, queryOnlyOnly ? QueryBroadPhase : overlapBroadPhase, queryOnlyOnly ? QueryLayers : overlapLayers);
            if (count <= results.Length)
                break;
            results = new uint[checked((int)count)];
        }
        if (count == 0)
            return 0;
        // Distinct filtered hits: linear checks for the usual handful, a set only for crowded spheres.
        var unique = count > 32 ? new HashSet<uint>() : null;
        Span<uint> kept = count <= 32 ? stackalloc uint[32] : default;
        var found = 0;
        for (var index = 0; index < count; index++)
        {
            var id = results[index];
            if (!includeSensors && Bodies.IsSensor(id) || !InMask(id, layerMask))
                continue;
            if (unique != null ? !unique.Add(id) : kept[..found].Contains(id))
                continue;
            if (unique == null)
                kept[found] = id;
            if (found < destination.Length)
                destination[found] = new PhysicsBodyId3D(Backend, id);
            found++;
        }
        return found;
    }

    public PhysicsCharacterId3D CreateCharacter(PhysicsCharacterSettings3D settings, float3 position)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        ValidateNeutralCapsule(settings.Radius, settings.Height);
        ValidateNeutralVector(position, nameof(position));
        using var shapeSettings = CapsuleShapeSettings.Create(Math.Max(.001f, settings.Height * .5f - settings.Radius), settings.Radius, default);
        using var shape = shapeSettings.CreateShape();
        using var characterSettings = CharacterVirtualSettings.Create();
        characterSettings.SetShape(shape);
        characterSettings.SetMaxSlopeAngle(settings.MaximumSlopeAngle);
        characterSettings.SetEnhancedInternalEdgeRemoval(true);
        characterSettings.SetMass(65);
        characterSettings.SetMaxStrength(600);
        var character = CharacterVirtual.Create(characterSettings, B(position), floatQuat.Identity, System);
        CharacterContacts.Add(character);
        character.SetCharacterVsCharacterCollision((CharacterVsCharacterCollision)CharacterContacts);
        var id = new PhysicsCharacterId3D(Backend, checked(++nextNeutralCharacterId));
        var record = new NeutralCharacter(character, settings);
        record.ContactListener.Changed = (bodyId, phase, point, normal, depth) => CharacterContactChanged?.Invoke(new(id, new(Backend, bodyId), phase, Bodies.IsSensor(bodyId), point, normal, depth));
        character.SetListener(record.ContactListener);
        neutralCharacters.Add(id, record);
        return id;
    }

    public PhysicsCharacterState3D GetCharacterState(PhysicsCharacterId3D characterId)
    {
        var record = NeutralCharacterFor(characterId);
        var character = record.Character;
        var state = OnSupportingGround(record, float3.UnitY);
        return new(B(character.GetPosition()), B(character.GetLinearVelocity()), state, B(character.GetGroundNormal()), default, B(character.GetGroundVelocity()));
    }

    /// <summary>
    /// Jolt's OnGround, limited to contacts under the capsule's bottom hemisphere. Pushing into a wall built from stacked or
    /// adjacent pieces touches the hidden top edge of a lower piece with the capsule's side; internal edge removal then
    /// reports that face's upward normal, which would let the player stand on the wall in mid-air.
    /// </summary>
    private static bool OnSupportingGround(NeutralCharacter record, float3 up)
    {
        var character = record.Character;
        if (character.GetGroundState() != CharacterBase.GroundState.OnGround)
            return false;
        // The contact's real direction (from the contact point to the bottom sphere's centre) must itself be a walkable
        // slope; the reported normal is not enough, because edge contacts report the hidden face's normal.
        var bottomSphere = B(character.GetPosition()) - up * Math.Max(0, record.Settings.Height * .5f - record.Settings.Radius);
        var towardsCentre = bottomSphere - B(character.GetGroundPosition());
        var length = MathF.Sqrt(Dot(towardsCentre, towardsCentre));
        if (length < record.Settings.Radius * .1f)
            return true; // Deeply embedded: no reliable direction, trust Jolt.
        // Contact points are not exactly on the sphere (padding, convex radius), so a contact also counts when the reported
        // normal agrees with its real direction: a true surface contact. Edge artifacts disagree sharply (an upward face
        // normal for a sideways contact).
        var direction = towardsCentre / length;
        var walkable = character.GetCosMaxSlopeAngle() - .05f;
        var normal = B(character.GetGroundNormal());
        return Dot(direction, up) >= walkable || Dot(direction, normal) >= .9f && Dot(normal, up) >= walkable;
    }

    public void SetCharacterVelocity(PhysicsCharacterId3D characterId, float3 velocity)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        ValidateNeutralVector(velocity, nameof(velocity));
        NeutralCharacterFor(characterId).Character.SetLinearVelocity(B(velocity));
    }

    public PhysicsCharacterState3D MoveCharacter(PhysicsCharacterId3D characterId, float3 desiredVelocity, float deltaTime)
    {
        var record = NeutralCharacterFor(characterId);
        return MoveCharacter(characterId, desiredVelocity, deltaTime, worldGravity, record.Settings.StepHeight, record.Settings.GroundSnapDistance);
    }

    public PhysicsCharacterState3D MoveCharacter(PhysicsCharacterId3D characterId, float3 desiredVelocity, float deltaTime, float3 gravity, float stepHeight, float groundSnapDistance, bool integrateGravity = true)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (!float.IsFinite(deltaTime) || deltaTime <= 0)
            throw new ArgumentOutOfRangeException(nameof(deltaTime));
        ValidateNeutralVector(desiredVelocity, nameof(desiredVelocity));
        ValidateNeutralVector(gravity, nameof(gravity));
        if (!float.IsFinite(stepHeight) || stepHeight < 0 || !float.IsFinite(groundSnapDistance) || groundSnapDistance < 0)
            throw new ArgumentOutOfRangeException(nameof(stepHeight));
        var record = NeutralCharacterFor(characterId);
        var character = record.Character;
        var up = gravity.LengthSquared() > 1e-12f ? -Normalize(gravity) : float3.UnitY;
        if (integrateGravity)
        {
            var vertical = Dot(B(character.GetLinearVelocity()), up);
            var desiredVertical = Dot(desiredVelocity, up);
            var grounded = OnSupportingGround(record, up);
            if (grounded && desiredVertical <= 0)
                vertical = 0;
            else if (desiredVertical > 0)
                vertical = desiredVertical;
            else
                vertical += Dot(gravity, up) * deltaTime;
            character.SetLinearVelocity(B(desiredVelocity - up * desiredVertical + up * vertical));
        }
        else
            character.SetLinearVelocity(B(desiredVelocity));
        var update = new CharacterVirtual.ExtendedUpdateSettings
        {
            StickToFloorStepDown = -up * groundSnapDistance,
            WalkStairsStepUp = up * stepHeight,
            WalkStairsMinStepForward = .02f,
            // After stepping up, the rounded capsule bottom must clear the step's corner or the floor reads
            // as too steep and the step is rejected. Jolt's .15 default suits a ~.3 radius; scale with ours.
            WalkStairsStepForwardTest = Math.Max(.15f, record.Settings.Radius * .6f),
            WalkStairsCosAngleForwardContact = MathF.Cos(record.Settings.StairSlopeAngle)
        };
        var filters = CharacterFilters(record.Settings.Layer);
        var supportedBefore = character.IsSupported();
        character.ExtendedUpdate(deltaTime, B(gravity), update, filters.BroadPhase, filters.Layers, AllBodies, AllShapes, Allocator);
        // ExtendedUpdate only sticks to the floor once the character has left the ground, and only if it did not move up.
        // Within the predictive contact distance Jolt still counts it as grounded, so a character rounding the top of a
        // slope, or walking down one fast, would hover a few centimetres up; and a character walking up a slope (moving up)
        // that passes its top ends the step in the air. A supported character asking to keep to the ground (a snap
        // distance) is put back onto the floor in both cases. A jump asks for no snap.
        var onGround = character.GetGroundState() == CharacterBase.GroundState.OnGround;
        if (groundSnapDistance > 0 && supportedBefore && (onGround ? Dot(desiredVelocity, up) <= 1e-4f : !character.IsSupported()))
            character.StickToFloor(B(-up * groundSnapDistance), filters.BroadPhase, filters.Layers, AllBodies, AllShapes, Allocator);
        return GetCharacterState(characterId);
    }

    public void SetCharacterPosition(PhysicsCharacterId3D characterId, float3 position, bool refreshContacts = true)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        ValidateNeutralVector(position, nameof(position));
        var record = NeutralCharacterFor(characterId);
        var character = record.Character;
        character.SetPosition(B(position));
        var filters = CharacterFilters(record.Settings.Layer);
        if (refreshContacts)
            character.RefreshContacts(filters.BroadPhase, filters.Layers, nonSensorBodies.Handle, AllShapes, Allocator);
    }

    public bool SetCharacterShape(PhysicsCharacterId3D characterId, float radius, float height, float minimumPenetrationDepth = .02f)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        ValidateNeutralCapsule(radius, height);
        if (!float.IsFinite(minimumPenetrationDepth) || minimumPenetrationDepth < 0)
            throw new ArgumentOutOfRangeException(nameof(minimumPenetrationDepth));
        var record = NeutralCharacterFor(characterId);
        using var settings = CapsuleShapeSettings.Create(Math.Max(.001f, height * .5f - radius), radius, default);
        using var shape = settings.CreateShape();
        var filters = CharacterFilters(record.Settings.Layer);
        // Resizing refreshes contacts like teleporting does. Let the next update report and discard sensor contacts.
        if (!record.Character.SetShape(shape, minimumPenetrationDepth, filters.BroadPhase, filters.Layers, nonSensorBodies.Handle, AllShapes, Allocator))
            return false;
        record.Settings = record.Settings with
        {
            Radius = radius,
            Height = height
        };
        return true;
    }

    public void DestroyCharacter(PhysicsCharacterId3D characterId)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        var record = NeutralCharacterFor(characterId);
        neutralCharacters.Remove(characterId);
        CharacterContacts.Remove(record.Character);
        record.ContactListener.Dispose();
        record.Character.Dispose();
    }

    private uint CreateNeutralBody(Shape shape, PhysicsBodyDefinition3D definition, MotionType motion, ushort layer)
    {
        using var settings = BodyCreationSettings.Create(shape, B(definition.Position), B(definition.Rotation), motion, layer);
        settings.SetIsSensor(definition.Shape.IsSensor || definition.QueryOnly);
        if (motion == MotionType.Kinematic && definition.Shape.IsSensor)
            settings.SetCollideKinematicVsNonDynamic(true);
        return Bodies.CreateAndAddBody(settings, motion == MotionType.Dynamic || motion == MotionType.Kinematic && definition.Shape.IsSensor
            ? Activation.Activate : Activation.DontActivate);
    }

    private static Shape CreateNeutralShape(PhysicsShapeDefinition3D definition)
    {
        switch (definition.Type)
        {
            case PhysicsShapeType3D.Box:
                {
                    using var settings = BoxShapeSettings.Create(B(definition.HalfExtents), .01f, default);
                    return settings.CreateShape();
                }
            case PhysicsShapeType3D.Sphere:
                {
                    using var settings = SphereShapeSettings.Create(definition.Radius, default);
                    return settings.CreateShape();
                }
            case PhysicsShapeType3D.Capsule:
                {
                    using var settings = CapsuleShapeSettings.Create(Math.Max(.001f, definition.Height * .5f - definition.Radius), definition.Radius, default);
                    return settings.CreateShape();
                }
            default:
                throw new ArgumentOutOfRangeException(nameof(definition));
        }
    }

    private uint NeutralBodyId(PhysicsBodyId3D bodyId)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (bodyId.Backend != Backend)
            throw new ArgumentException("The body ID belongs to a different 3D physics backend.", nameof(bodyId));
        if (bodyId.Value > uint.MaxValue)
            throw new ArgumentException("The body ID is not valid in this Jolt world.", nameof(bodyId));
        var id = (uint)bodyId.Value;
        if (!neutralBodies.ContainsKey(id) && !Bodies.IsAdded(id))
            throw new ArgumentException("The body ID is not valid in this Jolt world.", nameof(bodyId));
        return id;
    }

    private void ValidateNeutralIgnoredBody(PhysicsBodyId3D bodyId)
    {
        if (bodyId.Value != 0)
            NeutralBodyId(bodyId);
    }

    private NeutralCharacter NeutralCharacterFor(PhysicsCharacterId3D characterId)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (characterId.Backend != Backend)
            throw new ArgumentException("The character ID belongs to a different 3D physics backend.", nameof(characterId));
        if (!neutralCharacters.TryGetValue(characterId, out var record))
            throw new ArgumentException("The character ID is not valid in this Jolt world.", nameof(characterId));
        return record;
    }

    private static void ValidateNeutralShape(PhysicsShapeDefinition3D shape)
    {
        if (!float.IsFinite(shape.Density) || shape.Density < 0 || !float.IsFinite(shape.Friction) || shape.Friction < 0 || !float.IsFinite(shape.Restitution) || shape.Restitution < 0)
            throw new ArgumentOutOfRangeException(nameof(shape), "Shape material values must be finite and non-negative.");
        switch (shape.Type)
        {
            case PhysicsShapeType3D.Box:
                ValidateNeutralVector(shape.HalfExtents, nameof(shape));
                if (shape.HalfExtents.X <= 0 || shape.HalfExtents.Y <= 0 || shape.HalfExtents.Z <= 0)
                    throw new ArgumentOutOfRangeException(nameof(shape), "Box half-extents must be positive.");
                break;
            case PhysicsShapeType3D.Sphere:
                if (!float.IsFinite(shape.Radius) || shape.Radius <= 0)
                    throw new ArgumentOutOfRangeException(nameof(shape), "Sphere radius must be positive.");
                break;
            case PhysicsShapeType3D.Capsule:
                ValidateNeutralCapsule(shape.Radius, shape.Height);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(shape), "Unknown 3D shape type.");
        }
    }

    private static void ValidateNeutralCapsule(float radius, float height)
    {
        if (!float.IsFinite(radius) || radius <= 0 || !float.IsFinite(height) || height < radius * 2)
            throw new ArgumentOutOfRangeException(nameof(height), "A capsule must have positive radius and height at least twice its radius.");
    }

    private static void ValidateNeutralVector(float3 value, string parameterName)
    {
        if (!float.IsFinite(value.X) || !float.IsFinite(value.Y) || !float.IsFinite(value.Z))
            throw new ArgumentOutOfRangeException(parameterName, "Physics vectors must be finite.");
    }

    private static float Dot(float3 first, float3 second) => first.X * second.X + first.Y * second.Y + first.Z * second.Z;
    private static float3 Normalize(float3 value)
    {
        var length = MathF.Sqrt(value.LengthSquared());
        return length > 1e-6f ? value / length : float3.Zero;
    }
    // Bodies are returned to the caller, which removes/destroys them when unloading its scene.
    public uint[] CreateStaticGeometry(IEnumerable<CollisionTriangle> triangles)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        var created = new List<uint>();
        try
        {
            // One body per physics layer (and per 4096 triangles) so layer filtering follows each triangle's collider.
            foreach (var chunk in triangles.GroupBy(triangle => PhysicsLayerSettings.Clamp(triangle.Layer)).SelectMany(group => group.Chunk(4096)))
            {
                using var settings = StaticCompoundShapeSettings.Create();
                foreach (var triangle in chunk)
                {
                    using var shape = TriangleShapeSettings.Create(B(triangle.A), B(triangle.B), B(triangle.C));
                    settings.AddShape(default, floatQuat.Identity, shape);
                }
                using var compound = settings.CreateShape();
                using var body = BodyCreationSettings.Create(compound, default, floatQuat.Identity, MotionType.Static, ObjectLayer(StaticLayer, chunk[0].Layer));
                created.Add(Bodies.CreateAndAddBody(body, Activation.DontActivate));
            }
            return created.ToArray();
        }
        catch
        {
            foreach (var id in created)
            {
                Bodies.RemoveBody(id);
                Bodies.DestroyBody(id);
            }
            throw;
        }
    }
    public uint CreateStaticSensorSphere(float3 position, float radius)
        => CreateStaticSphere(position, radius, true);
    public uint CreateStaticSphere(float3 position, float radius, bool sensor = false)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (!float.IsFinite(radius) || radius <= 0)
            throw new ArgumentOutOfRangeException(nameof(radius));
        using var shapeSettings = SphereShapeSettings.Create(radius, default);
        using var shape = shapeSettings.CreateShape();
        using var body = BodyCreationSettings.Create(shape, B(position), floatQuat.Identity, MotionType.Static, StaticLayer);
        body.SetIsSensor(sensor);
        return Bodies.CreateAndAddBody(body, Activation.DontActivate);
    }
    public uint CreateStaticSensorBox(float3 position, float3 half, floatQuat rotation)
        => CreateStaticBox(position, half, rotation, true);
    public uint CreateQueryBox(float3 position, float3 half)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (!float.IsFinite(half.LengthSquared()) || half.X <= 0 || half.Y <= 0 || half.Z <= 0)
            throw new ArgumentOutOfRangeException(nameof(half));
        using var settings = BoxShapeSettings.Create(B(half), 0, default);
        using var shape = settings.CreateShape();
        using var body = BodyCreationSettings.Create(shape, B(position), floatQuat.Identity, MotionType.Static, QueryLayer);
        body.SetIsSensor(true);
        return Bodies.CreateAndAddBody(body, Activation.DontActivate);
    }
    public uint CreateStaticBox(float3 position, float3 half, floatQuat rotation, bool sensor = false)
    {
        if (!float.IsFinite(half.LengthSquared()) || half.X <= 0 || half.Y <= 0 || half.Z <= 0)
            throw new ArgumentOutOfRangeException(nameof(half));
        using var settings = BoxShapeSettings.Create(B(half), .01f, default);
        using var shape = settings.CreateShape();
        using var body = BodyCreationSettings.Create(shape, B(position), new floatQuat(rotation.X, rotation.Y, rotation.Z, rotation.W), MotionType.Static, StaticLayer);
        body.SetIsSensor(sensor);
        return Bodies.CreateAndAddBody(body, Activation.DontActivate);
    }
    public uint CreateStaticSensorCapsule(float3 position, float radius, float height, floatQuat rotation, int axis = 1)
        => CreateStaticCapsule(position, radius, height, rotation, axis, true);
    public uint CreateStaticCapsule(float3 position, float radius, float height, floatQuat rotation, int axis = 1, bool sensor = false)
    {
        if (!float.IsFinite(radius) || radius <= 0 || !float.IsFinite(height) || height < radius * 2)
            throw new ArgumentOutOfRangeException(nameof(height));
        floatQuat axisRotation = axis switch
        {
            0 => floatQuat.CreateFromAxisAngle(float3.UnitZ, MathF.PI * .5f),
            2 => floatQuat.CreateFromAxisAngle(float3.UnitX, MathF.PI * .5f),
            _ => floatQuat.Identity
        };
        rotation = floatQuat.Normalize(rotation * axisRotation);
        using var settings = CapsuleShapeSettings.Create(Math.Max(.001f, height * .5f - radius), radius, default);
        using var shape = settings.CreateShape();
        using var body = BodyCreationSettings.Create(shape, B(position), new floatQuat(rotation.X, rotation.Y, rotation.Z, rotation.W), MotionType.Static, StaticLayer);
        body.SetIsSensor(sensor);
        return Bodies.CreateAndAddBody(body, Activation.DontActivate);
    }
    public void StepSimulation(float deltaTime)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (!float.IsFinite(deltaTime) || deltaTime <= 0)
            throw new ArgumentOutOfRangeException(nameof(deltaTime));
        var error = System.Update(deltaTime, 1, Allocator, jobs);
        if (error != 0)
            throw new InvalidOperationException($"Jolt update failed: {error}");
        DrainContactEvents();
    }
    public void RegisterContactBody(uint bodyId, bool isTrigger = false)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (!contactBodies.TryAdd(bodyId, isTrigger))
            throw new ArgumentException($"Physics body {bodyId} is already registered for contact events.", nameof(bodyId));
    }
    void IPhysicsWorld3D.RegisterContactBody(PhysicsBodyId3D bodyId, bool isTrigger)
        => RegisterContactBody(ToJoltBodyId(bodyId), isTrigger);
    public void UnregisterContactBody(uint bodyId)
    {
        if (disposed || !contactBodies.ContainsKey(bodyId))
            return;
        foreach (var pair in activeContacts.Keys.Where(pair => pair.Body1 == bodyId || pair.Body2 == bodyId).ToArray())
        {
            if (contactSnapshots.TryGetValue(pair, out var snapshot))
                Dispatch(pair, PhysicsContactPhase.Exit, snapshot);
            activeContacts.Remove(pair);
            contactSnapshots.Remove(pair);
        }
        contactBodies.Remove(bodyId);
    }
    void IPhysicsWorld3D.UnregisterContactBody(PhysicsBodyId3D bodyId)
        => UnregisterContactBody(ToJoltBodyId(bodyId));
    private static uint ToJoltBodyId(PhysicsBodyId3D bodyId)
    {
        if (bodyId.Backend != PhysicsBackend3D.Jolt)
            throw new ArgumentException("The body ID belongs to a different 3D physics backend.", nameof(bodyId));
        if (bodyId.Value > uint.MaxValue)
            throw new ArgumentOutOfRangeException(nameof(bodyId), "Jolt body IDs must fit in an unsigned 32-bit value.");
        return (uint)bodyId.Value;
    }
    private void DrainContactEvents()
    {
        foreach (var events in contactsByBody.Values)
        {
            events.Clear();
            contactLists.Push(events);
        }
        contactsByBody.Clear();
        uint remaining;
        do
        {
            var count = contactListener.Drain(contactBuffer, out remaining);
            for (var i = 0; i < count; i++)
            {
                var contact = contactBuffer[i];
                var pair = new BodyPair(contact.Body1, contact.Body2);
                if (!contactBodies.ContainsKey(pair.Body1) && !contactBodies.ContainsKey(pair.Body2))
                    continue;
                if (!contactsByBody.TryGetValue(pair, out var events))
                    contactsByBody.Add(pair, events = contactLists.Count > 0 ? contactLists.Pop() : []);
                events.Add(contact);
            }
        } while (remaining > 0);

        foreach (var (pair, events) in contactsByBody)
        {
            var hadContact = activeContacts.TryGetValue(pair, out var subShapes) && subShapes.Count > 0;
            foreach (var contact in events)
            {
                var subShape = new SubShapePair(contact.SubShape1, contact.SubShape2);
                if (contact.Kind == ContactEventKind.Removed)
                    subShapes?.Remove(subShape);
                else
                {
                    if (subShapes == null)
                        activeContacts[pair] = subShapes = [];
                    subShapes.Add(subShape);
                    float3 normal = V(contact.Normal);
                    contactSnapshots[pair] = new(V(contact.Point), normal, contact.PenetrationDepth);
                }
            }
            var hasContact = activeContacts.TryGetValue(pair, out subShapes) && subShapes.Count > 0;
            if (!hadContact && hasContact && contactSnapshots.TryGetValue(pair, out var entered))
                Dispatch(pair, PhysicsContactPhase.Enter, entered);
            else if (hadContact && !hasContact)
            {
                if (contactSnapshots.TryGetValue(pair, out var exited))
                    Dispatch(pair, PhysicsContactPhase.Exit, exited);
                activeContacts.Remove(pair);
                contactSnapshots.Remove(pair);
            }
            else if (hadContact && hasContact)
            {
                var persisted = false;
                foreach (var contact in events)
                if (contact.Kind == ContactEventKind.Persisted)
                {
                    persisted = true;
                    break;
                }
                if (persisted && contactSnapshots.TryGetValue(pair, out var stayed))
                    Dispatch(pair, PhysicsContactPhase.Stay, stayed);
            }
        }
    }
    private void Dispatch(BodyPair pair, PhysicsContactPhase phase, ContactSnapshot snapshot)
    {
        var isTrigger = contactBodies.GetValueOrDefault(pair.Body1) || contactBodies.GetValueOrDefault(pair.Body2);
        ContactChanged?.Invoke(new(phase, pair.Body1, pair.Body2, isTrigger, snapshot.Point, snapshot.Normal, snapshot.PenetrationDepth));
        backendContactChanged?.Invoke(new(
            phase,
            new PhysicsBodyId3D(Backend, pair.Body1),
            new PhysicsBodyId3D(Backend, pair.Body2),
            isTrigger,
            snapshot.Point,
            snapshot.Normal,
            snapshot.PenetrationDepth));
    }
    public virtual void Dispose()
    {
        if (disposed)
            return;
        disposed = true;

        System.SetContactListener(default);
        nonSensorBodies.Dispose();
        contactListener.Dispose();
        ContactChanged = null;
        backendContactChanged = null;
        contactBodies.Clear();
        activeContacts.Clear();
        contactSnapshots.Clear();
        foreach (var record in neutralCharacters.Values)
        {
            CharacterContacts.Remove(record.Character);
            record.ContactListener.Dispose();
            record.Character.Dispose();
        }
        neutralCharacters.Clear();
        CharacterContactChanged = null;
        CharacterContacts.Dispose();
        AllShapes.Dispose();
        AllBodies.Dispose();
        foreach (var filters in characterFilters.Values)
        {
            filters.Layers.Dispose();
            filters.BroadPhase.Dispose();
        }
        characterFilters.Clear();
        overlapLayers.Dispose();
        overlapBroadPhase.Dispose();
        QueryLayers.Dispose();
        TriggerLayers.Dispose();
        TriggerBroadPhase.Dispose();
        QueryRaySettings.Dispose();
        System.Dispose();
        hingeCollisionFilter?.Dispose();
        broadPhaseFilter.Dispose();
        queryBroadPhaseFilter.Dispose();
        layerPairs.Dispose();
        queryLayerPairs.Dispose();
        broadPhase.Dispose();
        jobs.Dispose();
        Allocator.Dispose();
        Jolt.UnregisterTypes();
        Factory.DestroyInstance();

    }
    public static float3 B(float3 value) => new(value.X, value.Y, value.Z);
    public static floatQuat B(floatQuat value) => new(value.X, value.Y, value.Z, value.W);
    public static float3 V(float3 value) => new(value.X, value.Y, value.Z);
}
