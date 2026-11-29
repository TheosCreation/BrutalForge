using Brutal.Numerics;

namespace BrutalForge.Runtime.Rendering;

/// <summary>A moving prefab; identical ones in a row draw as instances.</summary>
internal interface IProjectileVisual
{
    string PrefabId { get; }
    float3 Previous { get; }
    float3 Position { get; }
    float3 Direction { get; }
    /// <summary>Seconds it has been visible; negative while it waits.</summary>
    float VisualAge { get; }
}

/// <summary>A bullet on a straight path, trailing its prefab's trail renderer.</summary>
internal interface IBulletVisual
{
    string PrefabId { get; }
    float3 Forward { get; }
    float Age { get; }
    float Delay { get; }
    float TravelTime { get; }
    float3 At(float age);
}
