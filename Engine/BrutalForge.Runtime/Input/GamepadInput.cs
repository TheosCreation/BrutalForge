using Brutal.Numerics;
using Brutal.GlfwApi;

namespace BrutalForge.Runtime.Input;

/// <summary>A gamepad other than a connected device, such as on-screen touch controls.</summary>
public interface IVirtualGamepad
{
    /// <summary>True while it should act as the gamepad; a connected controller always takes precedence.</summary>
    bool Active { get; }
    string Name { get; }
    /// <summary>The current state: GLFW gamepad buttons as bits, sticks in [-1, 1] (Y up), triggers held or not.</summary>
    GamepadSnapshot Read();
}

public sealed class GamepadInput
{
    /// <summary>The <see cref="Device"/> reported while <see cref="Virtual"/> drives the gamepad.</summary>
    public const int VirtualDevice = 100;
    private ushort previous, current;

    /// <summary>Used when no controller is connected (on-screen touch controls); <c>null</c> for none.</summary>
    public IVirtualGamepad? Virtual
    {
        get; set;
    }

    /// <summary>True when a real controller is connected (not <see cref="Virtual"/>).</summary>
    public bool PhysicalConnected => Device is >= 0 and not VirtualDevice;
    public int Device { get; private set; } = -1;
    public string Name { get; private set; } = "No controller";
    public float2 Move
    {
        get; private set;
    }
    public float2 Look
    {
        get; private set;
    }
    public float DeadZone { get; set; } = .18f;
    public float LookDegreesPerSecond { get; set; } = 180;
    public bool InvertLookY
    {
        get; set;
    }
    public bool Fire
    {
        get; private set;
    }
    public bool Aim
    {
        get; private set;
    }
    public bool Down(GlfwGamepadButton button) => (current & (1 << (int)button)) != 0;
    public bool Pressed(GlfwGamepadButton button) => Down(button) && (previous & (1 << (int)button)) == 0;
    public unsafe void Poll()
    {
        previous = current;
        current = 0;
        Move = Look = float2.Zero;
        Fire = Aim = false;
        if (Device is < 0 or VirtualDevice || !Glfw.JoystickIsGamepad(Device))
        {
            var was = Device;
            Device = -1;
            for (var i = 0; i <= 15; i++)
            if (Glfw.JoystickIsGamepad(i))
            {
                Device = i;
                break;
            }
            if (Device < 0 && Virtual is { Active: true } pad)
            {
                // The virtual pad keeps its previous buttons, so Pressed fires once per press.
                if (was != VirtualDevice)
                    previous = 0;
                var snapshot = pad.Read();
                Device = VirtualDevice;
                Name = pad.Name;
                current = snapshot.Buttons;
                Move = snapshot.Move;
                Look = snapshot.Look;
                Fire = snapshot.Fire;
                Aim = snapshot.Aim;
                return;
            }
            if (Device != was)
                previous = 0;
        }
        if (Device < 0 || !Glfw.GetGamepadState(Device, out var state))
        {
            Name = "No controller";
            return;
        }
        Name = Glfw.GetJoystickName(Device) ?? Glfw.GetGamepadName(Device) ?? "Controller";
        for (var i = 0; i < 15; i++)
        if (state.Buttons[i] != 0)
            current |= (ushort)(1 << i);
        Move = RadialDeadZone(new(state.Axes[0], -state.Axes[1]), DeadZone);
        Look = RadialDeadZone(new(state.Axes[2], state.Axes[3] * (InvertLookY ? -1 : 1)), DeadZone);
        Fire = state.Axes[5] > .1f;
        Aim = state.Axes[4] > .1f;
    }
    public GamepadSnapshot Snapshot => new(Device, Name, current, Move, Look, Fire, Aim);
    public void Capture(GamepadSnapshot snapshot)
    {
        previous = current;
        Device = snapshot.Device;
        Name = snapshot.Name;
        current = snapshot.Device >= 0 ? snapshot.Buttons : (ushort)0;
        Move = snapshot.Device >= 0 ? snapshot.Move : float2.Zero;
        Look = snapshot.Device >= 0 ? snapshot.Look : float2.Zero;
        Fire = snapshot.Device >= 0 && snapshot.Fire;
        Aim = snapshot.Device >= 0 && snapshot.Aim;
    }
    internal static float2 RadialDeadZone(float2 value, float deadZone)
    {
        if (!float.IsFinite(value.LengthSquared()))
            return float2.Zero;
        var length = value.Length();
        deadZone = Math.Clamp(deadZone, 0, .95f);
        return length <= deadZone ? float2.Zero : value / length * Math.Clamp((length - deadZone) / (1 - deadZone), 0, 1);
    }
}

public readonly record struct GamepadSnapshot(int Device, string Name, ushort Buttons, float2 Move, float2 Look, bool Fire, bool Aim);
