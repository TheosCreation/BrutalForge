using Brutal.ImGuiApi;

namespace BrutalForge.Editor;

/// <summary>
/// The Scene view grid, with TrenchBroom's keys: the grid size is the snap step, doubled and halved in powers of two, with
/// presets 1-9 for TrenchBroom's 1-256 unit grids at 32 units per metre (1/32 m to 8 m). See "TrenchBroom parity" in the CSG plugin README.
/// </summary>
public static class SceneGridSteps
{
    public const float Smallest = 1f / 64, Largest = 64;

    /// <summary>The next power of two above <paramref name="step"/>, within <see cref="Smallest"/>..<see cref="Largest"/>.</summary>
    public static float Larger(float step) => Math.Clamp(MathF.Pow(2, MathF.Floor(MathF.Log2(Valid(step)) + 1e-4f) + 1), Smallest, Largest);

    /// <summary>The next power of two below <paramref name="step"/>, within <see cref="Smallest"/>..<see cref="Largest"/>.</summary>
    public static float Smaller(float step) => Math.Clamp(MathF.Pow(2, MathF.Ceiling(MathF.Log2(Valid(step)) - 1e-4f) - 1), Smallest, Largest);

    /// <summary>TrenchBroom's grid preset for number key 1-9 (1, 2, 4 ... 256 units), in metres; null for other keys.</summary>
    public static float? Preset(int key) => key is >= 1 and <= 9 ? MathF.Pow(2, key - 1) / 32 : null;

    private static float Valid(float step) => float.IsFinite(step) && step > 0 ? step : 1;
}

public sealed partial class EditorApp
{
    /// <summary>Grid keys while the Scene view is hovered: + / - and ] / [ resize, 1-9 pick presets, 0 shows the grid, Alt+0 snaps.</summary>
    private void SceneGridShortcuts()
    {
        var io = ImGui.GetIO();
        if (io.WantTextInput || io.KeyCtrl || io.MouseDown[1])
            return;
        if (ImGui.IsKeyPressed(ImGuiKey._0, false))
        {
            if (io.KeyAlt) moveSnap = !moveSnap;
            else showGrid = !showGrid;
            return;
        }
        if (io.KeyAlt)
            return;
        if (ImGui.IsKeyPressed(ImGuiKey.Equal) || ImGui.IsKeyPressed(ImGuiKey.KeypadAdd) || ImGui.IsKeyPressed(ImGuiKey.RightBracket))
            moveSnapStep = SceneGridSteps.Larger(moveSnapStep);
        if (ImGui.IsKeyPressed(ImGuiKey.Minus) || ImGui.IsKeyPressed(ImGuiKey.KeypadSubtract) || ImGui.IsKeyPressed(ImGuiKey.LeftBracket))
            moveSnapStep = SceneGridSteps.Smaller(moveSnapStep);
        if (sceneTools.Any(tool => tool.UsesNumberKeys()))
            return;
        for (var key = 1; key <= 9; key++)
            if (ImGui.IsKeyPressed(ImGuiKey._1 + (key - 1), false) && SceneGridSteps.Preset(key) is { } preset)
                moveSnapStep = preset;
    }
}
