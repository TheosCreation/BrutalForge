using System.Runtime.InteropServices;
using Brutal.GlfwApi;
using Brutal.ImGuiApi;
using Brutal.Numerics;
using BrutalForge.Runtime.Text;

namespace BrutalForge.Runtime.Input;

/// <summary>An on-screen button of <see cref="TouchControls"/>: a GLFW gamepad button, or a trigger.</summary>
/// <param name="Label">Text drawn on the button.</param>
/// <param name="Button">The gamepad button it holds, or -1 for a trigger (<paramref name="Trigger"/>).</param>
/// <param name="Trigger">0 none, 1 right trigger (fire), 2 left trigger (aim).</param>
/// <param name="Offset">Centre, in screen heights from the bottom-right corner (negative X is left, negative Y is up).</param>
/// <param name="Radius">Radius in screen heights.</param>
public readonly record struct TouchButton(string Label, int Button, int Trigger, float2 Offset, float Radius);

/// <summary>How <see cref="TouchControls"/> fire (hold the right trigger).</summary>
public enum TouchFireMode
{
    /// <summary>Hold the fire button (the layout's right-trigger button).</summary>
    Button,
    /// <summary>
    /// Touch and hold anywhere on the right side of the screen, outside the other buttons: a finger held still briefly
    /// fires (and keeps firing while it drags to aim), a quick tap fires once, and a finger that starts by swiping only
    /// looks. The fire button is hidden.
    /// </summary>
    HoldRightSide
}

/// <summary>
/// On-screen controls for touch screens: a virtual gamepad, so games use their gamepad bindings unchanged. The left part of
/// the screen is a floating movement stick (fully pushed, it also holds the left stick press, for sprinting); dragging
/// anywhere else on the right looks around like the mouse; the buttons sit bottom right. Holding a trigger button (fire,
/// aim) and dragging also looks, so you can aim while firing.
/// </summary>
/// <remarks>
/// They show during gameplay (while the pointer is captured) on Android, and hide when a controller is connected; menus
/// keep taps as mouse clicks. Games can relabel or move the buttons through <see cref="Layout"/> before the player starts.
/// </remarks>
public sealed partial class TouchControls : IVirtualGamepad
{
    private const int StickPress = 9, Start = 7;
    private readonly Dictionary<int, Finger> fingers = [];
    private readonly Touch[] touches = new Touch[16];
    private GamepadSnapshot state;
    private float2 lookDelta, screen;
    private bool active;

    private enum Role { Move, Look, Button }
    private sealed class Finger(Role role, float2 start, int button)
    {
        public readonly Role Role = role;
        public readonly float2 Start = start;
        public readonly int Button = button;
        public float2 Position = start;
        public bool Tapped;
        public readonly long Began = System.Diagnostics.Stopwatch.GetTimestamp();
        // Hold-to-fire look fingers: Swiped once it moved before firing (it only looks), Firing once held still long enough.
        public bool Swiped, Firing;
    }

    /// <summary>Hold-right-side firing: how long a still finger waits before it fires, in seconds.</summary>
    public static float FireHoldSeconds { get; set; } = .15f;
    /// <summary>Hold-right-side firing: how far a finger may move before firing, in screen heights, and still count as held.</summary>
    public static float FireHoldSlop { get; set; } = .025f;

    [StructLayout(LayoutKind.Sequential)]
    private struct Touch
    {
        public int Id, Phase;
        public float X, Y;
    }

    /// <summary>
    /// The buttons. The default suits first-person games: A jump, B slide/crouch, X reload, Y interact, right trigger
    /// fire, left trigger aim or a secondary action, right bumper next weapon, Start pause.
    /// </summary>
    public static IReadOnlyList<TouchButton> Layout { get; set; } =
    [
        new("JUMP", 0, 0, new(-.14f, -.16f), .09f),
        new("FIRE", -1, 1, new(-.36f, -.24f), .085f),
        new("SLIDE", 1, 0, new(-.13f, -.40f), .065f),
        new("AIM", -1, 2, new(-.33f, -.46f), .06f),
        new("RELOAD", 2, 0, new(-.55f, -.12f), .055f),
        new("USE", 3, 0, new(-.55f, -.32f), .055f),
        new("SWAP", 5, 0, new(-.13f, -.60f), .055f),
        new("II", Start, 0, new(-.07f, -.93f), .045f),
    ];

    /// <summary>How the player fires; games set it from their options (see <see cref="TouchFireMode"/>).</summary>
    public static TouchFireMode FireMode { get; set; } = TouchFireMode.Button;

    /// <summary>Whether this device shows touch controls: Android, or BRUTALFORGE_TOUCH_CONTROLS=1 to try them on desktop.</summary>
    public static bool Supported => OperatingSystem.IsAndroid() || Environment.GetEnvironmentVariable("BRUTALFORGE_TOUCH_CONTROLS") is "1" or "true";

    /// <summary>Look speed: screen pixels of drag per pixel of mouse movement.</summary>
    public float LookSensitivity { get; set; } = .8f;

    /// <summary>The movement stick's reach, in screen heights.</summary>
    public float StickRadius { get; set; } = .11f;

    public bool Active => active;
    /// <summary>
    /// Whether on-screen controls are in use (gameplay on a touch screen without a controller). Their virtual gamepad has no
    /// shoulder or face buttons to show, so games hide gamepad button prompts while this is true.
    /// </summary>
    public static bool Showing
    {
        get; private set;
    }
    public string Name => "Touch controls";
    public GamepadSnapshot Read() => state;

    /// <summary>
    /// Reads the touches and updates the virtual gamepad. Call before the gamepad is polled; <paramref name="gameplay"/> is
    /// true while gameplay has the pointer and <paramref name="controllerConnected"/> while a real controller is present.
    /// </summary>
    public void Update(GlfwWindow window, InputManager input, bool gameplay, bool controllerConnected)
    {
        var show = Supported && gameplay && !controllerConnected && !Editing;
        if (show != active)
        {
            active = show;
            Showing = show;
            fingers.Clear();
        }
        // Touches stay mouse clicks for menus, except while the controls or the layout editor read them directly.
        if ((active || Editing) != rawTouches)
        {
            rawTouches = active || Editing;
            if (OperatingSystem.IsAndroid())
                bf_android_set_touch_mouse(rawTouches ? 0 : 1);
        }
        var size = window.Size;
        screen = new(size.X, size.Y);
        var count = OperatingSystem.IsAndroid() ? bf_android_get_touches(touches, touches.Length) : 0;
        if (Editing)
        {
            state = default;
            UpdateEditor(count);
            return;
        }
        if (!active)
        {
            state = default;
            return;
        }
        // Taps shorter than a frame were held for one frame; release them now.
        foreach (var id in fingers.Where(pair => pair.Value.Tapped).Select(pair => pair.Key).ToArray())
            fingers.Remove(id);
        for (var i = 0; i < count; i++)
        {
            var touch = touches[i];
            var position = new float2(touch.X, touch.Y);
            // A finger seen for the first time starts here, even if it already moved (began between two frames).
            if (touch.Phase == 5)
            {
                var tap = Begin(position);
                tap.Tapped = true;
                fingers[touch.Id] = tap;
            }
            else if (touch.Phase == 0 || touch.Phase < 3 && !fingers.ContainsKey(touch.Id))
                fingers[touch.Id] = Begin(position);
            else if (fingers.TryGetValue(touch.Id, out var finger))
            {
                // Look drags, and the trigger buttons (fire, aim) look while held: press and drag to aim while firing.
                if (finger.Role == Role.Look || finger.Role == Role.Button && Layout[finger.Button].Trigger != 0)
                    lookDelta += (position - finger.Position) * LookSensitivity;
                finger.Position = position;
                if (finger.Role == Role.Look && !finger.Firing && float2.Distance(position, finger.Start) > FireHoldSlop * screen.Y)
                    finger.Swiped = true;
                // A quick tap that never moved fires once: keep it for one frame (released at the next update).
                if (touch.Phase >= 3 && finger.Role == Role.Look && FireMode == TouchFireMode.HoldRightSide && !finger.Swiped && !finger.Firing)
                    finger.Tapped = true;
                else if (touch.Phase >= 3)
                    fingers.Remove(touch.Id);
            }
        }
        ushort buttons = 0;
        bool fire = false, aim = false;
        var move = float2.Zero;
        foreach (var finger in fingers.Values)
        {
            switch (finger.Role)
            {
                case Role.Look when FireMode == TouchFireMode.HoldRightSide:
                    if (!finger.Firing && !finger.Swiped && !finger.Tapped
                        && System.Diagnostics.Stopwatch.GetElapsedTime(finger.Began).TotalSeconds >= FireHoldSeconds)
                        finger.Firing = true;
                    if (finger.Firing || finger.Tapped && !finger.Swiped)
                        fire = true;
                    break;
                case Role.Move:
                    var reach = StickRadius * screen.Y;
                    var offset = (finger.Position - finger.Start) / reach;
                    if (offset.LengthSquared() > 1)
                        offset = float2.Normalize(offset);
                    move = new(offset.X, -offset.Y);
                    if (offset.LengthSquared() > .95f * .95f)
                        buttons |= 1 << StickPress;
                    break;
                case Role.Button:
                    var button = Layout[finger.Button];
                    if (button.Trigger == 1)
                        fire = true;
                    else if (button.Trigger == 2)
                        aim = true;
                    else if (button.Button is >= 0 and < 15)
                        buttons |= (ushort)(1 << button.Button);
                    break;
            }
        }
        state = new(GamepadInput.VirtualDevice, Name, buttons, move, float2.Zero, fire, aim);
    }

    /// <summary>Adds this frame's look drag to the mouse movement. Call after the input is polled.</summary>
    public void ApplyLook(InputManager input)
    {
        if (active)
            input.AddMouseDelta(lookDelta);
        lookDelta = float2.Zero;
    }

    private Finger Begin(float2 position)
    {
        for (var i = 0; i < Layout.Count; i++)
            if (Shown(Layout[i]) && float2.Distance(position, Centre(Layout[i])) <= Layout[i].Radius * screen.Y * 1.15f)
                return new(Role.Button, position, i);
        return new(position.X < screen.X * .4f ? Role.Move : Role.Look, position, -1);
    }

    /// <summary>Holding the right side fires instead of the fire button, which is then hidden.</summary>
    private static bool Shown(TouchButton button) => !(button.Trigger == 1 && FireMode == TouchFireMode.HoldRightSide);

    private float2 Centre(TouchButton button) => new(screen.X + button.Offset.X * screen.Y, screen.Y + button.Offset.Y * screen.Y);

    /// <summary>Draws the controls over the frame (inside the UI frame, before it renders).</summary>
    public unsafe void Draw()
    {
        if (Editing)
        {
            DrawEditor();
            return;
        }
        if (!active)
            return;
        var draw = ImGui.GetForegroundDrawList(null);
        var unit = screen.Y;
        var pressed = new HashSet<int>();
        foreach (var finger in fingers.Values)
        {
            if (finger.Role == Role.Button)
                pressed.Add(finger.Button);
            if (finger.Role != Role.Move)
                continue;
            var reach = StickRadius * unit;
            var knob = finger.Position - finger.Start;
            if (knob.Length() > reach)
                knob = float2.Normalize(knob) * reach;
            draw.AddCircleFilled(finger.Start, reach, new ImColor8(255, 255, 255, 40), 48);
            draw.AddCircle(finger.Start, reach, new ImColor8(255, 255, 255, 110), 48, 3);
            draw.AddCircleFilled(finger.Start + knob, reach * .42f, new ImColor8(255, 255, 255, 150), 32);
        }
        if (!fingers.Values.Any(finger => finger.Role == Role.Move))
        {
            // Where the stick appears: a faint hint in the lower left.
            var hint = new float2(screen.X * .14f, screen.Y * .72f);
            draw.AddCircle(hint, StickRadius * unit, new ImColor8(255, 255, 255, 45), 48, 2);
        }
        for (var i = 0; i < Layout.Count; i++)
        {
            var button = Layout[i];
            if (!Shown(button))
                continue;
            var centre = Centre(button);
            var radius = button.Radius * unit;
            var held = pressed.Contains(i);
            draw.AddCircleFilled(centre, radius, held ? new ImColor8(255, 255, 255, 120) : new ImColor8(0, 0, 0, 70), 40);
            draw.AddCircle(centre, radius, new ImColor8(255, 255, 255, held ? (byte)230 : (byte)150), 40, 3);
            var label = U8.Get(button.Label);
            var size = ImGui.CalcTextSize(label);
            draw.AddText(centre - size * .5f, new ImColor8(255, 255, 255, 230), label);
        }
    }

    [LibraryImport("glfw")]
    private static partial int bf_android_get_touches([Out] Touch[] touches, int capacity);
    [LibraryImport("glfw")]
    private static partial void bf_android_set_touch_mouse(int enabled);
}
