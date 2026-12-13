using Brutal.Numerics;
using BrutalForge.Runtime.Documents;

namespace BrutalForge.Runtime.UI;

/// <summary>struct.</summary>
/// <remarks>Full reference: <seealso href="https://deviousdevs.co.nz/brutalforge/reference/BrutalForge.Runtime.UI.struct.html">Open in Script Reference</seealso>.</remarks>
public readonly record struct CanvasSettings(float2 ReferenceResolution, bool ExpandToScreen)
{
    public static CanvasSettings From(AssetNode document)
    {
        AssetNode? canvas = null;
        for (var root = document.FirstChild; root != null && canvas == null; root = root.NextSibling)
            if (root.Name == "entity")
                for (var child = root.FirstChild; child != null; child = child.NextSibling)
                    if (child.Name == "component" && BrutalForge.Runtime.Scenes.BuiltinComponents.Normalize((string?)child.Property("type") ?? "") is "Engine.Canvas" or "Engine.UI.Canvas")
                    {
                        canvas = child;
                        break;
                    }
        string? resolution = null, screenFit = null;
        for (var field = canvas?.FirstChild; field != null; field = field.NextSibling)
        {
            var name = (string?)field.Property("name");
            if (name == "referenceResolution") resolution ??= field.Value;
            if (name == "screenFit") screenFit ??= field.Value;
        }
        float2 reference = RectTransform.Read(resolution, new(1920, 1080));
        if (reference.X <= 0 || reference.Y <= 0)
            reference = new(1920, 1080);
        return new(reference, screenFit == "Expand");
    }

    public float2 LogicalSize(float2 viewport)
    {
        if (!ExpandToScreen || viewport.X <= 0 || viewport.Y <= 0)
            return ReferenceResolution;
        var scale = MathF.Min(viewport.X / ReferenceResolution.X, viewport.Y / ReferenceResolution.Y);
        return viewport / scale;
    }
}
