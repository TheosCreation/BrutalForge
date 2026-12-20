using BrutalForge.Runtime.Assets;
using BrutalForge.Runtime.Events;
using BrutalForge.Runtime.Scenes;

namespace BrutalForge.Runtime.UI;

/// <summary>A checkbox connected to a public boolean property on a runtime target.</summary>
/// <remarks>Full reference: <seealso href="https://deviousdevs.co.nz/brutalforge/docs/api/BrutalForge.Runtime.UI.Toggle.html">Open in Script Reference</seealso>.</remarks>
public sealed class Toggle : UiComponent
{
    [JsonSerialization]
    public string ValueTarget = "";
    [JsonSerialization]
    public string ValueProperty = "";
    public ValueBinding Binding
    {
        get => new(ValueTarget, ValueProperty); set
        {
            ValueTarget = value.Target;
            ValueProperty = value.Property;
        }
    }
    [JsonSerialization(Name = "default")]
    public bool DefaultValue = false;
    [JsonSerialization]
    public float FontSize = 40;
    /// <summary>Tint applied to the background sprite (or the fallback box).</summary>
    [JsonSerialization]
    public Color Color = Color.White;
    /// <summary>Tint applied to the checked-state sprite (<see cref="Cross"/>) or fallback "X" mark while the toggle is on.</summary>
    [JsonSerialization]
    public Color CheckColor = Color.White;
    [JsonSerialization]
    public Color HoverColor = Color.White;
    [JsonSerialization]
    public Color PressedColor = Color.Gray80;
    [JsonSerialization]
    public Sprite? Background = null;
    [JsonSerialization]
    public Sprite? Cross = null;
    public bool GetValue(EventDispatcher events, string source) => Binding.Get(events, source, DefaultValue);
    public bool SetValue(EventDispatcher events, string source, bool value) => Binding.Set(events, source, value);

    public override string? Narration(UiDrawContext context)
    {
        var key = Binding.IsConfigured ? context.Id + "/value" : UiDrawHelpers.Value(context.Component, "binding");
        var state = Binding.IsConfigured && context.Model.Events != null && !context.Preview
            ? GetValue(context.Model.Events, context.Id) : context.Model.Get(key) is bool value ? value : DefaultValue;
        return context.Speech(state ? "On" : "Off");
    }

    public override void Draw(UiDrawContext context)
    {
        var key = Binding.IsConfigured ? context.Id + "/value" : UiDrawHelpers.Value(context.Component, "binding");
        if (key.Length == 0)
            key = context.Id + "/value";
        var state = Binding.IsConfigured && context.Model.Events != null && !context.Preview
            ? GetValue(context.Model.Events, context.Id) : context.Model.Get(key) is bool value ? value : DefaultValue;
        if (Background != null)
            context.Canvas.Image(Background, context.Rect.X, context.Rect.Y, context.Rect.Width, context.Rect.Height,
            UiDrawHelpers.Tint(Color, context.Opacity));
        else
            context.Canvas.Rect(context.Rect.X, context.Rect.Y, context.Rect.Width, context.Rect.Height, new Brutal.ImGuiApi.ImColor8(50, 50, 50));
        if (context.Interactive && context.Enabled)
        {
            if (context.Canvas.Button(context.Id, Cross == null && state ? "X" : "", context.Rect.X, context.Rect.Y, context.Rect.Width, context.Rect.Height,
                out _, FontSize, textColor: UiDrawHelpers.Tint(CheckColor, context.Opacity), hoverTextColor: UiDrawHelpers.Tint(HoverColor, context.Opacity),
                pressedTextColor: UiDrawHelpers.Tint(PressedColor, context.Opacity)))
            {
                if (Binding.IsConfigured && context.Model.Events != null && !context.Preview)
                    SetValue(context.Model.Events, context.Id, !state);
                else
                    context.Model.Set(key, !state);
            }
        }
        if (state)
        {
            if (Cross != null)
                context.Canvas.Image(Cross, context.Rect.X, context.Rect.Y, context.Rect.Width, context.Rect.Height,
                UiDrawHelpers.Tint(CheckColor, context.Opacity));
            else if (!context.Interactive || !context.Enabled)
                context.Canvas.Text("X", context.Rect.X + context.Rect.Width * .5f, context.Rect.Y + (context.Rect.Height - FontSize) * .5f, FontSize,
                    UiDrawHelpers.Tint(CheckColor, context.Opacity), true);
        }
    }
}
