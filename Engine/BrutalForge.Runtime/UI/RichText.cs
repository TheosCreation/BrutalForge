using BrutalForge.Runtime.Scenes;

namespace BrutalForge.Runtime.UI;

/// <summary>Rich text with inline input sprites, authored alignment, and optional fitting.</summary>
public sealed class RichText : UiComponent
{
    [JsonSerialization] public string Content = "";
    [JsonSerialization] public float FontSize = 40;
    [JsonSerialization] public TextAlignment Alignment = TextAlignment.Left;
    [JsonSerialization] public bool AutoSize;
    [JsonSerialization] public float MinSize = 1;
    [JsonSerialization] public float? MaxSize = null;
    [JsonSerialization] public Color Color = Color.White;

    public override void Draw(UiDrawContext context)
    {
        var text = Content.Length > 0 ? context.Model.Expand(context.Localize(Content), context.Canvas?.Localization) : context.Text;
        var font = context.Font;
        if (AutoSize || context.AutoSize)
        {
            var minimum = context.AutoSize ? context.AutoSizeMin : MinSize;
            var maximum = context.AutoSize && context.AutoSizeMax > 0 ? context.AutoSizeMax : MaxSize ?? Math.Max(FontSize, font);
            font = UiDrawHelpers.FitFont(context, text, minimum, maximum, true);
        }
        var width = context.Canvas.RichTextWidth(text, font);
        var x = Alignment switch
        {
            TextAlignment.Center => context.Rect.X + context.Rect.Width * .5f,
            TextAlignment.Right => context.Rect.X + context.Rect.Width - width,
            _ => context.Rect.X
        };
        var tint = context.ParentHighlighted ? Canvas.ButtonHighlightColor : UiDrawHelpers.Tint(Color, context.Opacity);
        context.Canvas.RichText(text, x, context.Rect.Y + ((AutoSize || context.AutoSize) ? font * .12f : 0), font,
            Alignment == TextAlignment.Center, tint);
    }
}
