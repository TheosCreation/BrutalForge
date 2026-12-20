using BrutalForge.Runtime.Assets;
using BrutalForge.Runtime.DependencyInjection;
using BrutalForge.Runtime.Events;
using BrutalForge.Runtime.Input;
using BrutalForge.Runtime.Scenes;

namespace BrutalForge.Runtime.UI;

/// <summary>A clickable UI component with an inline label and authored click connection.</summary>
/// <remarks>Full reference: <seealso href="https://deviousdevs.co.nz/brutalforge/docs/api/BrutalForge.Runtime.UI.Button.html">Open in Script Reference</seealso>.</remarks>
public sealed class Button : UiComponent
{
    [JsonSerialization]
    public Text Label = new() { Content = "", Alignment = TextAlignment.Center };

    /// <summary>Tint applied to the button background sprite.</summary>
    [JsonSerialization(Name = "buttonColor")]
    public Color Color = Color.White;

    [JsonSerialization]
    public Color HoverColor = Color.White;

    [JsonSerialization]
    public Color PressedColor = Color.Gray80;

    /// <summary>Optional solid background shown while pressed and on the click frame.</summary>
    [JsonSerialization]
    public Color PressedFillColor = Color.Clear;

    [JsonSerialization]
    public Color DisabledColor = Color.Gray50;

    [JsonSerialization]
    public Sprite? Background = null;

    [JsonSerialization]
    public AudioClip? HoverSound = null;

    [JsonSerialization]
    public AudioClip? ClickSound = null;

    [JsonSerialization(Flatten = true)]
    public ClickBindingSettings Click = new();

    /// <summary>
    /// Lets buttons and other controls drawn over this one (its children, for example) take the pointer where they are, so a
    /// whole card can be one button around smaller ones. Its highlight is then an outline in <see cref="HoverColor"/> around
    /// it instead of tinting its children.
    /// </summary>
    [JsonSerialization]
    public bool AllowOverlap = false;

    /// <summary>Resolves the authored connection and optional model expressions for a particular click.</summary>
    public ClickBinding OnClick(string source, Func<string, string>? expand = null) => Click.ToBinding(source, expand);
    /// <summary>Replaces the connection in C# storage. Its fields are persisted at the next save boundary.</summary>
    public void SetOnClick(ClickBinding binding) => Click = ClickBindingSettings.FromBinding(binding);

    public override void Draw(UiDrawContext context)
    {
        if (Background != null)
            context.Canvas.Image9Slice(Background, context.Rect.X, context.Rect.Y, context.Rect.Width, context.Rect.Height,
                UiDrawHelpers.Tint(Color, context.Opacity));
        var textColor = UiDrawHelpers.Tint(UiDrawHelpers.Bound(context.Model, Label.ColorBinding, Label.Color), context.Opacity);
        var label = Label.Content.Length > 0 ? context.Model.Expand(context.Localize(Label.Content), context.Canvas.Localization) : context.Text;
        var font = (Label.AutoSize || context.AutoSize)
            ? UiDrawHelpers.FitFont(context, label, context.AutoSize ? context.AutoSizeMin : Label.MinSize,
                context.AutoSize && context.AutoSizeMax > 0 ? context.AutoSizeMax : Label.MaxSize ?? Math.Max(Label.FontSize, context.Font), Label.RichText || context.RichText,
                !Label.Alignment.ToString().Equals("Center", StringComparison.OrdinalIgnoreCase) ? 16 : 0)
            : context.Font;
        var alignment = Label.Alignment.ToString().ToLowerInvariant();
        var clicked = false;
        var selected = false;
        var hoverStarted = false;
        var rich = Label.RichText || context.RichText;
        var chromatic = Label.Chromatic;
        if (context.Interactive && context.Enabled)
            clicked = context.Canvas.Button(context.Id, label, context.Rect.X, context.Rect.Y, context.Rect.Width, context.Rect.Height,
                out selected, out hoverStarted, font, UiDrawHelpers.Value(context.Component, "border") == "true", richText: rich,
                chromatic: chromatic, textColor: textColor, alignment: alignment, highlightAlpha: context.Opacity,
                hoverTextColor: UiDrawHelpers.Tint(HoverColor, context.Opacity), pressedTextColor: PressedFillColor.A > 0 ? textColor : UiDrawHelpers.Tint(PressedColor, context.Opacity),
                pressedFillColor: UiDrawHelpers.Tint(PressedFillColor, context.Opacity), allowOverlap: AllowOverlap);
        else
        {
            if (UiDrawHelpers.Value(context.Component, "border") == "true")
                context.Canvas.Outline(context.Rect.X, context.Rect.Y, context.Rect.Width, context.Rect.Height, textColor, 2);
            var width = rich ? context.Canvas.RichTextWidth(label, font) : context.Canvas.TextWidth(label, font);
            var x = alignment switch
            {
                "left" => context.Rect.X + 8,
                "right" => context.Rect.X + context.Rect.Width - 8 - width,
                _ => context.Rect.X + context.Rect.Width * .5f
            };
            var y = context.Rect.Y + (context.Rect.Height - (rich ? context.Canvas.RichTextHeight(label, font) : context.Canvas.TextHeight(label, font))) * .5f + (rich ? font * .12f : 0);
            var displayedTextColor = context.Enabled ? textColor : UiDrawHelpers.Tint(DisabledColor, context.Opacity);
            if (rich)
                context.Canvas.RichText(label, x, y, font, alignment == "center", displayedTextColor, chromatic);
            else
                context.Canvas.Text(label, x, y, font, displayedTextColor, alignment == "center", chromatic);
        }
        if (AllowOverlap)
        {
            if (selected)
                context.Canvas.Outline(context.Rect.X, context.Rect.Y, context.Rect.Width, context.Rect.Height, UiDrawHelpers.Tint(HoverColor, context.Opacity), 3,
                    UiDrawHelpers.Number(context.Component, "outlineRounding", 0, context.Model));
            selected = false;
        }
        context.ChildHighlighted = selected;
        if (clicked)
        {
            context.Model.PlayUiAudio(ClickSound ?? context.Model.Get("buttonClickSound") as AudioClip, .55f);
            Click.ToBinding(context.Id, context.Model.Expand).Dispatch(context.Model.Events ?? new EventDispatcher(), action =>
            {
                context.Model.ActionSources[action] = context.Id;
                context.Actions.Add(action);
            });
        }
        else if (hoverStarted)
            context.Model.PlayUiAudio(HoverSound ?? context.Model.Get("buttonHoverSound") as AudioClip, .25f);
    }
}
