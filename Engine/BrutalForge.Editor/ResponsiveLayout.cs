using Brutal.ImGuiApi;
using Brutal.Numerics;
using BrutalForge.Runtime.Text;

namespace BrutalForge.Editor;

public sealed partial class EditorApp
{
    private readonly EditorUiScale editorUiScale = new();
    private float UiPixels(float pixels) => pixels * editorUiScale.Scale;
    private float UiButtonWidth(string text, float minimum = 0)
        => Math.Max(UiPixels(minimum), ImGui.CalcTextSize(U8.Get(text)).X + ImGui.GetStyle().FramePadding.X * 2);
    private static float UiCheckboxWidth(string text)
        => ImGui.GetFrameHeight() + ImGui.GetStyle().ItemInnerSpacing.X + ImGui.CalcTextSize(U8.Get(text)).X;

    // ImGui advances to the next line after each item. Join the previous row only when
    // the next complete control fits inside this panel's content region.
    private static void ToolbarNext(float width)
    {
        var next = ImGui.GetItemRectMax().X + ImGui.GetStyle().ItemSpacing.X;
        var right = ImGui.GetCursorScreenPos().X + ImGui.GetContentRegionAvail().X;
        if (next + width <= right)
            ImGui.SameLine();
    }

    private float2 FitEditorWindow(float2 desired)
    {
        var available = float2.Max(new float2(1), ImGui.GetMainViewport().WorkSize - ImGui.GetStyle().WindowPadding * 2);
        return float2.Min(desired * editorUiScale.Scale, available);
    }
}
