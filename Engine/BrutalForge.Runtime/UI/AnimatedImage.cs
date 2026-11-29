using BrutalForge.Runtime.Scenes;
using BrutalForge.Runtime.Assets;

namespace BrutalForge.Runtime.UI;

/// <summary>A sequence of sprite frames selected by the UI host's model binding.</summary>
/// <remarks>Full reference: <seealso href="file:///C:/Users/Theo/RiderProjects/HelloBrutal/.build/ScriptReference/BrutalForge.Runtime.UI.AnimatedImage.html">Open in Script Reference</seealso>.</remarks>
public sealed class AnimatedImage : UiComponent
{
    [JsonSerialization]
    public Sprite[] Frames = [];
    [JsonSerialization]
    public string Binding = "";
    [JsonSerialization]
    public Color Color = Color.White;
    [JsonSerialization]
    public bool PreserveAspect = false;

    public override void Draw(UiDrawContext context)
    {
        if (Frames.Length == 0)
            return;
        var ready = Binding.Length > 0 && context.Model.Get(Binding) is true;
        var frame = Frames[ready ? ^1 : 0];
        if (frame != null)
            context.Canvas.Image(frame, context.Rect.X, context.Rect.Y, context.Rect.Width, context.Rect.Height,
            context.ParentHighlighted ? Canvas.ButtonHighlightColor : UiDrawHelpers.Tint(Color, context.Opacity), PreserveAspect);
    }
}
