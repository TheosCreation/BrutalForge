using BrutalForge.Runtime.Scenes;

namespace BrutalForge.Runtime.Curves;

/// <summary>Built-in falloff shapes. Custom edits an authored key list.</summary>
public enum CurvePreset
{
    Linear,
    Logarithmic,
    Inverse,
    InverseSquare,
    LogReverse,
    Custom
}

/// <summary>A single authored curve point. Time and value are normalized to 0..1.</summary>
public sealed class CurveKey
{
    [JsonSerialization] public float Time;
    [JsonSerialization] public float Value;
    public CurveKey() { }
    public CurveKey(float time, float value) { Time = time; Value = value; }
}

/// <summary>
/// A normalized 0..1 attenuation curve usable as an authored component setting.
/// Evaluate maps a normalized distance 0..1 to an attenuation 1..0.
/// </summary>
public sealed class Curve
{
    [JsonSerialization] public CurvePreset Preset = CurvePreset.Linear;
    [JsonSerialization] public CurveKey[] Keys = [new(0f, 1f), new(1f, 0f)];

    public float Evaluate(float t)
    {
        if (t <= 0) return 1;
        if (t >= 1) return 0;
        return Preset switch
        {
            CurvePreset.Linear => 1 - t,
            CurvePreset.Logarithmic => MathF.Log10(1 + 9 * (1 - t)),
            CurvePreset.Inverse => 1 / (1 + 9 * t),
            CurvePreset.InverseSquare => 1 / (1 + 9 * t * t),
            CurvePreset.LogReverse => 1 - MathF.Log10(1 + 9 * t),
            _ => Sample(t)
        };
    }

    private float Sample(float t)
    {
        var keys = (CurveKey[])Keys.Clone();
        Array.Sort(keys, static (a, b) => a.Time.CompareTo(b.Time));
        if (keys.Length == 0) return 1 - t;
        if (keys.Length == 1) return keys[0].Value;
        if (t <= keys[0].Time) return keys[0].Value;
        for (var i = 1; i < keys.Length; i++)
        {
            var previous = keys[i - 1];
            var next = keys[i];
            if (t <= next.Time)
            {
                var span = next.Time - previous.Time;
                var local = span <= 0 ? 0 : (t - previous.Time) / span;
                return previous.Value + (next.Value - previous.Value) * local;
            }
        }
        return keys[^1].Value;
    }
}
