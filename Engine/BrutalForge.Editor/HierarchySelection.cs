using BrutalForge.Runtime.Documents;
using Brutal.ImGuiApi;
using Brutal.Numerics;
using BrutalForge.Runtime.Scenes;
using BrutalForge.Runtime.Text;

namespace BrutalForge.Editor;

public sealed partial class EditorApp
{
    private readonly HashSet<string> hierarchySelection = new(StringComparer.Ordinal);
    private string? hierarchySelectionAnchor;
    private string? hierarchyPendingPlainClick;
    private float2 hierarchyPendingClickPosition;
    private bool hierarchyPendingClickDragged;
    private string[] hierarchyVisibleOrder = [];
    private bool IsHierarchySelected(string id) => selected != null && (id == selected || hierarchySelection.Contains(id));
    private AssetNode[] HierarchySelectedNodes() => selected == null ? [] : DocumentObjects.InOrder(hierarchySelection.Append(selected).Distinct(StringComparer.Ordinal));
    private string[] HierarchySelectedIds() => HierarchySelectedNodes().Select(e => (string)e.Property("id")!).ToArray();
    private void SetHierarchySelection(IEnumerable<string> ids, string? primary = null, string? anchor = null)
    {
        var wanted = ids.ToHashSet(StringComparer.Ordinal);
        var nodes = document.Scene.Root.Descendants().Where(e => (e.Name == "entity" || e.Name == "rect") && wanted.Contains((string?)e.Property("id") ?? "") && Editable(e)).ToArray();
        var active = nodes.FirstOrDefault(e => (string?)e.Property("id") == primary) ?? nodes.LastOrDefault();
        Select(active);
        hierarchySelection.UnionWith(nodes.Select(e => (string)e.Property("id")!));
        hierarchySelectionAnchor = anchor ?? selected;
    }
    private void CopyHierarchySelection()
    {
        if (play != null)
            return;
        var clipboard = document.SnapshotObjects(HierarchySelectedIds());
        if (clipboard.Roots.Length == 0)
            return;
        var text = clipboard.Encode();
        if (text.Length > ClipboardJson.MaxClipboardCharacters)
            throw new InvalidOperationException("The selected objects are too large to copy.");
        ImGui.SetClipboardText(U8.Get(text));
    }
    private void PasteHierarchySelection()
    {
        if (play != null)
            return;
        var clipboard = HierarchyClipboard.Parse(System.Text.Encoding.UTF8.GetString(ImGui.GetClipboardText()));
        if (clipboard == null)
            return;
        Try(() =>
        {
            foreach (var root in clipboard.Roots) embeddedOptions?.ValidateAddition?.Invoke(document.Scene, root);
            var copies = document.PasteObjects(clipboard);
            if (copies.Length == 0)
                return;
            SetHierarchySelection(copies.Select(node => (string)node.Property("id")!));
            viewportDirty = true;
            lastEdit = DateTime.UtcNow;
        });
    }
    private void SelectHierarchyRow(AssetNode node, bool toggle, bool range)
    {
        var id = (string)node.Property("id")!;
        var ids = HierarchySelectedIds().ToHashSet(StringComparer.Ordinal);
        var anchor = hierarchySelectionAnchor ?? selected ?? id;
        var start = Array.IndexOf(hierarchyVisibleOrder, anchor);
        var end = Array.IndexOf(hierarchyVisibleOrder, id);
        if (range && start >= 0 && end >= 0)
        {
            if (!toggle)
                ids.Clear();
            ids.UnionWith(hierarchyVisibleOrder.Skip(Math.Min(start, end)).Take(Math.Abs(start - end) + 1));
            SetHierarchySelection(ids, id, anchor);
        }
        else if (toggle)
        {
            if (!ids.Add(id))
                ids.Remove(id);
            SetHierarchySelection(ids, ids.Contains(id) ? id : null, id);
        }
        else
            Select(node);
    }
    private void ReparentHierarchySelection(AssetNode? parent)
    {
        parent ??= EditableSceneRoot;
        if (play != null)
            return;
        if (prefabMode && parent == null)
            parent = document.Scene.Root.Child("entity");
        var ids = HierarchySelectedIds();
        if (ids.Length == 0)
            return;
        Try(() =>
        {
            if (!document.ReparentObjects(ids, (string?)parent?.Property("id")))
                return;
            foreach (var node in document.ObjectRoots(ids))
            {
                Rebuild(node);
                QueueHierarchyAncestors(node);
            }
            viewportDirty = true;
            lastEdit = DateTime.UtcNow;
        });
    }
    private void MoveHierarchySelection(AssetNode? parent, AssetNode sibling, bool after)
    {
        if (play != null)
            return;
        var ids = HierarchySelectedIds();
        if (ids.Length == 0)
            return;
        Try(() =>
        {
            if (!document.MoveObjects(ids, (string?)parent?.Property("id"), (string?)sibling.Property("id"), after))
                return;
            foreach (var node in document.ObjectRoots(ids))
            {
                Rebuild(node);
                QueueHierarchyAncestors(node);
            }
            viewportDirty = true;
            lastEdit = DateTime.UtcNow;
        });
    }
    private void MoveHierarchySelectionBy(int direction)
    {
        if (play != null)
            return;
        var roots = document.ObjectRoots(HierarchySelectedIds());
        if (roots.Length == 0)
            return;
        var parent = roots[0].Parent;
        if (roots.Any(root => root.Parent != parent) || parent == null || parent.Name != "entity" && parent != document.Scene.Root)
            return;
        var siblings = parent.Children("entity").ToArray();
        var selectedIds = roots.Select(root => (string)root.Property("id")!).ToHashSet(StringComparer.Ordinal);
        var positions = siblings.Select((node, index) => (node, index)).Where(pair => selectedIds.Contains((string?)pair.node.Property("id") ?? "")).Select(pair => pair.index).ToArray();
        if (positions.Length == 0)
            return;
        if (direction < 0 && positions[0] > 0)
            MoveHierarchySelection(parent == document.Scene.Root ? null : parent, siblings[positions[0] - 1], false);
        else if (direction > 0 && positions[^1] + 1 < siblings.Length)
            MoveHierarchySelection(parent == document.Scene.Root ? null : parent, siblings[positions[^1] + 1], true);
    }
    private void SetHierarchyActive(bool active)
    {
        var nodes = HierarchySelectedNodes();
        if (nodes.Length == 0 || play != null)
            return;
        Change(() => { foreach (var node in nodes) node.SetProperty("active", active); foreach (var node in document.ObjectRoots(nodes.Select(e => (string)e.Property("id")!))) if (node.Name == "entity") Rebuild(node); });
    }
    private void MultiObjectInspector()
    {
        var nodes = HierarchySelectedNodes();
        ImGui.Text(U8.Get($"{nodes.Length} objects selected"));
        var allActive = nodes.All(e => (bool?)e.Property("active") != false);
        if (ImGui.Button(allActive ? "Deactivate Selected"u8 : "Activate Selected"u8))
            SetHierarchyActive(!allActive);
        if (ImGui.Button("Unparent Selected"u8))
            ReparentHierarchySelection(null);
        if (ImGui.Button("Duplicate Selected"u8))
            DuplicateHierarchySelection();
        ImGui.SameLine();
        if (ImGui.Button("Delete Selected"u8))
            DeleteHierarchySelection();
        ImGui.Separator();
        if (nodes.Length > 1 && nodes.All(node => SceneObjects.RectData(node) != null && SceneObjects.CanvasFor(node) != null))
            ImGui.TextDisabled("Combined RectTransform selection. Drag inside its outline in the 2D Scene view to move all selected objects."u8);
        DrawSharedComponents(nodes);
    }
}
