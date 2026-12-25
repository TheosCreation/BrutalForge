using Brutal.GlfwApi;

namespace BrutalForge.Runtime.Input;

/// <summary>The kind of device the player last used, which decides the button prompts shown.</summary>
public enum InputFamily
{
    KeyboardMouse, Xbox, PlayStation, Steam, GenericPad,
    /// <summary>A touch screen: there are no buttons to show, so prompts are left out.</summary>
    Touch
}

// Connection alone never replaces keyboard prompts. A meaningful input does.
/// <summary>Tracks the device the player last used (keyboard and mouse, touch, or a controller family).</summary>
public sealed class ActiveInputDevice
{
    /// <summary>The family whose prompts to show. Touch screens start on <see cref="InputFamily.Touch"/>.</summary>
    public InputFamily Family
    {
        get; private set;
    } = TouchControls.Supported ? InputFamily.Touch : InputFamily.KeyboardMouse;
    /// <summary>Reads this frame's input and updates <see cref="Family"/>.</summary>
    public void Poll(InputManager input)
    {
        var keys = false;
        for (var key = 32; key <= 348; key++)
            keys |= input.KeyPressed((GlfwKey)key);
        var pointer = input.Focused && (input.MouseDelta.LengthSquared() > 1 || input.Scroll != 0);
        for (var button = 0; button < 8; button++)
            pointer |= input.MousePressed((GlfwMouseButton)button);
        var pad = input.Gamepad;
        var controller = input.Focused && (pad.Move.LengthSquared() > .01f || pad.Look.LengthSquared() > .01f || pad.Fire || pad.Aim);
        for (var button = 0; button < 15; button++)
            controller |= input.Focused && pad.Pressed((GlfwGamepadButton)button);
        if (TouchControls.Supported)
        {
            // Touches arrive as mouse input and the system Back button as Escape: only an attached keyboard's keys mean keyboard.
            var keyboard = keys && PhysicalKeyboard.Connected;
            Observe(keyboard, controller && pad.PhysicalConnected, pad.PhysicalConnected, pad.Name,
                !keyboard && (pointer || keys || TouchControls.Showing));
        }
        else
            Observe(keys || pointer, controller, pad.Device >= 0, pad.Name);
    }
    internal void Observe(bool keyboard, bool controller, bool connected, string name, bool touch = false)
    {
        if (keyboard)
            Family = InputFamily.KeyboardMouse;
        else if (touch)
            Family = InputFamily.Touch;
        else if (connected && controller)
            Family = Classify(name);
        else if (!connected && Family is not (InputFamily.KeyboardMouse or InputFamily.Touch))
            Family = TouchControls.Supported ? InputFamily.Touch : InputFamily.KeyboardMouse;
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
