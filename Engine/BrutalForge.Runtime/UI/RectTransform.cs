using Brutal.Numerics;
using System.Globalization;
using BrutalForge.Runtime.Documents;
using BrutalForge.Runtime.Scenes;

namespace BrutalForge.Runtime.UI;

/// <summary>struct.</summary>
/// <remarks>Full reference: <seealso href="file:///C:/Users/Theo/RiderProjects/HelloBrutal/.build/ScriptReference/BrutalForge.Runtime.UI.struct.html">Open in Script Reference</seealso>.</remarks>
public readonly record struct Rect(float2 Min, float2 Size)
{
    public float2 Max => Min + Size;
}

// Canvas coordinates use bottom-left (0,0), matching familiar anchor/pivot semantics.
/// <summary>Rect Transform.</summary>
/// <remarks>Full reference: <seealso href="file:///C:/Users/Theo/RiderProjects/HelloBrutal/.build/ScriptReference/BrutalForge.Runtime.UI.RectTransform.html">Open in Script Reference</seealso>.</remarks>
public sealed class RectTransform : UiComponent
{
    [JsonSerialization] public float2 AnchorMin;
    [JsonSerialization] public float2 AnchorMax;
    [JsonSerialization] public float2 Pivot = new(.5f);
    [JsonSerialization] public float2 Position;
    [JsonSerialization] public float2 SizeDelta = new(160, 30);
    [JsonSerialization] public float3 Rotation;
    [JsonSerialization] public float3 Scale = float3.One;
    public float3x2 VisualMatrix(Rect rect)
    {
        float2 pivot = rect.Min + rect.Size * Pivot;
        var radians = Rotation * MathF.PI / 180;
        var matrix = float4x4.CreateScale(Scale) * float4x4.CreateFromYawPitchRoll(radians.Y, radians.X, radians.Z);
        return float3x2.CreateTranslation(-pivot) * new float3x2(matrix.M11, matrix.M12, matrix.M21, matrix.M22, 0, 0) * float3x2.CreateTranslation(pivot);
    }
    public Rect Resolve(Rect parent)
    {
        float2 size = parent.Size * (AnchorMax - AnchorMin) + SizeDelta;
        return new(parent.Min + parent.Size * (AnchorMin + (AnchorMax - AnchorMin) * Pivot) + Position - size * Pivot, size);
    }
    public float2 OffsetMin
    {
        get => Position - SizeDelta * Pivot; set
        {
            float2 change = value - OffsetMin;
            SizeDelta -= change;
            Position += change * (float2.One - Pivot);
        }
    }
    public float2 OffsetMax
    {
        get => Position + SizeDelta * (float2.One - Pivot); set
        {
            float2 change = value - OffsetMax;
            SizeDelta += change;
            Position += change * Pivot;
        }
    }
    public void SetAnchors(float2 min, float2 max, Rect parent, bool preserve = true)
    {
        if (!Finite(min) || !Finite(max) || min.X < 0 || min.Y < 0 || max.X > 1 || max.Y > 1 || min.X > max.X || min.Y > max.Y)
            throw new ArgumentOutOfRangeException(nameof(min));
        var before = Resolve(parent);
        AnchorMin = min;
        AnchorMax = max;
        if (preserve)
        {
            SizeDelta = before.Size - parent.Size * (max - min);
            Position = before.Min - parent.Min - parent.Size * (min + (max - min) * Pivot) + before.Size * Pivot;
        }
    }
    public void SetPivot(float2 pivot, Rect parent, bool preserve = true)
    {
        if (!Finite(pivot))
            throw new ArgumentOutOfRangeException(nameof(pivot));
        var before = Resolve(parent);
        Pivot = pivot;
        if (preserve)
            Position = before.Min - parent.Min - parent.Size * (AnchorMin + (AnchorMax - AnchorMin) * Pivot) + before.Size * Pivot;
    }
    public void FitAnchorsToRect(Rect parent)
    {
        if (!Finite(parent.Min) || !Finite(parent.Size) || parent.Size.X <= 0 || parent.Size.Y <= 0)
            throw new InvalidOperationException("The parent rect must have a positive width and height to fit anchors.");
        var rect = Resolve(parent);
        if (!Finite(rect.Min) || !Finite(rect.Size) || rect.Size.X < 0 || rect.Size.Y < 0)
            throw new InvalidOperationException("The rect must have a nonnegative width and height to fit anchors.");
        // Anchors may extend outside the parent when the rect does; never clamp its borders.
        AnchorMin = (rect.Min - parent.Min) / parent.Size;
        AnchorMax = (rect.Max - parent.Min) / parent.Size;
        Position = SizeDelta = float2.Zero;
    }
    public void Preset(float2 min, float2 max, Rect parent, bool setPivot, bool setPosition)
    {
        SetAnchors(min, max, parent);
        if (setPivot)
            SetPivot((min + max) * .5f, parent);
        if (setPosition)
        {
            Position = SizeDelta * (Pivot - min);
            if (min.X != max.X)
            {
                SizeDelta.X = 0;
                Position.X = 0;
            }
            if (min.Y != max.Y)
            {
                SizeDelta.Y = 0;
                Position.Y = 0;
            }
        }
    }
    public static float2 Read(string? value, float2 fallback = default)
    {
        var parts = value?.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts?.Length != 2)
            return fallback;
        float2 v = new float2(float.Parse(parts[0], CultureInfo.InvariantCulture), float.Parse(parts[1], CultureInfo.InvariantCulture));
        if (!Finite(v))
            throw new InvalidDataException("UI values must be finite.");
        return v;
    }
    public static string Text(float2 v) => FormattableString.Invariant($"{v.X:R} {v.Y:R}");
    private static bool Finite(float2 v) => float.IsFinite(v.X) && float.IsFinite(v.Y);
    public static RectTransform From(AssetNode e, bool topLeft = false)
    {
        var r = ComponentDocument.Load<RectTransform>(e);
        if (topLeft)
        {
            float2 min = r.AnchorMin;
            r.AnchorMin = new(min.X, 1 - r.AnchorMax.Y);
            r.AnchorMax = new(r.AnchorMax.X, 1 - min.Y);
            r.Pivot.Y = 1 - r.Pivot.Y;
            r.Position.Y = -r.Position.Y;
            r.Rotation *= new float3(-1, 1, -1);
        }
        return r;
    }
    public void Write(AssetNode e, bool topLeft = false)
    {
        if (!topLeft)
        {
            SyncToDocument(e);
            return;
        }
        var mapped = new RectTransform
        {
            AnchorMin = new(AnchorMin.X, 1 - AnchorMax.Y),
            AnchorMax = new(AnchorMax.X, 1 - AnchorMin.Y),
            Pivot = new(Pivot.X, 1 - Pivot.Y),
            Position = new(Position.X, -Position.Y),
            SizeDelta = SizeDelta,
            Rotation = Rotation * new float3(-1, 1, -1),
            Scale = Scale
        };
        mapped.SyncToDocument(e);
    }
}
