using Brutal.ImGuiApi;
using Brutal.Numerics;

namespace BrutalForge.Runtime.Rendering;

/// <summary>Runtime Credits.</summary>
/// <remarks>Full reference: <seealso href="https://theoscreation.github.io/BrutalForge/BrutalForge.Runtime.Rendering.RuntimeCredits.html">Open in Script Reference</seealso>.</remarks>
public static class RuntimeCredits
{
    private static bool open;
    private static readonly CreditsPanel panel = new();
    public static void Open() => open = true;
    public static void Draw()
    {
        if (ImGui.IsKeyPressed(ImGuiKey.F12, false))
            open = !open;
        if (!open)
            return;
        ImGui.SetNextWindowSize(new float2(840, 550), ImGuiCond.FirstUseEver);
        ImGui.SetNextWindowBgAlpha(1);
        if (ImGui.Begin("Credits and Licenses"u8, ref open))
            panel.Draw(false);
        ImGui.End();
    }
}
