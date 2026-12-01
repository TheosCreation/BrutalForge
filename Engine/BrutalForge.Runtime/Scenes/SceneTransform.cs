using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Globalization;
using Brutal.Numerics;
using BrutalForge.Runtime.Documents;

namespace BrutalForge.Runtime.Scenes;

/// <summary>Live typed access to an entity's transform. Assignments update the scene immediately.</summary>
public sealed class SceneTransform
{
    private readonly AssetNode entity;
    internal SceneTransform(AssetNode entity)
    {
        if (entity.Name != "entity") throw new ArgumentException("Only scene entities have transforms.", nameof(entity));
        this.entity = entity;
    }
    private AssetNode Data
    {
        get
        {
            if (entity.Child("transform") is { } data) return data;
            data = new AssetNode("transform"); entity.Add(data); return data;
        }
    }
    public float3 Position
    {
        get => ReadPosition(Data);
        set
        {
            RequireFinite(value);
            var data = Data;
            if (data.Property("position") is RuntimeValue<float3> position)
                position.Set(value);
            else
                data.SetProperty("position", SceneDocument.Text(value));
        }
    }
    public floatQuat Rotation
    {
        get => SceneObjects.ReadRotation(Data);
        set
        {
            var length = value.X * value.X + value.Y * value.Y + value.Z * value.Z + value.W * value.W;
            if (!float.IsFinite(length) || length <= 0) throw new ArgumentOutOfRangeException(nameof(value), "Rotation must be a finite, nonzero quaternion.");
            value = floatQuat.Normalize(value);
            var data = Data;
            if (data.Property("rotation") is RuntimeValue<floatQuat> rotation)
                rotation.Set(value);
            else
                data.SetProperty("rotation", RotationText(value));
        }
    }
    public float3 Scale
    {
        get => SceneDocument.Vector((string?)Data.Property("scale"), float3.One);
        set { RequireFinite(value); Data.SetProperty("scale", SceneDocument.Text(value)); }
    }
    public float4x4 WorldMatrix => SceneDocument.World(entity);
    public float3 WorldPosition
    {
        get => WorldMatrix.Translation;
        set
        {
            RequireFinite(value);
            var parent = entity.Parent;
            while (parent != null && parent.Name != "entity")
                parent = parent.Parent;
            if (parent == null) { Position = value; return; }
            if (!float4x4.Invert(SceneDocument.World(parent), out var inverse)) throw new InvalidOperationException("Parent transform is not invertible.");
            Position = float3.Transform(value, inverse);
        }
    }
    public void SetPose(float3 position, floatQuat rotation) { Position = position; Rotation = rotation; }

    internal static void AddRuntimePose(AssetNode transform)
    {
        transform.AddLoadedProperty(new RuntimeValue<float3>("position", default, "0 0 0", SceneDocument.Text));
        transform.AddLoadedProperty(new RuntimeValue<floatQuat>("rotation", floatQuat.Identity, "0 0 0 1", RotationText));
    }

    internal static float3 ReadPosition(AssetNode? transform)
    {
        var property = transform?.Property("position");
        return property is RuntimeValue<float3> { HasTypedValue: true } position
            ? position.TypedValue : SceneDocument.Vector((string?)property);
    }

    internal static floatQuat ReadLocalRotation(AssetNode? transform)
    {
        var property = transform?.Property("rotation");
        if (property is RuntimeValue<floatQuat> { HasTypedValue: true } rotation)
            return rotation.TypedValue;
        if (property == null)
            return floatQuat.Identity;
        var source = property.Value.AsSpan();
        Span<float> values = stackalloc float[4];
        var count = 0;
        foreach (var range in source.Split(' '))
        {
            var text = source[range];
            if (text.IsEmpty)
                continue;
            var value = float.Parse(text, CultureInfo.InvariantCulture);
            if (count < values.Length)
                values[count++] = value;
        }
        if (count < values.Length)
            throw new IndexOutOfRangeException();
        return new(values[0], values[1], values[2], values[3]);
    }

    private static string RotationText(floatQuat value)
        => string.Create(CultureInfo.InvariantCulture, $"{value.X:R} {value.Y:R} {value.Z:R} {value.W:R}");

    // Keep typed runtime writes allocation-free while document readers still see
    // a normal property. Cache the serialized form only when a reader needs it.
    private sealed class RuntimeValue<T>(string name, T value, string serialized, Func<T, string> format) : AssetProperty(name, serialized)
        where T : unmanaged
    {
        private string? text = serialized;
        public bool HasTypedValue { get; private set; } = true;
        public T TypedValue { get; private set; } = value;

        public override string Value
        {
            get => text ??= format(TypedValue);
            set
            {
                ArgumentNullException.ThrowIfNull(value);
                if (Value == value)
                    return;
                text = value;
                HasTypedValue = false;
                Parent?.PropertyChanged(this);
            }
        }

        public void Set(T value)
        {
            var previous = TypedValue;
            if (HasTypedValue && MemoryMarshal.AsBytes(MemoryMarshal.CreateReadOnlySpan(ref previous, 1))
                    .SequenceEqual(MemoryMarshal.AsBytes(MemoryMarshal.CreateReadOnlySpan(ref value, 1))))
                return;
            var oldText = HasTypedValue ? null : text;
            TypedValue = value;
            HasTypedValue = true;
            text = oldText is null ? null : format(value);
            if (oldText is null || oldText != text)
                Parent?.PropertyChanged(this);
        }
    }
    private static void RequireFinite(float3 value)
    {
        if (!float.IsFinite(value.X) || !float.IsFinite(value.Y) || !float.IsFinite(value.Z)) throw new ArgumentOutOfRangeException(nameof(value), "Transform values must be finite.");
    }
}

public static class SceneTransformAccess
{
    private static readonly ConditionalWeakTable<AssetNode, SceneTransform> transforms = new();
    extension(AssetNode entity)
    {
        public SceneTransform Transform => transforms.GetValue(entity, static node => new SceneTransform(node));
    }
}
