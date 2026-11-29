using Brutal.Numerics;

namespace BrutalForge.Runtime.Scenes;

/// <summary>Editable local geometry, loaded and saved through the shared component serializer.</summary>
public sealed class Transform : ComponentDocument
{
    [JsonSerialization] public float3 Position;
    [JsonSerialization] public floatQuat Rotation = floatQuat.Identity;
    [JsonSerialization] public float3 Scale = float3.One;
    public float4x4 LocalMatrix => float4x4.CreateScale(Scale) * float4x4.CreateFromQuaternion(Rotation) * float4x4.CreateTranslation(Position);
}
