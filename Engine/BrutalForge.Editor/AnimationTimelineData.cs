using System.Globalization;
using BrutalForge.Runtime.Documents;
using BrutalForge.Runtime.Animation;
using BrutalForge.Runtime.Scenes;
using Brutal.Numerics;

namespace BrutalForge.Editor;

internal static class AnimationTimelineData
{
    internal static float Number(AssetNode e, string name, float fallback = 0)
        => float.TryParse((string?)e.Property(name), CultureInfo.InvariantCulture, out var value) ? value : fallback;
    internal static string Text(float value) => value.ToString("R", CultureInfo.InvariantCulture);
    internal static float Snap(float time, float fps, float duration, bool snap = true)
        => Math.Clamp(snap ? MathF.Round(time * Math.Max(1, fps)) / Math.Max(1, fps) : time, 0, Math.Max(0, duration));
    internal static GameAnimationCurve Curve(AssetNode curve)
        => new((string?)curve.Property("path") ?? "", (string?)curve.Property("property") ?? "",
            curve.Children("key").OrderBy(k => Number(k, "time")).Select(k => new GameCurveKey(Number(k, "time"), Number(k, "value"), Number(k, "in"), Number(k, "out"), Number(k, "inWeight", 1 / 3f), Number(k, "outWeight", 1 / 3f), (int?)k.Property("weightedMode") ?? 0)).ToArray());
    internal static float Sample(AssetNode curve, float time) => Curve(curve).Sample(time);
    internal static AssetNode SetKey(AssetNode curve, float time, float value, float fps, float duration, bool snap = true)
    {
        time = Snap(time, fps, duration, snap);
        var key = curve.Children("key").FirstOrDefault(k => Math.Abs(Number(k, "time") - time) < .00001f);
        if (key == null)
        {
            key = new AssetNode("key", new AssetProperty("time", Text(time)), new AssetProperty("in", "0"), new AssetProperty("out", "0"), new AssetProperty("inWeight", Text(1 / 3f)), new AssetProperty("outWeight", Text(1 / 3f)), new AssetProperty("weightedMode", 0));
            curve.Add(key);
        }
        key.SetProperty("value", Text(value));
        Sort(curve);
        return key;
    }
    internal static void MoveKey(AssetNode key, float time, float fps, float duration, bool snap)
    {
        if (key.Parent is not { } curve)
            return;
        time = Snap(time, fps, duration, snap);
        curve.Children("key").Where(k => k != key && Math.Abs(Number(k, "time") - time) < .00001f).Remove();
        key.SetProperty("time", Text(time));
        Sort(curve);
    }
    internal static void Sort(AssetNode curve)
    {
        var keys = curve.Children("key").OrderBy(k => Number(k, "time")).ToArray();
        foreach (var key in keys)
            key.Remove();
        curve.Add(keys);
    }
    internal static AssetNode? Resolve(AssetNode root, string path)
    {
        var node = root;
        foreach (var name in path.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            node = node.Children("entity").FirstOrDefault(e => (string?)e.Property("name") == name);
            if (node == null)
                return null;
        }
        return node;
    }
    internal static readonly (string Attribute, string Property, string Default)[] Transforms =
        [("position", "m_LocalPosition", "0 0 0"), ("rotation", "m_LocalRotation", "0 0 0 1"), ("scale", "m_LocalScale", "1 1 1")];
    internal static int RecordTransforms(AssetNode clip, AssetNode before, AssetNode after, float time)
    {
        var count = 0;
        var fps = Number(clip, "fps", 60);
        var duration = Number(clip, "duration", 1);
        foreach (var entity in after.DescendantsAndSelf("entity"))
        {
            var id = (string?)entity.Property("id");
            var prior = before.DescendantsAndSelf("entity").FirstOrDefault(e => (string?)e.Property("id") == id);
            if (prior == null || entity.Child("transform") is not { } transform)
                continue;
            var path = string.Join('/', entity.AncestorsAndSelf("entity").TakeWhile(e => e != after).Reverse().Select(e => (string?)e.Property("name") ?? ""));
            foreach (var (attribute, property, fallback) in Transforms)
            {
                var old = ((string?)prior.Child("transform")?.Property(attribute) ?? fallback).Split(' ').Select(s => float.Parse(s, CultureInfo.InvariantCulture)).ToArray();
                var values = ((string?)transform.Property(attribute) ?? fallback).Split(' ').Select(s => float.Parse(s, CultureInfo.InvariantCulture)).ToArray();
                var eulerTracks = attribute == "rotation" ? clip.Children("curve").Where(c => (string?)c.Property("path") == path && ((string?)c.Property("property") ?? "").StartsWith("localEulerAngles", StringComparison.Ordinal)).ToArray() : [];
                if (eulerTracks.Length > 0)
                {
                    if (values.Zip(old).All(v => Math.Abs(v.First - v.Second) < .000001f))
                        continue;
                    float3 euler = SceneObjects.Euler(floatQuat.Normalize(new(values[0], values[1], values[2], values[3])));
                    float3 initial = SceneObjects.Euler(floatQuat.Normalize(new(old[0], old[1], old[2], old[3])));
                    var prefix = ((string)eulerTracks[0].Property("property")!);
                    prefix = prefix[..prefix.LastIndexOf('.')];
                    for (var i = 0; i < 3; i++)
                    {
                        var track = eulerTracks.FirstOrDefault(c => ((string?)c.Property("property"))?.EndsWith("." + "xyz"[i], StringComparison.Ordinal) == true);
                        var reference = track == null ? initial[i] : Sample(track, time);
                        var value = euler[i] + 360 * MathF.Round((reference - euler[i]) / 360);
                        if (track == null)
                        {
                            track = new AssetNode("curve", new AssetProperty("path", path), new AssetProperty("property", prefix + "." + "xyz"[i]), new AssetProperty("type", "Engine.Transform"));
                            clip.Add(track);
                            if (time > 0)
                                SetKey(track, 0, initial[i], fps, duration);
                        }
                        SetKey(track, time, value, fps, duration);
                        count++;
                    }
                    continue;
                }
                for (var i = 0; i < values.Length; i++)
                {
                    if (i >= old.Length || Math.Abs(values[i] - old[i]) < .000001f)
                        continue;
                    var name = property + "." + "xyzw"[i];
                    var curve = clip.Children("curve").FirstOrDefault(c => (string?)c.Property("path") == path && (string?)c.Property("property") == name);
                    if (curve == null)
                    {
                        curve = new AssetNode("curve", new AssetProperty("path", path), new AssetProperty("property", name), new AssetProperty("type", "Engine.Transform"));
                        clip.Add(curve);
                        if (time > 0)
                            SetKey(curve, 0, old[i], fps, duration);
                    }
                    SetKey(curve, time, values[i], fps, duration);
                    count++;
                }
            }
        }
        return count;
    }
    internal static void ApplyTransforms(AssetNode clip, AssetNode root, float time)
    {
        AnimationPreviewData.Sample(GameAnimationClip.FromNode(clip), root, time);
    }
}
