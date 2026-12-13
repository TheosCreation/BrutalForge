using BrutalForge.Runtime.Assets;
using BrutalForge.Runtime.Scenes;
using BrutalForge.Runtime.Events;
using Brutal.ImGuiApi;
using Brutal.Numerics;
using BrutalForge.Runtime.Text;

namespace BrutalForge.Runtime.UI;

/// <summary>An integer selection connected to a public integer property on a runtime target.</summary>
/// <remarks>Full reference: <seealso href="https://deviousdevs.co.nz/brutalforge/reference/BrutalForge.Runtime.UI.Dropdown.html">Open in Script Reference</seealso>.</remarks>
public sealed class Dropdown : UiComponent
{
    [JsonSerialization] public string ValueTarget = "";
    [JsonSerialization] public string ValueProperty = "";
    public ValueBinding Binding
    {
        get => new(ValueTarget, ValueProperty); set
        {
            ValueTarget = value.Target;
            ValueProperty = value.Property;
        }
    }
    [JsonSerialization(Name = "default")] public int DefaultValue = 0;
    [JsonSerialization] public string[] Options = ["First", "Second"];
    [JsonSerialization] public float FontSize = 32;
    [JsonSerialization] public Color HoverColor = Color.White;
    [JsonSerialization] public Color PressedColor = Color.Gray80;
    [JsonSerialization] public Color SelectedColor = Color.Gray50;
    [JsonSerialization] public Sprite? Background = null;
    [JsonSerialization] public Sprite? Arrow = null;
    public int GetValue(EventDispatcher events, string source) => Binding.Get(events, source, DefaultValue);
    public bool SetValue(EventDispatcher events, string source, int value) => Binding.Set(events, source, value);
    public string[] GetOptions(EventDispatcher events, string source)
    {
        var dynamic = Binding.Options(events, source);
        if (dynamic != null)
            return dynamic;
        if (Binding.IsConfigured)
        {
            try
            {
                var target = events.ResolveReference(Binding.Target, typeof(object))!;
                var property = target.GetType().GetProperty(Binding.Property, System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance);
                if (property != null && property.PropertyType.IsEnum)
                    return Enum.GetNames(property.PropertyType);
            }
            catch { }
        }
        return Options;
    }

    public override string? Narration(UiDrawContext context)
    {
        var typed = Binding.IsConfigured && context.Model.Events != null && !context.Preview;
        var key = Binding.IsConfigured ? context.Id + "/value" : UiDrawHelpers.Value(context.Component, "binding");
        if (key.Length == 0)
            key = context.Id + "/value";
        var choices = typed ? GetOptions(context.Model.Events!, context.Id) : context.Model.Choices.GetValueOrDefault(key) ?? Options;
        if (choices.Length == 0)
            return null;
        var value = typed ? GetValue(context.Model.Events!, context.Id) : context.Model.Get(key) is int selected ? selected : DefaultValue;
        return context.Speech(choices[Math.Clamp(value, 0, choices.Length - 1)]);
    }

    public override void Draw(UiDrawContext context)
    {
        var typed = Binding.IsConfigured;
        var key = typed ? context.Id + "/value" : UiDrawHelpers.Value(context.Component, "binding");
        if (key.Length == 0)
            key = context.Id + "/value";
        var choices = typed && context.Model.Events != null && !context.Preview
            ? GetOptions(context.Model.Events, context.Id)
            : context.Model.Choices.GetValueOrDefault(key) ?? Options;
        if (choices.Length == 0)
            return;
        var value = typed && context.Model.Events != null && !context.Preview
            ? GetValue(context.Model.Events, context.Id)
            : context.Model.Get(key) is int selected ? selected : DefaultValue;
        value = Math.Clamp(value, 0, choices.Length - 1);
        if (Background != null)
            context.Canvas.Image(Background, context.Rect.X, context.Rect.Y, context.Rect.Width, context.Rect.Height, null);
        if (context.Interactive && context.Enabled)
        {
            ImGui.SetCursorScreenPos(context.Canvas.Point(context.Rect.X, context.Rect.Y));
            ImGui.SetNextItemWidth(context.Rect.Width * context.Canvas.Scale);
            ImGui.PushFont(context.Canvas.Font, FontSize * context.Canvas.Scale);
            ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new float2(10, Math.Max(0, (context.Rect.Height - FontSize) * .5f)) * context.Canvas.Scale);
            ImGui.PushStyleColor(ImGuiCol.Header, new float4(SelectedColor.R, SelectedColor.G, SelectedColor.B, SelectedColor.A));
            ImGui.PushStyleColor(ImGuiCol.HeaderHovered, new float4(HoverColor.R, HoverColor.G, HoverColor.B, HoverColor.A));
            ImGui.PushStyleColor(ImGuiCol.HeaderActive, new float4(PressedColor.R, PressedColor.G, PressedColor.B, PressedColor.A));
            // The ID gets its own buffer: U8.Get(string) reuses one, so the preview text would overwrite it and every
            // dropdown showing the same choice would share an ImGui ID.
            var idText = "##" + context.Id;
            Span<byte> idBuffer = idText.Length <= 256 ? stackalloc byte[1024] : new byte[System.Text.Encoding.UTF8.GetMaxByteCount(idText.Length) + 1];
            if (ImGui.BeginCombo(U8.Get(idText, idBuffer), U8.Get(context.Localize(choices[value]))))
            {
                for (var i = 0; i < choices.Length; i++)
                {
                    if (ImGui.Selectable(U8.Get(context.Localize(choices[i])), value == i) && value != i)
                    {
                        if (typed && context.Model.Events != null && !context.Preview)
                            SetValue(context.Model.Events, context.Id, i);
                        else
                            context.Model.Set(key, i);
                    }
                    if (value == i)
                        ImGui.SetItemDefaultFocus();
                }
                ImGui.EndCombo();
            }
            ImGui.PopStyleColor(3);
            ImGui.PopStyleVar();
            ImGui.PopFont();
        }
        else
        {
            context.Canvas.Outline(context.Rect.X, context.Rect.Y, context.Rect.Width, context.Rect.Height, context.Color);
            context.Canvas.Text(choices[value], context.Rect.X + 10, context.Rect.Y + (context.Rect.Height - FontSize) * .5f, FontSize, context.Color);
        }
        if (Arrow != null)
            context.Canvas.Image(Arrow, context.Rect.X + context.Rect.Width - context.Rect.Height, context.Rect.Y, context.Rect.Height, context.Rect.Height, null);
    }
}
