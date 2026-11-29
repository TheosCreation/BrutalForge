using Brutal.Numerics;

namespace BrutalForge.Runtime.UI;

internal static class TextAutoSize
{
    // Measure at an ordinary size. Font backends can clamp very large baked
    // sizes, so measuring at the authored maximum gives an incorrect ratio.
    internal static float Fit(float2 bounds, float minimum, float maximum, Func<float, float2> measure)
    {
        if (bounds.X <= 0 || bounds.Y <= 0 || maximum <= 0)
            return 0;
        maximum = Math.Max(0, maximum);
        minimum = Math.Clamp(minimum, 0, maximum);
        var sample = measure(32);
        if (sample.X <= 0 && sample.Y <= 0)
            return Math.Clamp(bounds.Y, minimum, maximum);
        var fit = Math.Min(bounds.X / Math.Max(.001f, sample.X), bounds.Y / Math.Max(.001f, sample.Y)) * 32;
        var size = Math.Clamp(fit, minimum, maximum);
        // Account for pixel rounding at the final size, without ever asking
        // the font atlas to bake the potentially enormous authored maximum.
        for (var i = 0; i < 4 && size > minimum; i++)
        {
            var measured = measure(size);
            var ratio = Math.Min(bounds.X / Math.Max(.001f, measured.X), bounds.Y / Math.Max(.001f, measured.Y));
            if (ratio >= 1)
                break;
            size = Math.Max(minimum, size * ratio * .995f);
        }
        return size;
    }
}
