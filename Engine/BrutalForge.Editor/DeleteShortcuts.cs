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
    /// <summary>
    /// Ctrl+D, Ctrl+C and Ctrl+V on the scene selection while the Scene view has focus, as in the Hierarchy: an object
    /// picked in the view can be duplicated without clicking its Hierarchy row first.
    /// </summary>
    private void SceneSelectionShortcuts()
    {
        if (play != null || documentLoad != null || !ImGui.IsWindowFocused(ImGuiFocusedFlags.RootAndChildWindows)
            || ImGui.GetIO().WantTextInput || ImGui.IsAnyItemActive() || ImGui.IsMouseDown(ImGuiMouseButton.Right)
            || !(ImGui.GetIO().KeyCtrl || ImGui.GetIO().KeySuper))
            return;
        if (ImGui.IsKeyPressed(ImGuiKey.D, false))
            DuplicateHierarchySelection();
        if (ImGui.IsKeyPressed(ImGuiKey.C, false))
            Try(CopyHierarchySelection);
        if (ImGui.IsKeyPressed(ImGuiKey.V, false))
            PasteHierarchySelection();
    }
}
