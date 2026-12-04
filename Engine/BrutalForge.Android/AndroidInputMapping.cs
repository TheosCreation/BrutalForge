using Android.Views;

namespace BrutalForge.Android;

/// <summary>Maps Android key codes and gamepad input to GLFW's key codes and standard gamepad layout.</summary>
internal static class AndroidInputMapping
{
    /// <summary>The GLFW key for an Android key code, or -1 (GLFW_KEY_UNKNOWN).</summary>
    public static int Key(Keycode code) => code switch
    {
        >= Keycode.A and <= Keycode.Z => 65 + (code - Keycode.A),
        >= Keycode.Num0 and <= Keycode.Num9 => 48 + (code - Keycode.Num0),
        >= Keycode.F1 and <= Keycode.F12 => 290 + (code - Keycode.F1),
        >= Keycode.Numpad0 and <= Keycode.Numpad9 => 320 + (code - Keycode.Numpad0),
        Keycode.Space => 32,
        Keycode.Apostrophe => 39,
        Keycode.Comma => 44,
        Keycode.Minus => 45,
        Keycode.Period => 46,
        Keycode.Slash => 47,
        Keycode.Semicolon => 59,
        Keycode.Equals => 61,
        Keycode.LeftBracket => 91,
        Keycode.Backslash => 92,
        Keycode.RightBracket => 93,
        Keycode.Grave => 96,
        // Back is the platform's Escape: menus open and close with it.
        Keycode.Escape or Keycode.Back => 256,
        Keycode.Enter or Keycode.NumpadEnter => 257,
        Keycode.Tab => 258,
        Keycode.Del => 259,
        Keycode.Insert => 260,
        Keycode.ForwardDel => 261,
        Keycode.DpadRight => 262,
        Keycode.DpadLeft => 263,
        Keycode.DpadDown => 264,
        Keycode.DpadUp => 265,
        Keycode.PageUp => 266,
        Keycode.PageDown => 267,
        Keycode.MoveHome => 268,
        Keycode.MoveEnd => 269,
        Keycode.CapsLock => 280,
        Keycode.ScrollLock => 281,
        Keycode.NumLock => 282,
        Keycode.Sysrq => 283,
        Keycode.Break => 284,
        Keycode.ShiftLeft => 340,
        Keycode.CtrlLeft => 341,
        Keycode.AltLeft => 342,
        Keycode.MetaLeft => 343,
        Keycode.ShiftRight => 344,
        Keycode.CtrlRight => 345,
        Keycode.AltRight => 346,
        Keycode.MetaRight => 347,
        Keycode.Menu => 348,
        _ => -1,
    };

    public static int Mods(MetaKeyStates state) =>
        (state.HasFlag(MetaKeyStates.ShiftOn) ? AndroidPlatform.ModShift : 0)
        | (state.HasFlag(MetaKeyStates.CtrlOn) ? AndroidPlatform.ModControl : 0)
        | (state.HasFlag(MetaKeyStates.AltOn) ? AndroidPlatform.ModAlt : 0);

    /// <summary>The GLFW gamepad button (GLFW_GAMEPAD_BUTTON_*) for an Android gamepad key code, or -1.</summary>
    public static int GamepadButton(Keycode code) => code switch
    {
        Keycode.ButtonA => 0,
        Keycode.ButtonB => 1,
        Keycode.ButtonX => 2,
        Keycode.ButtonY => 3,
        Keycode.ButtonL1 => 4,
        Keycode.ButtonR1 => 5,
        Keycode.ButtonSelect or Keycode.Back => 6,
        Keycode.ButtonStart => 7,
        Keycode.ButtonMode => 8,
        Keycode.ButtonThumbl => 9,
        Keycode.ButtonThumbr => 10,
        Keycode.DpadUp => 11,
        Keycode.DpadRight => 12,
        Keycode.DpadDown => 13,
        Keycode.DpadLeft => 14,
        _ => -1,
    };

    public static bool IsGamepad(InputDevice? device) =>
        device != null && ((device.Sources & InputSourceType.Gamepad) == InputSourceType.Gamepad
            || (device.Sources & InputSourceType.Joystick) == InputSourceType.Joystick);
}
