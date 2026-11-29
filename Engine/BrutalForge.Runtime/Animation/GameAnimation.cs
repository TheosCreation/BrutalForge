using System.Globalization;
using BrutalForge.Runtime.Documents;
using BrutalForge.Runtime.Assets;
using BrutalForge.Runtime.Events;

namespace BrutalForge.Runtime.Animation
{
    /// <summary>Game Animation Curve.</summary>
    /// <remarks>Full reference: <seealso href="file:///C:/Users/Theo/RiderProjects/HelloBrutal/.build/ScriptReference/BrutalForge.Runtime.Animation.GameAnimationCurve.html">Open in Script Reference</seealso>.</remarks>
    public sealed record GameAnimationCurve(string Path, string Property, GameCurveKey[] Keys)
    {
        public float Sample(float time)
        {
            if (Keys.Length == 0)
                return 0;
            if (time <= Keys[0].Time)
                return Keys[0].Value;
            if (time >= Keys[^1].Time)
                return Keys[^1].Value;
            var lo = 0;
            var hi = Keys.Length - 1;
            while (hi - lo > 1)
            {
                var middle = (lo + hi) / 2;
                if (Keys[middle].Time > time)
                    hi = middle;
                else
                    lo = middle;
            }
            var a = Keys[lo];
            var b = Keys[hi];
            var duration = b.Time - a.Time;
            if (duration <= 0 || float.IsInfinity(a.Out) || float.IsInfinity(b.In))
                return a.Value;
            var t = (time - a.Time) / duration;
            if ((a.Weighted & 2) != 0 || (b.Weighted & 1) != 0)
            {
                var aw = (a.Weighted & 2) != 0 ? a.OutWeight : 1 / 3f;
                var bw = (b.Weighted & 1) != 0 ? b.InWeight : 1 / 3f;
                float Bezier(float u, float x1, float x2)
                {
                    var v = 1 - u;
                    return 3 * v * v * u * x1 + 3 * v * u * u * x2 + u * u * u;
                }
                var left = 0f;
                var right = 1f;
                for (var i = 0; i < 22; i++)
                {
                    var u = (left + right) * .5f;
                    if (Bezier(u, aw, 1 - bw) < t)
                        left = u;
                    else
                        right = u;
                }
                var s = (left + right) * .5f;
                var r = 1 - s;
                return r * r * r * a.Value + 3 * r * r * s * (a.Value + a.Out * duration * aw) + 3 * r * s * s * (b.Value - b.In * duration * bw) + s * s * s * b.Value;
            }
            var t2 = t * t;
            var t3 = t2 * t;
            return (2 * t3 - 3 * t2 + 1) * a.Value + (t3 - 2 * t2 + t) * duration * a.Out + (-2 * t3 + 3 * t2) * b.Value + (t3 - t2) * duration * b.In;
        }
    }

    /// <summary>struct.</summary>
    /// <remarks>Full reference: <seealso href="file:///C:/Users/Theo/RiderProjects/HelloBrutal/.build/ScriptReference/BrutalForge.Runtime.Animation.struct.html">Open in Script Reference</seealso>.</remarks>
    public readonly record struct GameCurveKey(float Time, float Value, float In, float Out, float InWeight, float OutWeight, int Weighted);

    /// <summary>Game Object Curve.</summary>
    /// <remarks>Full reference: <seealso href="file:///C:/Users/Theo/RiderProjects/HelloBrutal/.build/ScriptReference/BrutalForge.Runtime.Animation.GameObjectCurve.html">Open in Script Reference</seealso>.</remarks>
    public sealed record GameObjectCurve(string Path, string Property, (float Time, string Reference)[] Keys);

    /// <summary>Game Animation Clip.</summary>
    /// <remarks>Full reference: <seealso href="file:///C:/Users/Theo/RiderProjects/HelloBrutal/.build/ScriptReference/BrutalForge.Runtime.Animation.GameAnimationClip.html">Open in Script Reference</seealso>.</remarks>
    public sealed record GameAnimationClip(string Name, float Duration, bool Loop, GameAnimationCurve[] Curves)
    {
        public GameObjectCurve[] Objects { get; init; } = [];
        private GameAnimationEvent[] events = [];
        public GameAnimationEvent[] Events
        {
            get => events; init => events = value.OrderBy(item => item.Time).ToArray();
        }
        // Call from playback advancement, never from rendering/scrubbing. Times are unwrapped for looping clips.
        public int DispatchEvents(float previousTime, float currentTime, EventDispatcher dispatcher, string target = "")
            => DispatchEvents(previousTime, currentTime, dispatcher, target, null);
        public int DispatchEvents(float previousTime, float currentTime, EventDispatcher dispatcher, string target, Func<GameAnimationEvent, bool>? include)
        {
            if (!float.IsFinite(previousTime) || !float.IsFinite(currentTime) || currentTime <= previousTime || currentTime < 0 || Events.Length == 0)
                return 0;
            var first = Loop && Duration > 0 ? Math.Max(0, Math.Floor(previousTime / Duration)) : 0;
            var last = Loop && Duration > 0 ? Math.Floor(currentTime / Duration) : 0;
            if (last - first > 1024)
            {
                dispatcher.Report(Name, "Animation advancement crossed more than 1024 loops; events were skipped.");
                return 0;
            }
            var count = 0;
            for (var loop = first; loop <= last; loop++)
            foreach (var item in Events)
            {
                if (include?.Invoke(item) == false)
                    continue;
                var time = loop * Duration + item.Time;
                if (time <= previousTime || time > currentTime)
                    continue;
                if (item.Binding($"Animation {Name} at {item.Time:R}", target).Dispatch(dispatcher, _ => dispatcher.Report(Name, "Animation events do not accept string actions.")))
                    count++;
            }
            return count;
        }
        public static GameAnimationClip Load(string path)
            => FromNode(GameAssetCatalog.ReadDocument(path));

        public static GameAnimationClip FromNode(AssetNode xml)
        {
            if (xml.Name != "animation")
                throw new InvalidDataException("Expected an animation document.");
            float Number(AssetNode e, string name, float fallback = 0) => float.TryParse((string?)e.Property(name), CultureInfo.InvariantCulture, out var n) ? n : fallback;
            var preserveTransformPath = (string?)xml.Property("preserveTransformPath");
            var curves = xml.Children("curve").Where(c => ((string?)c.Property("type")) is "Engine.Transform" or "Engine.RectTransform" or "Engine.Renderer" or "Engine.SkinnedMeshRenderer" or "Engine.MeshRenderer" or "Engine.SpriteRenderer" or "Engine.GameObject" or "Engine.CanvasGroup" or "TMPro.TextMeshProUGUI" or "Engine.UI.Image")
                .Where(c => preserveTransformPath == null || (string?)c.Property("path") != preserveTransformPath || (string?)c.Property("type") != "Engine.Transform")
                .Select(c => new GameAnimationCurve((string?)c.Property("path") ?? "", (string?)c.Property("property") ?? "",
                    c.Children("key").Select(k => new GameCurveKey(Number(k, "time"), Number(k, "value"), Number(k, "in"), Number(k, "out"), Number(k, "inWeight"), Number(k, "outWeight"), (int?)k.Property("weightedMode") ?? 0)).ToArray())).ToArray();
            return new((string?)xml.Property("name") ?? "", Number(xml, "duration"), (bool?)xml.Property("loop") ?? false, curves)
            {
                Events = xml.Children("event").Select(e => GameAnimationEvent.Read(e, Number(xml, "duration"))).OrderBy(e => e.Time).ToArray(),
                Objects = xml.Children("objectCurve").Where(c => (string?)c.Property("type") is "Engine.Renderer" or "Engine.SpriteRenderer" or "Engine.UI.Image").Select(c => new GameObjectCurve((string?)c.Property("path") ?? "", (string?)c.Property("property") ?? "",
                    c.Children("key").Select(k => (Number(k, "time"), (string?)k.Property("ref") ?? "")).ToArray())).ToArray()
            };
        }
    }
}
