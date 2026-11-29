using Brutal.JoltApi;
using Brutal.Numerics;

namespace BrutalForge.Runtime.Physics;

// Wheeled vehicles on Jolt's VehicleConstraint: spring suspension, tyre friction, an engine with an automatic gearbox and
// one differential per driven axle.
public partial class JoltWorld
{
    /// <summary>Jolt's body friction, which static level geometry keeps.</summary>
    private const float DefaultGroundFriction = .2f;
    public unsafe IPhysicsVehicle3D CreateVehicle(PhysicsVehicleDefinition3D definition)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (definition.Wheels.Count == 0)
            throw new ArgumentException("A vehicle needs at least one wheel.", nameof(definition));
        var bodyId = ToJoltBodyId(definition.Body);
        var body = System.GetBodyLockInterfaceNoLock().TryGetBody(bodyId);
        if (body.IsNull())
            throw new ArgumentException("The vehicle body is not in this Jolt world.", nameof(definition));
        var up = float3.Normalize(definition.Up);
        var forward = float3.Normalize(definition.Forward - up * float3.Dot(definition.Forward, up));
        var gravity = System.GetGravity().Length();

        using var settings = VehicleConstraintSettings.Create();
        settings.SetUp(up);
        settings.SetForward(forward);
        settings.SetMaxPitchRollAngle(definition.MaxPitchRollAngle);
        var wheels = new WheelSettings[definition.Wheels.Count];
        var wheelSettings = new WheelSettingsWV[wheels.Length];
        var rest = new float[wheels.Length];
        for (var i = 0; i < wheels.Length; i++)
        {
            var wheel = definition.Wheels[i];
            var travel = Math.Max(.02f, wheel.SuspensionTravel);
            var frequency = Math.Max(.1f, wheel.SuspensionFrequency);
            // The spring sags under the car's weight; hang the wheel so it sits at its authored position at rest.
            var sag = Math.Clamp(gravity / MathF.Pow(2 * MathF.PI * frequency, 2), 0, travel * .8f);
            const float minimum = .02f;
            var maximum = minimum + travel;
            rest[i] = maximum - sag;
            var settingsWv = WheelSettingsWV.Create();
            settingsWv.SetPosition(wheel.Position + up * rest[i]);
            settingsWv.SetSuspensionDirection(-up);
            settingsWv.SetSteeringAxis(up);
            settingsWv.SetWheelUp(up);
            settingsWv.SetWheelForward(forward);
            settingsWv.SetSuspensionMinLength(minimum);
            settingsWv.SetSuspensionMaxLength(maximum);
            using (var spring = SpringSettings.Create(SpringMode.FrequencyAndDamping, frequency, Math.Max(0, wheel.SuspensionDamping)))
                settingsWv.SetSuspensionSpring(spring);
            settingsWv.SetRadius(Math.Max(.01f, wheel.Radius));
            settingsWv.SetWidth(Math.Max(.01f, wheel.Width));
            settingsWv.SetMaxSteerAngle(wheel.Steering ? Math.Max(0, wheel.MaxSteerAngle) : 0);
            settingsWv.SetMaxBrakeTorque(Math.Max(0, wheel.MaxBrakeTorque));
            // Jolt combines tyre and ground friction as sqrt(tyre * ground); level surfaces keep Jolt's default 0.2, so the
            // tyre curve is scaled for the requested grip there. Curve shapes are Jolt's defaults (peak 1.2, sliding 1.0).
            var grip = Math.Max(0, wheel.Grip) * Math.Max(0, wheel.Grip) / DefaultGroundFriction / 1.2f;
            using (var longitudinal = LinearCurve.Create())
            {
                longitudinal.AddPoint(0, 0); longitudinal.AddPoint(.06f, 1.2f * grip); longitudinal.AddPoint(.2f, 1f * grip);
                settingsWv.SetLongitudinalFriction(longitudinal);
            }
            using (var lateral = LinearCurve.Create())
            {
                lateral.AddPoint(0, 0); lateral.AddPoint(3, 1.2f * grip); lateral.AddPoint(20, 1f * grip);
                settingsWv.SetLateralFriction(lateral);
            }
            // The hand brake locks the non-steering wheels, as on a road car.
            settingsWv.SetMaxHandBrakeTorque(wheel.Steering ? 0 : Math.Max(0, wheel.MaxHandBrakeTorque));
            wheels[i] = settingsWv;
            wheelSettings[i] = settingsWv;
        }
        settings.SetWheels(wheels);

        using var controller = WheeledVehicleControllerSettings.Create();
        // GetEngine returns a copy of the controller's engine settings; write it back.
        using (var engine = controller.GetEngine())
        {
            engine.SetMaxTorque(Math.Max(0, definition.EngineTorque));
            engine.SetMaxRPM(Math.Max(1000, definition.MaxRpm));
            controller.SetEngine(engine);
        }
        // Jolt's default gearbox shifts up at 4000 rpm whatever the redline, so a high-revving engine ran through its
        // gears in moments; shift near the redline instead.
        using (var transmission = controller.GetTransmission())
        {
            transmission.SetShiftUpRPM(definition.EffectiveShiftUpRpm);
            transmission.SetShiftDownRPM(definition.EffectiveShiftDownRpm);
            if (definition.GearRatios is { Count: > 0 } ratios)
                transmission.SetGearRatios(ratios.Select(r => Math.Max(.05f, r)).ToArray());
            controller.SetTransmission(transmission);
        }
        // One differential per driven axle: pair driven wheels by their position along the car.
        var right = float3.Cross(forward, up);
        var driven = Enumerable.Range(0, wheels.Length).Where(i => definition.Wheels[i].Driven).ToArray();
        var axles = driven.GroupBy(i => MathF.Round(float3.Dot(definition.Wheels[i].Position, forward), 1)).ToArray();
        var differentials = axles.Select(axle =>
        {
            var ordered = axle.OrderBy(i => float3.Dot(definition.Wheels[i].Position, right)).ToArray();
            return new VehicleDifferentialSettings
            {
                LeftWheel = ordered[0],
                RightWheel = ordered.Length > 1 ? ordered[^1] : -1,
                DifferentialRatio = 3.42f,
                LeftRightSplit = .5f,
                LimitedSlipRatio = 1.4f,
                EngineTorqueRatio = 1f / Math.Max(1, axles.Length)
            };
        }).ToArray();
        controller.SetDifferentials(differentials);
        settings.SetController(controller);

        var constraint = VehicleConstraint.Create(body, settings);
        var tester = VehicleCollisionTesterCastCylinder.Create(ObjectLayer(MovingLayer, BodyLayer(bodyId)), .05f);
        constraint.SetVehicleCollisionTester(tester);
        System.AddConstraint(constraint);
        System.AddStepListener(constraint);
        // The wheel settings stay referenced: their brake torques change while driving (burnouts brake the front only).
        var brakes = definition.Wheels.Select(w => Math.Max(0, w.MaxBrakeTorque)).ToArray();
        WheeledVehicleController wheeled = (void*)constraint.GetController().Pointer.Value;
        return new JoltVehicle(this, bodyId, constraint, tester, wheeled, rest, wheelSettings, brakes);
    }

    private sealed class JoltVehicle(JoltWorld world, uint body, VehicleConstraint constraint, VehicleCollisionTesterCastCylinder tester,
        WheeledVehicleController controller, float[] rest, WheelSettingsWV[] wheelSettings, float[] brakes) : IPhysicsVehicle3D
    {
        private bool disposed, neutral;
        public void SetNeutral(bool value)
        {
            if (disposed || value == neutral) return;
            neutral = value;
            var transmission = controller.GetTransmission();
            if (value)
            {
                transmission.SetMode(TransmissionMode.Manual);
                transmission.Set(0, 0);
            }
            else
                transmission.SetMode(TransmissionMode.Auto);
            world.Bodies.ActivateBody(body);
        }
        public void SetWheelBrake(int index, float scale)
        {
            if (disposed || index < 0 || index >= wheelSettings.Length) return;
            wheelSettings[index].SetMaxBrakeTorque(brakes[index] * Math.Clamp(scale, 0, 1));
        }
        public void SetInput(float forward, float right, float brake, float handBrake)
        {
            if (disposed) return;
            controller.SetDriverInput(Math.Clamp(forward, -1, 1), Math.Clamp(right, -1, 1), Math.Clamp(brake, 0, 1), Math.Clamp(handBrake, 0, 1));
            // A sleeping body ignores input; wake it while the driver asks for anything.
            if (forward != 0 || right != 0)
                world.Bodies.ActivateBody(body);
        }
        public PhysicsWheelState3D Wheel(int index)
        {
            if (disposed || index < 0 || index >= rest.Length) return default;
            var wheel = constraint.GetWheel((uint)index);
            return new(wheel.GetSteerAngle(), wheel.GetRotationAngle(), wheel.GetSuspensionLength() - rest[index], wheel.HasContact());
        }
        public float EngineRpm => disposed ? 0 : controller.GetEngine().GetCurrentRPM();
        public int Gear => disposed ? 0 : controller.GetTransmission().GetCurrentGear();
        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            if (!world.disposed)
            {
                world.System.RemoveStepListener(constraint);
                world.System.RemoveConstraint(constraint);
            }
            constraint.Dispose();
            tester.Dispose();
            foreach (var wheel in wheelSettings) wheel.Dispose();
        }
    }
}
