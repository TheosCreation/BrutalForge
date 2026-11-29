using Brutal.ImGuiApi;

namespace BrutalForge.Editor;

public sealed partial class EditorApp
{
    private void DeleteSelectionShortcut(bool content)
    {
        if (play != null || documentLoad != null || ContentAssetDeletionRunning || !ImGui.IsWindowFocused(ImGuiFocusedFlags.RootAndChildWindows)
            || ImGui.GetIO().WantTextInput || ImGui.IsAnyItemActive() || !ImGui.IsKeyPressed(ImGuiKey.Delete, false))
            return;
        if (content)
        {
            Try(() => RequestDeleteContentSelection());
        }
        else
            DeleteHierarchySelection();
    }
}
