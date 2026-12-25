using Brutal.GlfwApi;
using Brutal.Numerics;
using BrutalForge.Runtime.Documents;

namespace BrutalForge.Runtime.Input;

/// <summary>How an Input Actions asset is applied to an <see cref="InputManager"/>.</summary>
public sealed record InputActionMapOptions
{
    /// <summary>
    /// Control-scheme groups (a binding's groups, such as <c>Keyboard&amp;Mouse</c>) that players may rebind. Bindings outside
    /// them are fixed: always active alongside the player's own, and never replaced by a saved profile. Empty: every binding
    /// is rebindable.
    /// </summary>
    public IReadOnlyCollection<string> RebindableGroups { get; init; } = [];
    /// <summary>Action maps whose actions keep working while gameplay input is off (menus, debug keys).</summary>
    public IReadOnlyCollection<string> InterfaceMaps { get; init; } = ["Interface", "Debug"];
}

/// <summary>
/// Loads action maps authored by the engine's Input Actions asset editor. Actions read as buttons, <c>Vector2</c> values
/// (2DVector composites or sticks) or <c>Axis</c> values (1DAxis composites, or simple bindings such as the mouse wheel).
/// A 2DVector composite path may name its mode, as Unity does: <c>2DVector(mode=1)</c> keeps digital diagonals at full
/// length instead of normalizing them. A fixed binding with the <c>Press</c> interaction acts only on the frame its control
/// goes down (a shoulder button that steps a weapon cycle once).
/// An action may carry menu labels: <c>m_DisplayName</c> (otherwise its name, spaced out: <c>FlyVertical</c> reads
/// "Fly Vertical") and <c>m_PartNames</c>, the composite positions separated by <c>;</c> (otherwise the composite's own
/// part names, such as Up, Left, Down, Right).
/// </summary>
public static class InputActionMap
{
    public static void Load(InputManager input, string path, InputActionMapOptions? options = null) => Bind(input, AssetDocument.Read(path), options);

    public static void Bind(InputManager input, AssetNode document, InputActionMapOptions? options = null)
    {
        options ??= new();
        if ((string?)document.Property("type") != "Engine.InputSystem.InputActionAsset")
            throw new InvalidDataException("Expected an Input Actions asset.");
        var fields = document.Children().Where(n => n.Property("name") != null)
            .ToDictionary(n => (string)n.Property("name")!, n => n.Value);
        string Read(string name) => fields.GetValueOrDefault(name, "");
        int Count(string name) => int.TryParse(Read(name), out var count) && count is >= 0 and <= 10000
            ? count : throw new InvalidDataException($"Invalid input action array size: {name}.");
        for (var map = 0; map < Count("m_ActionMaps.Array.size"); map++)
        {
            var prefix = $"m_ActionMaps.Array.data[{map}].";
            var category = Read(prefix + "m_Name");
            var bindings = Enumerable.Range(0, Count(prefix + "m_Bindings.Array.size")).Select(index =>
            {
                var key = prefix + $"m_Bindings.Array.data[{index}].";
                return new Binding(Read(key + "m_Action"), Read(key + "m_Name"), Read(key + "m_Path"),
                    int.TryParse(Read(key + "m_Flags"), out var flags) ? flags : 0, Read(key + "m_Groups"), Read(key + "m_Interactions"));
            }).ToArray();
            for (var actionIndex = 0; actionIndex < Count(prefix + "m_Actions.Array.size"); actionIndex++)
            {
                var key = prefix + $"m_Actions.Array.data[{actionIndex}].";
                var action = Read(key + "m_Name");
                var kind = Read(key + "m_ExpectedControlType") switch { "Vector2" => ValueKind.Vector, "Axis" => ValueKind.Axis, _ => ValueKind.Button };
                var controls = new List<int[]>();
                string[] partNames = [];
                var fixedControls = new List<FixedControl>();
                var mouseDelta = false;
                var normalize = true;
                for (var index = 0; index < bindings.Length; index++)
                {
                    var binding = bindings[index];
                    if (binding.Action != action || (binding.Flags & 8) != 0) continue;
                    var isFixed = options.RebindableGroups.Count > 0 && !binding.InGroups(options.RebindableGroups);
                    var press = binding.Interactions.Split(';', ',').Any(i => i.Trim().StartsWith("Press", StringComparison.OrdinalIgnoreCase));
                    if (press && !isFixed)
                        throw new InvalidDataException($"Input action '{action}': the Press interaction is supported on fixed bindings only.");
                    int[] set;
                    if ((binding.Flags & 4) != 0)
                    {
                        var (composite, mode) = Composite(binding.Path);
                        var parts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                        while (index + 1 < bindings.Length && (bindings[index + 1].Flags & 8) != 0)
                        {
                            var part = bindings[++index]; parts.Add(part.Name, Control(part.Path));
                        }
                        if (kind == ValueKind.Vector && composite.Equals("2DVector", StringComparison.OrdinalIgnoreCase))
                        {
                            set = [parts["up"], parts["left"], parts["down"], parts["right"]];
                            partNames = ["Up", "Left", "Down", "Right"];
                            normalize &= mode == 0;
                        }
                        else if (kind == ValueKind.Axis && composite.Equals("1DAxis", StringComparison.OrdinalIgnoreCase))
                        {
                            set = [parts["positive"], parts["negative"]];
                            partNames = ["Positive", "Negative"];
                        }
                        else
                            throw new InvalidDataException($"Unsupported input composite '{binding.Path}' for '{action}'.");
                    }
                    else if (binding.Path.Equals("<Mouse>/delta", StringComparison.OrdinalIgnoreCase))
                    {
                        mouseDelta = true;
                        continue;
                    }
                    else set = kind == ValueKind.Vector ? VectorControls(binding.Path) : [Control(binding.Path)];
                    if (press && set.Any(control => control >= InputManager.GamepadAxisStart))
                        throw new InvalidDataException($"Input action '{action}': the Press interaction needs buttons or keys, not axes.");
                    if (isFixed) fixedControls.Add(new(set, press));
                    else controls.Add(set);
                }
                // Mouse delta is a displacement; keep it separate from rate-based stick look in gameplay.
                if (mouseDelta && (kind != ValueKind.Vector || controls.Count != 0 || fixedControls.Count != 0))
                    throw new InvalidDataException($"Mouse delta requires its own Vector2 action: '{action}'.");
                var boundWidth = controls.FirstOrDefault()?.Length ?? 1;
                var fixedWidth = fixedControls.FirstOrDefault()?.Controls.Length ?? 1;
                var fixedSets = fixedControls.ToArray();
                float Fixed(InputManager manager, int position)
                {
                    var value = 0f;
                    foreach (var control in fixedSets)
                        if (position < control.Controls.Length)
                            value = Math.Max(value, control.Press ? manager.ControlPressed(control.Controls[position]) ? 1 : 0
                                : manager.ControlValue(control.Controls[position]));
                    return value;
                }
                float Value(InputManager manager, int position) => manager.ActionControlAxis(action, position) + Fixed(manager, position);
                input.Bind(action, manager =>
                {
                    if (mouseDelta) return InputActionValue.Axis(manager.MouseDelta);
                    switch (kind)
                    {
                        case ValueKind.Vector:
                        {
                            var value = new float2(Value(manager, 3) - Value(manager, 1), Value(manager, 0) - Value(manager, 2));
                            if (normalize && value.LengthSquared() > 1) value = float2.Normalize(value);
                            return InputActionValue.Axis(value);
                        }
                        case ValueKind.Axis:
                        {
                            // The player's own bindings win while they move the axis; fixed ones (a pad) otherwise.
                            var bound = boundWidth >= 2 ? manager.ActionControlAxis(action, 0) - manager.ActionControlAxis(action, 1) : manager.ActionControlAxis(action, 0);
                            var pad = fixedWidth >= 2 ? Fixed(manager, 0) - Fixed(manager, 1) : Fixed(manager, 0);
                            return InputActionValue.Axis(new(bound != 0 ? bound : pad, 0));
                        }
                        default:
                            if (manager.ActionDown(action)) return InputActionValue.Button(true);
                            foreach (var control in fixedSets)
                                foreach (var code in control.Controls)
                                    if (control.Press ? manager.ControlPressed(code) : manager.ControlDown(code))
                                        return InputActionValue.Button(true);
                            return InputActionValue.Button(false);
                    }
                }, !options.InterfaceMaps.Contains(category), category, controls, DisplayName(Read(key + "m_DisplayName"), action),
                    PartNames(Read(key + "m_PartNames"), partNames, controls.FirstOrDefault()?.Length ?? 1));
            }
        }
    }

    private enum ValueKind { Button, Vector, Axis }

    /// <summary>The authored label, or the action name spaced out at word and number boundaries.</summary>
    internal static string DisplayName(string authored, string action)
    {
        if (!string.IsNullOrWhiteSpace(authored))
            return authored.Trim();
        var text = new System.Text.StringBuilder(action.Length + 4);
        for (var i = 0; i < action.Length; i++)
        {
            var c = action[i];
            if (i > 0 && action[i - 1] != ' ' && c != ' ' && (char.IsUpper(c) && !char.IsUpper(action[i - 1])
                || char.IsAsciiDigit(c) != char.IsAsciiDigit(action[i - 1])))
                text.Append(' ');
            text.Append(c);
        }
        return text.Length > 0 ? char.ToUpperInvariant(text[0]) + text.ToString(1, text.Length - 1) : action;
    }

    /// <summary>Authored composite labels when they cover every position, otherwise the composite's own.</summary>
    internal static string[] PartNames(string authored, string[] composite, int width)
    {
        var names = authored.Split(';', StringSplitOptions.TrimEntries);
        return names.Length == width && width > 1 && names.All(name => name.Length > 0) ? names : width > 1 ? composite : [];
    }

    private sealed record FixedControl(int[] Controls, bool Press);

    private static (string Name, int Mode) Composite(string path)
    {
        var open = path.IndexOf('(');
        if (open < 0) return (path, 0);
        var name = path[..open];
        var mode = 0;
        foreach (var parameter in path[(open + 1)..].TrimEnd(')').Split(','))
        {
            var pair = parameter.Split('=', 2);
            if (pair.Length == 2 && pair[0].Trim().Equals("mode", StringComparison.OrdinalIgnoreCase) && !int.TryParse(pair[1].Trim(), out mode))
                throw new InvalidDataException($"Invalid input composite mode in '{path}'.");
        }
        return (name, mode);
    }

    private sealed record Binding(string Action, string Name, string Path, int Flags, string Groups, string Interactions)
    {
        internal bool InGroups(IReadOnlyCollection<string> groups) => Groups.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Any(group => groups.Contains(group, StringComparer.OrdinalIgnoreCase));
    }

    private static int[] VectorControls(string path) => path.ToLowerInvariant() switch
    {
        "<gamepad>/leftstick" => [1102, 1100, 1103, 1101],
        "<gamepad>/rightstick" => [1106, 1104, 1107, 1105],
        "<gamepad>/dpad" => [1011, 1014, 1013, 1012],
        _ => throw new InvalidDataException($"Unsupported input vector path '{path}'.")
    };

    private static int Control(string path)
    {
        var slash = path.IndexOf('/');
        if (slash < 0) throw new InvalidDataException($"Invalid input control path '{path}'.");
        var device = path[..slash].ToLowerInvariant();
        var control = path[(slash + 1)..].ToLowerInvariant();
        if (device == "<keyboard>")
        {
            control = control switch { "leftctrl" => "leftcontrol", "rightctrl" => "rightcontrol",
                "uparrow" => "up", "downarrow" => "down", "leftarrow" => "left", "rightarrow" => "right", _ => control };
            if (control.Length == 1 && char.IsAsciiDigit(control[0])) control = "number" + control;
            if (control.StartsWith("digit")) control = "number" + control[5..];
            if (Enum.TryParse<GlfwKey>(control, true, out var key) && InputManager.IsSupportedControl((int)key)) return (int)key;
        }
        if (device == "<mouse>")
        {
            var mouse = control switch { "leftbutton" => -1, "rightbutton" => -2, "middlebutton" => -3,
                "forwardbutton" => -5, "backbutton" => -4, "scroll/up" => InputManager.MouseWheelUp,
                "scroll/down" => InputManager.MouseWheelDown, _ => 0 };
            if (mouse != 0) return mouse;
        }
        if (device == "<gamepad>")
        {
            var button = control switch { "buttonsouth" => 0, "buttoneast" => 1, "buttonwest" => 2, "buttonnorth" => 3,
                "leftshoulder" => 4, "rightshoulder" => 5, "select" => 6, "start" => 7,
                "leftstickpress" => 9, "rightstickpress" => 10, "dpad/up" => 11, "dpad/right" => 12,
                "dpad/down" => 13, "dpad/left" => 14, _ => -1 };
            if (button >= 0) return InputManager.GamepadButtonStart + button;
            var axis = control switch { "leftstick/left" => 0, "leftstick/right" => 1, "leftstick/up" => 2,
                "leftstick/down" => 3, "rightstick/left" => 4, "rightstick/right" => 5, "rightstick/up" => 6,
                "rightstick/down" => 7, "lefttrigger" => 8, "righttrigger" => 9, _ => -1 };
            if (axis >= 0) return InputManager.GamepadAxisStart + axis;
        }
        throw new InvalidDataException($"Unsupported input control path '{path}'.");
    }
}
