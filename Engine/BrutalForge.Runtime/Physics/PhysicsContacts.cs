using Brutal.Numerics;

namespace BrutalForge.Runtime.Physics;

/// <summary>Physics Contact Phase.</summary>
/// <remarks>Full reference: <seealso href="file:///C:/Users/Theo/RiderProjects/HelloBrutal/.build/ScriptReference/BrutalForge.Runtime.Physics.PhysicsContactPhase.html">Open in Script Reference</seealso>.</remarks>
public enum PhysicsContactPhase
{
    Enter,
    Stay,
    Exit
}

/// <summary>struct.</summary>
/// <remarks>Full reference: <seealso href="file:///C:/Users/Theo/RiderProjects/HelloBrutal/.build/ScriptReference/BrutalForge.Runtime.Physics.struct.html">Open in Script Reference</seealso>.</remarks>
public readonly record struct PhysicsContact(
    PhysicsContactPhase Phase,
    uint Body1,
    uint Body2,
    bool IsTrigger,
    float3 Point,
    float3 Normal,
    float PenetrationDepth);

/// <summary>A backend-neutral 3D contact between two identified bodies.</summary>
public readonly record struct PhysicsWorldContact3D(
    PhysicsContactPhase Phase,
    PhysicsBodyId3D Body1,
    PhysicsBodyId3D Body2,
    bool IsTrigger,
    float3 Point,
    float3 Normal,
    float PenetrationDepth);

/// <summary>A backend-neutral 2D contact between two identified bodies.</summary>
public readonly record struct PhysicsWorldContact2D(
    PhysicsContactPhase Phase,
    PhysicsBodyId2D Body1,
    PhysicsBodyId2D Body2,
    bool IsTrigger,
    float2 Point,
    float2 Normal,
    float PenetrationDepth);
