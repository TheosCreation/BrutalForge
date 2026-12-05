using Brutal.Numerics;
using BrutalForge.Runtime.Documents;
using BrutalForge.Runtime.Rendering;
using BrutalForge.Runtime.Scenes;

namespace BrutalForge.Runtime.Physics;

/// <summary>
/// A running scene: its level geometry, physics bodies and scripts, loaded and stepped together. The engine drives it
/// (<see cref="Player.PlayerWorldService"/>); a game derives from it to add its rules through the hooks and never steps it.
/// </summary>
public abstract class SceneSimulation : PhysicsWorld, IRenderWorld
{
    /// <summary>Seconds simulated per fixed step (Project Settings &gt; Physics).</summary>
    public static float StepTime => PhysicsSettings.Current.RuntimeTimestep;

    /// <summary>The loaded level; null while nothing is loaded.</summary>
    public SceneGeometry? Map { get; private set; }
    /// <summary>The level's rigidbodies and moving colliders.</summary>
    internal EntityBodies? SourceBodies { get; private set; }
    /// <summary>The level's running scripts.</summary>
    internal SceneScriptRuntime ScriptRuntime { get; } = new();
    /// <summary>The level's baked ground navmesh and air octree, loaded with it.</summary>
    public BrutalForge.Runtime.Navigation.NavigationWorld Navigation { get; } = new();
    public float3 SpawnPosition => Map?.Spawn ?? new float3(0, 1, 7);
    public float SpawnYaw => Map?.SpawnYaw ?? 0;

    internal SceneWorld Scripts => ScriptRuntime.Scene;
    internal long ScriptGeneration => ScriptRuntime.Generation;
    internal AssetNode RuntimeEntity(string id) => ScriptRuntime.RuntimeEntity(id);
    internal T[] FindScripts<T>(bool includeInactive = true) where T : class, ISceneBehaviour => ScriptRuntime.FindScripts<T>(includeInactive);
    internal void CollectVisuals(SceneVisualFrame frame) => ScriptRuntime.CollectVisuals(frame);
    internal void RegisterVisual(SceneBehaviour behaviour) => ScriptRuntime.RegisterVisual(behaviour);

    protected SceneSimulation(string backendId) : base(backendId, PhysicsSettings.Current.Gravity)
    {
    }

    // ---- What a game supplies ----

    /// <summary>The player's view of the scene; null without a player.</summary>
    protected internal virtual IRenderViewer? Viewer => null;
    /// <summary>The player's radius when pushing doors ahead of them, and the speed they need to.</summary>
    protected virtual (float Radius, float MinimumSpeed) PlayerPush => (.5f, 4);
    /// <summary>Game time in seconds, for animated skies.</summary>
    protected virtual float SceneTime => 0;
    /// <summary>How weather darkens and flashes the sky and world.</summary>
    protected virtual IWeatherLighting SceneWeather => ClearWeather.Instance;
    protected virtual IRoofSky? SceneRoofSky => null;
    /// <summary>The scene's particles; null while nothing is running.</summary>
    internal virtual ISceneParticles? SceneParticles => null;
    protected internal virtual IRenderWater? SceneWater => null;
    /// <summary>The level's collision and bodies exist: start its scripts and the game's own systems. An exception unloads the level.</summary>
    protected virtual void SceneLoaded(SceneGeometry scene, Action<string>? startupTrace)
    {
    }
    /// <summary>The level is about to be unloaded: stop the game's own systems. Scripts stop after this.</summary>
    protected virtual void SceneUnloading()
    {
    }
    /// <summary>The scripts have run this step; physics moves next.</summary>
    protected virtual void BeforePhysics(float dt)
    {
    }
    /// <summary>Physics has moved and the scripts' after-physics phase has run.</summary>
    /// <summary>
    /// Right after the physics step, before the scene's moving objects take the bodies' poses: the place to move bodies
    /// yourself (e.g. carry props through a portal) through <see cref="DynamicBodies"/>, <c>SetBodyPose</c> and
    /// <c>SetBodyLinearVelocity</c>.
    /// </summary>
    protected virtual void AfterPhysicsStep(float dt)
    {
    }
    /// <summary>The scene's own enabled dynamic bodies (rigidbody props), without hinged doors.</summary>
    internal IEnumerable<EntityBodies.DynamicBody> DynamicBodies => SourceBodies?.Dynamic ?? [];
    protected virtual void AfterPhysics(float dt)
    {
    }

    // ---- Loading ----

    public void LoadMap(SceneGeometry map, Action<string>? startupTrace = null)
    {
        var timer = startupTrace == null ? null : System.Diagnostics.Stopwatch.StartNew();
        void Trace(string phase)
        {
            if (timer == null)
                return;
            startupTrace?.Invoke($"{phase} ({timer.ElapsedMilliseconds} ms)");
            timer.Restart();
        }
        // Build new bodies first so a failed import leaves the current level intact.
        var brushRange = map.ReplaceableBrushPreview ? map.BrushCollision : null;
        var staged = StageStaticCollision(brushRange is { } range && range.Count > 0
            ? map.Collision.Take(range.Start).Concat(map.Collision.Skip(range.Start + range.Count)).ToArray()
            : map.Collision);
        Trace("physics static collision staged");
        EntityBodies? nextBodies = null;
        StagedCollision? brushes = null;
        try
        {
            if (brushRange is { Count: > 0 } brush)
                brushes = StageStaticCollision(map.Collision.GetRange(brush.Start, brush.Count));
            if (map.GameData != null)
                nextBodies = new(this, map);
            Trace("physics source systems created");
        }
        catch
        {
            nextBodies?.Dispose();
            DiscardStaged(staged);
            if (brushes != null) DiscardStaged(brushes);
            throw;
        }
        ClearLevel();
        CommitStaticCollision(staged);
        CommitBrushPreviewCollision(brushes);
        SourceBodies = nextBodies;
        try
        {
            Map = map;
            map.HiddenEntities.Clear();
            if (map.RuntimeState is { } state)
            {
                state.Reset();
                state.SceneLoaded();
                foreach (var id in map.EntityCollision.Keys)
                    SourceBodies?.SetEnabled(id, state.Visible(id));
            }
            Trace("physics backend initialized");
            try
            {
                Navigation.Load(map);
            }
            catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or EndOfStreamException)
            {
                Navigation.Clear();
                Logging.DebugConsole.Assets.Warning($"Navigation data for {map.Name} could not be loaded: {error.Message}");
            }
            Trace("navigation loaded");
            SceneLoaded(map, startupTrace);
            Trace("physics scene started");
        }
        catch
        {
            // The game's start can fail after scripts attach.
            ClearLevel();
            throw;
        }
    }

    public void ClearLevel()
    {
        SceneUnloading();
        StopScripts();
        SourceBodies?.Dispose();
        SourceBodies = null;
        ClearLevelPhysics();
        Navigation.Clear();
        Map = null;
    }

    internal virtual void StopScripts() => ScriptRuntime.Stop();

    /// <summary>Shows a level without simulating it (asset thumbnails).</summary>
    internal void SetPreviewMap(SceneGeometry map)
    {
        ClearLevel();
        Map = map;
    }

    /// <summary>Shows a level in the editor, with ray tests against its static collision.</summary>
    internal void SetAuthoringMap(SceneGeometry map)
    {
        SetPreviewMap(map);
        if (map.ReplaceableBrushPreview && map.BrushCollision is { Count: > 0 } brush)
        {
            SetStaticRays(map.Collision.Take(brush.Start).Concat(map.Collision.Skip(brush.Start + brush.Count)).ToArray());
            CommitBrushPreviewCollision(new StagedCollision([], new TriangleBvh(map.Collision.GetRange(brush.Start, brush.Count))));
        }
        else SetStaticRays(map.Collision);
    }

    internal void ReplaceBrushPreviewCollision(IReadOnlyCollection<CollisionTriangle> triangles, TriangleBvh rays, bool rayOnly)
        => CommitBrushPreviewCollision(triangles.Count == 0 ? null
            : new StagedCollision(rayOnly ? [] : CreateStaticGeometry(triangles), rays));

    internal void RefreshAuthoringRays()
    {
        if (Map is not { } map)
            return;
        var posed = PosedCollision(map);
        SetStaticRays([.. posed.Static, .. posed.Owned.Values.SelectMany(t => t)]);
    }

    /// <summary>Rebuilds collision after the Inspector moved or hid scene parts during play.</summary>
    public void RebuildInspectedGeometry()
    {
        if (Map is not { } map || map.CollisionOrigins.Count == 0)
            return;
        var (triangles, owned, dynamicColliders) = PosedCollision(map);
        CommitStaticCollision(StageStaticCollision(triangles));
        map.Collision.Clear();
        map.Collision.AddRange(triangles);
        SourceBodies?.Dispose();
        map.EntityCollision.Clear();
        foreach (var group in owned)
            map.EntityCollision.Add(group.Key, group.Value);
        SourceBodies = new(this, map, dynamicColliders);
        foreach (var rigidbody in FindScripts<Rigidbody>())
            SourceBodies.Attach(rigidbody);
        if (ScriptRuntime.Running)
            Scripts.RebindColliders();
        foreach (var joint in FindScripts<HingeJoint>())
            joint.Rebind(SourceBodies);
        foreach (var id in owned.Keys)
            SourceBodies.SetEnabled(id, map.RuntimeState?.Visible(id) != false);
    }

    // ---- Running ----

    /// <summary>Once per rendered frame, before the fixed steps.</summary>
    internal void UpdateFrame(float dt) => ScriptRuntime.UpdateFrame(dt);

    /// <summary>Runs the scripts now; <see cref="Step"/> then does not run them again this step (checks that drive a step by hand).</summary>
    internal void StepScripts() => ScriptRuntime.Step(StepTime);

    /// <summary>One fixed step: scripts, physics, then everything that follows the bodies.</summary>
    public void Step()
    {
        var dt = StepTime;
        if (Viewer is { } viewer)
            SourceBodies?.SyncBillboardBodies(viewer.EyePosition, viewer.Forward);
        ScriptRuntime.CompleteStep(dt);
        BeforePhysics(dt);
        simulation.StepSimulation(dt);
        AfterPhysicsStep(dt);
        SourceBodies?.SyncDynamicBodies();
        ScriptRuntime.AfterPhysics(dt);
        AfterPhysics(dt);
        foreach (var box in Boxes)
        {
            if (!box.Dynamic)
                continue;
            var pose = GetBodyState(box.Id);
            box.Position = pose.Position;
            box.Rotation = pose.Rotation;
        }
    }

    internal override string? EntityForBody(PhysicsBodyId3D body) => Map?.GameData == null ? null : (string?)Scripts.EntityForBody(body)?.Property("id");
    internal override void CastSceneBodies(float3 origin, float3 direction, ref float nearest, ref string? entity, string? ignoredEntity)
        => SourceBodies?.Cast(origin, direction, ref nearest, ref entity, ignoredEntity);
    internal override void CastSceneBodySurfaces(float3 origin, float3 direction, ref float limit, ref float3 normal)
        => SourceBodies?.CastParticleSurface(origin, direction, ref limit, ref normal);
    internal override void PlayerMoving(float3 position, float3 velocity)
        => SourceBodies?.PushDoorAheadOfPlayer(position, velocity, PlayerPush.Radius, PlayerPush.MinimumSpeed);
    internal override void PlayerTouched(PhysicsCharacterContact3D contact, uint bodyId)
    {
        if (Viewer != null && contact.Phase != PhysicsContactPhase.Exit && !bodies.IsSensor(contact.Body))
            SourceBodies?.PushFromPlayer(bodyId, playerPushVelocity, contact.Point, StepTime);
    }

    SceneGeometry? IRenderWorld.Scene => Map;
    long IRenderWorld.ScriptGeneration => ScriptGeneration;
    T[] IRenderWorld.FindScripts<T>(bool includeInactive) => FindScripts<T>(includeInactive);
    void IRenderWorld.CollectVisuals(SceneVisualFrame frame) => CollectVisuals(frame);
    IRenderViewer? IRenderWorld.Viewer => Viewer;
    ISceneParticles? IRenderWorld.Particles => SceneParticles;
    IReadOnlyList<PhysicsBox> IRenderWorld.Boxes => Boxes;
    float IRenderWorld.Time => SceneTime;
    IRoofSky? IRenderWorld.RoofSky => SceneRoofSky;
    IWeatherLighting IRenderWorld.Weather => SceneWeather;
    IRenderWater? IRenderWorld.Water => SceneWater;
    bool IRenderWorld.Raycast(float3 origin, float3 translation, out PhysicsQueryHit3D hit, uint? ignoredBody, bool includeSensors, bool queryOnlyOnly, uint? layerMask)
        => Raycast(origin, translation, out hit, ignoredBody, includeSensors, queryOnlyOnly, layerMask);

    public override void Dispose()
    {
        ClearLevel();
        base.Dispose();
    }

    private sealed class ClearWeather : IWeatherLighting
    {
        internal static readonly ClearWeather Instance = new();
        public bool Active => false;
        public float3 Light => float3.One;
        public float3 Flash => float3.Zero;
    }
}
