using BrutalForge.Runtime.Scenes;

namespace BrutalForge.Runtime.UI;

/// <summary>A filled UI rectangle with an authored color and corner radius.</summary>
/// <remarks>Full reference: <seealso href="file:///C:/Users/Theo/RiderProjects/HelloBrutal/.build/ScriptReference/BrutalForge.Runtime.UI.Panel.html">Open in Script Reference</seealso>.</remarks>
public sealed class Panel : UiComponent
{
    [JsonSerialization]
    public Color Color = Color.Black.WithAlpha(.9f);
    [JsonSerialization]
    public float Rounding = 0;

    public override void Draw(UiDrawContext context)
        => context.Canvas.Rect(context.Rect.X, context.Rect.Y, context.Rect.Width, context.Rect.Height,
            UiDrawHelpers.Tint(Color, context.Opacity), Rounding);
}
