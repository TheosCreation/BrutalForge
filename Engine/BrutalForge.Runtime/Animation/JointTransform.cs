using Brutal.Numerics;

namespace BrutalForge.Runtime.Animation;

/// <summary>A local joint pose used by model animation and skinning.</summary>
/// <remarks>Full reference: <seealso href="file:///C:/Users/Theo/RiderProjects/HelloBrutal/.build/ScriptReference/BrutalForge.Runtime.Animation.JointTransform.html">Open in Script Reference</seealso>.</remarks>
public readonly record struct JointTransform(float3 Position, floatQuat Rotation, float3 Scale)
{
    /// <summary>Gets the scale, rotation, and translation matrix for this pose.</summary>
    public float4x4 Matrix => float4x4.CreateScale(Scale)
        * float4x4.CreateFromQuaternion(Rotation)
        * float4x4.CreateTranslation(Position);

    /// <summary>Interpolates position, rotation, and scale between two poses.</summary>
    public static JointTransform Blend(JointTransform a, JointTransform b, float t) =>
        new(float3.Lerp(a.Position, b.Position, t),
            floatQuat.Normalize(floatQuat.Slerp(a.Rotation, b.Rotation, t)),
            float3.Lerp(a.Scale, b.Scale, t));
}
