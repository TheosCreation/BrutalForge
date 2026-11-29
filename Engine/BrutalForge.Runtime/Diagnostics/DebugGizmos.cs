using System.Diagnostics;
using Brutal.Numerics;

namespace BrutalForge.Runtime.Diagnostics;

/// <summary>A world-space debug line and its RGBA color.</summary>
public readonly record struct DebugLine(float3 Start, float3 End, float4 Color);

/// <summary>Queues short-lived world-space debug lines and physics-query shapes.</summary>
public static class DebugGizmos
{
    private const int MaxLines = 32768;
    private sealed record TimedLine(DebugLine Line, long ExpiresAt);
    private static readonly object gate = new();
    private static readonly List<TimedLine> lines = [];
    private static int enabled;
    private static readonly float4 defaultColor = new(1, .72f, .12f, 1);

    /// <summary>Enables or clears queued debug gizmos.</summary>
    public static bool Enabled
    {
        get => Volatile.Read(ref enabled) != 0;
        set
        {
            Volatile.Write(ref enabled, value ? 1 : 0);
            if (!value)
                Clear();
        }
    }

    /// <summary>Queues a line until its duration expires.</summary>
    /// <param name="start">World-space start point.</param>
    /// <param name="end">World-space end point.</param>
    /// <param name="color">Optional RGBA color.</param>
    /// <param name="duration">Visible duration in seconds.</param>
    public static void Line(float3 start, float3 end, float4? color = null, float duration = .15f)
    {
        if (!Enabled)
            return;
        ValidateDuration(duration);
        var line = new DebugLine(start, end, color ?? defaultColor);
        if (!Finite(start) || !Finite(end) || !Finite(line.Color))
            throw new ArgumentException("Debug gizmo coordinates and color must be finite.");
        Add(line, duration);
    }

    /// <summary>Queues a ray segment, normalizing its direction to the requested length.</summary>
    /// <param name="origin">World-space ray origin.</param>
    /// <param name="direction">Ray direction; it must be non-zero when gizmos are enabled.</param>
    /// <param name="length">World-space ray length.</param>
    /// <param name="color">Optional RGBA color.</param>
    /// <param name="duration">Visible duration in seconds.</param>
    public static void Ray(float3 origin, float3 direction, float length, float4? color = null, float duration = .15f)
    {
        if (!float.IsFinite(length) || length < 0)
            throw new ArgumentOutOfRangeException(nameof(length));
        if (!Enabled || length == 0)
            return;
        if (!Finite(direction) || direction.LengthSquared() < 1e-12f)
            throw new ArgumentException("Ray direction must be finite and non-zero.", nameof(direction));
        Line(origin, origin + float3.Normalize(direction) * length, color, duration);
    }

    /// <summary>Queues a wireframe sphere.</summary>
    /// <param name="center">World-space sphere center.</param>
    /// <param name="radius">Sphere radius.</param>
    /// <param name="color">Optional RGBA color.</param>
    /// <param name="duration">Visible duration in seconds.</param>
    public static void WireSphere(float3 center, float radius, float4? color = null, float duration = .15f)
    {
        if (!Enabled)
            return;
        if (!float.IsFinite(radius) || radius <= 0)
            throw new ArgumentOutOfRangeException(nameof(radius));
        ValidateDuration(duration);
        if (!Finite(center))
            throw new ArgumentException("Debug gizmo coordinates must be finite.", nameof(center));
        var tint = color ?? defaultColor;
        if (!Finite(tint))
            throw new ArgumentException("Debug gizmo color must be finite.", nameof(color));
        const int segments = 20;
        var step = MathF.Tau / segments;
        for (var plane = 0; plane < 3; plane++)
        {
            float3 Offset(float angle) => plane switch
            {
                0 => new float3(MathF.Cos(angle) * radius, MathF.Sin(angle) * radius, 0),
                1 => new float3(MathF.Cos(angle) * radius, 0, MathF.Sin(angle) * radius),
                _ => new float3(0, MathF.Cos(angle) * radius, MathF.Sin(angle) * radius)
            };
            for (var segment = 0; segment < segments; segment++)
                Add(new(center + Offset(segment * step), center + Offset((segment + 1) * step), tint), duration);
        }
    }

    /// <summary>Queues the swept volume of a sphere moving between two centers.</summary>
    /// <param name="start">World-space starting center.</param>
    /// <param name="end">World-space ending center.</param>
    /// <param name="radius">Sphere radius.</param>
    /// <param name="color">Optional RGBA color.</param>
    /// <param name="duration">Visible duration in seconds.</param>
    public static void SphereCast(float3 start, float3 end, float radius, float4? color = null, float duration = .15f)
    {
        if (!Enabled)
            return;
        if (!float.IsFinite(radius) || radius <= 0)
            throw new ArgumentOutOfRangeException(nameof(radius));
        ValidateDuration(duration);
        if (!Finite(start) || !Finite(end))
            throw new ArgumentException("Debug gizmo coordinates must be finite.");
        var tint = color ?? defaultColor;
        if (!Finite(tint))
            throw new ArgumentException("Debug gizmo color must be finite.", nameof(color));
        WireSphere(start, radius, tint, duration);
        if (float3.DistanceSquared(start, end) < 1e-8f)
            return;
        WireSphere(end, radius, tint, duration);
        var axis = float3.Normalize(end - start);
        var reference = Math.Abs(float3.Dot(axis, float3.UnitY)) > .95f ? float3.UnitX : float3.UnitY;
        var right = float3.Normalize(float3.Cross(axis, reference));
        var up = float3.Normalize(float3.Cross(axis, right));
        for (var index = 0; index < 8; index++)
        {
            var angle = MathF.Tau * index / 8;
            var offset = (right * MathF.Cos(angle) + up * MathF.Sin(angle)) * radius;
            Add(new(start + offset, end + offset, tint), duration);
        }
    }

    /// <summary>Returns the currently active line commands.</summary>
    public static DebugLine[] Snapshot()
    {
        if (!Enabled)
            return [];
        var now = Stopwatch.GetTimestamp();
        lock (gate)
        {
            if (!Enabled)
                return [];
            lines.RemoveAll(line => line.ExpiresAt <= now);
            return lines.Select(line => line.Line).ToArray();
        }
    }

    /// <summary>Removes all queued gizmos.</summary>
    public static void Clear()
    {
        lock (gate)
            lines.Clear();
    }

    private static void Add(DebugLine line, float duration)
    {
        var ticks = (long)Math.Ceiling(Math.Max(duration, .03f) * Stopwatch.Frequency);
        lock (gate)
        {
            if (!Enabled)
                return;
            lines.Add(new(line, Stopwatch.GetTimestamp() + ticks));
            if (lines.Count > MaxLines)
                lines.RemoveRange(0, MaxLines / 8);
        }
    }

    private static void ValidateDuration(float duration)
    {
        if (!float.IsFinite(duration) || duration < 0)
            throw new ArgumentOutOfRangeException(nameof(duration));
    }

    private static bool Finite(float3 value) => float.IsFinite(value.X) && float.IsFinite(value.Y) && float.IsFinite(value.Z);
    private static bool Finite(float4 value) => float.IsFinite(value.X) && float.IsFinite(value.Y) && float.IsFinite(value.Z) && float.IsFinite(value.W);
}
