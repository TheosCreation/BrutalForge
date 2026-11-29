using BrutalForge.Runtime.Scenes;

namespace BrutalForge.Runtime.UI;

/// <summary>A rectangular UI outline with authored color and line thickness.</summary>
/// <remarks>Full reference: <seealso href="file:///C:/Users/Theo/RiderProjects/HelloBrutal/.build/ScriptReference/BrutalForge.Runtime.UI.Outline.html">Open in Script Reference</seealso>.</remarks>
public sealed class Outline : UiComponent
{
    [JsonSerialization]
    public Color Color = Color.White;
    [JsonSerialization]
    public float Thickness = 2;

    public override void Draw(UiDrawContext context)
        => context.Canvas.Outline(context.Rect.X, context.Rect.Y, context.Rect.Width, context.Rect.Height,
            UiDrawHelpers.Tint(Color, context.Opacity), Thickness);
}
