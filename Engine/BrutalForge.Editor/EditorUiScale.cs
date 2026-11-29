using Brutal.ImGuiApi;
using Brutal.Numerics;

namespace BrutalForge.Editor;

// Keep the theme's unscaled metrics: ScaleAllSizes rounds, so multiplying the previous
// frame's style during a resize would accumulate rounding errors and drift.
internal sealed class EditorUiScale
{
    private ImGuiStyle baseline;
    private bool initialized;
    internal float Scale { get; private set; } = 1;
    private float appliedScale = float.NaN;

    internal unsafe void SetTheme(bool light)
    {
        var style = ImGui.GetStyle();
        var dpi = style.FontScaleDpi;
        if (initialized)
            *style.Ptr = baseline;
        style.FontScaleDpi = dpi;
        EditorTheme.Apply(light);
        baseline = *style.Ptr;
        initialized = true;
        appliedScale = float.NaN;
    }

    internal static float Calculate(float2 size, float preference)
    {
        if (!float.IsFinite(preference) || preference is < .75f or > 2)
            preference = 1;
        if (!float.IsFinite(size.X) || !float.IsFinite(size.Y) || size.X <= 0 || size.Y <= 0)
            return preference;
        // The editor starts at 1440x900 logical pixels. Compact windows retain readable
        // 12px default text; larger windows continue to respect the user's chosen scale.
        return preference * Math.Clamp(Math.Min(size.X / 1440, size.Y / 900), .75f, 1);
    }

    internal unsafe void Apply(float2 size, float preference)
    {
        if (!initialized) SetTheme(false);
        Scale = Calculate(size, preference);
        if (Scale == appliedScale) return;
        var style = ImGui.GetStyle();
        var dpi = style.FontScaleDpi;
        *style.Ptr = baseline;
        style.ScaleAllSizes(Scale);
        style.FontScaleMain = Scale;
        style.FontScaleDpi = dpi;
        appliedScale = Scale;
    }
}
