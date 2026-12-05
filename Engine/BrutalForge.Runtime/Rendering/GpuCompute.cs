using Brutal.OpenGlApi;
using static Brutal.OpenGlApi.OpenGl;

namespace BrutalForge.Runtime.Rendering;

/// <summary>Whether this context runs compute shaders with storage buffers: OpenGL 4.3 or OpenGL ES 3.1 and later.</summary>
internal static class GpuCompute
{
    /// <summary>True when compute shaders, storage buffers and memory barriers are available; <paramref name="version"/> names the context.</summary>
    internal static unsafe bool Available(out string version)
    {
        Span<int> numbers = stackalloc int[2];
        GetIntegerv((GlEnum)0x821B, numbers[..1]);
        GetIntegerv((GlEnum)0x821C, numbers[1..]);
        var es = ShaderSourceLoader.IsEs;
        version = $"OpenGL{(es ? " ES" : "")} {numbers[0]}.{numbers[1]}";
        var required = es ? (3, 1) : (4, 3);
        return (numbers[0], numbers[1]).CompareTo(required) >= 0 && Native.glDispatchCompute != null
            && Native.glMemoryBarrier != null && Native.glBindBufferBase != null;
    }
}
