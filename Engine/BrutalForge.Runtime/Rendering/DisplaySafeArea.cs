using System.Globalization;
using Brutal.Numerics;

namespace BrutalForge.Runtime.Rendering;

/// <summary>
/// The part of the game's window that the screen shows in full: phones cut the window's edges with camera cut-outs and
/// rounded corners. Screen-anchored text such as the frame-rate counter is placed inside it. Platform backends report the
/// insets with <see cref="Report"/> (the Android activity does from its window insets); elsewhere the whole window is safe.
/// <c>BRUTALFORGE_SAFE_AREA=left,top,right,bottom</c> (fractions of the window, e.g. <c>0.04,0.03,0,0</c>) simulates one
/// on desktop.
/// </summary>
public static class DisplaySafeArea
{
    // Replaced as a whole, so readers on other threads always see one consistent set.
    private static float4[] fractions = [Simulated()];

    /// <summary>The unsafe margins as fractions of the window's width and height: left, top, right, bottom.</summary>
    public static float4 Fractions => fractions[0];

    /// <summary>Whether any edge has an unsafe margin.</summary>
    public static bool Any => Fractions != float4.Zero;

    /// <summary>The unsafe margins (left, top, right, bottom) in a space <paramref name="size"/> units across, such as ImGui's display size.</summary>
    public static float4 Insets(float2 size)
    {
        var f = Fractions;
        return new float4(f.X * size.X, f.Y * size.Y, f.Z * size.X, f.W * size.Y);
    }

    /// <summary>
    /// Called by a platform backend (any thread) with the unsafe margins in pixels of a window <paramref name="width"/> x
    /// <paramref name="height"/> pixels in size.
    /// </summary>
    public static void Report(float left, float top, float right, float bottom, float width, float height)
    {
        if (!(width > 0) || !(height > 0))
            return;
        static float Clamp(float value) => float.IsFinite(value) ? Math.Clamp(value, 0, .45f) : 0;
        fractions = [new float4(Clamp(left / width), Clamp(top / height), Clamp(right / width), Clamp(bottom / height))];
    }

    private static float4 Simulated()
    {
        var parts = Environment.GetEnvironmentVariable("BRUTALFORGE_SAFE_AREA")?.Split(',');
        if (parts is not { Length: 4 })
            return float4.Zero;
        var values = new float[4];
        for (var i = 0; i < 4; i++)
            if (!float.TryParse(parts[i], NumberStyles.Float, CultureInfo.InvariantCulture, out values[i]))
                return float4.Zero;
        return new float4(values[0], values[1], values[2], values[3]);
    }
}
