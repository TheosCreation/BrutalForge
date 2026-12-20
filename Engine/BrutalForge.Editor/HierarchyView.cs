using BrutalForge.Runtime.Documents;
using Brutal.Numerics;
using System.Globalization;
using Brutal.ImGuiApi;
using BrutalForge.Runtime.Text;
using BrutalForge.Runtime.UI;
using BrutalForge.Runtime.Scenes;

namespace BrutalForge.Editor;

public sealed partial class EditorApp
{
    private readonly ImInputString hierarchyFilter = new(512);
    private readonly Dictionary<string, bool> hierarchyOpen = [];
    private string? hierarchyScrollTo;
    internal static (bool Root, int Depth) HierarchyPrefabInfo(AssetNode node)
    {
        var depth = 0;
        AssetNode? previous = null;
        var isRoot = false;
        foreach (var ancestor in node.AncestorsAndSelf("entity").Reverse())
        {
            var source = (string?)ancestor.Property("prefabSource");
            if (string.IsNullOrEmpty(source))
                continue;
            var guid = GlobalGuid(source);
            var boundary = previous == null || ancestor.Property("prefabPath") != null
                || guid != null && guid != GlobalGuid((string)previous.Property("prefabSource")!);
            if (boundary)
                depth++;
            if (ancestor == node)
                isRoot = boundary;
            previous = ancestor;
        }
        return (isRoot, depth);
    }
    private static string HierarchyName(AssetNode node)
    {
        if (node.Property("name") is { Value.Length: > 0 } name)
            return name.Value;
        if (node.Property("text") is { Value.Length: > 0 } text)
            return text.Value.Replace('\n', ' ')[..Math.Min(text.Value.Length, 80)];
        var id = (string?)node.Property("id") ?? "";
        return id.StartsWith("GlobalObject", StringComparison.Ordinal) || id.Length > 50 ? "GameObject" : FieldName(id);
    }
    private void QueueHierarchyAncestors(AssetNode? node)
    {
        if (node == null)
            return;
        foreach (var ancestor in node.Ancestors("entity"))
            hierarchyOpen[(string)ancestor.Property("id")!] = true;
    }
    private void HierarchyTree(AssetNode scene, bool runtime)
    {
        if (prefabMode)
            prefabDropHierarchyTargets.Clear();
        var insertionIndicators = new List<(float2 Start, float2 End)>();
        // Only Expand/Collapse All and deferred clicks need every object; walking a large level each frame is not free.
        IEnumerable<AssetNode> all = scene.Descendants().Where(e => e.Name == "entity" || e.Name == "rect");
        var flat = scene.Children("rect").ToArray();
        IEnumerable<AssetNode> Children(AssetNode node) => node.Children("entity").Concat(flat.Where(e => (string?)e.Property("parent") == (string?)node.Property("id")));
        void SetBranch(AssetNode node, bool open)
        {
            hierarchyOpen[(string)node.Property("id")!] = open;
            foreach (var child in Children(node))
                SetBranch(child, open);
        }
        if (!runtime && ImGui.Button("+"u8))
            ImGui.OpenPopup("Create object"u8);
        if (!runtime && ImGui.BeginPopup("Create object"u8))
        {
            CreateObjectMenu(null);
            ImGui.EndPopup();
        }
        if (!runtime)
            ImGui.SameLine();
        ImGui.SetNextItemWidth(Math.Max(60, ImGui.GetContentRegionAvail().X - 40 - ImGui.GetFrameHeight()));
        ImGui.InputTextWithHint("##hierarchy-search"u8, "Search... (t: Renderer)"u8, hierarchyFilter);
        if (ImGui.IsItemHovered() && ImGui.IsMouseClicked(ImGuiMouseButton.Right))
        {
            ImGui.Internal.ClearActiveID();
            hierarchyFilter.Clear();
        }
        ImGui.SameLine();
        if (ImGui.Button("×##clear-hierarchy-search"u8, new float2(ImGui.GetFrameHeight())))
        {
            ImGui.Internal.ClearActiveID();
            hierarchyFilter.Clear();
        }
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Clear search"u8);
        ImGui.SameLine();
        if (ImGui.Button("..."u8))
            ImGui.OpenPopup("Hierarchy options"u8);
        if (ImGui.BeginPopup("Hierarchy options"u8))
        {
            if (ImGui.MenuItem("Expand All"u8))
            foreach (var node in all)
                hierarchyOpen[(string)node.Property("id")!] = true;
            if (ImGui.MenuItem("Collapse All"u8))
            foreach (var node in all)
                hierarchyOpen[(string)node.Property("id")!] = false;
            ImGui.EndPopup();
        }
        var filter = hierarchyFilter.ToString();
        var search = new HierarchySearch(filter);
        var matchingBranches = new Dictionary<AssetNode, bool>();
        var drawn = new List<string>();
        bool Matches(AssetNode node)
        {
            if (matchingBranches.TryGetValue(node, out var matches))
                return matches;
            return matchingBranches[node] = search.Matches(node, HierarchyName(node)) || Children(node).Any(Matches);
        }
        if (!runtime && ImGui.IsWindowFocused(ImGuiFocusedFlags.RootAndChildWindows) && !ImGui.GetIO().WantTextInput)
        {
            DeleteSelectionShortcut(false);
            if (ImGui.IsKeyPressed(ImGuiKey.F2, false))
                BeginHierarchyRename();
            if (ImGui.GetIO().KeyCtrl || ImGui.GetIO().KeySuper)
            {
                if (ImGui.IsKeyPressed(ImGuiKey.C, false))
                    Try(CopyHierarchySelection);
                if (ImGui.IsKeyPressed(ImGuiKey.V, false))
                    PasteHierarchySelection();
                if (ImGui.IsKeyPressed(ImGuiKey.D, false))
                    DuplicateHierarchySelection();
                if (ImGui.IsKeyPressed(ImGuiKey.A, false))
                    SetHierarchySelection(hierarchyVisibleOrder);
                if (ImGui.GetIO().KeyShift && ImGui.IsKeyPressed(ImGuiKey.P, false))
                    ReparentHierarchySelection(null);
            }
        }
        void Row(AssetNode node)
        {
            if (node.Parent == null || !Matches(node))
                return;
            var id = (string)node.Property("id")!;
            var children = Children(node).ToArray();
            ImGui.PushID(U8.Get((runtime ? "live/" : "edit/") + id));
            if (!runtime)
                drawn.Add(id);
            var flags = ImGuiTreeNodeFlags.OpenOnArrow | ImGuiTreeNodeFlags.SpanAvailWidth;
            if (children.Length == 0)
                flags |= ImGuiTreeNodeFlags.Leaf;
            if (runtime ? id == runtimeSelected : IsHierarchySelected(id))
                flags |= ImGuiTreeNodeFlags.Selected;
            if (hierarchyOpen.Remove(id, out var forced))
                ImGui.SetNextItemOpen(forced, ImGuiCond.Always);
            else if (filter.Length > 0)
                ImGui.SetNextItemOpen(true, ImGuiCond.Always);
            var prefabSource = (string?)node.Property("prefabSource");
            var isPrefabInstance = !string.IsNullOrEmpty(prefabSource);
            var (isPrefabRoot, prefabDepth) = HierarchyPrefabInfo(node);
            var prefabColor = ((prefabDepth - 1) % 4) switch
            {
                1 => new float4(.91f, .66f, .34f, 1),
                2 => new float4(.68f, .56f, .93f, 1),
                3 => new float4(.42f, .78f, .65f, 1),
                _ => new float4(.45f, .68f, 1, 1)
            };
            var inactive = node.AncestorsAndSelf().Any(e => (bool?)e.Property("active") == false) || (!prefabMode && (bool?)node.Property("activeInHierarchy") == false);
            if (inactive)
                prefabColor = new float4(prefabColor.X * .65f, prefabColor.Y * .65f, prefabColor.Z * .65f, 1);
            ImGui.PushStyleColor(ImGuiCol.Text, prefabDepth > 0 ? prefabColor : inactive ? new float4(.5f, .51f, .54f, 1) : (userPreferences.Theme == "Light" ? new float4(.14f, .15f, .18f, 1) : new float4(.85f, .86f, .89f, 1)));
            var row = ImGui.GetCursorScreenPos();
            var open = ImGui.TreeNodeEx(U8.Get("      " + (hierarchyRename == id ? "" : HierarchyName(node)) + "###object"), flags);
            ImGui.PopStyleColor();
            if (!runtime && hierarchyScrollTo == id)
            {
                ImGui.SetScrollHereY(.5f);
                hierarchyScrollTo = null;
            }
            if (!runtime && play == null)
            {
                BeginHierarchyDrag(node);
                if (node.Name == "entity")
                    AcceptHierarchyDrop(node, insertionIndicators);
            }
            if (prefabMode && !runtime)
                prefabDropHierarchyTargets.Add((id, ImGui.GetItemRectMin(), ImGui.GetItemRectMax()));
            if (!runtime && play == null && AcceptDraggedPrefab(node))
                open = true;
            var rowClicked = ImGui.IsItemClicked();
            var rowToggled = ImGui.IsItemToggledOpen();
            var rowDoubleClick = ImGui.IsItemHovered() && ImGui.IsMouseDoubleClicked(ImGuiMouseButton.Left);
            var end = ImGui.GetCursorScreenPos();
            if (rowClicked && !rowToggled)
            {
                if (runtime)
                    SelectRuntimeObject(id);
                else if (!ImGui.GetIO().KeyCtrl && !ImGui.GetIO().KeySuper && !ImGui.GetIO().KeyShift)
                {
                    hierarchyPendingPlainClick = id;
                    hierarchyPendingClickPosition = ImGui.GetIO().MousePos;
                    hierarchyPendingClickDragged = false;
                }
                else
                    SelectHierarchyRow(node, ImGui.GetIO().KeyCtrl || ImGui.GetIO().KeySuper, ImGui.GetIO().KeyShift);
            }
            if (rowDoubleClick)
                FrameHierarchyObject(node);
            if (ImGui.BeginPopupContextItem("##object-actions"u8, ImGuiPopupFlags.MouseButtonRight))
            {
                if (runtime)
                    SelectRuntimeObject(id);
                else if (!IsHierarchySelected(id))
                    SelectHierarchyRow(node, false, false);
                if (ImGui.MenuItem("Expand Children"u8))
                foreach (var item in runtime ? [node] : HierarchySelectedNodes())
                    SetBranch(item, true);
                if (ImGui.MenuItem("Collapse Children"u8))
                foreach (var item in runtime ? [node] : HierarchySelectedNodes())
                    SetBranch(item, false);
                if (isPrefabInstance && ImGui.MenuItem("Open Source Prefab"u8))
                    Try(() => OpenPrefabSource(prefabSource!));
                if (!runtime)
                {
                    ImGui.Separator();
                    if (ImGui.MenuItem("Rename"u8, "F2"u8))
                        BeginHierarchyRename();
                    ImGui.BeginDisabled(HierarchySelectedNodes().Any(IsPrefabRoot));
                    if (ImGui.MenuItem("Duplicate"u8, "Ctrl+D"u8))
                        DuplicateHierarchySelection();
                    if (ImGui.MenuItem("Move Up"u8))
                        MoveHierarchySelectionBy(-1);
                    if (ImGui.MenuItem("Move Down"u8))
                        MoveHierarchySelectionBy(1);
                    if (ImGui.MenuItem("Unparent"u8, "Ctrl+Shift+P"u8))
                        ReparentHierarchySelection(null);
                    ImGui.EndDisabled();
                    var allActive = HierarchySelectedNodes().All(e => (bool?)e.Property("active") != false);
                    if (ImGui.MenuItem(allActive ? "Deactivate Selected"u8 : "Activate Selected"u8))
                        SetHierarchyActive(!allActive);
                    if (HierarchySelectedNodes().Length == 1)
                    {
                        if (ImGui.MenuItem("Save as Prefab..."u8))
                            Try(() => SaveObjectAsPrefab(node));
                        if (ImGui.BeginMenu("Create Child"u8))
                        {
                            CreateObjectMenu(node);
                            ImGui.EndMenu();
                        }
                    }
                    ImGui.Separator();
                    ImGui.BeginDisabled(HierarchySelectedNodes().Any(IsPrefabRoot));
                    if (ImGui.MenuItem("Delete"u8, "Delete"u8))
                        DeleteHierarchySelection();
                    ImGui.EndDisabled();
                }
                ImGui.EndPopup();
            }
            var draw = ImGui.GetWindowDrawList();
            var icon = row + new float2(22, 2);
            var iconColor = prefabDepth > 0 ? new ImColor8((byte)(prefabColor.X * 255), (byte)(prefabColor.Y * 255), (byte)(prefabColor.Z * 255)) : inactive ? new ImColor8(95, 98, 105) : new ImColor8(93, 153, 210);
            if (isPrefabRoot)
            {
                var left = icon + new float2(0, 4);
                var top = icon + new float2(6, 1);
                var right = icon + new float2(12, 4);
                var leftBottom = icon + new float2(0, 10);
                var bottom = icon + new float2(6, 13);
                var rightBottom = icon + new float2(12, 10);
                var center = icon + new float2(6, 7);
                draw.AddLine(left, top, iconColor, 1.4f);
                draw.AddLine(top, right, iconColor, 1.4f);
                draw.AddLine(right, rightBottom, iconColor, 1.4f);
                draw.AddLine(rightBottom, bottom, iconColor, 1.4f);
                draw.AddLine(bottom, leftBottom, iconColor, 1.4f);
                draw.AddLine(leftBottom, left, iconColor, 1.4f);
                draw.AddLine(top, center, iconColor, 1.2f);
                draw.AddLine(left, center, iconColor, 1.2f);
                draw.AddLine(right, center, iconColor, 1.2f);
                draw.AddLine(center, bottom, iconColor, 1.2f);
                ImGui.SetCursorScreenPos(row + new float2(21, 0));
                var openPrefab = ImGui.InvisibleButton("##open-prefab"u8, new float2(15, ImGui.GetFrameHeight()));
                if (ImGui.IsItemHovered())
                    ImGui.SetTooltip("Open the source prefab."u8);
                if (openPrefab)
                    Try(() => OpenPrefabSource(prefabSource!));
                ImGui.SetCursorScreenPos(end);
            }
            else
                draw.AddRectFilled(icon + new float2(2, 3), icon + new float2(10, 11), iconColor, 2);
            if (!runtime && hierarchyRename == id)
            {
                ImGui.SetCursorScreenPos(row + new float2(45, 0));
                ImGui.SetNextItemWidth(Math.Max(60, ImGui.GetContentRegionAvail().X));
                if (focusHierarchyName)
                {
                    ImGui.SetKeyboardFocusHere();
                    focusHierarchyName = false;
                }
                if (ImGui.InputText("##rename"u8, hierarchyName, ImGuiInputTextFlags.EnterReturnsTrue) || ImGui.IsItemDeactivatedAfterEdit())
                {
                    var name = hierarchyName.ToString().Trim();
                    if (name.Length > 0)
                        Try(() => RenameHierarchyObject(node, name));
                    hierarchyRename = null;
                }
                if (ImGui.IsKeyPressed(ImGuiKey.Escape, false))
                    hierarchyRename = null;
                ImGui.SetCursorScreenPos(end);
            }
            if (open)
            {
                foreach (var child in children)
                    Row(child);
                ImGui.TreePop();
            }
            ImGui.PopID();
        }
        if (prefabMode && !runtime)
        {
            foreach (var root in scene.Children("entity").ToArray())
                Row(root);
        }
        else
        {
            var sceneName = (string?)scene.Property("name") ?? "Scene";
            if (runtime)
                sceneName += play!.Paused ? " (Paused)" : " (Live)";
            if (filter.Length > 0 || !runtime && hierarchyScrollTo != null)
                ImGui.SetNextItemOpen(true, ImGuiCond.Always);
            var sceneOpen = ImGui.TreeNodeEx(U8.Get(sceneName + "###scene-root"), ImGuiTreeNodeFlags.DefaultOpen | ImGuiTreeNodeFlags.SpanAvailWidth);
            if (!runtime && play == null)
                AcceptHierarchyParent(null);
            if (prefabMode && !runtime)
                prefabDropHierarchyTargets.Add((null, ImGui.GetItemRectMin(), ImGui.GetItemRectMax()));
            if (!runtime && play == null && AcceptDraggedPrefab(null))
                sceneOpen = true;
            if (sceneOpen)
            {
                foreach (var root in (EditableSceneRoot?.Children("entity") ?? scene.Children("entity").Concat(flat.Where(e => string.IsNullOrEmpty((string?)e.Property("parent"))))).ToArray())
                    if (root.Name != "entity" || !Locked(root))
                        Row(root);
                ImGui.TreePop();
            }
        }
        if (!runtime && hierarchyPendingPlainClick != null)
        {
            var mouseDelta = ImGui.GetIO().MousePos - hierarchyPendingClickPosition;
            if (ImGui.IsMouseDragging(ImGuiMouseButton.Left) || mouseDelta.X * mouseDelta.X + mouseDelta.Y * mouseDelta.Y > 36)
                hierarchyPendingClickDragged = true;
            if (ImGui.IsMouseReleased(ImGuiMouseButton.Left))
            {
                if (!hierarchyPendingClickDragged)
                    Select(all.FirstOrDefault(node => (string?)node.Property("id") == hierarchyPendingPlainClick));
                hierarchyPendingPlainClick = null;
                hierarchyPendingClickDragged = false;
            }
        }
        var emptySpace = ImGui.GetContentRegionAvail();
        if (emptySpace.X > 0 && emptySpace.Y > 0)
        {
            ImGui.InvisibleButton("##hierarchy-empty-space"u8, emptySpace);
            KeepDefaultCursorForLastItem();
            if (prefabMode && !runtime)
                prefabDropHierarchyTargets.Add((null, ImGui.GetItemRectMin(), ImGui.GetItemRectMax()));
            if (!runtime && ImGui.IsItemClicked())
                Select(null);
            if (!runtime && play == null)
                AcceptDraggedPrefab(null);
            if (!runtime && play == null)
                AcceptHierarchyParent(null);
            if (!runtime && ImGui.BeginPopupContextItem("##hierarchy-empty-actions"u8, ImGuiPopupFlags.MouseButtonRight))
            {
                CreateObjectMenu(null);
                ImGui.EndPopup();
            }
        }
        var hierarchyDraw = ImGui.GetWindowDrawList();
        foreach (var (start, end) in insertionIndicators)
        {
            hierarchyDraw.AddLine(start, end, new ImColor8(20, 24, 32, 255), 4);
            hierarchyDraw.AddLine(start, end, new ImColor8(90, 200, 255), 2);
        }
        if (!runtime)
            hierarchyVisibleOrder = drawn.ToArray();
    }
    private void FrameHierarchyObject(AssetNode node)
    {
        if (uiMode)
            return;
        float3 target = node.Property("runtimeWorldPosition") is { } livePosition
            ? SceneDocument.Vector(livePosition.Value) : HierarchyObjectWorld(node).Translation;
        if (!float.IsFinite(target.X) || !float.IsFinite(target.Y) || !float.IsFinite(target.Z))
            return;
        float3 forward = target - camera.Eye;
        if (!float.IsFinite(forward.X) || !float.IsFinite(forward.Y) || !float.IsFinite(forward.Z) || forward.LengthSquared() < 1e-6f)
        {
            forward = camera.Forward;
            if (!float.IsFinite(forward.X) || !float.IsFinite(forward.Y) || !float.IsFinite(forward.Z) || forward.LengthSquared() < 1e-6f)
                forward = -float3.UnitZ;
        }
        forward = float3.Normalize(forward);
        var distance = Math.Clamp(.75f / MathF.Tan(camera.Fov * MathF.PI / 360), .75f, 1.5f);
        var eye = target - forward * distance;
        camera = camera with
        {
            Eye = eye,
            Forward = forward
        };
        yaw = MathF.Atan2(forward.X, -forward.Z);
        pitch = MathF.Asin(Math.Clamp(forward.Y, -1, 1));
    }
    private float4x4 HierarchyObjectWorld(AssetNode node)
    {
        var transform = node.Child("transform");
        if (document.Scene.Root.Name == "level" && (bool?)transform?.Property("native") != true
            && transform?.Property("world") is { } world)
        {
            var values = world.Value.Split(' ', StringSplitOptions.RemoveEmptyEntries)
                .Select(value => float.Parse(value, CultureInfo.InvariantCulture)).ToArray();
            if (values.Length != 16 || values.Any(value => !float.IsFinite(value)))
                throw new InvalidDataException("Expected 16 finite transform world values.");
            float4x4 matrix = new float4x4(values[0], values[1], values[2], values[3], values[4], values[5], values[6], values[7],
                values[8], values[9], values[10], values[11], values[12], values[13], values[14], values[15]);
            float4x4 reflection = float4x4.CreateScale(1, 1, -1);
            return reflection * matrix * reflection;
        }
        return SceneDocument.World(node);
    }
    private void CreateHierarchyRoot(bool text) => CreateSceneObject(text ? "Text" : "Empty");
}
