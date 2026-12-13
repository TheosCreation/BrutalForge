using Brutal.ImGuiApi;
using Brutal.Numerics;
using BrutalForge.Runtime.Assets;
using BrutalForge.Runtime.Events;
using BrutalForge.Runtime.Scenes;

namespace BrutalForge.Runtime.UI;

/// <summary>A bounded scalar control connected to a public float property on a runtime target.</summary>
/// <remarks>Full reference: <seealso href="https://deviousdevs.co.nz/brutalforge/reference/BrutalForge.Runtime.UI.Slider.html">Open in Script Reference</seealso>.</remarks>
public sealed class Slider : UiComponent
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
    [JsonSerialization(Name = "min")]
    public float Minimum = 0;
    [JsonSerialization(Name = "max")]
    public float Maximum = 1;
    [JsonSerialization(Name = "default")]
    public float DefaultValue = 0;
    [JsonSerialization]
    public float FontSize = 32;
    [JsonSerialization]
    public Color Color = Color.White;
    [JsonSerialization]
    public Color HoverColor = Color.White;
    [JsonSerialization]
    public Color PressedColor = Color.Gray80;
    [JsonSerialization]
    public Sprite? Background = null;
    [JsonSerialization]
    public Sprite? Handle = null;
    public float GetValue(EventDispatcher events, string source) => Binding.Get(events, source, DefaultValue);
    public bool SetValue(EventDispatcher events, string source, float value)
    {
        if (!float.IsFinite(value) || !float.IsFinite(Minimum) || !float.IsFinite(Maximum) || Maximum < Minimum)
        {
            events.Report(source, "Slider requires a finite value and ordered finite limits.");
            return false;
        }
        return Binding.Set(events, source, Math.Clamp(value, Minimum, Maximum));
    }

    public override string? Narration(UiDrawContext context)
    {
        var key = Binding.IsConfigured ? context.Id + "/value" : UiDrawHelpers.Value(context.Component, "binding");
        var value = Binding.IsConfigured && context.Model.Events != null && !context.Preview
            ? GetValue(context.Model.Events, context.Id) : context.Model.Get(key) is float number ? number : DefaultValue;
        var span = Maximum - Minimum;
        return span is > 0 and <= 1.0001f && Minimum >= 0
            ? $"{(value - Minimum) / span * 100:0}%"
            : value.ToString(span <= 10 ? "0.##" : "0", System.Globalization.CultureInfo.CurrentCulture);
    }

    public override void Draw(UiDrawContext context)
    {
        var key = Binding.IsConfigured ? context.Id + "/value" : UiDrawHelpers.Value(context.Component, "binding");
        if (key.Length == 0)
            key = context.Id + "/value";
        var current = context.Model.Get(key);
        var value = Binding.IsConfigured && context.Model.Events != null && !context.Preview
            ? GetValue(context.Model.Events, context.Id)
            : current == null ? DefaultValue : Convert.ToSingle(current, System.Globalization.CultureInfo.InvariantCulture);
        var fraction = Math.Clamp((value - Minimum) / Math.Max(.001f, Maximum - Minimum), 0, 1);
        var tint = UiDrawHelpers.Tint(Color, context.Opacity);
        if (Background != null)
            context.Canvas.Image(Background, context.Rect.X, context.Rect.Y, context.Rect.Width, context.Rect.Height, null);
        else
            context.Canvas.Rect(context.Rect.X, context.Rect.Y, context.Rect.Width, context.Rect.Height, new ImColor8(40, 45, 52));
        context.Canvas.Rect(context.Rect.X, context.Rect.Y, context.Rect.Width * fraction, context.Rect.Height, tint);
        var hovered = false;
        var pressed = false;
        if (context.Interactive && context.Enabled)
        {
            ImGui.SetCursorScreenPos(context.Canvas.Point(context.Rect.X, context.Rect.Y));
            ImGui.InvisibleButton(BrutalForge.Runtime.Text.U8.Get("##" + context.Id), new float2(context.Rect.Width, context.Rect.Height) * context.Canvas.Scale);
            hovered = ImGui.IsItemHovered();
            pressed = ImGui.IsItemActive();
            var before = value;
            if (pressed)
                value = Minimum + (Maximum - Minimum) * Math.Clamp(((ImGui.GetIO().MousePos.X - context.Canvas.Offset.X) / context.Canvas.Scale - context.Rect.X) / Math.Max(1, context.Rect.Width), 0, 1);
            if (ImGui.IsItemFocused())
            {
                if (ImGui.IsKeyPressed(ImGuiKey.LeftArrow))
                    value = Math.Max(Minimum, value - (Maximum - Minimum) * .01f);
                if (ImGui.IsKeyPressed(ImGuiKey.RightArrow))
                    value = Math.Min(Maximum, value + (Maximum - Minimum) * .01f);
            }
            if (before != value)
            {
                if (Binding.IsConfigured && context.Model.Events != null && !context.Preview)
                    SetValue(context.Model.Events, context.Id, value);
                else
                    context.Model.Set(key, value);
            }
        }
        var handleWidth = Math.Min(context.Rect.Height, context.Rect.Width);
        var handleColor = UiDrawHelpers.Tint(pressed ? PressedColor : hovered ? HoverColor : Color, context.Opacity);
        var handleX = context.Rect.X + context.Rect.Width * Math.Clamp((value - Minimum) / Math.Max(.001f, Maximum - Minimum), 0, 1) - handleWidth * .5f;
        if (Handle != null)
            context.Canvas.Image(Handle, handleX, context.Rect.Y, handleWidth, context.Rect.Height, handleColor);
        else
            context.Canvas.Rect(handleX, context.Rect.Y, handleWidth, context.Rect.Height, handleColor);
    }
}
