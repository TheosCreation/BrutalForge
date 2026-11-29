using Brutal.Numerics;
using BrutalForge.Runtime.Documents;
using BrutalForge.Runtime.Logging;
using BrutalForge.Runtime.Scenes;
using Microsoft.Extensions.DependencyInjection;

namespace BrutalForge.Runtime.Physics;

public readonly record struct PhysicsHingeDefinition3D(PhysicsBodyId3D Body, PhysicsBodyId3D ConnectedBody,
    float3 Anchor, float3 Axis, bool UseLimits, float MinimumAngle, float MaximumAngle,
    bool UseSpring = false, float SpringFrequency = 0, float SpringDamping = 1, float TargetAngle = 0);

public interface IPhysicsWorld3DJoints
{
    IDisposable CreateHinge(PhysicsHingeDefinition3D definition);
}

public interface IHingeJointSource
{
    IDisposable Attach(HingeJoint joint);
}

/// <summary>Constrains a rigidbody to rotate around an authored local hinge axis.</summary>
public sealed class HingeJoint : SceneBehaviour
{
    [JsonSerialization(Name = "m_Anchor")] public float3 Anchor;
    [JsonSerialization(Name = "m_Axis")] public float3 Axis = float3.UnitY;
    [JsonSerialization(Name = "m_ConnectedBody")] public Rigidbody? ConnectedBody;
    [JsonSerialization(Name = "m_UseLimits")] public bool UseLimits;
    [JsonSerialization(Name = "m_Limits.min")] public float MinimumAngle = -90;
    [JsonSerialization(Name = "m_Limits.max")] public float MaximumAngle = 90;
    [JsonSerialization(Name = "m_UseSpring")] public bool UseSpring;
    [JsonSerialization(Name = "m_Spring.spring")] public float Spring = 300;
    [JsonSerialization(Name = "m_Spring.damper")] public float Damper = 40;
    [JsonSerialization(Name = "m_Spring.targetPosition")] public float TargetPosition;
    private IDisposable? constraint;

    private IHingeJointSource? source;
    public override void Start()
    {
        source ??= World.Services.Services.GetService<IHingeJointSource>();
        // A dangling m_ConnectedBody silently anchors the hinge to the world, where the leaf can jam against its own frame.
        if (ConnectedBody == null && Component.Children().FirstOrDefault(f => (string?)f.Property("name") == "m_ConnectedBody") is { } field
            && (string?)field.Property("ref") is { Length: > 0 } missing)
            DebugConsole.Runtime.Warning($"Hinge on '{(string?)Entity.Property("name") ?? Id}' references a missing connected body '{missing}'; it is anchored to the world instead.");
        constraint = source?.Attach(this);
    }
    public void Rebind(IHingeJointSource value)
    {
        Stop();
        source = value;
        if (IsActiveAndEnabled) Start();
    }
    public override void Stop() { constraint?.Dispose(); constraint = null; }
}
