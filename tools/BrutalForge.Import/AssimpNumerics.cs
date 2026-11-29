using Brutal.Numerics;

namespace BrutalForge.Import;

// Assimp exposes System.Numerics at its external API boundary. Engine/import processing uses BRUTAL values.
public static class AssimpNumerics
{
    public static float3 Native(System.Numerics.Vector3 value) => new(value.X, value.Y, value.Z);
    public static float4 Native(System.Numerics.Vector4 value) => new(value.X, value.Y, value.Z, value.W);
    public static floatQuat Native(System.Numerics.Quaternion value) => new(value.X, value.Y, value.Z, value.W);
    public static float4x4 Native(System.Numerics.Matrix4x4 value) => new(
        value.M11, value.M12, value.M13, value.M14, value.M21, value.M22, value.M23, value.M24,
        value.M31, value.M32, value.M33, value.M34, value.M41, value.M42, value.M43, value.M44);
}
