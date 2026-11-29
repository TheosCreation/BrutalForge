using Brutal.Numerics;
using BrutalForge.Runtime.Assets;
using BrutalForge.Runtime.Scenes;

namespace BrutalForge.Runtime.Rendering;

/// <summary>How a level's fall limit looks: rolling fog, a dark void, or nothing.</summary>
public enum LevelBoundaryStyle
{
    Fog, DarkVoid, None
}

// Components submit appearance; only the renderer owns GPU resources and camera-facing geometry.
public interface ISceneVisual : ISceneBehaviour
{
    void CollectVisuals(SceneVisualFrame frame);
}

public readonly record struct PrefabVisual(string Prefab, float4x4 Pose, string? Material = null,
    GameComponentData? Billboard = null, bool NormalizeRoot = false, float Fabrication = 1, float MaxDistance = 120, bool Hologram = false);
public readonly record struct RibbonVisual(float3 From, float3 To, string Material, float Width, bool Repeat)
{
    public float4 Tint { get; init; } = float4.One;
}
public readonly record struct TubeVisual(float3[] Points, float StartWidth, float EndWidth, string Material)
{
    public string[] AdditionalMaterials { get; init; } = [];
    /// <summary>The object that drew it (an enemy), for lookups and checks.</summary>
    public object? Owner
    {
        get; init;
    }
}
public readonly record struct BoundaryVisual(float Height, float Radius, float CloudScale, float DriftSpeed, float3 Color, LevelBoundaryStyle Style, float VoidEngulfDistance);

public sealed class SceneVisualFrame
{
    public float3 Eye;
    public float Alpha, Time;
    public float VoidConsumption;
    public readonly List<PrefabVisual> Prefabs = [];
    public readonly List<RibbonVisual> Ribbons = [];
    public readonly List<TubeVisual> Tubes = [];
    public readonly List<BoundaryVisual> Boundaries = [];
    public void Clear(float3 eye, float alpha, float time)
    {
        Eye = eye;
        Alpha = alpha;
        Time = time;
        VoidConsumption = 0;
        Prefabs.Clear();
        Ribbons.Clear();
        Tubes.Clear();
        Boundaries.Clear();
    }
}
