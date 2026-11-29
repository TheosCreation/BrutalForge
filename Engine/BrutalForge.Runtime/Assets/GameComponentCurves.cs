using System.Runtime.CompilerServices;
using BrutalForge.Runtime.Documents;
using BrutalForge.Runtime.Animation;

namespace BrutalForge.Runtime.Assets;

/// <summary>Curves authored as component fields, parsed once per component.</summary>
internal static class GameComponentCurves
{
    /// <summary>The curve field's value at <paramref name="t"/>, or <paramref name="fallback"/> when it has no keys.</summary>
    internal static float SampleCurve(this GameComponentData data, string name, float t, float fallback)
    {
        var curves = curveCache.GetValue(data, _ => new());
        if (!curves.TryGetValue(name, out var curve))
        {
            var field = data.Element.Children("field").FirstOrDefault(f => (string?)f.Property("name") == name);
            curve = new("", name, field?.Children("key").Select(k => new GameCurveKey((float)k.Property("time")!, (float)k.Property("value")!, (float?)k.Property("in") ?? 0, (float?)k.Property("out") ?? 0, (float?)k.Property("inWeight") ?? 0, (float?)k.Property("outWeight") ?? 0, (int?)k.Property("weightedMode") ?? 0)).ToArray() ?? []);
            curves[name] = curve;
        }
        return curve.Keys.Length == 0 ? fallback : curve.Sample(t);
    }
    private static readonly ConditionalWeakTable<GameComponentData, Dictionary<string, GameAnimationCurve>> curveCache = new();
}
