using Brutal.GlfwApi;
using Brutal.ImGuiApi;
using BrutalForge.Runtime.Player;
using BrutalForge.Runtime.Input;

namespace BrutalForge.Runtime.Rendering;

/// <summary>Ui Window Input.</summary>
/// <remarks>Full reference: <seealso href="file:///C:/Users/Theo/RiderProjects/HelloBrutal/.build/ScriptReference/BrutalForge.Runtime.Rendering.UiWindowInput.html">Open in Script Reference</seealso>.</remarks>
public static class UiWindowInput
{
    public static void UpdateText(PlayerInputSnapshot? forwarded, ref long lastSequence)
    {
        if (forwarded is not { } remote) return;
        var previous = lastSequence;
        lastSequence = remote.TextSequence;
        if (!remote.Focused || remote.TextSequence <= previous) return;
        var count = (int)Math.Min(remote.TextSequence - previous, remote.Text.Length);
        foreach (var character in remote.Text.Span[^count..])
            ImGui.GetIO().AddInputCharacter(character);
    }

    public static void OnMouseButton(GlfwWindow window, GlfwMouseButton button, GlfwButtonAction action, GlfwModifier modifiers)
    {
        // Queue the current position before the backend queues the button press.
        // A stationary cursor may still have an invalid position from focus loss.
        if (action == GlfwButtonAction.Press)
            Update(window);
    }
    public static void Update(GlfwWindow window, PlayerInputSnapshot? forwarded = null)
    {
        if (!window.Visible && forwarded == null)
            return;
        var io = ImGui.GetIO();
        var focused = forwarded?.Focused ?? PlayerConnection.IsWindowFocused(window);
        if (forwarded is { } remote)
        {
            io.AddFocusEvent(remote.Focused);
            io.AddMousePosEvent(focused ? remote.MousePosition.X : -float.MaxValue, focused ? remote.MousePosition.Y : -float.MaxValue);
            for (var button = 0; button < 5; button++)
                io.AddMouseButtonEvent(button, focused && remote.ControlDown(-button - 1));
            io.AddMouseWheelEvent(0, focused ? remote.Scroll : 0);
            for (var key = 32; key < 349; key++)
                if (ToImGuiKey(key) is { } mapped && mapped != ImGuiKey.None)
                    io.AddKeyEvent(mapped, focused && remote.ControlDown(key));
            io.AddKeyEvent(ImGuiKey.Mod_Ctrl, focused && (remote.ControlDown((int)GlfwKey.LeftControl) || remote.ControlDown((int)GlfwKey.RightControl)));
            io.AddKeyEvent(ImGuiKey.Mod_Shift, focused && (remote.ControlDown((int)GlfwKey.LeftShift) || remote.ControlDown((int)GlfwKey.RightShift)));
            io.AddKeyEvent(ImGuiKey.Mod_Alt, focused && (remote.ControlDown((int)GlfwKey.LeftAlt) || remote.ControlDown((int)GlfwKey.RightAlt)));
            io.AddKeyEvent(ImGuiKey.Mod_Super, focused && (remote.ControlDown((int)GlfwKey.LeftSuper) || remote.ControlDown((int)GlfwKey.RightSuper)));
            return;
        }
        // The GLFW backend polls top-level activation. Reconcile keyboard focus
        // and cursor position after that poll for an embedded player window.
        io.AddFocusEvent(focused);
        if (focused && window.GetInputMode(GlfwInputMode.Cursor) == (int)GlfwCursorMode.Normal)
        {
            var cursor = window.CursorPos;
            io.AddMousePosEvent((float)cursor.X, (float)cursor.Y);
        }
        // Focus changes and native capture transfers can drop a button release.
        // Reconcile after the position, so a restored press hits the current widget.
        for (var button = 0; button < 5; button++)
            io.AddMouseButtonEvent(button, focused && window.GetMouseButton((GlfwMouseButton)button) == GlfwButtonAction.Press);
    }
    public static void UpdateGamepad(GamepadInput pad, bool focused)
    {
        var io = ImGui.GetIO();
        var connected = pad.Device >= 0;
        if (connected) io.BackendFlags |= ImGuiBackendFlags.HasGamepad;
        else io.BackendFlags &= ~ImGuiBackendFlags.HasGamepad;
        void Button(ImGuiKey key, GlfwGamepadButton button) => io.AddKeyEvent(key, connected && focused && pad.Down(button));
        void Axis(ImGuiKey key, float value)
        {
            value = connected && focused ? Math.Clamp(value, 0, 1) : 0;
            io.AddKeyAnalogEvent(key, value > .1f, value);
        }
        Button(ImGuiKey.GamepadStart, GlfwGamepadButton.Start);
        Button(ImGuiKey.GamepadBack, GlfwGamepadButton.Back);
        Button(ImGuiKey.GamepadFaceDown, GlfwGamepadButton.A);
        Button(ImGuiKey.GamepadFaceRight, GlfwGamepadButton.B);
        Button(ImGuiKey.GamepadFaceLeft, GlfwGamepadButton.X);
        Button(ImGuiKey.GamepadFaceUp, GlfwGamepadButton.Y);
        Button(ImGuiKey.GamepadDpadLeft, GlfwGamepadButton.DpadLeft);
        Button(ImGuiKey.GamepadDpadRight, GlfwGamepadButton.DpadRight);
        Button(ImGuiKey.GamepadDpadUp, GlfwGamepadButton.DpadUp);
        Button(ImGuiKey.GamepadDpadDown, GlfwGamepadButton.DpadDown);
        Button(ImGuiKey.GamepadL1, GlfwGamepadButton.LeftBumper);
        Button(ImGuiKey.GamepadR1, GlfwGamepadButton.RightBumper);
        Button(ImGuiKey.GamepadL3, GlfwGamepadButton.LeftThumb);
        Button(ImGuiKey.GamepadR3, GlfwGamepadButton.RightThumb);
        Axis(ImGuiKey.GamepadL2, pad.Aim ? 1 : 0);
        Axis(ImGuiKey.GamepadR2, pad.Fire ? 1 : 0);
        Axis(ImGuiKey.GamepadLStickLeft, -pad.Move.X);
        Axis(ImGuiKey.GamepadLStickRight, pad.Move.X);
        Axis(ImGuiKey.GamepadLStickUp, pad.Move.Y);
        Axis(ImGuiKey.GamepadLStickDown, -pad.Move.Y);
        Axis(ImGuiKey.GamepadRStickLeft, -pad.Look.X);
        Axis(ImGuiKey.GamepadRStickRight, pad.Look.X);
        Axis(ImGuiKey.GamepadRStickUp, -pad.Look.Y);
        Axis(ImGuiKey.GamepadRStickDown, pad.Look.Y);
    }
    internal static ImGuiKey ToImGuiKey(int key)
    {
        if (key is >= 48 and <= 57)
            return (ImGuiKey)((int)ImGuiKey._0 + key - 48);
        if (key is >= 65 and <= 90)
            return (ImGuiKey)((int)ImGuiKey.A + key - 65);
        if (key is >= 290 and <= 314)
            return (ImGuiKey)((int)ImGuiKey.F1 + key - 290);
        return key switch
        {
            32 => (ImGuiKey)ImGuiKey.Space,
            39 => (ImGuiKey)ImGuiKey.Apostrophe,
            44 => (ImGuiKey)ImGuiKey.Comma,
            45 => (ImGuiKey)ImGuiKey.Minus,
            46 => (ImGuiKey)ImGuiKey.Period,
            47 => (ImGuiKey)ImGuiKey.Slash,
            59 => (ImGuiKey)ImGuiKey.Semicolon,
            61 => (ImGuiKey)ImGuiKey.Equal,
            91 => (ImGuiKey)ImGuiKey.LeftBracket,
            92 => (ImGuiKey)ImGuiKey.Backslash,
            93 => (ImGuiKey)ImGuiKey.RightBracket,
            96 => (ImGuiKey)ImGuiKey.GraveAccent,
            256 => (ImGuiKey)ImGuiKey.Escape,
            257 => (ImGuiKey)ImGuiKey.Enter,
            258 => (ImGuiKey)ImGuiKey.Tab,
            259 => (ImGuiKey)ImGuiKey.Backspace,
            260 => (ImGuiKey)ImGuiKey.Insert,
            261 => (ImGuiKey)ImGuiKey.Delete,
            262 => (ImGuiKey)ImGuiKey.RightArrow,
            263 => (ImGuiKey)ImGuiKey.LeftArrow,
            264 => (ImGuiKey)ImGuiKey.DownArrow,
            265 => (ImGuiKey)ImGuiKey.UpArrow,
            266 => (ImGuiKey)ImGuiKey.PageUp,
            267 => (ImGuiKey)ImGuiKey.PageDown,
            268 => (ImGuiKey)ImGuiKey.Home,
            269 => (ImGuiKey)ImGuiKey.End,
            280 => (ImGuiKey)ImGuiKey.CapsLock,
            281 => (ImGuiKey)ImGuiKey.ScrollLock,
            282 => (ImGuiKey)ImGuiKey.NumLock,
            283 => (ImGuiKey)ImGuiKey.PrintScreen,
            284 => (ImGuiKey)ImGuiKey.Pause,
            340 => (ImGuiKey)ImGuiKey.LeftShift,
            341 => (ImGuiKey)ImGuiKey.LeftCtrl,
            342 => (ImGuiKey)ImGuiKey.LeftAlt,
            343 => (ImGuiKey)ImGuiKey.LeftSuper,
            344 => (ImGuiKey)ImGuiKey.RightShift,
            345 => (ImGuiKey)ImGuiKey.RightCtrl,
            346 => (ImGuiKey)ImGuiKey.RightAlt,
            347 => (ImGuiKey)ImGuiKey.RightSuper,
            348 => (ImGuiKey)ImGuiKey.Menu,
            _ => (ImGuiKey)ImGuiKey.None
        };
    }
}
