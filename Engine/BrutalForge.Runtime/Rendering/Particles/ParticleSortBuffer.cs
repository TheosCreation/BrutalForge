using Brutal.Numerics;
using Brutal.Collections;

namespace BrutalForge.Runtime.Rendering;

// Only indices and distances live in native memory; particle objects retain their
// normal managed ownership. The renderer owns and disposes this reusable buffer.
internal sealed class ParticleSortBuffer : IDisposable
{
    private readonly NativeList<ulong> entries = new();
    public static int ParticleIndex(ulong key) => unchecked((int)key);
    public static float DistanceSquared(ulong key)
    {
        var order = (uint)(key >> 32);
        return order == uint.MaxValue ? float.NaN : BitConverter.UInt32BitsToSingle(0x7f800000u - order);
    }
    private bool disposed;
    /// <summary>Back-to-front keys for <paramref name="particles"/>; <paramref name="position"/> reads each one's position (pass a static lambda).</summary>
    public ReadOnlySpan<ulong> Sort<T>(IReadOnlyList<T> particles, Func<T, float3> position, float3 eye, float3? forward = null)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        entries.Count = particles.Count;
        var span = entries.AsSpan();
        for (var i = 0; i < span.Length; i++)
        {
            var distance = forward is { } direction
                ? Math.Max(0, float3.Dot(position(particles[i]) - eye, direction))
                : float3.DistanceSquared(position(particles[i]), eye);
            // Nonnegative float bits preserve numeric order. Reverse the range
            // from infinity to zero; reserve the last key for invalid positions.
            var order = float.IsNaN(distance) ? uint.MaxValue : 0x7f800000u - (BitConverter.SingleToUInt32Bits(distance) & 0x7fffffffu);
            span[i] = ((ulong)order << 32) | (uint)i;
        }
        span.Sort();
        return span;
    }
    public void Dispose()
    {
        if (disposed)
            return;
        disposed = true;
        entries.Dispose();
    }
}
