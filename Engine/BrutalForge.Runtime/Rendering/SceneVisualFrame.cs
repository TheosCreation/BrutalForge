using Brutal.Numerics;
using BrutalForge.Runtime.Assets;
using BrutalForge.Runtime.Scenes;

namespace BrutalForge.Runtime.Rendering;

// Components submit appearance; only the renderer owns GPU resources and camera-facing geometry.
public interface ISceneVisual : ISceneBehaviour
{
    void CollectVisuals(SceneVisualFrame frame);
}

public readonly record struct PrefabVisual(string Prefab, float4x4 Pose, string? Material = null,
    GameComponentData? Billboard = null, bool NormalizeRoot = false, float Reveal = 1, float MaxDistance = 120, bool Hologram = false);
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
/// <summary>Per-frame visual data a game or plugin collects next to the engine's (see <see cref="SceneVisualFrame.Extension{T}"/>).</summary>
public interface ISceneVisualData
{
    /// <summary>Forgets the previous frame's data.</summary>
    void Clear();
}

public sealed class SceneVisualFrame
{
    public float3 Eye;
    public float Alpha, Time;
    public readonly List<PrefabVisual> Prefabs = [];
    public readonly List<RibbonVisual> Ribbons = [];
    public readonly List<TubeVisual> Tubes = [];
    private readonly Dictionary<Type, ISceneVisualData> extensions = [];
    /// <summary>The frame's data of type <typeparamref name="T"/>, which game components fill and render features draw; cleared each frame.</summary>
    public T Extension<T>() where T : class, ISceneVisualData, new()
    {
        if (!extensions.TryGetValue(typeof(T), out var data))
            extensions[typeof(T)] = data = new T();
        return (T)data;
    }
    public void Clear(float3 eye, float alpha, float time)
    {
        Eye = eye;
        Alpha = alpha;
        Time = time;
        Prefabs.Clear();
        Ribbons.Clear();
        Tubes.Clear();
        foreach (var data in extensions.Values)
            data.Clear();
    }
}
