using Brutal.GlfwApi;

namespace BrutalForge.Runtime.Input;

public enum InputFamily
{
    KeyboardMouse, Xbox, PlayStation, Steam, GenericPad
}

// Connection alone never replaces keyboard prompts. A meaningful input does.
public sealed class ActiveInputDevice
{
    public InputFamily Family
    {
        get; private set;
    }
    public void Poll(InputManager input)
    {
        var keyboard = input.Focused && (input.MouseDelta.LengthSquared() > 1 || input.Scroll != 0);
        for (var key = 32; key <= 348; key++)
            keyboard |= input.KeyPressed((GlfwKey)key);
        for (var button = 0; button < 8; button++)
            keyboard |= input.MousePressed((GlfwMouseButton)button);
        var pad = input.Gamepad;
        var controller = input.Focused && (pad.Move.LengthSquared() > .01f || pad.Look.LengthSquared() > .01f || pad.Fire || pad.Aim);
        for (var button = 0; button < 15; button++)
            controller |= input.Focused && pad.Pressed((GlfwGamepadButton)button);
        Observe(keyboard, controller, pad.Device >= 0, pad.Name);
    }
    internal void Observe(bool keyboard, bool controller, bool connected, string name)
    {
        if (!connected || keyboard)
            Family = InputFamily.KeyboardMouse;
        else if (controller)
            Family = Classify(name);
    }
    internal static InputFamily Classify(string name)
    {
        var n = name.ToLowerInvariant();
        if (n.Contains("steam"))
            return InputFamily.Steam;
        if (n.Contains("playstation") || n.Contains("dualshock") || n.Contains("dualsense") || n.Contains("wireless controller") || n.Contains("ps4") || n.Contains("ps5") || n.Contains("sony"))
            return InputFamily.PlayStation;
        if (n.Contains("xbox") || n.Contains("xinput") || n.Contains("microsoft"))
            return InputFamily.Xbox;
        return InputFamily.GenericPad;
    }
}
