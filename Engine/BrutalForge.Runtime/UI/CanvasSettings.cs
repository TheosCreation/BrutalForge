using Brutal.Numerics;
using BrutalForge.Runtime.Documents;

namespace BrutalForge.Runtime.UI;

/// <summary>struct.</summary>
/// <remarks>Full reference: <seealso href="file:///C:/Users/Theo/RiderProjects/HelloBrutal/.build/ScriptReference/BrutalForge.Runtime.UI.struct.html">Open in Script Reference</seealso>.</remarks>
public readonly record struct CanvasSettings(float2 ReferenceResolution, bool ExpandToScreen)
{
    public static CanvasSettings From(AssetNode document)
    {
        var canvas = document.Children("entity").SelectMany(root => root.Children("component"))
            .FirstOrDefault(component => BrutalForge.Runtime.Scenes.BuiltinComponents.Normalize((string?)component.Property("type") ?? "") is "Engine.Canvas" or "Engine.UI.Canvas");
        string? Value(string name) => canvas?.Children().FirstOrDefault(field => (string?)field.Property("name") == name)?.Value;
        float2 reference = RectTransform.Read(Value("referenceResolution"), new(1920, 1080));
        if (reference.X <= 0 || reference.Y <= 0)
            reference = new(1920, 1080);
        return new(reference, Value("screenFit") == "Expand");
    }

    public float2 LogicalSize(float2 viewport)
    {
        if (!ExpandToScreen || viewport.X <= 0 || viewport.Y <= 0)
            return ReferenceResolution;
        var scale = MathF.Min(viewport.X / ReferenceResolution.X, viewport.Y / ReferenceResolution.Y);
        return viewport / scale;
    }
}
