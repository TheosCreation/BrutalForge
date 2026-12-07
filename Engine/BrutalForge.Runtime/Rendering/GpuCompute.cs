using BrutalForge.Graphics;
using static BrutalForge.Graphics.Gpu;
namespace BrutalForge.Runtime.Rendering;

/// <summary>Whether this context runs compute shaders with storage buffers: OpenGL 4.3 or OpenGL ES 3.1 and later.</summary>
internal static class GpuCompute
{
    /// <summary>True when compute shaders, storage buffers and memory barriers are available; <paramref name="version"/> names the context.</summary>
    internal static unsafe bool Available(out string version)
    {
        version = GetString(StringName.Version);
        return Supports(GpuFeature.Compute);
    }
}
