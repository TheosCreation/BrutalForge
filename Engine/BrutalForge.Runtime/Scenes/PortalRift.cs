using Brutal.Numerics;
using System.Text.Json.Serialization;
using BrutalForge.Runtime.Documents;
using BrutalForge.Runtime.Assets;
using BrutalForge.Runtime.Rendering;

namespace BrutalForge.Runtime.Scenes;

/// <summary>Something a rift can carry through (the player): a capsule moving through the world.</summary>
public interface IPortalTraveller
{
    float3 Position { get; }
    float3 Velocity { get; }
    float3 Forward { get; }
    float PortalRadius { get; }
    float PortalHalfHeight { get; }
    /// <summary>Moves the traveller to the paired rift; <paramref name="map"/> maps the entry side's space to the exit's.</summary>
    void TransferThroughPortal(float3 position, float3 forward, float3 velocity, float4x4 map);
    /// <summary>
    /// As <see cref="TransferThroughPortal(float3, float3, float3, float4x4)"/>, also giving the exit rift's plane
    /// (<paramref name="exitPoint"/>, and <paramref name="exitNormal"/> pointing to the side the traveller comes out on),
    /// so a traveller that interpolates its rendering can carry the step's motion across without looking behind the exit.
    /// </summary>
    void TransferThroughPortal(float3 position, float3 forward, float3 velocity, float4x4 map, float3 exitPoint, float3 exitNormal)
        => TransferThroughPortal(position, forward, velocity, map);
}

public class PortalRift : ISceneBehaviour
{
    private const float MinimumCameraActiveDistance = 300;
    private readonly SceneBehaviourContext? context;
    public AssetNode Entity
    {
        get;
    }
    public GameComponentData Data
    {
        get;
    }
    [JsonIgnore] public string Id;
    [JsonIgnore] public float4x4 World;
    [JsonIgnore] public PortalRift? Pair;
    /// <summary>The pair from Pair Portal; <see cref="Restore"/> returns to it after a <see cref="PortalReturnToEntry"/> retarget.</summary>
    [JsonIgnore] public PortalRift? AuthoredPair;
    /// <summary>An enabled <see cref="PortalReturnToEntry"/> sits on this rift: arriving here re-points it at the rift entered.</summary>
    [JsonIgnore] public readonly bool ReturnsToEntry;
    [JsonIgnore] public bool Open;
    [JsonIgnore] public float Amount;
    public string PairReference => Data.Reference("pairPortal");
    public bool StartClosed => Data.Boolean("startClosed");
    /// <summary>After the player goes through this rift, close it and its pair (one-shot illusion doorway).</summary>
    public bool CloseOnTraverse => Data.Boolean("closeOnTraverse");
    public bool RequireFrontEntry => Data.Boolean("requireFrontEntry", true);
    public float ExitOffset => Data.Number("exitOffset", .1f);
    public float ExitExtraNudge => Data.Number("exitExtraNudge", .02f);
    public int CooldownFrames => Data.Integer("cooldownFrames", 3);
    public float CooldownSeconds => Math.Max(.05f, CooldownFrames / 60f);
    /// <summary>Live view range in meters. Values below 300 use the minimum range; image resolution drops with distance (see SceneRenderer.PortalQuality).</summary>
    public float CameraActiveDistance => Math.Max(MinimumCameraActiveDistance, Data.Number("cameraActiveDistance", MinimumCameraActiveDistance));
    public bool RequireFrontSide => Data.Boolean("requireFrontSide", true);
    /// <summary>Rendered from both faces (requireFrontSide off): entering the back face exits the pair's back face.</summary>
    public bool TwoSided => !RequireFrontSide;
    /// <summary>Reflects the rift's own side instead of showing a pair. Mirrors never teleport.</summary>
    public bool Mirror => Data.Boolean("mirror");
    /// <summary>Portal-in-portal depth this rift may be seen at (1 = only directly). Deeper openings reuse a projected earlier image.</summary>
    public int MaxRecursions => Math.Clamp(Data.Integer("maxRecursions", 2), 1, 6);
    /// <summary>When off, the opening only shows a live view to the real camera, not inside other portal views.</summary>
    public bool AppearsInRecursions => Data.Boolean("appearsInRecursions", true);
    /// <summary>Skybox material used for everything seen through this rift; empty keeps the level sky.</summary>
    public string SkyboxOverride => Data.Reference("skyboxOverride");
    public float3 Position => World.Translation;
    public float3 Forward => float3.Normalize(float3.TransformNormal(-float3.UnitZ, World));
    public float4x4 ToPair
    {
        get
        {
            float4x4.Invert(World, out float4x4 inverse);
            return inverse * float4x4.CreateScale(-1, 1, -1) * Pair!.World;
        }
    }

    public PortalRift(SceneBehaviourContext context) : this(context.Entity, new GameComponentData(context.Component)) => this.context = context;

    internal PortalRift(AssetNode entity, GameComponentData data)
    {
        Entity = entity;
        Data = data;
        Id = (string)entity.Property("id")!;
        ReturnsToEntry = GameComponentData.Find(entity, "PortalReturnToEntry") is { } returns && (bool?)returns.Element.Property("enabled") != false;
        RefreshWorld();
        Reset();
    }

    public void Start()
    {
        if (context == null)
            return;
        var reference = PairReference;
        if (Mirror)
            return;
        Pair = AuthoredPair = context.FindObjectsByType<PortalRift>(true).FirstOrDefault(p => p.Id == reference || p.Entity.Children()
            .Any(c => (c.Name == "component" || c.Name == "transform") && (string?)c.Property("id") == reference));
    }

    internal void BindPair(AssetNode? entity, IEnumerable<PortalRift> rifts) => Pair = AuthoredPair = Mirror ? null : rifts.FirstOrDefault(p => p.Entity == entity);
    /// <summary>The player came out of this rift after entering <paramref name="entry"/>; a return-to-entry rift now leads back there.</summary>
    internal void Arrived(PortalRift entry)
    {
        if (ReturnsToEntry && !Mirror && entry != this)
            Pair = entry;
    }
    internal void RefreshWorld() => World = SceneRuntimeState.NativeWorld(Entity);
    public void Reset() => Restore(!StartClosed);
    public void Restore(bool open)
    {
        if (AuthoredPair != null)
            Pair = AuthoredPair;
        Open = open;
        Amount = open ? 1 : 0;
    }
    public void SetOpen(bool value) => Open = value;
    public void Update(float deltaTime) => Amount = Math.Clamp(Amount + (Open ? 1 : -1) * deltaTime / .16666667f, 0, 1);

    /// <summary>A body (centre plus half-extent along this rift's normal) overlaps the rift trigger.</summary>
    internal bool TouchesBody(float3 center, float extent) => Contains(center, extent, extent);
    internal bool ContainsTraveller(IPortalTraveller traveller) => Contains(traveller.Position, traveller.PortalRadius, traveller.PortalHalfHeight);
    internal bool TouchesTrigger(float3 position, float3 half) => Contains(position, Math.Min(half.X, half.Z), half.Y);
    internal float3 EnemyEntryNormal(float3 position) => !RequireFrontEntry && float3.Dot(position - Position, Forward) < 0 ? -Forward : Forward;
    internal float EnemyContactPadding => Math.Max(0, ExitOffset + ExitExtraNudge);
    internal bool TouchesPaddedTrigger(float3 position, float3 half, float3 normal)
    {
        var distance = Math.Max(0, float3.Dot(position - Position, normal));
        return TouchesTrigger(position - normal * Math.Min(distance, EnemyContactPadding), half);
    }
    internal float EnemyApproachDistance(float3 half, float3 normal)
    {
        var depth = 0f;
        float4x4 reflection = float4x4.CreateScale(1, 1, -1);
        foreach (var collider in Entity.Children("collider"))
        {
            if ((string?)collider.Property("type") != "BoxCollider")
                continue;
            var native = (bool?)Entity.Child("transform")?.Property("native") == true || collider.Property("world") == null;
            float4x4 colliderWorld = native ? SceneRuntimeState.NativeWorld(Entity) : GameAssetCatalog.Matrix((string?)collider.Property("world"));
            float4x4 matrix = colliderWorld * reflection;
            float3 center = GameAssetCatalog.Vector((string?)collider.Property("center"));
            float3 size = GameAssetCatalog.Vector((string?)collider.Property("size")) * .5f;
            for (var i = 0; i < 8; i++)
            {
                float3 p = center + size * new float3((i & 1) == 0 ? -1 : 1, (i & 2) == 0 ? -1 : 1, (i & 4) == 0 ? -1 : 1);
                depth = Math.Max(depth, float3.Dot(float3.Transform(p, matrix) - Position, normal));
            }
        }
        return depth + float3.Dot(float3.Abs(normal), half) + EnemyContactPadding + .5f;
    }
    private (float2 A, float2 B, float2 C)[] aperture = [];
    private float apertureHalfWidth;
    /// <summary>The opening's bounds in the rift's local XY plane (null without opening surfaces).</summary>
    internal float2? OpeningLocalMin, OpeningLocalMax;
    /// <summary>Render-space bounds of the opening surfaces (before runtime moves), for view culling.</summary>
    internal float3? OpeningMin, OpeningMax;
    /// <summary>+1 when <paramref name="point"/> is on the front (Forward) side of the rift plane, -1 behind it.</summary>
    internal float Side(float3 point) => float3.Dot(point - Position, Forward) >= 0 ? 1 : -1;
    internal float? ApertureHalfWidth => aperture.Length == 0 ? null : apertureHalfWidth * float3.TransformNormal(float3.UnitX, World).Length();
    internal void ConfigureAperture(IEnumerable<MapSurface> surfaces)
    {
        float4x4.Invert(World, out float4x4 inverse);
        var triangles = new List<(float2, float2, float2)>();
        apertureHalfWidth = 0;
        OpeningMin = OpeningMax = null;
        OpeningLocalMin = OpeningLocalMax = null;
        float2 Project(float3 p)
        {
            float3 local = float3.Transform(p, inverse);
            return new(local.X, local.Y);
        }
        foreach (var surface in surfaces)
        for (var i = 0; i + 2 < surface.Indices.Length; i += 3)
        {
            foreach (var index in (ReadOnlySpan<uint>)[surface.Indices[i], surface.Indices[i + 1], surface.Indices[i + 2]])
            {
                float3 p = surface.Vertices[index].Position;
                OpeningMin = OpeningMin is { } min ? float3.Min(min, p) : p;
                OpeningMax = OpeningMax is { } max ? float3.Max(max, p) : p;
            }
            float2 a = Project(surface.Vertices[surface.Indices[i]].Position);
            float2 b = Project(surface.Vertices[surface.Indices[i + 1]].Position);
            float2 c = Project(surface.Vertices[surface.Indices[i + 2]].Position);
            if (Math.Abs(Cross(b - a, c - a)) < .000001f)
                continue;
            triangles.Add((a, b, c));
            foreach (var corner in (ReadOnlySpan<float2>)[a, b, c])
            {
                OpeningLocalMin = OpeningLocalMin is { } low ? float2.Min(low, corner) : corner;
                OpeningLocalMax = OpeningLocalMax is { } high ? float2.Max(high, corner) : corner;
            }
            apertureHalfWidth = Math.Max(apertureHalfWidth, Math.Max(Math.Abs(a.X), Math.Max(Math.Abs(b.X), Math.Abs(c.X))));
        }
        aperture = triangles.ToArray();
    }
    private static float Cross(float2 a, float2 b) => a.X * b.Y - a.Y * b.X;
    internal bool ContainsPoint(float3 point)
    {
        if (!Contains(point))
            return false;
        if (aperture.Length == 0)
            return true;
        float4x4.Invert(World, out float4x4 inverse);
        float3 local = float3.Transform(point, inverse);
        float2 p = new float2(local.X, local.Y);
        foreach (var (a, b, c) in aperture)
        {
            var ab = Cross(b - a, p - a);
            var bc = Cross(c - b, p - b);
            var ca = Cross(a - c, p - c);
            if (ab >= -.0001f && bc >= -.0001f && ca >= -.0001f || ab <= .0001f && bc <= .0001f && ca <= .0001f)
                return true;
        }
        return false;
    }
    private bool Contains(float3 position, float radius = 0, float height = 0) => Entity.Children("collider").Any(c => SceneRuntimeState.Contains(c, position, radius, height, true));

    internal bool TryTeleport(IPortalTraveller player)
    {
        if (!Open || Pair == null || RequireFrontEntry && float3.Dot(Forward, player.Velocity) >= 0)
            return false;
        // Two-sided rifts: entering through the back face exits through the pair's back face.
        var along = float3.Dot(Forward, player.Velocity);
        var side = !TwoSided || along < 0 ? 1 : along > 0 ? -1 : Side(player.Position);
        float4x4 map = ToPair;
        var destination = Pair;
        float3 position = float3.Transform(player.Position, map);
        float3 velocity = float3.TransformNormal(player.Velocity, map);
        float3 forward = float3.Normalize(float3.TransformNormal(player.Forward, map));
        float3 n = destination.Forward * side;
        var radius = player.PortalRadius;
        float3 half = float3.Abs(n);
        var extent = (half.X + half.Z) * radius + half.Y * player.PortalHalfHeight;
        var clearance = extent + ExitOffset + ExitExtraNudge;
        position += n * Math.Max(0, clearance - float3.Dot(n, position - destination.Position));
        var inward = float3.Dot(velocity, n);
        if (inward < 0)
            velocity -= n * inward;
        player.TransferThroughPortal(position, forward, velocity, map, destination.Position, n);
        return true;
    }

    public sealed record Crossing(PortalRift Rift, float Distance, float3 Entry, float3 Exit, float3 Direction);
    public Crossing? CastPortal(float3 origin, float3 direction, float range)
    {
        if (!Open || Pair == null)
            return null;
        var denominator = float3.Dot(direction, Forward);
        // The rendered/front face is the traversable entry for a cast; two-sided rifts also accept the back face.
        if (Math.Abs(denominator) <= .00001f || denominator > 0 && (!TwoSided || RequireFrontEntry))
            return null;
        var side = denominator < 0 ? 1 : -1;
        var distance = float3.Dot(Position - origin, Forward) / denominator;
        if (distance <= .005f || distance > range)
            return null;
        float3 entry = origin + direction * distance;
        if (!ContainsPoint(entry))
            return null;
        float3 exit = float3.Transform(entry, ToPair) + Pair.Forward * (.025f * side);
        return new(this, distance, entry, exit, float3.Normalize(float3.TransformNormal(direction, ToPair)));
    }
}
