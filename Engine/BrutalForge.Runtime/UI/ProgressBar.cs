using Brutal.ImGuiApi;
using BrutalForge.Runtime.Scenes;

namespace BrutalForge.Runtime.UI;

/// <summary>A normalized UI model value displayed as a filled, optionally segmented bar.</summary>
/// <remarks>Full reference: <seealso href="file:///C:/Users/Theo/RiderProjects/HelloBrutal/.build/ScriptReference/BrutalForge.Runtime.UI.ProgressBar.html">Open in Script Reference</seealso>.</remarks>
public sealed class ProgressBar : UiComponent
{
    [JsonSerialization]
    public string Binding = "";
    [JsonSerialization]
    public Color Color = Color.Red;
    [JsonSerialization]
    public int Segments = 0;

    public override void Draw(UiDrawContext context)
    {
        var raw = context.Model.Get(Binding);
        var amount = raw == null ? UiDrawHelpers.Number(context.Component, "preview", .75f, context.Model) : Convert.ToSingle(raw, System.Globalization.CultureInfo.InvariantCulture);
        var fraction = Math.Clamp(amount, 0, 1);
        var tint = UiDrawHelpers.Tint(Color, context.Opacity);
        context.Canvas.Rect(context.Rect.X, context.Rect.Y, context.Rect.Width * fraction, context.Rect.Height, tint);
        for (var i = 1; i < Segments; i++)
        {
            var x = context.Rect.X + context.Rect.Width * i / Segments;
            context.Canvas.DrawList.AddLine(context.Canvas.Point(x, context.Rect.Y), context.Canvas.Point(x, context.Rect.Y + context.Rect.Height), new Brutal.ImGuiApi.ImColor8(255, 255, 210), context.Canvas.Scale);
        }
    }
}
