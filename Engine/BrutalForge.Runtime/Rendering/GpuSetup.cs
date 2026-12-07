using System.Runtime.CompilerServices;
using BrutalForge.Graphics;

namespace BrutalForge.Runtime.Rendering;

/// <summary>Gives the graphics layer what it needs from the engine as the engine loads.</summary>
internal static class GpuSetup
{
    [ModuleInitializer]
    internal static void Initialize()
    {
        // BC (S3TC) textures on GPUs that cannot store them compressed (phones with Vulkan) are decoded to RGBA8.
        Gpu.CompressedDecoder = static (format, width, height, blocks) => format is >= GpuFormat.Bc1Rgb and <= GpuFormat.Bc3Rgba
            ? GlesCompatibility.DecodeS3tc((uint)format, width, height, blocks)
            : null;
    }
}
