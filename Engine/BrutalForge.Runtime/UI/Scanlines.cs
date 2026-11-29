using Brutal.ImGuiApi;
using Brutal.Numerics;
using BrutalForge.Runtime.Scenes;

namespace BrutalForge.Runtime.UI;

/// <summary>A filled UI panel with regularly spaced horizontal scan lines.</summary>
public sealed class Scanlines : UiComponent
{
    [JsonSerialization] public Color Color = new(.02f, .07f, .12f, .34f);
    [JsonSerialization] public Color LineColor = new(.82f, .9f, 1, .11f);
    [JsonSerialization] public float Spacing = 22;
    [JsonSerialization] public float Thickness = 4;
    /// <summary>Logical units the scan lines scroll per second.</summary>
    [JsonSerialization] public float ScrollSpeed = 99;
    /// <summary>Strength of the shared scanline brightness pulse from zero to one.</summary>
    [JsonSerialization] public float FlickerAmount = .35f;
    [JsonSerialization] public float NoiseAmount = .1f;
    [JsonSerialization] public float NoiseScale = 2000;
    [JsonSerialization] public float2 NoiseSpeed = new(.02f, .02f);

    public override void Draw(UiDrawContext context) => context.Canvas.ScanlineImage(context.Rect, Color, LineColor, Spacing, Thickness,
        ScrollSpeed, FlickerAmount, NoiseAmount, NoiseScale, NoiseSpeed, context.Opacity);
}
