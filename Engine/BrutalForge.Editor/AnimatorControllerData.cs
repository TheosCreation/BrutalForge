using System.Globalization;
using BrutalForge.Runtime.Documents;
namespace BrutalForge.Editor;

internal static class AnimatorControllerData
{
    internal static bool IsAsset(string type, string name) => type.EndsWith(".AnimatorController", StringComparison.Ordinal)
        || type.EndsWith(".AnimatorOverrideController", StringComparison.Ordinal)
        || name.EndsWith(".controller.json", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".controller.json", StringComparison.OrdinalIgnoreCase)
        || name.EndsWith(".overrideController.json", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".overrideController.json", StringComparison.OrdinalIgnoreCase);
    internal static bool IsOverride(AssetNode xml) => xml.Name == "animationOverrideController" || ((string?)xml.Property("type"))?.EndsWith("AnimatorOverrideController", StringComparison.Ordinal) == true;
    internal static AssetNode? Field(AssetNode xml, string name) => xml.Children("field").FirstOrDefault(f => (string?)f.Property("name") == name);
    internal static string Value(AssetNode xml, string name, string fallback = "") => Field(xml, name)?.Value ?? fallback;
    internal static string Reference(AssetNode xml, string name) => (string?)Field(xml, name)?.Property("ref") ?? "";
    internal static int Count(AssetNode xml, string name) => int.TryParse(Value(xml, name), out var count) ? Math.Clamp(count, 0, 10000) : 0;
    internal static void Set(AssetNode xml, string name, string value, bool reference = false)
    {
        var field = Field(xml, name);
        if (field == null)
        {
            field = new AssetNode("field", new AssetProperty("name", name), new AssetProperty("kind", reference ? "ObjectReference" : "String"));
            xml.Add(field);
        }
        if (reference)
            field.SetProperty("ref", value);
        else
            field.Value = value;
    }
    internal static (string Original, string Replacement)[] Overrides(AssetNode xml) => Enumerable.Range(0, Count(xml, "m_Clips.Array.size"))
        .Select(i => (Reference(xml, $"m_Clips.Array.data[{i}].m_OriginalClip"), Reference(xml, $"m_Clips.Array.data[{i}].m_OverrideClip"))).ToArray();
    internal static void SetOverride(AssetNode xml, string original, string replacement)
    {
        if (string.IsNullOrEmpty(original))
            throw new InvalidDataException("An override needs an original clip.");
        var slots = Overrides(xml);
        var index = Array.FindIndex(slots, s => s.Original == original);
        if (index < 0)
        {
            index = slots.Length;
            Set(xml, "m_Clips.Array.size", (index + 1).ToString(CultureInfo.InvariantCulture));
            Set(xml, $"m_Clips.Array.data[{index}].m_OriginalClip", original, true);
        }
        Set(xml, $"m_Clips.Array.data[{index}].m_OverrideClip", replacement, true);
    }
    internal static void ValidateOverrides(AssetNode xml)
    {
        if (!IsOverride(xml))
            return;
        if (Reference(xml, "m_Controller").Length == 0)
            throw new InvalidDataException("Choose a base controller before saving.");
        var originals = Overrides(xml).Select(s => s.Original).ToArray();
        if (originals.Any(string.IsNullOrWhiteSpace) || originals.Distinct(StringComparer.Ordinal).Count() != originals.Length)
            throw new InvalidDataException("Override slots must have unique, non-empty original clips.");
    }
    internal static string[] Clips(string root, Func<string, (string Type, AssetNode Xml)?> resolve)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var clips = new HashSet<string>(StringComparer.Ordinal);
        void Visit(string reference)
        {
            if (reference.Length == 0 || !seen.Add(reference) || resolve(reference) is not { } asset)
                return;
            if (asset.Type == "Engine.AnimationClip")
            {
                clips.Add(reference);
                return;
            }
            if (!asset.Type.Contains("Animator", StringComparison.Ordinal) && !asset.Type.Contains("Animation", StringComparison.Ordinal))
                return;
            foreach (var clip in asset.Xml.Child("states")?.Children("state") ?? [])
            {
                var id = (string?)clip.Property("clip");
                if (!string.IsNullOrEmpty(id))
                    clips.Add(id);
            }
            foreach (var id in asset.Xml.Descendants().Properties("ref"))
                Visit(id.Value);
        }
        Visit(root);
        return clips.Order(StringComparer.Ordinal).ToArray();
    }
}
