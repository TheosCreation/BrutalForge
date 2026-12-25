using Brutal.Numerics;
using Brutal.GlfwApi;
using System.Diagnostics;

namespace BrutalForge.Runtime.Input;

/// <summary>The evaluated value of an input binding.</summary>
public readonly record struct InputActionValue(float2 Value, bool Down)
{
    public static InputActionValue Button(bool down) => new(down ? float2.UnitX : float2.Zero, down);
    public static InputActionValue Axis(float2 value) => new(value, value.LengthSquared() > 0);
}

/// <summary>A cached action snapshot. Reading it never consumes its edges.</summary>
public readonly record struct InputActionState(float2 Value, bool Down, bool Pressed, bool Released);

/// <summary>Metadata for an input action registered with <see cref="InputManager.Bind"/>.</summary>
/// <summary>A rebindable action as menus show it.</summary>
/// <param name="Name">Stable action name used by code and saved profiles.</param>
/// <param name="Category">UI grouping label (the action map's name).</param>
/// <param name="DisplayName">User-facing label.</param>
public sealed record InputActionDefinition(string Name, string Category, string DisplayName)
{
    /// <summary>
    /// Labels for the positions of a composite control set, such as Forward, Left, Back and Right for a movement vector.
    /// Empty for single-control actions.
    /// </summary>
    public IReadOnlyList<string> Parts { get; init; } = [];
}

/// <summary>Polls devices once per frame and shares action snapshots with scene components.</summary>
public sealed class InputManager : IDisposable
{
    public const int MouseWheelUp = -9;
    public const int MouseWheelDown = -10;

    private sealed class Binding(string name, Func<InputManager, InputActionValue> evaluate, bool gameplay, string category, string displayName, int[][] defaults, string[] parts)
    {
        internal readonly string Name = name;
        internal readonly Func<InputManager, InputActionValue> Evaluate = evaluate;
        internal readonly bool Gameplay = gameplay;
        internal readonly string Category = category, DisplayName = displayName;
        internal readonly int[][] Defaults = Clone(defaults);
        internal readonly string[] Parts = parts;
        internal List<int[]> Controls = Clone(defaults).ToList();
        internal InputActionState Raw, Frame;
        internal bool PendingPress, PendingRelease;
    }
    private sealed class RebindCapture(string action, int bindingIndex, int controlCount)
    {
        internal readonly string Action = action;
        internal readonly int BindingIndex = bindingIndex, ControlCount = controlCount;
        internal readonly List<int> Controls = [];
    }
    private sealed class PressBinding(int control, Action action, Func<bool>? enabled)
    {
        internal readonly int Control = control;
        internal readonly Action Action = action;
        internal readonly Func<bool>? Enabled = enabled;
    }
    private sealed class SequenceBinding(int[] controls, Action action, Func<bool>? enabled, long timeoutTicks)
    {
        internal readonly int[] Controls = controls;
        internal readonly Action Action = action;
        internal readonly Func<bool>? Enabled = enabled;
        internal readonly long TimeoutTicks = timeoutTicks;
        internal int Index;
        internal long LastPressedTimestamp;
    }
    private readonly Dictionary<string, Binding> bindings = new(StringComparer.Ordinal);
    private readonly List<PressBinding> pressBindings = [];
    private readonly List<SequenceBinding> sequenceBindings = [];
    private readonly bool[] controls = new bool[357], previous = new bool[357];
    private bool initialized, gameplayEnabled = true;
    private RebindCapture? rebindCapture;
    private GlfwWindow? pointerWindow;
    private PointerCapture? pointer;
    private bool disposed;
    public InputManager(GamepadInput? gamepad = null, ActiveInputDevice? activeDevice = null)
    {
        Gamepad = gamepad ?? new();
        ActiveDevice = activeDevice ?? new();
    }
    public GamepadInput Gamepad
    {
        get;
    }
    public ActiveInputDevice ActiveDevice
    {
        get;
    }
    public bool Focused
    {
        get; private set;
    }
    public bool GameplayEnabled => gameplayEnabled;
    /// <summary>Registered actions, including their UI category and display label.</summary>
    public IReadOnlyList<InputActionDefinition> Actions => bindings.Values
        .Select(binding => new InputActionDefinition(binding.Name, binding.Category, binding.DisplayName) { Parts = binding.Parts })
        .OrderBy(action => action.Category, StringComparer.Ordinal).ThenBy(action => action.DisplayName, StringComparer.Ordinal).ToArray();
    /// <summary>Whether this manager is currently waiting for a control to be rebound.</summary>
    public bool IsRebinding => rebindCapture != null;
    /// <summary>The action currently being rebound, or null when capture is idle.</summary>
    public string? RebindingAction => rebindCapture?.Action;
    /// <summary>The binding slot currently being rebound.</summary>
    public int RebindingBindingIndex => rebindCapture?.BindingIndex ?? -1;
    /// <summary>Number of controls required to complete the pending binding.</summary>
    public int RebindingControlCount => rebindCapture?.ControlCount ?? 0;
    /// <summary>Controls captured so far for the pending binding.</summary>
    public IReadOnlyList<int> RebindingControls => rebindCapture?.Controls.ToArray() ?? [];
    /// <summary>True for the frame where a rebind was completed, cancelled, or interrupted by focus loss.</summary>
    public bool RebindingCompletedThisFrame
    {
        get; private set;
    }
    /// <summary>Raised after a registered action's bindings change.</summary>
    public event Action<string, IReadOnlyList<int[]>>? BindingsChanged;
    public float2 MousePosition
    {
        get; private set;
    }
    public float2 MouseDelta
    {
        get; private set;
    }
    public float Scroll
    {
        get; private set;
    }
    /// <summary>Whether this manager owns relative pointer capture for its window.</summary>
    public bool PointerCaptured
    {
        get; private set;
    }
    /// <summary>Captures or releases the window's pointer and clears accumulated mouse motion and simulation edges.</summary>
    /// <remarks>A captured manager cannot be reassigned to a different window until capture is released.</remarks>
    public void CapturePointer(GlfwWindow window, bool captured)
    {
        AttachPointer(window);
        pointer!.Set(captured);
        PointerCaptured = captured;
        initialized = false;
        MouseDelta = float2.Zero;
        EndSimulationStep();
    }
    /// <summary>Sets logical pointer capture when the host forwards input instead of owning the game window.</summary>
    public void CapturePointer(bool captured) => CaptureRemotePointer(captured);

    /// <summary>Compatibility name for host-independent pointer capture requests.</summary>
    public void CaptureRemotePointer(bool captured)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (PointerCaptured == captured)
            return;
        // A standalone window may already own native capture. Keep native and logical state together.
        pointer?.Set(captured);
        PointerCaptured = captured;
        initialized = false;
        MouseDelta = float2.Zero;
        EndSimulationStep();
    }
    private void AttachPointer(GlfwWindow window)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        ArgumentNullException.ThrowIfNull(window);
        if (ReferenceEquals(pointerWindow, window))
            return;
        if (PointerCaptured)
            throw new InvalidOperationException("Release pointer capture before changing input windows.");
        pointer?.Dispose();
        pointerWindow = window;
        pointer = new PointerCapture(window);
        initialized = false;
        MouseDelta = float2.Zero;
        EndSimulationStep();
    }
    public void Bind(string name, Func<InputManager, InputActionValue> evaluate, bool gameplay = true)
        => Bind(name, evaluate, gameplay, "Gameplay", [], null);
    /// <summary>Registers an input action and its default control sets for runtime rebinding.</summary>
    /// <param name="name">Stable action name used by runtime consumers and saved profiles.</param>
    /// <param name="evaluate">Evaluates the action from this manager's cached device state.</param>
    /// <param name="gameplay">Whether gameplay gating suppresses the action.</param>
    /// <param name="category">UI grouping label. New actions can use the default overload and appear in Gameplay.</param>
    /// <param name="defaultBindings">Alternative control sets. Each set's positions can represent a composite action.</param>
    /// <param name="displayName">Optional user-facing label; defaults to the action name.</param>
    /// <param name="parts">Optional labels for the positions of a composite control set (see <see cref="InputActionDefinition.Parts"/>).</param>
    public void Bind(string name, Func<InputManager, InputActionValue> evaluate, bool gameplay, string category,
        IEnumerable<int[]> defaultBindings, string? displayName = null, IReadOnlyList<string>? parts = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(evaluate);
        ArgumentException.ThrowIfNullOrWhiteSpace(category);
        ArgumentNullException.ThrowIfNull(defaultBindings);
        var defaults = ValidateBindings(defaultBindings, name);
        bindings[name] = new(name, evaluate, gameplay, category, displayName ?? name, defaults, parts?.ToArray() ?? []);
    }
    /// <summary>Runs an input handler once when a cached control becomes pressed.</summary>
    /// <remarks>Handlers run during frame capture, after device state is cached. GLFW access stays in this manager.</remarks>
    public void BindPressed(int control, Action action, Func<bool>? enabled = null)
    {
        if (!IsSupportedControl(control))
            throw new ArgumentOutOfRangeException(nameof(control));
        ArgumentNullException.ThrowIfNull(action);
        pressBindings.Add(new(control, action, enabled));
    }
    /// <summary>Runs an input handler when cached pressed controls match an ordered sequence.</summary>
    /// <remarks>Other pressed controls reset a partial sequence. Disabled sequences reset without consuming input.</remarks>
    public void BindSequence(IEnumerable<int> sequence, Action action, Func<bool>? enabled = null, TimeSpan? maximumGap = null)
    {
        ArgumentNullException.ThrowIfNull(sequence);
        ArgumentNullException.ThrowIfNull(action);
        var controls = sequence.ToArray();
        if (controls.Length == 0)
            throw new ArgumentException("Input sequences need at least one control.", nameof(sequence));
        if (controls.Any(control => !IsSupportedControl(control)))
            throw new ArgumentOutOfRangeException(nameof(sequence));
        if (maximumGap is { } gap && gap <= TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(maximumGap));
        var timeoutTicks = maximumGap is { } timeout ? (long)(timeout.TotalSeconds * Stopwatch.Frequency) : 0;
        sequenceBindings.Add(new(controls, action, enabled, timeoutTicks));
    }
    /// <summary>Returns the current alternative control sets for a registered action.</summary>
    public IReadOnlyList<int[]> GetActionBindings(string name) => bindings.TryGetValue(name, out var binding)
        ? Clone(binding.Controls).ToArray() : [];
    /// <summary>Returns the default control sets for a registered action.</summary>
    public IReadOnlyList<int[]> GetDefaultActionBindings(string name) => bindings.TryGetValue(name, out var binding)
        ? Clone(binding.Defaults) : [];
    /// <summary>Tests a control position across an action's alternative control sets.</summary>
    public bool ActionControlDown(string name, int controlIndex = 0)
    {
        if (controlIndex < 0)
            throw new ArgumentOutOfRangeException(nameof(controlIndex));
        if (bindings.TryGetValue(name, out var binding))
            foreach (var controls in binding.Controls)
            if (controlIndex < controls.Length && ControlDown(controls[controlIndex]))
                return true;
        return false;
    }
    /// <summary>
    /// Reads an action's selected control as an axis value; digital controls return 1 and sticks preserve magnitude. A wheel
    /// bound alone reads wheel up -1 and wheel down 1; inside a composite (a set of two or more controls, such as a 1DAxis's
    /// positive and negative parts) it reads 1 like a key, since the part gives the direction.
    /// </summary>
    public float ActionControlAxis(string name, int controlIndex = 0)
    {
        if (controlIndex < 0)
            throw new ArgumentOutOfRangeException(nameof(controlIndex));
        if (!bindings.TryGetValue(name, out var binding))
            return 0;
        var maximum = 0f;
        var found = false;
        foreach (var profile in binding.Controls)
        {
            if (controlIndex >= profile.Length)
                continue;
            if (profile[controlIndex] == MouseWheelUp && Scroll > 0)
                return profile.Length > 1 ? 1 : -1;
            if (profile[controlIndex] == MouseWheelDown && Scroll < 0)
                return 1;
            if (profile[controlIndex] is MouseWheelUp or MouseWheelDown)
                continue;
            var value = ControlValue(profile[controlIndex]);
            if (!found || value > maximum || float.IsNaN(maximum))
                maximum = value;
            found = true;
        }
        return maximum;
    }
    /// <summary>Tests whether any control in any current set for an action is held.</summary>
    public bool ActionDown(string name)
    {
        if (bindings.TryGetValue(name, out var binding))
            foreach (var controls in binding.Controls)
                foreach (var control in controls)
                    if (ControlDown(control))
                        return true;
        return false;
    }
    /// <summary>Replaces an action's alternative control sets.</summary>
    public void SetActionBindings(string name, IEnumerable<int[]> controls)
    {
        ArgumentNullException.ThrowIfNull(controls);
        if (!bindings.TryGetValue(name, out var binding))
            throw new KeyNotFoundException($"Input action '{name}' is not registered.");
        var next = ValidateBindings(controls, name, binding.Defaults.FirstOrDefault()?.Length
            ?? binding.Controls.FirstOrDefault()?.Length ?? 1);
        binding.Controls = next.ToList();
        binding.Raw = binding.Frame = default;
        binding.PendingPress = binding.PendingRelease = false;
        BindingsChanged?.Invoke(name, Clone(binding.Controls).ToArray());
    }
    /// <summary>Applies saved profiles to actions registered by this manager; unknown action names are ignored.</summary>
    public void ApplyActionBindings(IReadOnlyDictionary<string, List<int[]>> profiles)
    {
        ArgumentNullException.ThrowIfNull(profiles);
        foreach (var (name, controls) in profiles)
            if (bindings.ContainsKey(name))
                SetActionBindings(name, controls);
    }
    /// <summary>Restores an action's authored default control sets.</summary>
    public void ResetActionBindings(string name)
    {
        if (!bindings.TryGetValue(name, out var binding))
            throw new KeyNotFoundException($"Input action '{name}' is not registered.");
        SetActionBindings(name, binding.Defaults);
    }
    /// <summary>Restores all registered actions to their authored defaults.</summary>
    public void ResetActionBindings()
    {
        foreach (var name in bindings.Keys.ToArray())
            ResetActionBindings(name);
    }
    /// <summary>Begins capturing a new or existing alternative control set for an action.</summary>
    public void BeginRebinding(string name, int bindingIndex)
    {
        if (!bindings.TryGetValue(name, out var binding))
            throw new KeyNotFoundException($"Input action '{name}' is not registered.");
        if (bindingIndex < 0 || bindingIndex > binding.Controls.Count)
            throw new ArgumentOutOfRangeException(nameof(bindingIndex));
        var controlCount = bindingIndex < binding.Controls.Count ? binding.Controls[bindingIndex].Length
            : binding.Defaults.FirstOrDefault()?.Length ?? 1;
        rebindCapture = new(name, bindingIndex, controlCount);
    }
    /// <summary>Stops a pending rebind without changing the saved controls.</summary>
    public void CancelRebinding() => rebindCapture = null;
    /// <summary>Formats a GLFW keyboard, mouse, or wheel control for user-facing binding labels.</summary>
    public static string ControlName(int control, InputFamily family)
    {
        if (family == InputFamily.PlayStation && control is >= GamepadButtonStart and < GamepadButtonStart + 15)
            return (GlfwGamepadButton)(control - GamepadButtonStart) switch
            {
                GlfwGamepadButton.A => "Cross", GlfwGamepadButton.B => "Circle",
                GlfwGamepadButton.X => "Square", GlfwGamepadButton.Y => "Triangle",
                GlfwGamepadButton.LeftBumper => "L1", GlfwGamepadButton.RightBumper => "R1",
                GlfwGamepadButton.LeftThumb => "L3", GlfwGamepadButton.RightThumb => "R3",
                GlfwGamepadButton.Back => "Create", GlfwGamepadButton.Start => "Options",
                _ => ControlName(control)
            };
        return ControlName(control);
    }
    public static string ControlName(int control) => control switch
    {
        >= GamepadAxisStart and < GamepadAxisStart + 10 => (control - GamepadAxisStart) switch
        {
            0 => "Left Stick Left", 1 => "Left Stick Right", 2 => "Left Stick Up", 3 => "Left Stick Down",
            4 => "Right Stick Left", 5 => "Right Stick Right", 6 => "Right Stick Up", 7 => "Right Stick Down",
            8 => "Left Trigger", _ => "Right Trigger"
        },
        >= GamepadButtonStart and < GamepadButtonStart + 15 => "Gamepad " + ((GlfwGamepadButton)(control - GamepadButtonStart)).ToString(),
        -1 => "LMB",
        -2 => "RMB",
        -3 => "MMB",
        -4 => "Mouse 4",
        -5 => "Mouse 5",
        -6 => "Mouse 6",
        -7 => "Mouse 7",
        -8 => "Mouse 8",
        MouseWheelUp => "Mouse Wheel Up",
        MouseWheelDown => "Mouse Wheel Down",
        (int)GlfwKey.Space => "Space",
        (int)GlfwKey.LeftControl => "Ctrl",
        (int)GlfwKey.RightControl => "Right Ctrl",
        (int)GlfwKey.LeftShift => "Shift",
        (int)GlfwKey.RightShift => "Right Shift",
        _ => Enum.GetName((GlfwKey)control)?.Replace("Number", "", StringComparison.Ordinal) ?? control.ToString()
    };
    /// <summary>First controller button code; offsets 0 through 14 match GLFW gamepad buttons.</summary>
    public const int GamepadButtonStart = 1000;
    /// <summary>Directional stick controls (left/right/up/down for each stick), then left and right triggers.</summary>
    public const int GamepadAxisStart = 1100;
    private readonly bool[] previousGamepadAxes = new bool[10];

    private float GamepadAxis(int offset) => offset switch
    {
        0 => Math.Max(0, -Gamepad.Move.X), 1 => Math.Max(0, Gamepad.Move.X),
        2 => Math.Max(0, Gamepad.Move.Y), 3 => Math.Max(0, -Gamepad.Move.Y),
        4 => Math.Max(0, -Gamepad.Look.X), 5 => Math.Max(0, Gamepad.Look.X),
        6 => Math.Max(0, -Gamepad.Look.Y), 7 => Math.Max(0, Gamepad.Look.Y),
        8 => Gamepad.Aim ? 1 : 0, 9 => Gamepad.Fire ? 1 : 0,
        _ => 0
    };
    public static bool IsSupportedControl(int control) => control is >= GamepadAxisStart and < GamepadAxisStart + 10
        || control is >= GamepadButtonStart and < GamepadButtonStart + 15
        || control is >= MouseWheelDown and <= 348 && (control < 0 || control >= 32);
    private static int[][] ValidateBindings(IEnumerable<int[]> profiles, string action, int? expectedWidth = null)
    {
        var result = profiles.Select(profile => profile?.ToArray()
            ?? throw new ArgumentException($"Input action '{action}' contains a null control set.", nameof(profiles))).ToArray();
        var width = expectedWidth ?? result.FirstOrDefault()?.Length;
        foreach (var profile in result)
        {
            if (profile.Length == 0 || width.HasValue && profile.Length != width.Value)
                throw new ArgumentException($"Input action '{action}' control sets must all contain {width ?? profile.Length} controls.", nameof(profiles));
            if (profile.Any(control => !IsSupportedControl(control)))
                throw new ArgumentOutOfRangeException(nameof(profiles), $"Input action '{action}' contains an unsupported control.");
        }
        return result;
    }
    private static int[][] Clone(IEnumerable<int[]> controls) => controls.Select(control => control.ToArray()).ToArray();
    public InputActionState GetAction(string name) => bindings.TryGetValue(name, out var binding) ? binding.Frame : default;
    public InputActionState GetRawAction(string name) => bindings.TryGetValue(name, out var binding) ? binding.Raw : default;
    public InputActionState GetSimulationAction(string name) => bindings.TryGetValue(name, out var binding)
        ? new(binding.Frame.Value, binding.Frame.Down, binding.PendingPress, binding.PendingRelease) : default;
    public void EndSimulationStep()
    {
        foreach (var binding in bindings.Values)
            binding.PendingPress = binding.PendingRelease = false;
    }
    public void SetGameplayEnabled(bool enabled)
    {
        if (gameplayEnabled == enabled)
            return;
        gameplayEnabled = enabled;
        foreach (var binding in bindings.Values)
        if (binding.Gameplay)
        {
            binding.Frame = default;
            binding.PendingPress = binding.PendingRelease = false;
        }
    }
    private static int Index(int control) => control >= 0 && control < 349 ? control : control is >= -8 and <= -1 ? 348 - control : -1;
    public bool ControlDown(int control) => control switch
    {
        >= GamepadAxisStart and < GamepadAxisStart + 10 => Focused && GamepadAxis(control - GamepadAxisStart) > .5f,
        >= GamepadButtonStart and < GamepadButtonStart + 15 => Focused && Gamepad.Down((GlfwGamepadButton)(control - GamepadButtonStart)),
        MouseWheelUp => Scroll > 0,
        MouseWheelDown => Scroll < 0,
        _ => Index(control) is var index && index >= 0 && controls[index]
    };
    public bool KeyDown(GlfwKey key) => ControlDown((int)key);
    /// <summary>Whether a key, mouse button or gamepad button went down this frame; the wheel counts while it turns. Not for sticks or triggers.</summary>
    public bool ControlPressed(int control) => control switch
    {
        >= GamepadButtonStart and < GamepadButtonStart + 15 => Focused && Gamepad.Pressed((GlfwGamepadButton)(control - GamepadButtonStart)),
        MouseWheelUp => Scroll > 0,
        MouseWheelDown => Scroll < 0,
        _ => Index(control) is var index && index >= 0 && controls[index] && !previous[index]
    };
    /// <summary>Reads a cached control's magnitude, preserving analog stick values after the dead zone.</summary>
    public float ControlValue(int control) => control is >= GamepadAxisStart and < GamepadAxisStart + 10
        ? Focused ? GamepadAxis(control - GamepadAxisStart) : 0 : ControlDown(control) ? 1 : 0;
    public bool KeyPressed(GlfwKey key) => Index((int)key) is var index && index >= 0 && controls[index] && !previous[index];
    public bool KeyReleased(GlfwKey key) => Index((int)key) is var index && index >= 0 && !controls[index] && previous[index];
    public bool MouseDown(GlfwMouseButton button) => ControlDown(-(int)button - 1);
    public bool MousePressed(GlfwMouseButton button) => Index(-(int)button - 1) is var index && index >= 0 && controls[index] && !previous[index];
    /// <summary>Adds pointer movement from another source to this frame's <see cref="MouseDelta"/> (touch look).</summary>
    public void AddMouseDelta(float2 delta)
    {
        if (Focused && float.IsFinite(delta.X) && float.IsFinite(delta.Y))
            MouseDelta += delta;
    }
    public void Poll(GlfwWindow window, float scroll, bool focused, bool pollGamepad = true)
    {
        AttachPointer(window);
        if (pollGamepad) Gamepad.Poll();
        var cursor = window.CursorPos;
        float2 position = new float2((float)cursor.X, (float)cursor.Y);
        float2 mouseDelta = PointerCaptured
            ? focused ? pointer!.ReadDelta() : float2.Zero
            : initialized && Focused ? position - MousePosition : float2.Zero;
        RebindingCompletedThisFrame = false;
        Array.Copy(controls, previous, controls.Length);
        for (var key = 32; key < 349; key++)
            controls[key] = focused && window.GetKey((GlfwKey)key) != GlfwKeyAction.Release;
        for (var button = 0; button < 8; button++)
            controls[349 + button] = focused && window.GetMouseButton((GlfwMouseButton)button) == GlfwButtonAction.Press;
        CompleteCaptureFrame(position, mouseDelta, scroll, focused);
    }
    /// <summary>Captures a supplied device snapshot, also supporting hosts and deterministic tests without GLFW.</summary>
    public void CaptureFrame(Func<int, bool> controlDown, float2 mousePosition, float2 mouseDelta, float scroll, bool focused)
    {
        ArgumentNullException.ThrowIfNull(controlDown);
        RebindingCompletedThisFrame = false;
        Array.Copy(controls, previous, controls.Length);
        for (var key = 32; key < 349; key++)
            controls[key] = focused && controlDown(key);
        for (var button = 0; button < 8; button++)
            controls[349 + button] = focused && controlDown(-button - 1);
        CompleteCaptureFrame(mousePosition, mouseDelta, scroll, focused);
    }
    /// <summary>Captures a host-forwarded keyboard and mouse snapshot.</summary>
    public void CaptureFrame(ReadOnlySpan<bool> controlStates, float2 mousePosition, float2 mouseDelta, float scroll, bool focused)
    {
        if (controlStates.Length < controls.Length)
            throw new ArgumentException("Input snapshots must contain at least 357 controls.", nameof(controlStates));
        RebindingCompletedThisFrame = false;
        Array.Copy(controls, previous, controls.Length);
        for (var key = 32; key < 349; key++)
            controls[key] = focused && controlStates[key];
        for (var button = 0; button < 8; button++)
            controls[349 + button] = focused && controlStates[349 + button];
        CompleteCaptureFrame(mousePosition, mouseDelta, scroll, focused);
    }
    private void CompleteCaptureFrame(float2 mousePosition, float2 mouseDelta, float scroll, bool focused)
    {
        var focusChanged = focused != Focused;
        Focused = focused;
        MousePosition = mousePosition;
        MouseDelta = focused && initialized && !focusChanged ? mouseDelta : float2.Zero;
        Scroll = focused ? scroll : 0;
        initialized = true;
        CaptureRebindingControl(focused);
        for (var axis = 0; axis < previousGamepadAxes.Length; axis++)
        {
            previousGamepadAxes[axis] = focused && GamepadAxis(axis) > .5f;
        }
        ActiveDevice.Poll(this);
        foreach (var binding in bindings.Values)
        {
            var value = focused ? binding.Evaluate(this) : default;
            var prior = binding.Raw;
            binding.Raw = focused ? new(value.Value, value.Down, value.Down && !prior.Down, !value.Down && prior.Down) : default;
            binding.Frame = binding.Gameplay && !gameplayEnabled ? default : binding.Raw;
            if (!focused || binding.Gameplay && !gameplayEnabled)
                binding.PendingPress = binding.PendingRelease = false;
            else
            {
                binding.PendingPress |= binding.Frame.Pressed;
                binding.PendingRelease |= binding.Frame.Released;
            }
        }
        DispatchPressedControls(focused);
        InputState.CopyFrom(this);
    }
    private void DispatchPressedControls(bool focused)
    {
        if (!focused)
        {
            foreach (var binding in sequenceBindings)
                binding.Index = 0;
            return;
        }
        var pressed = PressedControls();
        foreach (var binding in pressBindings)
            if ((binding.Enabled?.Invoke() ?? true) && pressed.Contains(binding.Control))
                binding.Action();
        var timestamp = Stopwatch.GetTimestamp();
        foreach (var binding in sequenceBindings)
        {
            if (!(binding.Enabled?.Invoke() ?? true))
            {
                binding.Index = 0;
                continue;
            }
            foreach (var control in pressed)
            {
                if (binding.Index > 0 && binding.TimeoutTicks > 0 && timestamp - binding.LastPressedTimestamp > binding.TimeoutTicks)
                    binding.Index = 0;
                if (control == binding.Controls[binding.Index])
                {
                    binding.LastPressedTimestamp = timestamp;
                    if (++binding.Index == binding.Controls.Length)
                    {
                        binding.Index = 0;
                        binding.Action();
                    }
                }
                else
                    binding.Index = control == binding.Controls[0] ? 1 : 0;
            }
        }
    }
    private List<int> PressedControls()
    {
        var result = new List<int>();
        for (var key = 32; key < 349; key++)
        if (controls[key] && !previous[key])
            result.Add(key);
        for (var button = 0; button < 8; button++)
        {
            var control = -button - 1;
            if (controls[Index(control)] && !previous[Index(control)])
                result.Add(control);
        }
        if (Scroll > 0)
            result.Add(MouseWheelUp);
        else if (Scroll < 0)
            result.Add(MouseWheelDown);
        return result;
    }
    private void CaptureRebindingControl(bool focused)
    {
        if (rebindCapture == null)
            return;
        if (!focused)
        {
            CancelRebinding();
            RebindingCompletedThisFrame = true;
            return;
        }
        var pressed = Enumerable.Range(32, 349 - 32).FirstOrDefault(key => controls[key] && !previous[key]);
        var control = pressed != 0 ? pressed : Enumerable.Range(0, 8).Select(button => -button - 1)
            .FirstOrDefault(button => ControlDown(button) && !previous[Index(button)]);
        if (control == 0)
            control = Scroll > 0 ? MouseWheelUp : Scroll < 0 ? MouseWheelDown : 0;
        if (control == 0)
        {
            for (var button = 0; button < 15; button++)
            {
                if (Gamepad.Pressed((GlfwGamepadButton)button))
                {
                    control = GamepadButtonStart + button;
                    break;
                }
            }
        }
        if (control == 0)
        {
            for (var axis = 0; axis < previousGamepadAxes.Length; axis++)
            {
                if (GamepadAxis(axis) > .5f && !previousGamepadAxes[axis])
                {
                    control = GamepadAxisStart + axis;
                    break;
                }
            }
        }
        if (control == 0)
            return;
        if (control == (int)GlfwKey.Escape)
        {
            CancelRebinding();
            RebindingCompletedThisFrame = true;
            return;
        }
        if (!rebindCapture.Controls.Contains(control))
            rebindCapture.Controls.Add(control);
        if (rebindCapture.Controls.Count < rebindCapture.ControlCount)
            return;
        var capture = rebindCapture;
        rebindCapture = null;
        var binding = bindings[capture.Action];
        var next = Clone(binding.Controls).ToList();
        if (capture.BindingIndex == next.Count)
            next.Add(capture.Controls.ToArray());
        else
            next[capture.BindingIndex] = capture.Controls.ToArray();
        SetActionBindings(capture.Action, next);
        RebindingCompletedThisFrame = true;
    }
    /// <summary>Releases pointer capture and the associated window input state.</summary>
    public void Dispose()
    {
        if (disposed)
            return;
        disposed = true;
        try
        {
            pointer?.Dispose();
        }
        finally
        {
            pointer = null;
            pointerWindow = null;
            PointerCaptured = false;
            initialized = false;
            Focused = false;
            MouseDelta = float2.Zero;
            Scroll = 0;
            CancelRebinding();
            RebindingCompletedThisFrame = false;
            pressBindings.Clear();
            sequenceBindings.Clear();
            Array.Clear(controls);
            Array.Clear(previous);
            foreach (var binding in bindings.Values)
            {
                binding.Raw = binding.Frame = default;
                binding.PendingPress = binding.PendingRelease = false;
            }
        }
    }
}
