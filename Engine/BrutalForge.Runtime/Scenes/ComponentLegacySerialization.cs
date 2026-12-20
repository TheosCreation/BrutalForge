using BrutalForge.Runtime.Documents;
using BrutalForge.Runtime.UI;
using BrutalForge.Runtime.Assets;
using Brutal.Numerics;

namespace BrutalForge.Runtime.Scenes;

// Compatibility belongs at the load boundary, rather than in individual settings classes.
internal static class ComponentLegacySerialization
{
    internal static bool TryReadVector(Type type, string text, out object? value)
    {
        value = null;
        if (type != typeof(float2) && type != typeof(float3) && type != typeof(float4) && type != typeof(floatQuat)) return false;
        var count = type == typeof(float2) ? 2 : type == typeof(float3) ? 3 : 4;
        var numbers = GameAssetCatalog.Numbers(text, count);
        value = type == typeof(float2) ? (object)new float2(numbers[0], numbers[1])
            : type == typeof(float3) ? new float3(numbers[0], numbers[1], numbers[2])
            : type == typeof(float4) ? new float4(numbers[0], numbers[1], numbers[2], numbers[3])
            : new floatQuat(numbers[0], numbers[1], numbers[2], numbers[3]);
        return true;
    }
    private static readonly HashSet<string> labelFields = new(StringComparer.Ordinal) {
        "content","text","fontSize","color","colorBinding","autoSize","maxSize","minSize","richText","alignment","chromatic"
    };

    internal static AssetNode Normalize(Type type, AssetNode document)
    {
        if (type != typeof(Button))
            return document;
        var fields = document.Children().ToArray();
        var hasLabel = fields.Any(field => (string?)field.Property("name") == "label");
        var hasMode = fields.Any(field => (string?)field.Property("name") == "clickMode");
        var legacyLabel = hasLabel ? [] : fields.Where(field => labelFields.Contains((string?)field.Property("name") ?? "")).ToArray();
        if (hasMode && legacyLabel.Length == 0)
            return document;
        var normalized = new AssetNode(document);
        if (!hasMode)
            normalized.Add(new AssetNode("property", new AssetProperty("name", "clickMode"), new AssetProperty("type", "string"), "String"));
        if (legacyLabel.Length > 0)
            normalized.Add(new AssetNode("property", new AssetProperty("name", "label"), new AssetProperty("type", "object"), legacyLabel.Select(field => new AssetNode(field))));
        return normalized;
    }
}
