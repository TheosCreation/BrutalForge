using Brutal.ImGuiApi;
using Brutal.Numerics;
using BrutalForge.Editor.Contracts;
using BrutalForge.Runtime.Assets;
using BrutalForge.Runtime.Documents;
using BrutalForge.Runtime.Navigation;
using BrutalForge.Runtime.Scenes;
using BrutalForge.Runtime.Spatial;

namespace BrutalForge.Editor;

internal static class NavigationBoundsEditing
{
    internal static void Write(AssetNode component, SpatialBounds bounds)
    {
        var center = bounds.Center;
        if ((bool?)component.Parent?.Child("transform")?.Property("native") != true) center.Z = -center.Z;
        NavigationDebug.Set(component, "bounds", "Bounds", SceneDocument.Text(center) + " " + SceneDocument.Text(float3.Max(bounds.Size, new(.001f))));
    }
    internal static SpatialBounds Resize(SpatialBounds bounds, float4x4 delta)
    {
        var values = ColliderGizmos.Resize("BoxCollider", new(bounds.Center, bounds.Size, 0, 0, 0), delta);
        return new(values.Center, values.Size);
    }
}

public sealed partial class EditorApp
{
    private string? navigationGizmoOwnerId;
    private int navigationGizmoIndex = -1;
    private bool navigationGizmoDragging;
    private SpatialBounds? navigationGizmoStart;

    private AssetNode? ActiveNavigationGizmo(AssetNode? owner) => owner != null
        && navigationGizmoOwnerId == (string?)owner.Property("id")
        ? owner.Children("component").Where(NavigationDebug.IsVolume).ElementAtOrDefault(navigationGizmoIndex) : null;

    /// <summary>The volume the Rect tool edits on <paramref name="owner"/>: the one picked with Edit Bounds, else its first navigation volume.</summary>
    private AssetNode? NavigationBoundsTarget(AssetNode? owner) => ActiveNavigationGizmo(owner)
        ?? (owner != null && colliderGizmoOwnerId == null && probeGizmoOwnerId == null ? owner.Children("component").FirstOrDefault(NavigationDebug.IsVolume) : null);

    private void ActivateNavigationGizmo(AssetNode component)
    {
        var owner = component.Parent;
        if (owner?.Property("id") is not { } id) return;
        navigationGizmoOwnerId = id.Value;
        navigationGizmoIndex = owner.Children("component").Where(NavigationDebug.IsVolume).TakeWhile(c => c != component).Count();
        navigationGizmoStart = null;
        colliderGizmoOwnerId = probeGizmoOwnerId = null;
        transformTool = 1024;
    }

    private void AutoSizeNavigationBounds(AssetNode component)
    {
        var roots = document.Scene.Root.Descendants("entity")
            .Where(e => (string?)e.Property("name") is "LevelObjects" or "Level Objects").ToArray();
        if (roots.Length == 0) throw new InvalidOperationException("Add a LevelObjects root containing the level's renderers first.");
        float3 min = new(float.PositiveInfinity), max = new(float.NegativeInfinity);
        var reflect = float4x4.CreateScale(1, 1, -1);
        foreach (var root in roots)
        {
            if (viewport is not ISceneBoundsSource source || !source.TryGetLocalBounds(root, out var lo, out var hi, includeInactive: true)) continue;
            var world = (bool?)root.Child("transform")?.Property("native") == true
                ? SceneDocument.World(root) : reflect * SceneDocument.World(root) * reflect;
            for (var i = 0; i < 8; i++)
            {
                var point = float3.Transform(new float3((i & 1) == 0 ? lo.X : hi.X, (i & 2) == 0 ? lo.Y : hi.Y, (i & 4) == 0 ? lo.Z : hi.Z), world);
                min = float3.Min(min, point);
                max = float3.Max(max, point);
            }
        }
        if (!SceneRectBounds.Valid(min, max)) throw new InvalidOperationException("No renderer bounds were found under LevelObjects.");
        document.Change(() => NavigationBoundsEditing.Write(component, new((min + max) * .5f, max - min)));
        navigationGizmoStart = null;
        status = "Navigation bounds fitted to LevelObjects renderers. Build Navigation to update baked data.";
    }

    private bool DrawNavigationGizmo(AssetNode owner, float4x4 view, float4x4 projection, float2 origin, float2 size)
    {
        var component = NavigationBoundsTarget(owner);
        if (component == null || play != null || transformTool != 1024) return false;
        if (!navigationGizmoDragging && !SceneGizmo.bf_gizmo_using()) navigationGizmoStart = NavigationDebug.AuthoredBounds(component);
        if (navigationGizmoStart is not { } bounds) return true;
        var model = float4x4.Identity;
        var changed = SceneGizmo.DrawBounds(origin, size, view, projection, ref model, bounds.Min, bounds.Max,
            SceneTransformTools.SnapEnabled(moveSnap, ImGui.GetIO().KeyShift), new float3(moveSnapStep), ColliderGizmos.Rgb(255, 210, 50));
        if (SceneGizmo.bf_gizmo_using()) navigationGizmoDragging = true;
        if (changed) document.Change(() => NavigationBoundsEditing.Write(component, NavigationBoundsEditing.Resize(bounds, model)), true);
        if (navigationGizmoDragging && !SceneGizmo.bf_gizmo_using())
        {
            navigationGizmoDragging = false;
            navigationGizmoStart = null;
            document.EndGesture();
        }
        return true;
    }
}
