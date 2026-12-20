using BrutalForge.Runtime.Scenes;

namespace BrutalForge.Runtime.UI;

/// <summary>An editable text component rendered by the UI host.</summary>
/// <remarks>Full reference: <seealso href="https://deviousdevs.co.nz/brutalforge/docs/api/BrutalForge.Runtime.UI.Text.html">Open in Script Reference</seealso>.</remarks>
public sealed class Text : UiComponent
{
    [JsonSerialization]
    public string Content = "Text";

    [JsonSerialization]
    public float FontSize = 40;

    [JsonSerialization]
    public bool RichText = false;

    [JsonSerialization]
    public bool AutoSize = false;

    [JsonSerialization]
    public float MinSize = 1;

    [JsonSerialization]
    public float? MaxSize = null;

    [JsonSerialization]
    public Color Color = Color.White;

    /// <summary>Model value (a <see cref="BrutalForge.Runtime.Color"/> or "r g b a" text) that replaces <see cref="Color"/>,
    /// such as the highlighted tab of a leaderboard. Empty uses <see cref="Color"/>.</summary>
    [JsonSerialization]
    public string ColorBinding = "";

    [JsonSerialization]
    public TextAlignment Alignment = TextAlignment.Left;

    [JsonSerialization]
    public bool Chromatic = true;

    public override void Draw(UiDrawContext context)
    {
        var text = Content.Length > 0 ? context.Model.Expand(context.Localize(Content), context.Canvas.Localization) : context.Text;
        var font = context.Font;
        if (AutoSize || context.AutoSize)
        {
            var minimum = context.AutoSize ? context.AutoSizeMin : MinSize;
            var maximum = context.AutoSize && context.AutoSizeMax > 0 ? context.AutoSizeMax : MaxSize ?? Math.Max(FontSize, font);
            font = UiDrawHelpers.FitFont(context, text, minimum, maximum, RichText);
        }
        var textWidth = RichText ? context.Canvas.RichTextWidth(text, font) : context.Canvas.TextWidth(text, font);
        var x = Alignment switch
        {
            TextAlignment.Center => context.Rect.X + context.Rect.Width * .5f,
            TextAlignment.Right => context.Rect.X + context.Rect.Width - textWidth,
            _ => context.Rect.X
        };
        var tint = context.ParentHighlighted ? Canvas.ButtonHighlightColor : UiDrawHelpers.Tint(UiDrawHelpers.Bound(context.Model, ColorBinding, Color), context.Opacity);
        if (RichText)
            context.Canvas.RichText(text, x, context.Rect.Y + ((AutoSize || context.AutoSize) ? font * .12f : 0), font, Alignment == TextAlignment.Center, tint, Chromatic);
        else
            context.Canvas.Text(text, x, context.Rect.Y, font, tint, Alignment == TextAlignment.Center, Chromatic);
    }
}
