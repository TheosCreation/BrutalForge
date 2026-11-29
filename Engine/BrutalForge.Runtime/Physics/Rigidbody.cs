using Brutal.Numerics;
using BrutalForge.Runtime.Documents;
using BrutalForge.Runtime.Scenes;
using Microsoft.Extensions.DependencyInjection;

namespace BrutalForge.Runtime.Physics;

/// <summary>Creates the backend body owned by an authored <see cref="Rigidbody"/> component.</summary>
public interface IRigidbodySource
{
    IRigidbodyBody Attach(Rigidbody component);
}

/// <summary>Runtime body controlled by a scene Rigidbody lifecycle.</summary>
public interface IRigidbodyBody
{
    bool Enabled
    {
        set;
    }
}

/// <summary>Engine rigid-body component. Authored settings are applied before it attaches its runtime body.</summary>
public sealed class Rigidbody : SceneBehaviour
{
    [JsonSerialization(Name = "m_Mass")] public float Mass = 1;
    [JsonSerialization(Name = "m_LinearDamping")] public float LinearDamping;
    [JsonSerialization(Name = "m_AngularDamping")] public float AngularDamping = .05f;
    [JsonSerialization(Name = "m_CenterOfMass")] public float3 CenterOfMass;
    [JsonSerialization(Name = "m_InertiaTensor")] public float3 InertiaTensor = float3.One;
    [JsonSerialization(Name = "m_InertiaRotation")] public floatQuat InertiaRotation = floatQuat.Identity;
    [JsonSerialization(Name = "m_IncludeLayers")] public int IncludeLayers;
    [JsonSerialization(Name = "m_ExcludeLayers")] public int ExcludeLayers;
    [JsonSerialization(Name = "m_ImplicitCom")] public bool AutomaticCenterOfMass = true;
    [JsonSerialization(Name = "m_ImplicitTensor")] public bool AutomaticInertiaTensor = true;
    [JsonSerialization(Name = "m_UseGravity")] public bool UseGravity = true;
    [JsonSerialization(Name = "m_IsKinematic")] public bool IsKinematic;
    [JsonSerialization(Name = "m_Interpolate")] public int Interpolation;
    [JsonSerialization(Name = "m_Constraints")] public int Constraints;
    [JsonSerialization(Name = "m_CollisionDetection")] public int CollisionDetection;
    /// <summary>Physics layer of the body; -1 uses its first collider's layer.</summary>
    [JsonSerialization(Name = "layer")] public int Layer = -1;

    private IRigidbodyBody? body;

    /// <summary>Finds the active, non-kinematic Rigidbody that owns an entity's collider geometry.</summary>
    public static AssetNode? DynamicOwner(AssetNode entity) => entity.AncestorsAndSelf("entity").FirstOrDefault(candidate =>
        candidate.Children("component").FirstOrDefault(component => (string?)component.Property("type") == "Engine.Rigidbody") is { } component
        && (bool?)component.Property("enabled") != false && !Read(component).IsKinematic);

    private static Rigidbody Read(AssetNode component)
    {
        var rigidbody = new Rigidbody();
        ComponentAuthoring.Apply(rigidbody, component, (_, _) => null);
        return rigidbody;
    }

    internal void PrepareBody()
    {
        if (body != null)
            return;
        var source = World.Services.Services.GetService<IRigidbodySource>();
        if (source != null)
            body = source.Attach(this);
    }
    public override void Construct() => PrepareBody();
    public override void Start()
    {
        if (body != null)
            body.Enabled = true;
    }
    public override void Stop()
    {
        if (body != null)
            body.Enabled = false;
    }
}
