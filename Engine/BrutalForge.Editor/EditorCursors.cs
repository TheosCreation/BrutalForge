using Brutal.ImGuiApi;

namespace BrutalForge.Editor;

public sealed partial class EditorApp
{
    private static ImGuiID passiveCursorItem;

    private static void KeepDefaultCursorForLastItem()
    {
        if (ImGui.IsItemHovered())
            passiveCursorItem = ImGui.GetItemID();
    }

    private static void UpdateClickableCursor()
    {
        var passive = passiveCursorItem;
        passiveCursorItem = default;
        if (ImGui.GetMouseCursor() != ImGuiMouseCursor.Arrow || ImGui.Internal.IsDragDropActive())
            return;
        var context = ImGui.GetCurrentContext();
        if (context.HoveredId != 0 && context.HoveredId != passive && !context.HoveredIdIsDisabled)
            ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
    }
}
