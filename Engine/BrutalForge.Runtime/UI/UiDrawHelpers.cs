using Brutal.Numerics;
using Brutal.ImGuiApi;
using BrutalForge.Runtime.Documents;
using BrutalForge.Runtime.Assets;

namespace BrutalForge.Runtime.UI;

// Shared helpers used by per-component Draw overrides. Moved from UiManager so components can render themselves.
public static class UiDrawHelpers
{
    public static float FitFont(UiDrawContext context, string text, float minimum, float maximum, bool richText, float widthReduction = 0)
    {
        var bounds = new float2(Math.Max(0, context.Rect.Width - widthReduction), context.Rect.Height);
        return TextAutoSize.Fit(bounds, minimum, maximum, size => richText
            ? new float2(context.Canvas.RichTextWidth(text, size), context.Canvas.RichTextHeight(text, size))
            : new float2(context.Canvas.TextWidth(text, size), context.Canvas.TextHeight(text, size)));
    }

    public static ImColor8 Tint(Color color, float opacity = 1)
        => new((byte)(Math.Clamp(color.R, 0, 1) * 255), (byte)(Math.Clamp(color.G, 0, 1) * 255),
            (byte)(Math.Clamp(color.B, 0, 1) * 255), (byte)(Math.Clamp(color.A * Math.Clamp(opacity, 0, 1), 0, 1) * 255));

    public static string Value(AssetNode? component, string key, string fallback = "")
        => Canvas.Value(component, key, fallback);

    public static float Number(AssetNode c, string key, float fallback, UiModel model)
        => float.TryParse(model.Expand(Value(c, key)), System.Globalization.CultureInfo.InvariantCulture, out var value) && float.IsFinite(value) ? value : fallback;

    /// <summary>The color a model value names (a <see cref="BrutalForge.Runtime.Color"/> or "r g b a" text), or <paramref name="fallback"/>.</summary>
    public static BrutalForge.Runtime.Color Bound(UiModel model, string binding, BrutalForge.Runtime.Color fallback)
    {
        if (binding.Length == 0) return fallback;
        switch (model.Get(binding))
        {
            case BrutalForge.Runtime.Color color: return color;
            case string text when text.Length > 0:
                Span<float> n = stackalloc float[4];
                n[3] = 1;
                GameAssetCatalog.ReadNumbers(text, n);
                return new(n[0], n[1], n[2], n[3]);
            default: return fallback;
        }
    }
    public static ImColor8 Color(AssetNode c, UiModel model)
    {
        var value = Value(c, "color", "1 1 1 1");
        var binding = Value(c, "colorBinding");
        if (binding.Length > 0 && model.Get(binding) is string tint)
            value = tint;
        Span<float> n = stackalloc float[4];
        GameAssetCatalog.ReadNumbers(value, n);
        var opacity = c.Parent?.Name == "entity" ? 1f : 1f;
        return new ImColor8((byte)(Math.Clamp(n[0], 0, 1) * 255), (byte)(Math.Clamp(n[1], 0, 1) * 255), (byte)(Math.Clamp(n[2], 0, 1) * 255), (byte)(Math.Clamp(n[3], 0, 1) * opacity * 255));
    }
}
