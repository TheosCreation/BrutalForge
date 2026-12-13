using Brutal.ImGuiApi;
using Brutal.Numerics;
using BrutalForge.Runtime.Scenes;
using BrutalForge.Runtime.Text;
using System.Text;

namespace BrutalForge.Runtime.UI;

/// <summary>An editable string field bound to a value in the current UI model.</summary>
/// <remarks>Full reference: <seealso href="https://deviousdevs.co.nz/brutalforge/reference/BrutalForge.Runtime.UI.InputField.html">Open in Script Reference</seealso>.</remarks>
public sealed class InputField : UiComponent
{
    [JsonSerialization]
    public string ValueBinding = "";

    [JsonSerialization]
    public string Placeholder = "";

    [JsonSerialization]
    public int MaxUtf8Bytes = 4096;

    [JsonSerialization]
    public bool Multiline = true;

    [JsonSerialization]
    public float FontSize = 32;

    [JsonSerialization]
    public Color Color = Color.White;

    [JsonSerialization]
    public Color PlaceholderColor = Color.Gray50;

    [JsonSerialization]
    public Color BackgroundColor = new(.04f, .05f, .07f, .92f);

    [JsonSerialization]
    public Color BorderColor = new(.35f, .48f, .6f, .9f);

    public override string? Narration(UiDrawContext context) => context.Speech(Placeholder.Length > 0 ? Placeholder : "Text field");

    public override void Draw(UiDrawContext context)
    {
        var binding = string.IsNullOrWhiteSpace(ValueBinding) ? context.Id + "/value" : ValueBinding;
        var value = context.Model.Get(binding)?.ToString() ?? "";
        var color = UiDrawHelpers.Tint(Color, context.Opacity);
        var placeholderColor = UiDrawHelpers.Tint(PlaceholderColor, context.Opacity);
        var backgroundColor = UiDrawHelpers.Tint(BackgroundColor, context.Opacity);
        if (!context.Interactive || !context.Enabled || context.Preview)
        {
            context.Canvas.Rect(context.Rect.X, context.Rect.Y, context.Rect.Width, context.Rect.Height, backgroundColor, 4);
            context.Canvas.Outline(context.Rect.X, context.Rect.Y, context.Rect.Width, context.Rect.Height, UiDrawHelpers.Tint(BorderColor, context.Opacity), 2, 4);
            context.Canvas.Text(value.Length == 0 ? Placeholder : value, context.Rect.X + 12, context.Rect.Y + 8, FontSize,
                value.Length == 0 ? placeholderColor : color, false, false);
            return;
        }

        var capacity = Math.Clamp(MaxUtf8Bytes, 64, 65535);
        var buffer = context.Canvas.InputBuffer(context.Id, value, capacity);
        var labelText = "##" + context.Id;
        Span<byte> labelStorage = stackalloc byte[Encoding.UTF8.GetByteCount(labelText) + 1];
        var label = U8.Get(labelText.AsSpan(), labelStorage);
        ImGui.SetCursorScreenPos(context.Canvas.Point(context.Rect.X, context.Rect.Y));
        ImGui.PushStyleColor(ImGuiCol.FrameBg, StyleColor(BackgroundColor, context.Opacity));
        ImGui.PushStyleColor(ImGuiCol.FrameBgHovered, StyleColor(BackgroundColor, context.Opacity));
        ImGui.PushStyleColor(ImGuiCol.FrameBgActive, StyleColor(BackgroundColor, context.Opacity));
        ImGui.PushStyleColor(ImGuiCol.Text, StyleColor(Color, context.Opacity));
        ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new float2(12, 8) * context.Canvas.Scale);
        ImGui.PushFont(context.Canvas.Font, FontSize * context.Canvas.Scale);
        bool changed;
        bool focused;
        bool hovered;
        try
        {
            if (Multiline)
                changed = ImGui.InputTextMultiline(label, buffer, new float2(context.Rect.Width, context.Rect.Height) * context.Canvas.Scale);
            else
            {
                Span<byte> placeholderStorage = stackalloc byte[Encoding.UTF8.GetByteCount(Placeholder) + 1];
                var placeholder = U8.Get(Placeholder.AsSpan(), placeholderStorage);
                ImGui.SetNextItemWidth(context.Rect.Width * context.Canvas.Scale);
                changed = ImGui.InputTextWithHint(label, placeholder, buffer);
            }
            focused = ImGui.IsItemActive() || ImGui.IsItemFocused();
            hovered = ImGui.IsItemHovered();
            // Typing into this field: touch platforms show their on-screen keyboard.
            if (ImGui.IsItemActive())
                BrutalForge.Runtime.Platform.SoftKeyboard.Request();
        }
        finally
        {
            ImGui.PopFont();
            ImGui.PopStyleVar();
            ImGui.PopStyleColor(4);
        }

        context.Canvas.Outline(context.Rect.X, context.Rect.Y, context.Rect.Width, context.Rect.Height,
            UiDrawHelpers.Tint(focused || hovered ? Color : BorderColor, context.Opacity), 2, 4);
        context.ChildHighlighted = focused || hovered;
        if (Multiline && buffer.IsEmpty && !focused && Placeholder.Length > 0)
            context.Canvas.Text(Placeholder, context.Rect.X + 12, context.Rect.Y + 8, FontSize, placeholderColor, false, false);
        if (changed)
            context.Model.Set(binding, buffer.ToString());
    }

    private static float4 StyleColor(BrutalForge.Runtime.Color color, float opacity)
        => new(color.R, color.G, color.B, Math.Clamp(color.A * Math.Clamp(opacity, 0, 1), 0, 1));
}
