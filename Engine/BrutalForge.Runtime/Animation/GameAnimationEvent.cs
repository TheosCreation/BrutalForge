using System.Globalization;
using BrutalForge.Runtime.Documents;
using BrutalForge.Runtime.Events;

namespace BrutalForge.Runtime.Animation;

/// <summary>Game Animation Event.</summary>
/// <remarks>Full reference: <seealso href="file:///C:/Users/Theo/RiderProjects/HelloBrutal/.build/ScriptReference/BrutalForge.Runtime.Animation.GameAnimationEvent.html">Open in Script Reference</seealso>.</remarks>
public sealed record GameAnimationEvent(float Time, AssetNode Data)
{
    public ClickBinding Binding(string source, string defaultTarget = "")
    {
        var component = new AssetNode("component");
        void Property(string key, string value) => component.Add(new AssetNode("property", new AssetProperty("name", key), value));
        Property("clickMode", (string?)Data.Property("mode") ?? "Function");
        Property("clickEvent", (string?)Data.Property("asset") ?? "");
        Property("clickTarget", (string?)Data.Property("target") ?? defaultTarget);
        Property("clickFunction", (string?)Data.Property("function") ?? "");
        foreach (var key in new[] { "string", "float", "int", "bool", "ref" })
            Property("click" + (key == "ref" ? "Reference" : char.ToUpperInvariant(key[0]) + key[1..]), (string?)Data.Property(key) ?? (key is "float" or "int" ? "0" : key == "bool" ? "false" : ""));
        return ClickBinding.Read(component, source);
    }
    internal static GameAnimationEvent Read(AssetNode xml, float duration)
    {
        if (!float.TryParse((string?)xml.Property("time"), NumberStyles.Float, CultureInfo.InvariantCulture, out var time) || !float.IsFinite(time) || time < 0 || time > duration)
            throw new InvalidDataException("Animation event time must be inside the clip.");
        return new(time, new(xml));
    }
}
