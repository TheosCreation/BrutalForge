using Brutal.ImGuiApi;
using Brutal.Numerics;
using BrutalForge.Runtime.Assets;
using BrutalForge.Runtime.Scenes;

namespace BrutalForge.Runtime.UI;

/// <summary>A draggable handle for a vertical scroll target.</summary>
public sealed class ScrollBar : UiComponent
{
    [JsonSerialization] public string Target = "";
    [JsonSerialization] public string ScrollKey = "";
    [JsonSerialization] public float Padding = 6;
    [JsonSerialization] public float MinimumHandle = 15;
    [JsonSerialization] public float Thickness = 3;
    [JsonSerialization] public Color Color = Color.White;
    [JsonSerialization] public Color HandleColor = Color.White;
    [JsonSerialization] public Sprite? Background;
    [JsonSerialization] public Sprite? Handle;

    public override void Draw(UiDrawContext context)
    {
        var target = context.Instance + Target;
        if (ScrollKey.Length > 0)
            target += ":" + context.Model.Get(ScrollKey);
        var range = context.ReadScrollState?.Invoke(target) ?? (context.Rect.Height, context.Rect.Height, 0f);
        var limit = Math.Max(0, range.Content - range.View);
        var handleHeight = Math.Clamp(Math.Max(MinimumHandle, context.Rect.Height * Math.Min(1, range.View / Math.Max(1, range.Content))), 0, context.Rect.Height);
        var position = limit <= 0 ? 0 : Math.Clamp(range.Offset / limit, 0, 1) * Math.Max(0, context.Rect.Height - handleHeight);
        context.RegisterScrollbar?.Invoke(target, (context.Canvas.Point(context.Rect.X, context.Rect.Y), context.Canvas.Point(context.Rect.X + context.Rect.Width, context.Rect.Y + context.Rect.Height)));
        if (Background != null)
            context.Canvas.Image(Background, context.Rect.X, context.Rect.Y, context.Rect.Width, context.Rect.Height, null);
        else
            context.Canvas.Outline(context.Rect.X, context.Rect.Y, context.Rect.Width, context.Rect.Height, UiDrawHelpers.Tint(Color, context.Opacity), Thickness);
        var left = context.Rect.X + Padding;
        var width = Math.Max(0, context.Rect.Width - Padding * 2);
        var y = context.Rect.Y + position;
        if (Handle != null)
            context.Canvas.Image(Handle, left, y, width, handleHeight, null);
        else
            context.Canvas.Rect(left, y, width, handleHeight, UiDrawHelpers.Tint(HandleColor, context.Opacity));
        if (!context.Interactive || !context.Enabled || limit <= 0)
            return;
        var min = context.Canvas.Point(context.Rect.X, context.Rect.Y);
        ImGui.SetCursorScreenPos(min);
        ImGui.InvisibleButton(BrutalForge.Runtime.Text.U8.Get("##" + context.Id), new float2(context.Rect.Width, context.Rect.Height) * context.Canvas.Scale);
        if (ImGui.IsItemActive())
        {
            var offset = ((ImGui.GetIO().MousePos.Y - context.Canvas.Offset.Y) / context.Canvas.Scale - context.Rect.Y - handleHeight * .5f)
                / Math.Max(1, context.Rect.Height - handleHeight) * limit;
            context.WriteScroll?.Invoke(target, Math.Clamp(offset, 0, limit));
        }
    }
}
