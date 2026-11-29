using System.Globalization;
using Brutal.Numerics;
using BrutalForge.Runtime.Documents;
using BrutalForge.Runtime.Assets;
using BrutalForge.Runtime.Physics;
using BrutalForge.Runtime.Scenes;

namespace BrutalForge.Runtime.Physics;

/// <summary>
/// Gives a running scene's scripts their colliders: creates the bodies authored colliders need (or shares the rigidbody they
/// belong to) and delivers the player character's contacts. A game says which entities own their collision themselves and which
/// parts move.
/// </summary>
/// <param name="physics">The running scene.</param>
/// <param name="actor">What scripts find on the player character's collider.</param>
/// <param name="motion">Where the player character is, and how scripts launch it.</param>
internal class SceneColliders(SceneSimulation physics, object actor, ICharacterMotion motion) : ISceneColliderSource, ISceneActivation
{
    private readonly SceneRuntimeState? state = physics.Map?.RuntimeState;
    private readonly Collider character = Collider.External(actor, motion);
    private readonly Dictionary<uint, Binding> shared = [];
    private readonly HashSet<string> worldGeometry = physics.Map?.CollisionOrigins.Where(origin => origin.Owner == null)
        .Select(origin => origin.Entity).ToHashSet(StringComparer.Ordinal) ?? [];
    /// <summary>An actor that makes its own bodies (the player, enemies): its authored colliders are not bound.</summary>
    protected virtual bool OwnsCollision(AssetNode entity) => false;
    /// <summary>A part a script moves: its colliders become kinematic bodies.</summary>
    protected virtual bool Moves(AssetNode entity) => false;
    public bool CanBind(AssetNode entity, AssetNode definition)
    {
        if (entity.AncestorsAndSelf("entity").Any(OwnsCollision))
            return false;
        // These meshes already belong to the world's static triangle body. They have no
        // separately owned script body to bind, and must not become duplicate primitives.
        return !((string?)definition.Property("type") == "MeshCollider" && (bool?)definition.Property("trigger") != true
            && worldGeometry.Contains((string)entity.Property("id")!));
    }
    public bool IsActive(AssetNode entity)
    {
        var id = (string)entity.Property("id")!;
        if (state?.Resolve(id) != null)
            return state.Visible(id);
        for (var current = entity; current != null; current = current.Parent)
            if (current.Name == "entity" && (bool?)current.Property("active") == false)
                return false;
        return true;
    }
    public event Action? Changed { add { if (state != null) state.VisibilityChanged += value; } remove { if (state != null) state.VisibilityChanged -= value; } }

    public ISceneColliderBody CreateCollider(Collider collider)
    {
        var data = collider.Definition!;
        var native = (bool?)collider.Entity!.Child("transform")?.Property("native") == true;
        float4x4 transform = native ? SceneRuntimeState.NativeWorld(collider.Entity) : data.Property("world") is { } authored
            ? GameAssetCatalog.Matrix(authored.Value) : SceneRuntimeState.NativeWorld(collider.Entity);
        float3 center = float3.Transform(GameAssetCatalog.Vector((string?)data.Property("center") ?? "0 0 0"), transform);
        if (data.Property("world") != null && !native)
        {
            center.Z = -center.Z;
            float4x4 reflection = float4x4.CreateScale(1, 1, -1);
            transform = reflection * transform * reflection;
        }
        float4x4 preview = state?.RenderTransform((string)collider.Entity!.Property("id")!) ?? float4x4.Identity;
        center = float3.Transform(center, preview);
        transform *= preview;
        // Imported solid geometry already has a compound body, including mesh colliders.
        if (!collider.IsTrigger && physics.SourceBodies is { } bodies)
            foreach (var entity in collider.Entity!.AncestorsAndSelf("entity"))
            {
                var id = (string)entity.Property("id")!;
                if (!bodies.TryGetBody(id, out var existing))
                    continue;
                if (!shared.TryGetValue(existing, out var binding))
                {
                    binding = new Binding(physics, collider, character, existing, false, enabled => bodies.SetColliderEnabled(id, enabled), () => shared.Remove(existing));
                    shared.Add(existing, binding);
                }
                return binding.Add(collider, center);
            }
        if (!float4x4.Decompose(transform, out float3 scale, out floatQuat rotation, out _))
            throw new InvalidDataException("Collider transform cannot be decomposed.");
        scale = float3.Abs(scale);
        var largest = Math.Max(scale.X, Math.Max(scale.Y, scale.Z));
        if (!float.IsFinite(largest) || largest <= 0)
            throw new InvalidDataException("Collider requires a positive finite scale.");
        float Number(string name, float fallback) => float.TryParse((string?)data.Property(name), NumberStyles.Float, CultureInfo.InvariantCulture, out var value) ? value : fallback;
        var moving = collider.Entity!.AncestorsAndSelf("entity").Any(Moves);
        var motionType = moving ? PhysicsMotionType3D.Kinematic : PhysicsMotionType3D.Static;
        // Per-collider layer; Unity-imported colliders inherit their entity's layer.
        var layer = PhysicsLayerSettings.Clamp((int?)data.Property("layer") ?? (int?)collider.Entity.Property("layer") ?? PhysicsLayerSettings.Default);
        uint Create(PhysicsShapeDefinition3D shape) => physics.CreateBody(new(motionType, center, rotation, shape, Layer: layer));
        var body = (string?)data.Property("type") switch
        {
            "SphereCollider" => Create(new(PhysicsShapeType3D.Sphere, float3.Zero, Number("radius", .5f) * largest, 0, collider.IsTrigger)),
            "BoxCollider" => Create(new(PhysicsShapeType3D.Box, GameAssetCatalog.Vector((string?)data.Property("size") ?? "1 1 1") * scale * .5f, 0, 0, collider.IsTrigger, 1, .7f)),
            "CapsuleCollider" => physics.CreateStaticCapsule(center, Number("radius", .5f) * largest, Number("height", 2) * largest, rotation, (int)Number("axis", 1), collider.IsTrigger, layer),
            _ => throw new NotSupportedException($"Unsupported scripted collider: {(string?)data.Property("type")} on '{(string?)collider.Entity.Property("name")}' ({(string?)collider.Entity.Property("id")}).")
        };
        return new Binding(physics, collider, character, body, true, null).Add(collider, center);
    }

    private sealed class Binding : ISceneBehaviour
    {
        private readonly SceneWorld scene;
        private readonly Collider character;
        private readonly uint id;
        private readonly PhysicsBodyId3D backendId;
        private readonly PhysicsWorld.TriggerRegistration registration;
        private readonly List<Handle> handles = [];
        private readonly Action? released;
        private bool disposed;
        internal Binding(PhysicsWorld world, Collider collider, Collider character, uint id, bool owned, Action<bool>? enable, Action? released = null)
        {
            scene = collider.World!;
            this.character = character;
            this.id = id;
            backendId = world.BackendBody(id);
            this.released = released;
            registration = world.RegisterCharacterBody(id, this, collider.IsTrigger, owned, enable);
            try
            {
                scene.BindPhysicsBody(world, backendId, collider.Entity!, collider.IsTrigger);
            }
            catch { registration.Dispose(); throw; }
        }
        internal Handle Add(Collider collider, float3 center)
        {
            var handle = new Handle(this, collider, center);
            handles.Add(handle);
            return handle;
        }
        private void Refresh() => registration.SetEnabled(handles.Any(h => h.Active));
        private void Remove(Handle handle)
        {
            handles.Remove(handle);
            if (handles.Count > 0)
            {
                Refresh();
                return;
            }
            if (disposed)
                return;
            disposed = true;
            scene.UnbindPhysicsBody(backendId);
            registration.Dispose();
            released?.Invoke();
        }
        public void Update(float deltaTime)
        {
        }
        private void Dispatch(PhysicsContactPhase phase, bool trigger)
        {
            var self = handles.FirstOrDefault(h => h.Active)?.Collider;
            if (trigger)
                self?.Trigger(character, phase);
            else
                self?.Collision(character, phase);
        }
        public void OnTriggerEnter(SceneContact contact) => Dispatch(contact.Phase, true);
        public void OnTriggerStay(SceneContact contact) => Dispatch(contact.Phase, true);
        public void OnTriggerExit(SceneContact contact) => Dispatch(contact.Phase, true);
        public void OnCollisionEnter(SceneContact contact) => Dispatch(contact.Phase, false);
        public void OnCollisionStay(SceneContact contact) => Dispatch(contact.Phase, false);
        public void OnCollisionExit(SceneContact contact) => Dispatch(contact.Phase, false);

        internal sealed class Handle(Binding owner, Collider collider, float3 center) : ISceneColliderBody
        {
            internal Collider Collider => collider;
            internal bool Active;
            public uint BodyId => owner.id;
            public float3 Position => center;
            public void SetEnabled(bool enabled)
            {
                Active = enabled;
                owner.Refresh();
            }
            public void Dispose() => owner.Remove(this);
        }
    }
}
