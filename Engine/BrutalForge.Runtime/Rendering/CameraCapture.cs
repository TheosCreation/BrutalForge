using System.Globalization;
using Brutal.Numerics;
using BrutalForge.Graphics;
using static BrutalForge.Graphics.Gpu;

namespace BrutalForge.Runtime.Rendering;

/// <summary>
/// Turns a camera render into a PNG: reads a rendered view texture back from the GPU, averages supersampled pixels down to
/// the wanted size and writes the file. The editor's Game view (Render Camera to PNG, and <c>--render-camera</c>) uses it.
/// </summary>
public static class CameraCapture
{
    /// <summary>Named output sizes offered by the editor.</summary>
    public static IReadOnlyList<(string Name, int2 Size)> Presets { get; } =
    [
        ("3840 x 1240 (Steam library hero)", new(3840, 1240)),
        ("1438 x 410 (wide banner)", new(1438, 410)),
        ("1920 x 1080 (HD)", new(1920, 1080)),
        ("2560 x 1440 (QHD)", new(2560, 1440)),
        ("3840 x 2160 (4K)", new(3840, 2160)),
        ("1232 x 706 (Steam main capsule)", new(1232, 706)),
        ("1080 x 1920 (vertical)", new(1080, 1920)),
        ("2048 x 2048 (square)", new(2048, 2048)),
    ];

    /// <summary>How many times larger than the output the view is drawn, then averaged down, to smooth edges.</summary>
    public const int DefaultSupersample = 2;

    /// <summary>The largest render target side the capture asks for; supersampling is reduced to stay within it.</summary>
    public const int MaxRenderSide = 8192;

    /// <summary>Parses "3840x1240" (or "3840 x 1240").</summary>
    public static bool TryParseSize(string? text, out int2 size)
    {
        size = default;
        var parts = text?.Split(['x', 'X', '*'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts is not { Length: 2 }
            || !int.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out var width)
            || !int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var height)
            || width < 1 || height < 1 || width > MaxRenderSide || height > MaxRenderSide)
            return false;
        size = new(width, height);
        return true;
    }

    /// <summary>Parses a comma-separated list of sizes, such as "3840x1240,1438x410".</summary>
    public static bool TryParseSizes(string? text, out int2[] sizes)
    {
        var parsed = new List<int2>();
        foreach (var part in (text ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (!TryParseSize(part, out var size))
            {
                sizes = [];
                return false;
            }
            parsed.Add(size);
        }
        sizes = [.. parsed];
        return sizes.Length > 0;
    }

    /// <summary>The supersample factor actually used for <paramref name="size"/>: at most <paramref name="wanted"/>, within <see cref="MaxRenderSide"/>.</summary>
    public static int Supersample(int2 size, int wanted = DefaultSupersample)
    {
        var factor = Math.Max(1, wanted);
        while (factor > 1 && (size.X * factor > MaxRenderSide || size.Y * factor > MaxRenderSide))
            factor--;
        return factor;
    }

    /// <summary>
    /// Reads an RGBA8 view texture of <paramref name="width"/> x <paramref name="height"/> (rows bottom first, as rendered)
    /// and returns it top row first, opaque, averaged down by <paramref name="supersample"/>.
    /// </summary>
    public static unsafe byte[] ReadTexture(uint texture, int width, int height, int supersample = 1)
    {
        if (texture == 0 || width < 1 || height < 1)
            throw new ArgumentException("There is no rendered view to read.");
        var pixels = new byte[checked(width * height * 4)];
        BindTexture(TextureTarget.Texture2D, texture);
        PixelStorei(PixelStore.PackAlignment, 1);
        fixed (byte* data = pixels)
            GetTexImage(TextureTarget.Texture2D, 0, PixelLayout.Rgba, PixelType.UnsignedByte, data);
        PixelStorei(PixelStore.PackAlignment, 4);
        BindTexture(TextureTarget.Texture2D, default);
        return Downsample(pixels, width, height, Math.Max(1, supersample), flip: true);
    }

    /// <summary>Box-filters RGBA8 pixels down by <paramref name="factor"/>, optionally flipping rows, and makes them opaque.</summary>
    public static byte[] Downsample(byte[] rgba, int width, int height, int factor, bool flip)
    {
        var outWidth = width / factor;
        var outHeight = height / factor;
        var result = new byte[outWidth * outHeight * 4];
        var samples = factor * factor;
        Parallel.For(0, outHeight, y =>
        {
            var target = (flip ? outHeight - 1 - y : y) * outWidth * 4;
            for (var x = 0; x < outWidth; x++, target += 4)
            {
                int r = 0, g = 0, b = 0;
                for (var sy = 0; sy < factor; sy++)
                {
                    var source = ((y * factor + sy) * width + x * factor) * 4;
                    for (var sx = 0; sx < factor; sx++, source += 4)
                    {
                        r += rgba[source];
                        g += rgba[source + 1];
                        b += rgba[source + 2];
                    }
                }
                result[target] = (byte)((r + samples / 2) / samples);
                result[target + 1] = (byte)((g + samples / 2) / samples);
                result[target + 2] = (byte)((b + samples / 2) / samples);
                result[target + 3] = 255;
            }
        });
        return result;
    }

    /// <summary>Writes top-row-first RGBA8 pixels to <paramref name="path"/> as a PNG, creating its folder.</summary>
    public static void SavePng(string path, byte[] rgba, int width, int height)
    {
        if (Path.GetDirectoryName(Path.GetFullPath(path)) is { Length: > 0 } directory)
            Directory.CreateDirectory(directory);
        File.WriteAllBytes(path, Projects.PlayerSettings.Png(rgba, width, height));
    }

    /// <summary>A file name for a capture of <paramref name="scene"/>: <c>Screenshots/&lt;scene&gt;-&lt;time&gt;.png</c> under <paramref name="projectDirectory"/>.</summary>
    public static string DefaultPath(string projectDirectory, string scene, int2 size)
    {
        var name = string.Concat(scene.Select(c => Path.GetInvalidFileNameChars().Contains(c) || c == ' ' ? '_' : c));
        return Path.Combine(projectDirectory, "Screenshots", $"{name}-{size.X}x{size.Y}-{DateTime.Now:yyyyMMdd-HHmmss}.png");
    }
}
