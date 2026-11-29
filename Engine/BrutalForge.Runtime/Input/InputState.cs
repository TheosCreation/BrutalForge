using Brutal.Numerics;
using Brutal.GlfwApi;

namespace BrutalForge.Runtime.Input;

// Raw frame input. Games choose their own bindings and behaviours.
/// <summary>Input State.</summary>
/// <remarks>Full reference: <seealso href="file:///C:/Users/Theo/RiderProjects/HelloBrutal/.build/ScriptReference/BrutalForge.Runtime.Input.InputState.html">Open in Script Reference</seealso>.</remarks>
public static class InputState
{
    private static readonly bool[] keys = new bool[349], previousKeys = new bool[349], buttons = new bool[8], previousButtons = new bool[8];
    public static float2 MousePosition
    {
        get; private set;
    }
    public static float2 MouseDelta
    {
        get; private set;
    }
    public static float Scroll
    {
        get; private set;
    }
    public static bool Down(GlfwKey key) => (int)key >= 0 && (int)key < keys.Length && keys[(int)key];
    public static bool Pressed(GlfwKey key) => Down(key) && !previousKeys[(int)key];
    public static bool Released(GlfwKey key) => (int)key >= 0 && (int)key < keys.Length && !keys[(int)key] && previousKeys[(int)key];
    public static bool MouseDown(GlfwMouseButton button) => (int)button >= 0 && (int)button < buttons.Length && buttons[(int)button];
    public static bool MousePressed(GlfwMouseButton button) => MouseDown(button) && !previousButtons[(int)button];
    internal static void CopyFrom(InputManager input)
    {
        Array.Copy(keys, previousKeys, keys.Length);
        Array.Copy(buttons, previousButtons, buttons.Length);
        for (var key = 32; key < keys.Length; key++)
            keys[key] = input.KeyDown((GlfwKey)key);
        for (var button = 0; button < buttons.Length; button++)
            buttons[button] = input.MouseDown((GlfwMouseButton)button);
        MousePosition = input.MousePosition;
        MouseDelta = input.MouseDelta;
        Scroll = input.Scroll;
    }
}
