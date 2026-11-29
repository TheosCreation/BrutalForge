using Brutal.Numerics;
using BrutalForge.Runtime.Scenes;
using BrutalForge.Runtime.Spatial;

namespace BrutalForge.Runtime.Navigation;

/// <summary>The region a scene bakes navigation for: the air octree and ground navmesh settings, plus their debug drawing. Stored data is separate (.ocv / .navmesh).</summary>
public sealed class NavigationVolume : ComponentDocument
{
    [JsonSerialization]
    public SpatialBounds Bounds = new(float3.Zero, new float3(32));
    [JsonSerialization]
    public bool ShowBounds = false;
    [JsonSerialization]
    public bool ShowOctreeGizmos = false;
    [JsonSerialization]
    public bool ShowEmptyLeavesGizmos = false;
    [JsonSerialization]
    public bool ShowHitGizmos = false;
    [JsonSerialization]
    public bool DrawGraph = false;
    [JsonSerialization]
    public bool DrawGizmosOnlyWhenSelected = true;
    /// <summary>Bake the air octree (flying agents).</summary>
    [JsonSerialization]
    public bool BakeAir = true;
    /// <summary>Bake the ground navmesh (walking agents) alongside the octree.</summary>
    [JsonSerialization]
    public bool BakeGround = true;
    [JsonSerialization]
    public float AgentRadius = .5f;
    [JsonSerialization]
    public float AgentHeight = 2;
    [JsonSerialization]
    public float MaxSlope = 45;
    [JsonSerialization]
    public float StepHeight = .4f;
    [JsonSerialization]
    public float GroundCellSize = .3f;
    [JsonSerialization]
    public bool ShowNavMesh = false;
    [JsonSerialization]
    public bool ShowNavLinks = false;
}
