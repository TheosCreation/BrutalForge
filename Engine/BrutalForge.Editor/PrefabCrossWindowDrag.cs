using System.Runtime.InteropServices;
using BrutalForge.Runtime.Documents;
using Brutal.ImGuiApi;
using Brutal.Numerics;

namespace BrutalForge.Editor;

public sealed partial class EditorApp
{
    private string? activeCrossWindowPrefabDrag;
    private string? pendingCrossWindowAssetDrop;
    private float2 pendingCrossWindowAssetPosition;
    private readonly List<(string? ParentId, float2 Min, float2 Max)> prefabDropHierarchyTargets = [];
    private float2 prefabDropSceneOrigin, prefabDropSceneSize;

    // In-window content-asset drops: every Open inspector draws ReferenceControl
    // buttons, so a release that missed the exact hover frame can still be
    // matched against the spatially recorded rows.
    private sealed record ReferenceDropRow(Action<string> Write, string? AssetType, float2 Min, float2 Max);
    private readonly List<ReferenceDropRow> referenceDropTargets = [];
    private string? contentAssetDropReference;
    private float2 contentAssetDropPosition;
    private bool contentAssetDropDelivered;

    private void ResetReferenceDropTargets()
    {
        referenceDropTargets.Clear();
        contentAssetDropDelivered = false;
    }

    // Call after all windows were drawn, while the ImGui frame is still open.
    private void CompleteContentAssetDrop()
    {
        var io = ImGui.GetIO();
        if (io.MouseDown[0])
        {
            // Remember the dragged reference and cursor so a release that missed
            // the exact hover frame can still resolve against recorded rows.
            if (activeCrossWindowPrefabDrag is { } reference)
            {
                contentAssetDropReference = reference;
                contentAssetDropPosition = io.MousePos;
            }
            return;
        }
        // Embedded hosts have no external prefab windows to complete this drag.
        // Clear its preview on release before any drop-validation early returns.
        if (embeddedOptions != null)
        {
            activeCrossWindowPrefabDrag = null;
            viewport?.PreviewPrefabPlacement(null, float3.Zero);
        }
        if (contentAssetDropReference is not { } dragged)
            return;
        contentAssetDropReference = null;
        contentAssetDropPosition = io.MousePos;
        if (contentAssetDropDelivered || !contentIndexReady)
            return;
        if (FindContentReference(dragged) is not { } entry)
            return;
        foreach (var row in referenceDropTargets)
        {
            if (!Contains(row.Min, row.Max, contentAssetDropPosition))
                continue;
            if (!ReferenceTypeMatches(entry.Type, row.AssetType))
            {
                status = "Choose a " + ComponentName((row.AssetType ?? entry.Type).Split('|')[0]) + " asset for this reference.";
                return;
            }
            row.Write(entry.Id ?? entry.Path);
            return;
        }
    }

    private void CompleteCrossWindowPrefabDrag()
    {
        if (activeCrossWindowPrefabDrag is not { } reference || (GetAsyncKeyState(1) & 0x8000) != 0)
            return;
        activeCrossWindowPrefabDrag = null;
        if (!GetCursorPos(out var cursor))
            return;
        var target = GetAncestor(WindowFromPoint(cursor), 2);
        if (target == 0)
            return;
        GetWindowThreadProcessId(target, out var processId);
        var prefab = prefabWindows.FirstOrDefault(pair => !pair.Value.HasExited && pair.Value.Id == processId);
        if (prefab.Key != null && !PrefabWindowSession.SendDrop(prefab.Key, reference, cursor.X, cursor.Y))
            status = "Could not deliver the asset to its editor window.";
    }

    private void ProcessPrefabWindowDrops(PrefabWindowSession session)
    {
        if (!contentIndexReady)
            return;
        while (session.TakeDrop(out var drop))
        {
            var entry = FindContentReference(drop.Reference);
            if (entry == null)
            {
                status = "The dropped asset is no longer available.";
                continue;
            }
            var origin = new NativePoint();
            if (!ClientToScreen(session.WindowHandle, ref origin) || !GetClientRect(session.WindowHandle, out var bounds))
                continue;
            var viewport = ImGui.GetMainViewport();
            var cursor = new float2(viewport.Pos.X + (drop.X - origin.X) * viewport.Size.X / Math.Max(1, bounds.Right),
                viewport.Pos.Y + (drop.Y - origin.Y) * viewport.Size.Y / Math.Max(1, bounds.Bottom));
            if (IsPrefabAsset(entry) && Contains(prefabDropSceneOrigin, prefabDropSceneOrigin + prefabDropSceneSize, cursor))
            {
                var position = SceneDropWorldPosition(prefabDropSceneOrigin, prefabDropSceneSize, cursor);
                Try(() => InstantiatePrefabAsset(entry, null, position));
                PrefabWindowSession.FocusWindow(session.WindowHandle);
                window.Focus();
                continue;
            }
            if (IsPrefabAsset(entry))
            {
                var target = prefabDropHierarchyTargets.LastOrDefault(row => Contains(row.Min, row.Max, cursor));
                if (target.Min != target.Max)
                {
                    var parent = target.ParentId == null ? null : document.Scene.Root.Descendants("entity")
                        .FirstOrDefault(node => (string?)node.Property("id") == target.ParentId);
                    if (target.ParentId == null || parent != null)
                    {
                        Try(() => InstantiatePrefabAsset(entry, parent));
                        PrefabWindowSession.FocusWindow(session.WindowHandle);
                        window.Focus();
                        continue;
                    }
                }
            }
            pendingCrossWindowAssetDrop = drop.Reference;
            pendingCrossWindowAssetPosition = cursor;
            PrefabWindowSession.FocusWindow(session.WindowHandle);
            window.Focus();
        }
    }

    private bool ApplyCrossWindowReferenceDrop(string? assetType, Action<string> write)
    {
        if (pendingCrossWindowAssetDrop is not { } reference)
            return false;
        var entry = FindContentReference(reference);
        var min = ImGui.GetItemRectMin();
        var max = ImGui.GetItemRectMax();
        if (!Contains(min, max, pendingCrossWindowAssetPosition))
            return false;
        if (entry == null)
        {
            status = "The dropped asset is no longer available.";
            pendingCrossWindowAssetDrop = null;
            return true;
        }
        if (!ReferenceTypeMatches(entry.Type, assetType))
        {
            status = "Choose a " + ComponentName(assetType!.Split('|')[0]) + " asset for this reference.";
            pendingCrossWindowAssetDrop = null;
            return true;
        }
        write(entry.Id ?? entry.Path);
        pendingCrossWindowAssetDrop = null;
        return true;
    }

    private static bool Contains(float2 min, float2 max, float2 point) => point.X >= min.X && point.Y >= min.Y && point.X < max.X && point.Y < max.Y;

    [StructLayout(LayoutKind.Sequential)]
    private struct NativePoint
    {
        public int X, Y;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        public int Left, Top, Right, Bottom;
    }
    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int key);
    [DllImport("user32.dll")] private static extern bool GetCursorPos(out NativePoint point);
    [DllImport("user32.dll")] private static extern nint WindowFromPoint(NativePoint point);
    [DllImport("user32.dll")] private static extern nint GetAncestor(nint window, uint flags);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint window, out uint processId);
    [DllImport("user32.dll")] private static extern bool ClientToScreen(nint window, ref NativePoint point);
    [DllImport("user32.dll")] private static extern bool GetClientRect(nint window, out NativeRect rectangle);
}
