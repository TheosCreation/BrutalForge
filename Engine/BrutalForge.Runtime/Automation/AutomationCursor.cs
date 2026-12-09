using Brutal.ImGuiApi;
using Brutal.Numerics;

namespace BrutalForge.Runtime.Automation;

/// <summary>
/// Draws the automation's fake mouse pointer over everything in the window, so recordings show where it points and clicks:
/// an arrow that dips while a button is held and a ring that spreads from each click.
/// </summary>
public static class AutomationCursor
{
    // An arrow pointer outline, tip at the origin, in window units at scale 1.
    private static readonly float2[] Arrow =
    [
        new(0, 0), new(0, 17), new(4.2f, 13.2f), new(7.2f, 20f), new(10f, 18.8f), new(7.1f, 12.2f), new(12.4f, 12.2f),
    ];

    /// <summary>Draws the pointer of <paramref name="driver"/> when it is visible. Call between ImGui's new frame and render.</summary>
    public static void Draw(AutomationDriver? driver)
    {
        if (driver is not { CursorVisible: true })
            return;
        var io = ImGui.GetIO();
        var scale = new float2(Math.Max(driver.PixelScale.X, .01f), Math.Max(driver.PixelScale.Y, .01f));
        var tip = driver.CursorPixels / scale;
        // Readable at recording sizes: about 1.5% of the window height.
        var size = Math.Clamp(io.DisplaySize.Y / 900f, 1f, 2.4f) * 1.35f;
        var draw = ImGui.GetForegroundDrawList();
        var ripple = driver.SecondsSinceClick;
        if (ripple is >= 0 and < .45)
        {
            var t = (float)(ripple / .45);
            var alpha = (byte)(200 * (1 - t));
            draw.AddCircleFilled(tip, (8 + 26 * t) * size, new ImColor8(255, 214, 64, (byte)(alpha / 3)));
            draw.AddCircle(tip, (8 + 26 * t) * size, new ImColor8(255, 214, 64, alpha), 0, 2.5f * size);
        }
        var press = driver.MouseHeld ? .88f : 1f;
        Span<float2> points = stackalloc float2[Arrow.Length];
        for (var index = 0; index < Arrow.Length; index++)
            points[index] = tip + Arrow[index] * size * press;
        // Shadow, white body as a fan of triangles (the outline is not convex), black edge.
        var shadow = new float2(1.5f, 2f) * size;
        Fill(draw, points, shadow, new ImColor8(0, 0, 0, 70));
        Fill(draw, points, float2.Zero, new ImColor8(255, 255, 255, 255));
        for (var index = 0; index < points.Length; index++)
            draw.AddLine(points[index], points[(index + 1) % points.Length], new ImColor8(0, 0, 0, 255), 1.4f * size);
    }

    private static void Fill(ImDrawListPtr draw, ReadOnlySpan<float2> points, float2 offset, ImColor8 color)
    {
        // Two convex pieces: the head (0,1,2,5,6) and the tail (2,3,4,5).
        draw.AddTriangleFilled(points[0] + offset, points[1] + offset, points[2] + offset, color);
        draw.AddTriangleFilled(points[0] + offset, points[2] + offset, points[5] + offset, color);
        draw.AddTriangleFilled(points[0] + offset, points[5] + offset, points[6] + offset, color);
        draw.AddTriangleFilled(points[2] + offset, points[3] + offset, points[4] + offset, color);
        draw.AddTriangleFilled(points[2] + offset, points[4] + offset, points[5] + offset, color);
    }
}
