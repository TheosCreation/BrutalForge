using Brutal.Numerics;

namespace BrutalForge.Editor;

public static class RectAlignment
{
    // Thresholds are screen pixels, so snapping feels the same at every zoom level.
    public static (float Delta, float? Guide) Find(IEnumerable<float> moving, IEnumerable<float> guides, float threshold)
    {
        var best = threshold;
        var delta = 0f;
        float? guide = null;
        var targets = guides.ToArray();
        foreach (var point in moving)
        foreach (var target in targets)
        {
            var distance = Math.Abs(target - point);
            if (distance > best)
                continue;
            best = distance;
            delta = target - point;
            guide = target;
        }
        return (delta, guide);
    }
    public static (float Delta, float? X, float? Y) Along(float2 point, float2 direction, IEnumerable<float> xs, IEnumerable<float> ys, float threshold)
    {
        var best = threshold;
        var result = 0f;
        float? x = null, y = null;
        var length = direction.Length();
        if (length < .0001f)
            return (0, null, null);
        void Check(float target, bool horizontal)
        {
            var axis = horizontal ? direction.X : direction.Y;
            if (Math.Abs(axis) < .0001f)
                return;
            var delta = (target - (horizontal ? point.X : point.Y)) / axis;
            var distance = Math.Abs(delta) * length;
            if (distance > best)
                return;
            best = distance;
            result = delta;
            x = horizontal ? target : null;
            y = horizontal ? null : target;
        }
        foreach (var target in xs)
            Check(target, true);
        foreach (var target in ys)
            Check(target, false);
        return (result, x, y);
    }
}
