namespace BrutalForge.Runtime.Accessibility;

/// <summary>
/// Player-wide presentation options for menus and HUD drawn by <see cref="UI.Canvas"/>. High contrast makes panels
/// opaque and dark, outlines text, drops decorative screen effects and marks the selected item in bright yellow.
/// </summary>
public static class UiAccessibility
{
    /// <summary>Whether high-contrast UI is on (a player option).</summary>
    public static bool HighContrast { get; set; }

    /// <summary>Multiplier for caption text size; 1 is the default size.</summary>
    public static float TextScale { get; set; } = 1;

    /// <summary>The highlight for the selected item in high-contrast mode.</summary>
    public static Color SelectionColor => new(1, .86f, 0, 1);
}
