using Brutal.Numerics;

namespace BrutalForge.Runtime.Physics;

/// <summary>
/// One wheel of a <see cref="PhysicsVehicleDefinition3D"/>, in the vehicle body's local space. <see cref="Position"/> is the
/// wheel centre at rest; the suspension hangs it below its attachment point and springs it up and down. <see cref="Grip"/> is
/// the tyre's peak friction coefficient on ordinary level ground (whose surfaces have the default friction).
/// </summary>
public readonly record struct PhysicsWheelDefinition3D(
    float3 Position,
    float Radius,
    float Width,
    bool Steering,
    bool Driven,
    float MaxSteerAngle = .6f,
    float SuspensionTravel = .25f,
    float SuspensionFrequency = 1.5f,
    float SuspensionDamping = .5f,
    float MaxBrakeTorque = 1500,
    float MaxHandBrakeTorque = 4000,
    float Grip = 1.1f);

/// <summary>A wheeled vehicle built on an existing dynamic body. Up and forward are body-local directions.</summary>
public sealed record PhysicsVehicleDefinition3D(
    PhysicsBodyId3D Body,
    float3 Up,
    float3 Forward,
    IReadOnlyList<PhysicsWheelDefinition3D> Wheels,
    float EngineTorque = 500,
    float MaxRpm = 6500,
    float MaxPitchRollAngle = MathF.PI,
    float ShiftUpRpm = 0,
    float ShiftDownRpm = 0,
    IReadOnlyList<float>? GearRatios = null)
{
    /// <summary>
    /// Automatic gearbox: shifts up above <see cref="ShiftUpRpm"/> and down below <see cref="ShiftDownRpm"/>; 0 uses 95%
    /// and 45% of <see cref="MaxRpm"/>, so each gear revs out before the next. Forward gear ratios (first gear first);
    /// null keeps the backend's default five.
    /// </summary>
    public float EffectiveShiftUpRpm => ShiftUpRpm > 0 ? Math.Min(ShiftUpRpm, MaxRpm) : MaxRpm * .95f;
    public float EffectiveShiftDownRpm => Math.Min(ShiftDownRpm > 0 ? ShiftDownRpm : MaxRpm * .45f, EffectiveShiftUpRpm * .8f);
}

/// <summary>A wheel's simulated state: steering and spin angles (radians) and its centre's drop from rest along the suspension.</summary>
public readonly record struct PhysicsWheelState3D(float SteerAngle, float RotationAngle, float SuspensionOffset, bool Contact);

/// <summary>A live vehicle. Disposing it removes the vehicle (the body stays).</summary>
public interface IPhysicsVehicle3D : IDisposable
{
    /// <summary>Forward/reverse throttle and steering (-1..1, right positive), brake and hand brake (0..1).</summary>
    void SetInput(float forward, float right, float brake, float handBrake);
    PhysicsWheelState3D Wheel(int index);
    float EngineRpm { get; }
    int Gear { get; }
    /// <summary>Holds the gearbox in neutral with the clutch open, so the throttle revs the engine without driving the
    /// wheels; false hands it back to the automatic gearbox.</summary>
    void SetNeutral(bool neutral) { }
    /// <summary>Scales one wheel's brake (1 = as built, 0 = no brake on that wheel), e.g. front brakes only for a burnout.</summary>
    void SetWheelBrake(int index, float scale) { }
}

/// <summary>Backends that simulate wheeled vehicles (Jolt). Others leave vehicles unsupported.</summary>
public interface IPhysicsWorld3DVehicles
{
    IPhysicsVehicle3D CreateVehicle(PhysicsVehicleDefinition3D definition);
}
