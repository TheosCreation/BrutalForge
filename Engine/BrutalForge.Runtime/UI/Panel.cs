using BrutalForge.Runtime.Scenes;

namespace BrutalForge.Runtime.UI;

/// <summary>A filled UI rectangle with an authored color and corner radius.</summary>
/// <remarks>Full reference: <seealso href="https://deviousdevs.co.nz/brutalforge/reference/BrutalForge.Runtime.UI.Panel.html">Open in Script Reference</seealso>.</remarks>
public sealed class Panel : UiComponent
{
    [JsonSerialization]
    public Color Color = Color.Black.WithAlpha(.9f);
    [JsonSerialization]
    public float Rounding = 0;

    public override void Draw(UiDrawContext context)
        => context.Canvas.Rect(context.Rect.X, context.Rect.Y, context.Rect.Width, context.Rect.Height,
            UiDrawHelpers.Tint(Accessibility.UiAccessibility.HighContrast ? HighContrast(Color) : Color, context.Opacity), Rounding);

    // High contrast: backing panels become nearly opaque and darker so text on them stands out.
    private static Color HighContrast(Color color) =>
        color.A < .3f ? color : new Color(color.R * .3f, color.G * .3f, color.B * .3f, MathF.Max(color.A, .97f));
}
