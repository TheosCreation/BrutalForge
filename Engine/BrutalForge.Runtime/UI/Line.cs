using Brutal.Numerics;
using Brutal.ImGuiApi;
using BrutalForge.Runtime.Scenes;

namespace BrutalForge.Runtime.UI;

/// <summary>A line rendered inside a UI element's rectangle.</summary>
public sealed class Line : UiComponent
{
    [JsonSerialization] public float2 From = float2.Zero;
    [JsonSerialization] public float2 To = float2.One;
    [JsonSerialization] public float Thickness = 2;
    [JsonSerialization] public Color Color = Color.White;

    public override void Draw(UiDrawContext context)
        => context.Canvas.DrawList.AddLine(context.Canvas.Point(context.Rect.X + From.X, context.Rect.Y + From.Y),
            context.Canvas.Point(context.Rect.X + To.X, context.Rect.Y + To.Y), UiDrawHelpers.Tint(Color, context.Opacity), Thickness * context.Canvas.Scale);
}
