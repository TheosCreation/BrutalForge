using Brutal.GlfwApi;

namespace BrutalForge.Runtime.Automation;

/// <summary>Names for keys and mouse buttons in automation commands: GLFW key names, single characters and short aliases.</summary>
public static class AutomationControls
{
    private static readonly Dictionary<string, int> Aliases = new(StringComparer.OrdinalIgnoreCase)
    {
        ["ctrl"] = (int)GlfwKey.LeftControl,
        ["control"] = (int)GlfwKey.LeftControl,
        ["shift"] = (int)GlfwKey.LeftShift,
        ["alt"] = (int)GlfwKey.LeftAlt,
        ["win"] = (int)GlfwKey.LeftSuper,
        ["super"] = (int)GlfwKey.LeftSuper,
        ["esc"] = (int)GlfwKey.Escape,
        ["return"] = (int)GlfwKey.Enter,
        ["del"] = (int)GlfwKey.Delete,
        ["space"] = (int)GlfwKey.Space,
        ["lmb"] = -1,
        ["rmb"] = -2,
        ["mmb"] = -3,
    };

    /// <summary>
    /// Parses one control: a GLFW key name ("Space", "LeftShift", "F5", "Escape"), a single letter or digit, an alias
    /// ("ctrl", "esc", "del"), "mouse1".."mouse8" / "lmb" / "rmb" / "mmb", or a raw key code.
    /// </summary>
    public static int Parse(string name)
    {
        name = name.Trim();
        if (Aliases.TryGetValue(name, out var alias))
            return alias;
        if (name.Length == 1 && char.IsAsciiLetterOrDigit(name[0]))
            return char.ToUpperInvariant(name[0]);
        if (name.StartsWith("mouse", StringComparison.OrdinalIgnoreCase) && int.TryParse(name.AsSpan(5), out var button) && button is >= 1 and <= 8)
            return -button;
        if (Enum.TryParse<GlfwKey>(name, ignoreCase: true, out var key) && Enum.IsDefined(key))
            return (int)key;
        if (int.TryParse(name, out var code))
            return code;
        throw new InvalidOperationException($"Unknown key \"{name}\".");
    }

    /// <summary>Parses "ctrl+shift+s" into its controls, in press order.</summary>
    public static int[] ParseCombo(string combo)
    {
        var parts = combo.Length == 1 ? [combo] : combo.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        // "ctrl++" means Ctrl and the plus key.
        if (combo.EndsWith("++", StringComparison.Ordinal))
            parts = [.. parts, "Equal"];
        return parts.Select(Parse).ToArray();
    }

    /// <summary>Parses "left", "right", "middle" or a mouse control name into -1, -2, -3...</summary>
    public static int ParseMouseButton(string name) => name.ToLowerInvariant() switch
    {
        "left" => -1,
        "right" => -2,
        "middle" => -3,
        _ => Parse(name) is < 0 and var button ? button : throw new InvalidOperationException($"\"{name}\" is not a mouse button."),
    };
}
