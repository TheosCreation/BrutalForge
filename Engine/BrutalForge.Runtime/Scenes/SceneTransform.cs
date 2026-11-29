using System.Runtime.CompilerServices;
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
        get => SceneDocument.Vector((string?)Data.Property("position"));
        set { RequireFinite(value); Data.SetProperty("position", SceneDocument.Text(value)); }
    }
    public floatQuat Rotation
    {
        get => SceneObjects.ReadRotation(Data);
        set
        {
            var length = value.X * value.X + value.Y * value.Y + value.Z * value.Z + value.W * value.W;
            if (!float.IsFinite(length) || length <= 0) throw new ArgumentOutOfRangeException(nameof(value), "Rotation must be a finite, nonzero quaternion.");
            value = floatQuat.Normalize(value);
            Data.SetProperty("rotation", FormattableString.Invariant($"{value.X:R} {value.Y:R} {value.Z:R} {value.W:R}"));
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
            var parent = entity.Ancestors("entity").FirstOrDefault();
            if (parent == null) { Position = value; return; }
            if (!float4x4.Invert(SceneDocument.World(parent), out var inverse)) throw new InvalidOperationException("Parent transform is not invertible.");
            Position = float3.Transform(value, inverse);
        }
    }
    public void SetPose(float3 position, floatQuat rotation) { Position = position; Rotation = rotation; }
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
