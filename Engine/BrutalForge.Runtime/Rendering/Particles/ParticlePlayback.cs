using Brutal.Numerics;
using BrutalForge.Runtime.Assets;
using BrutalForge.Runtime.Documents;
using BrutalForge.Runtime.Scenes;

namespace BrutalForge.Runtime.Rendering;

/// <summary>
/// Plays particle systems authored in prefabs: emission, forces, collision, trails and sub-emitters. Systems are defined under
/// a key and played by it. A game derives from it to define its effects and drive continuous ones.
/// </summary>
internal class ParticlePlayback
{
    private sealed class Emitter(AuthoredParticleDefinition definition)
    {
        public AuthoredParticleDefinition Definition = definition; public float Fraction, DistanceFraction, Age; public bool Started, HasPrevious; public float3 Previous;
    }
    protected readonly Dictionary<string, AuthoredParticleDefinition[]> definitions = [];
    private readonly Dictionary<string, Emitter[]> continuous = [];
    private sealed class TimedSmoke(float3 position, Emitter[] emitters)
    {
        public float3 Position = position; public Emitter[] Emitters = emitters; public float Age;
    }
    private readonly List<TimedSmoke> timedSmoke = [];
    private readonly Dictionary<string, AuthoredParticleDefinition> systemsByComponent = [];
    private readonly HashSet<string> subEmitters = [];
    private readonly List<(AuthoredParticle Particle, float3 Point, float3 Normal)> collisions = [];
    public BrutalForge.Runtime.Physics.PhysicsWorld? CollisionWorld
    {
        get; set;
    }
    internal float SimulationTime
    {
        get; private set;
    }
    internal float SimulationStepSquares
    {
        get; private set;
    }
    internal int Revision
    {
        get; private set;
    }
    private float3 previousOrigin;
    private bool hasPrevious;
    public List<AuthoredParticle> Particles { get; } = [];
    public IReadOnlyDictionary<string, AuthoredParticleDefinition[]> Definitions => definitions;
    private static AuthoredParticleForceField[] ReadForceFields(AssetNode root)
    {
        float4x4 rootWorld = root.Child("transform")?.Property("world") is { } rootMatrix ? GameAssetCatalog.Matrix(rootMatrix.Value) : BrutalForge.Runtime.Scenes.SceneDocument.World(root);
        float4x4.Invert(rootWorld, out float4x4 inverse);
        float3 rootScale = GameAssetCatalog.Vector((string?)root.Child("transform")?.Property("scale"));
        float4x4 reflect = float4x4.CreateScale(1, 1, -1);
        return root.DescendantsAndSelf("entity")
            .Select(entity => (Entity: entity, Data: GameComponentData.Find(entity, "Engine.ParticleSystemForceField")))
            .Where(item => item.Data != null)
            .Select(item =>
            {
                var world = (item.Entity.Child("transform")?.Property("world") is { } matrix ? GameAssetCatalog.Matrix(matrix.Value) : BrutalForge.Runtime.Scenes.SceneDocument.World(item.Entity)) * inverse;
                world *= float4x4.CreateScale(rootScale);
                return new AuthoredParticleForceField(item.Data!, reflect * world * reflect, (int?)item.Entity.Property("layer") ?? 0);
            }).ToArray();
    }
    private static AuthoredParticleForceField[] SelectForceFields(GameComponentData system, AuthoredParticleForceField[] available)
    {
        if (!system.Boolean("ExternalForcesModule.enabled"))
            return [];
        if (system.Integer("ExternalForcesModule.influenceFilter") == 1)
        {
            var ids = Enumerable.Range(0, system.Integer("ExternalForcesModule.influenceList.Array.size"))
                .Select(i => system.Reference($"ExternalForcesModule.influenceList.Array.data[{i}]"))
                .Where(id => !string.IsNullOrEmpty(id)).ToHashSet(StringComparer.Ordinal);
            return available.Where(field => ids.Contains((string?)field.Data.Element.Property("id") ?? "")).ToArray();
        }
        var mask = system.Integer("ExternalForcesModule.influenceMask", -1);
        return available.Where(field => field.Layer is >= 0 and < 32 && (mask & (1 << field.Layer)) != 0).ToArray();
    }
    public void ConfigurePreview(GameAssetCatalog assets, AssetNode prefab)
    {
        BrutalForge.Runtime.Scenes.RendererComponent.Upgrade(prefab);
        definitions.Clear();
        Clear();
        var root = prefab.DescendantsAndSelf("entity").FirstOrDefault();
        var forceFields = root == null ? [] : ReadForceFields(root);
        foreach (var entity in prefab.Descendants("entity"))
        {
            var data = GameComponentData.Find(entity, "Engine.ParticleSystem");
            var render = BrutalForge.Runtime.Scenes.RendererComponent.Find(entity, BrutalForge.Runtime.Scenes.RendererKind.Particle);
            if (data == null || render == null || entity.Property("id") is not { } id)
                continue;
            GameMaterial Material(int slot)
            {
                var reference = render.Reference($"m_Materials.Array.data[{slot}]");
                var material = assets.Assets.ContainsKey(reference) ? GameMaterial.Load(assets, reference) : new GameMaterial();
                return material with
                {
                    Unlit = true,
                    Transparent = true,
                    CullMode = 0,
                    AlphaCutoff = -1
                };
            }
            definitions[id.Value] = [new(id.Value+"/"+(string?)data.Element.Property("id"),(string?)entity.Property("name") ?? "Particle",data,Material(0),Material(1),float4x4.Identity) {
                ForceFields=SelectForceFields(data,forceFields)
            }];
        }
    }
    public void Preview(string entityId, bool playing, float3 at, float3 forward, float dt)
    {
        Continuous(entityId, playing, at, float4x4.CreateWorld(float3.Zero, forward, Math.Abs(forward.Y) > .99f ? float3.UnitZ : float3.UnitY), dt);
    }
    private static float RandomSigned() => Random.Shared.NextSingle() * 2 - 1;
    /// <summary>
    /// Fraction of authored particles emitted, and the most alive at once. A <see cref="DeviceTier.Low"/> device spawns half,
    /// up to 1500: each particle costs its simulation and its overdraw.
    /// </summary>
    internal static float Density => DeviceClass.Tier == DeviceTier.Low ? .5f : 1f;
    internal static int MaxParticles => DeviceClass.Tier == DeviceTier.Low ? 1500 : 5000;
    protected void Emit(AuthoredParticleDefinition d, float3 at, float4x4 orientation, int count, string? follow = null)
    {
        // Scaled counts round randomly, so single-particle emissions (trails) still happen, at the same reduced rate.
        if (Density < 1 && count > 0)
        {
            var scaled = count * Density;
            count = (int)scaled + (Random.Shared.NextSingle() < scaled - (int)scaled ? 1 : 0);
        }
        var data = d.Data;
        float4x4 matrix = d.Local * orientation * float4x4.CreateTranslation(at);
        float3 scale = new float3(new float3(matrix.M11, matrix.M12, matrix.M13).Length(), new float3(matrix.M21, matrix.M22, matrix.M23).Length(), new float3(matrix.M31, matrix.M32, matrix.M33).Length());
        for (var i = 0; i < count && Particles.Count < MaxParticles; i++)
        {
            var seed = Random.Shared.NextSingle();
            float3 local = float3.Zero;
            float3 direction = float3.UnitZ;
            if (data.Boolean("ShapeModule.enabled"))
            {
                var radius = data.Number("ShapeModule.radius.value", 1);
                var angle = Random.Shared.NextSingle() * MathF.Tau;
                var r = MathF.Sqrt(Random.Shared.NextSingle()) * radius;
                switch (data.Integer("ShapeModule.type"))
                {
                    case 5:
                        local = new(RandomSigned() * .5f, RandomSigned() * .5f, RandomSigned() * .5f);
                        break;
                    case 0:
                    case 1:
                        direction = float3.Normalize(new float3(RandomSigned(), RandomSigned(), RandomSigned()));
                        local = direction * radius * MathF.Pow(Random.Shared.NextSingle(), 1f / 3);
                        break;
                    default:
                        local = new(MathF.Cos(angle) * r, MathF.Sin(angle) * r, 0);
                        var spread = data.Number("ShapeModule.angle", 25) * MathF.PI / 180;
                        direction = float3.Normalize(new(local.X * MathF.Tan(spread), local.Y * MathF.Tan(spread), radius));
                        break;
                }
                float3 shapeScale = data.Vector("ShapeModule.m_Scale", float3.One);
                local *= shapeScale;
                local += data.Vector("ShapeModule.m_Position", float3.Zero);
            }
            local.Z = -local.Z;
            direction.Z = -direction.Z;
            float3 position = float3.Transform(local, matrix);
            float3 velocity = float3.TransformNormal(direction, matrix);
            velocity = velocity.LengthSquared() > .00001f ? float3.Normalize(velocity) * d.Curve("InitialModule.startSpeed", 0, seed, 0) * d.SpeedMultiplier : float3.Zero;
            float3 Axis(float3 axis)
            {
                float3 transformed = float3.TransformNormal(axis, matrix);
                return transformed.LengthSquared() > .00001f ? float3.Normalize(transformed) : axis;
            }
            var worldSpace = data.Boolean("VelocityModule.inWorldSpace");
            var p = new AuthoredParticle(d, position, velocity, Math.Max(.001f, d.Curve("InitialModule.startLifetime", 0, seed, 1)), d.Curve("InitialModule.startSize", 0, seed, 1) * scale.X, d.Curve("InitialModule.startRotation", 0, seed, 0), seed, d.Color("InitialModule.startColor", 0, seed))
            {
                Follow = d.LocalSpace ? follow : null,
                EmitterOrigin = float3.Transform(float3.Zero, matrix),
                OrbitalAxisX = worldSpace ? float3.UnitX : Axis(float3.UnitX),
                OrbitalAxisY = worldSpace ? float3.UnitY : Axis(float3.UnitY),
                OrbitalAxisZ = worldSpace ? float3.UnitZ : Axis(float3.UnitZ),
                ParticleRootTransform = orientation * float4x4.CreateTranslation(at)
            };
            Particles.Add(p);
        }
    }
    public void Burst(string key, float3 at, float3 normal, float scale = 1)
    {
        if (!TryDefinition(key, out var systems))
            return;
        float3 forward = normal;
        var orientation = float4x4.CreateScale(scale) * float4x4.CreateWorld(float3.Zero, forward, Math.Abs(normal.Y) > .99f ? float3.UnitZ : float3.UnitY);
        foreach (var d in systems.Where(d => !subEmitters.Contains((string)d.Data.Element.Property("id")!)))
        for (var i = 0; i < d.Data.Integer("EmissionModule.m_Bursts.Array.size"); i++)
        {
            var prefix = $"EmissionModule.m_Bursts.Array.data[{i}].";
            Emit(d, at, orientation, (int)d.Curve(prefix + "countCurve", 0, .5f, 0));
        }
    }
    /// <summary>
    /// Defines the system <paramref name="key"/> names the first time it plays, when it was not defined up front; true when it
    /// now is. The default defines nothing.
    /// </summary>
    protected virtual bool DefineOnDemand(string key) => false;
    protected bool TryDefinition(string key, out AuthoredParticleDefinition[] systems)
        => definitions.TryGetValue(key, out systems!) || DefineOnDemand(key) && definitions.TryGetValue(key, out systems!);
    public void PlayEffect(string key, float3 at, float3 normal, float scale, float duration)
    {
        if (!TryDefinition(key, out var systems))
            return;
        var orientation = float4x4.CreateScale(scale) * float4x4.CreateWorld(float3.Zero, normal, Math.Abs(normal.Y) > .99f ? float3.UnitZ : float3.UnitY);
        duration = Math.Clamp(duration, 0, 5);
        foreach (var d in systems.Where(d => !subEmitters.Contains((string)d.Data.Element.Property("id")!)))
        {
            var data = d.Data;
            var count = 0;
            if (data.Boolean("EmissionModule.enabled"))
                count = (int)Math.Clamp(Math.Ceiling(Math.Max(0, d.Curve("EmissionModule.rateOverTime", 0, .5f, 0)) * duration), 0, 500);
            for (var i = 0; i < data.Integer("EmissionModule.m_Bursts.Array.size"); i++)
            {
                var prefix = $"EmissionModule.m_Bursts.Array.data[{i}].";
                count += (int)d.Curve(prefix + "countCurve", 0, .5f, 0);
            }
            if (count > 0)
                Emit(d, at, orientation, count);
        }
    }
    /// <summary>Emits a system's rate over its own length at one place.</summary>
    protected void PlayTimed(string key, float3 at)
    {
        if (definitions.TryGetValue(key, out var systems))
            timedSmoke.Add(new(at, systems.Select(s => new Emitter(s)).ToArray()));
    }
    /// <summary>Whether particles emitted under <paramref name="key"/> move with the step's origin (the player); others are moved by their owner.</summary>
    protected virtual bool FollowsOrigin(string key) => true;
    /// <summary>Whether stopping a continuous system removes its particles at once.</summary>
    protected virtual bool ClearsWhenStopped(string key) => false;
    /// <summary>How a game adjusts a system it defines: its root rotation and offset, speed and gravity.</summary>
    protected internal readonly record struct SystemOptions(bool ApplyRootRotation = false, bool ApplyRootPosition = false, float Speed = 1, float Gravity = 1, bool SkipUntexturedRoot = false);
    /// <summary>Defines <paramref name="key"/> from a particle prefab.</summary>
    protected void Define(GameAssetCatalog assets, string key, string id, SystemOptions? settings = null)
    {
        var options = settings ?? new SystemOptions(Speed: 1);
        var root = GameAssetCatalog.ReadDocument(assets.PathFor(id)).Child("entity")!;
        float4x4 rootWorld = GameAssetCatalog.Matrix((string?)root.Child("transform")?.Property("world"));
        float4x4.Invert(rootWorld, out float4x4 inverse);
        var forceFields = ReadForceFields(root);
        float4x4 reflect = float4x4.CreateScale(1, 1, -1);
        var systems = new List<AuthoredParticleDefinition>();
        foreach (var entity in root.DescendantsAndSelf("entity"))
        {
            var data = GameComponentData.Find(entity, "Engine.ParticleSystem");
            var render = BrutalForge.Runtime.Scenes.RendererComponent.Find(entity, BrutalForge.Runtime.Scenes.RendererKind.Particle);
            if (data == null || render == null)
                continue;
            GameMaterial Material(int slot)
            {
                var material = GameMaterial.Load(assets, render.Reference($"m_Materials.Array.data[{slot}]"));
                return material with
                {
                    Unlit = true,
                    Transparent = true,
                    CullMode = 0,
                    AlphaCutoff = -1
                };
            }
            var material = Material(0);
            // This root material has no texture, so its particles render as solid white quads.
            if (options.SkipUntexturedRoot && entity == root && material.Diffuse == null)
                continue;
            float4x4 world = GameAssetCatalog.Matrix((string?)entity.Child("transform")?.Property("world")) * inverse;
            float3 rootScale = GameAssetCatalog.Vector((string?)root.Child("transform")?.Property("scale"));
            var q = GameAssetCatalog.Numbers((string?)root.Child("transform")?.Property("rotation"), 4);
            world *= float4x4.CreateScale(rootScale);
            if (options.ApplyRootRotation)
                world *= float4x4.CreateFromQuaternion(new(q[0], q[1], q[2], q[3]));
            if (options.ApplyRootPosition)
                world *= float4x4.CreateTranslation(GameAssetCatalog.Vector((string?)root.Child("transform")?.Property("position")));
            systems.Add(new(id + "/" + (string?)entity.Property("id"), (string?)entity.Property("name") ?? key, data, material, Material(1), reflect * world * reflect)
            {
                ForceFields = SelectForceFields(data, forceFields),
                SpeedMultiplier = options.Speed,
                GravityMultiplier = options.Gravity
            });
        }
        definitions[key] = systems.ToArray();
        foreach (var system in systems)
        {
            systemsByComponent[(string)system.Data.Element.Property("id")!] = system;
            if (!system.Data.Boolean("SubModule.enabled"))
                continue;
            for (var i = 0; i < system.Data.Integer("SubModule.subEmitters.Array.size"); i++)
                subEmitters.Add(system.Data.Reference($"SubModule.subEmitters.Array.data[{i}].emitter"));
        }
    }
    protected void StopContinuous(string key)
    {
        continuous.Remove(key);
        definitions.Remove(key);
        foreach (var p in Particles)
            if (p.Follow == key)
                p.Follow = null;
    }
    protected void Continuous(string key, bool enabled, float3 at, float4x4 orientation, float dt)
    {
        if (!enabled)
        {
            if (continuous.Remove(key) && ClearsWhenStopped(key) && definitions.TryGetValue(key, out var stopped))
            {
                var remaining = 0;
                for (var i = 0; i < Particles.Count; i++)
                if (!stopped.Contains(Particles[i].Definition))
                    Particles[remaining++] = Particles[i];
                if (remaining < Particles.Count)
                    Particles.RemoveRange(remaining, Particles.Count - remaining);
            }
            return;
        }
        if (!definitions.TryGetValue(key, out var systems))
            return;
        if (!continuous.TryGetValue(key, out var emitters))
            continuous[key] = emitters = systems.Where(s => !subEmitters.Contains((string)s.Data.Element.Property("id")!)).Select(s => new Emitter(s)).ToArray();
        foreach (var e in emitters)
        {
            var d = e.Definition;
            var age = e.Age;
            e.Age += dt;
            e.Fraction += Math.Max(0, d.Curve("EmissionModule.rateOverTime", age / Math.Max(.01f, d.Data.Number("lengthInSec", 5)), .5f, 0)) * dt;
            var count = (int)e.Fraction;
            e.Fraction -= count;
            if (!e.Started)
            {
                e.Started = true;
                for (var b = 0; b < d.Data.Integer("EmissionModule.m_Bursts.Array.size"); b++)
                    count += (int)d.Curve($"EmissionModule.m_Bursts.Array.data[{b}].countCurve", 0, .5f, 0);
            }
            var distance = e.HasPrevious ? float3.Distance(at, e.Previous) : 0;
            e.DistanceFraction += Math.Max(0, d.Curve("EmissionModule.rateOverDistance", 0, .5f, 0)) * distance;
            var byDistance = (int)e.DistanceFraction;
            e.DistanceFraction -= byDistance;
            var total = count + byDistance;
            for (var i = 0; i < total; i++)
                Emit(d, e.HasPrevious && !d.LocalSpace ? float3.Lerp(e.Previous, at, (i + 1f) / total) : at, orientation, 1, key);
            e.Previous = at;
            e.HasPrevious = true;
        }
    }
    /// <summary>Advances every particle; those following <paramref name="origin"/> move with it.</summary>
    protected void Step(float3 origin, float dt)
    {
        SimulationTime += dt;
        SimulationStepSquares += dt * dt;
        float3 delta = hasPrevious ? origin - previousOrigin : float3.Zero;
        hasPrevious = true;
        previousOrigin = origin;
        collisions.Clear();
        foreach (var p in Particles)
        {
            p.Age += dt;
            if (p.Age >= p.Lifetime)
                continue;
            if (p.GpuOwner != null)
            {
                p.AdvanceGpu(dt);
                continue;
            }
            if (p.Follow != null && FollowsOrigin(p.Follow))
            {
                p.Position += delta;
                p.EmitterOrigin += delta;
                p.ParticleRootTransform.M41 += delta.X;
                p.ParticleRootTransform.M42 += delta.Y;
                p.ParticleRootTransform.M43 += delta.Z;
                for (var i = 0; i < p.Trail.Count; i++)
                    p.Trail[i] = (p.Trail[i].Position + delta, p.Trail[i].Time);
            }
            p.Velocity -= float3.UnitY * 9.81f * p.Definition.Curve("InitialModule.gravityModifier", p.Age / p.Lifetime, p.Seed, 0) * p.Definition.GravityMultiplier * dt;
            var forceMultiplier = p.Definition.Curve("ExternalForcesModule.multiplierCurve", p.Age / p.Lifetime, p.Seed, 1);
            foreach (var field in p.Definition.ForceFields)
                ApplyForceField(p, field, dt, forceMultiplier);
            var next = p.Position + p.Velocity * dt;
            if (p.Definition.Data.Boolean("VelocityModule.enabled"))
            {
                var age = p.Age / p.Lifetime;
                var seed = p.Seed;
                var center = p.EmitterOrigin
                    + p.OrbitalAxisX * p.Definition.Curve("VelocityModule.orbitalOffsetX", age, seed, 0)
                    + p.OrbitalAxisY * p.Definition.Curve("VelocityModule.orbitalOffsetY", age, seed, 0)
                    + p.OrbitalAxisZ * p.Definition.Curve("VelocityModule.orbitalOffsetZ", age, seed, 0);
                var angularVelocity =
                    p.OrbitalAxisX * p.Definition.Curve("VelocityModule.orbitalX", age, seed, 0)
                    + p.OrbitalAxisY * p.Definition.Curve("VelocityModule.orbitalY", age, seed, 0)
                    + p.OrbitalAxisZ * p.Definition.Curve("VelocityModule.orbitalZ", age, seed, 0);
                var angularVelocityLength = angularVelocity.Length();
                var angularSpeed = angularVelocityLength * p.Definition.Curve("VelocityModule.speedModifier", age, seed, 1);
                if (angularSpeed > 0.00001f)
                {
                    floatQuat rotation = floatQuat.CreateFromAxisAngle(angularVelocity / angularVelocityLength, angularSpeed * dt);
                    next = center + float3.Transform(next - center, rotation);
                }
            }
            if (p.SurfaceNormal == null && p.Definition.Data.Boolean("CollisionModule.enabled") && CollisionWorld?.TraceParticleSurface(p.Position, next, out float3 contact, out float3 normal) == true)
            {
                p.Position = contact;
                collisions.Add((p, contact, normal));
                var loss = p.Definition.Curve("CollisionModule.m_EnergyLossOnCollision", p.Age / p.Lifetime, p.Seed, 0);
                p.Age += p.Lifetime * Math.Clamp(loss, 0, 1);
                var bounce = p.Definition.Curve("CollisionModule.m_Bounce", p.Age / p.Lifetime, p.Seed, 0);
                p.Velocity = float3.Reflect(p.Velocity, normal) * bounce;
                p.Position += normal * .002f;
            }
            else
                p.Position = next;
            if (p.Definition.Data.Boolean("RotationModule.enabled"))
                p.Rotation += p.Definition.Curve("RotationModule.curve", p.Age / p.Lifetime, p.Seed, 0) * dt;
            if (p.Definition.Trails)
            {
                if (float3.DistanceSquared(p.Trail[^1].Position, p.Position) >= MathF.Pow(p.Definition.Data.Number("TrailModule.minVertexDistance", .2f), 2))
                    p.Trail.Add((p.Position, p.Age));
                var lifetime = p.Definition.Curve("TrailModule.lifetime", 0, p.Seed, 1) * p.Lifetime;
                var expired = 0;
                while (expired < p.Trail.Count && p.Age - p.Trail[expired].Time > lifetime)
                    expired++;
                if (expired > 0)
                    p.Trail.RemoveRange(0, expired);
                if (p.Trail.Count == 0)
                    p.Trail.Add((p.Position, p.Age));
                if (p.Trail.Count > 48)
                    p.Trail.RemoveRange(0, p.Trail.Count - 48);
            }
        }
        Particles.RemoveAll(p => p.Age >= p.Lifetime);
        for (var i = timedSmoke.Count - 1; i >= 0; i--)
        {
            var smoke = timedSmoke[i];
            smoke.Age += dt;
            foreach (var emitter in smoke.Emitters)
            {
                var definition = emitter.Definition;
                var duration = Math.Max(.01f, definition.Data.Number("lengthInSec", 5));
                if (smoke.Age > duration)
                    continue;
                emitter.Fraction += Math.Max(0, definition.Curve("EmissionModule.rateOverTime", smoke.Age / duration, .5f, 0)) * dt;
                var count = (int)emitter.Fraction;
                emitter.Fraction -= count;
                Emit(definition, smoke.Position, float4x4.Identity, count);
            }
            if (smoke.Emitters.All(e => smoke.Age >= e.Definition.Data.Number("lengthInSec", 5)))
                timedSmoke.RemoveAt(i);
        }
        foreach (var collision in collisions)
            EmitCollisionMarks(collision.Particle, collision.Point, collision.Normal);
    }
    private static void ApplyForceField(AuthoredParticle particle, AuthoredParticleForceField field, float dt, float multiplier)
    {
        float4x4 transform = field.Local * particle.ParticleRootTransform;
        float3 origin = float3.Transform(float3.Zero, transform);
        float3 offset = particle.Position - origin;
        var distance = offset.Length();
        var scale = Math.Max(
            float3.TransformNormal(float3.UnitX, transform).Length(),
            Math.Max(float3.TransformNormal(float3.UnitY, transform).Length(), float3.TransformNormal(float3.UnitZ, transform).Length()));
        var start = field.Data.Number("m_Parameters.m_StartRange") * scale;
        var end = field.Data.Number("m_Parameters.m_EndRange") * scale;
        if (end <= start || distance < start || distance > end)
            return;
        var range = (distance - start) / (end - start);
        var gravity = AuthoredParticleDefinition.EvaluateCurve(field.Data, "m_Parameters.m_GravityCurve", range, particle.Seed, 0) * multiplier;
        if (gravity != 0 && distance > .00001f)
            particle.Velocity -= offset / distance * gravity * dt;
        var speed = AuthoredParticleDefinition.EvaluateCurve(field.Data, "m_Parameters.m_RotationSpeedCurve", range, particle.Seed, 0) * multiplier;
        var attraction = AuthoredParticleDefinition.EvaluateCurve(field.Data, "m_Parameters.m_RotationAttractionCurve", range, particle.Seed, 0);
        float3 axis = float3.TransformNormal(float3.UnitZ, transform);
        var axisLength = axis.Length();
        var angularSpeed = speed * attraction;
        if (axisLength < .00001f || Math.Abs(angularSpeed) < .00001f)
            return;
        floatQuat rotation = floatQuat.CreateFromAxisAngle(axis / axisLength, angularSpeed * dt);
        particle.Position = origin + float3.Transform(offset, rotation);
    }
    private void EmitCollisionMarks(AuthoredParticle parent, float3 point, float3 normal)
    {
        var data = parent.Definition.Data;
        if (!data.Boolean("SubModule.enabled"))
            return;
        for (var i = 0; i < data.Integer("SubModule.subEmitters.Array.size"); i++)
        {
            var prefix = $"SubModule.subEmitters.Array.data[{i}].";
            if (data.Integer(prefix + "type") != 1 || Random.Shared.NextSingle() > data.Number(prefix + "emitProbability", 1) || !systemsByComponent.TryGetValue(data.Reference(prefix + "emitter"), out var mark))
                continue;
            var count = 0;
            for (var b = 0; b < mark.Data.Integer("EmissionModule.m_Bursts.Array.size"); b++)
                count += (int)mark.Curve($"EmissionModule.m_Bursts.Array.data[{b}].countCurve", 0, Random.Shared.NextSingle(), 1);
            var start = Particles.Count;
            Emit(mark, point, float4x4.Identity, count);
            for (var n = start; n < Particles.Count; n++)
            {
                var p = Particles[n];
                p.Position = point + normal * .03f;
                p.Velocity = float3.Zero;
                p.SurfaceNormal = normal;
                p.Rotation = Random.Shared.NextSingle() * MathF.Tau;
                p.Trail.Clear();
                p.Trail.Add((p.Position, 0));
            }
        }
    }
    public virtual void Clear()
    {
        Revision++;
        Particles.Clear();
        continuous.Clear();
        timedSmoke.Clear();
        hasPrevious = false;
    }
}
