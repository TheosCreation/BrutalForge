using Brutal.Numerics;

namespace BrutalForge.Runtime;

/// <summary>Explicit row-major matrix storage for native APIs whose memory format is part of their contract.</summary>
public static class NumericsInterop
{
    public static void WriteRowMajor(in float4x4 value, Span<float> target)
    {
        if (target.Length < 16)
            throw new ArgumentException("A matrix requires sixteen values.", nameof(target));
        target[0] = value.M11;
        target[1] = value.M12;
        target[2] = value.M13;
        target[3] = value.M14;
        target[4] = value.M21;
        target[5] = value.M22;
        target[6] = value.M23;
        target[7] = value.M24;
        target[8] = value.M31;
        target[9] = value.M32;
        target[10] = value.M33;
        target[11] = value.M34;
        target[12] = value.M41;
        target[13] = value.M42;
        target[14] = value.M43;
        target[15] = value.M44;
    }
    public static float4x4 ReadRowMajor(ReadOnlySpan<float> values)
    {
        if (values.Length < 16)
            throw new ArgumentException("A matrix requires sixteen values.", nameof(values));
        return new(values[0], values[1], values[2], values[3], values[4], values[5], values[6], values[7],
            values[8], values[9], values[10], values[11], values[12], values[13], values[14], values[15]);
    }
}
