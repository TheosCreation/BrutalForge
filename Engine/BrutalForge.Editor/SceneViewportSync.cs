using BrutalForge.Editor.Contracts;
using BrutalForge.Runtime.Documents;

namespace BrutalForge.Editor;

/// <summary>
/// Incremental scene view updates. The editor keeps a copy of the scene as the viewport last saw it; a refresh diffs the
/// edited scene against it by entity id and sends only added, changed and removed objects to the viewport, which re-imports
/// just those. Edits it cannot patch (level settings, procedural geometry, lights, actors, very large edits) reload fully.
/// </summary>
public sealed partial class EditorApp
{
    /// <summary>Most objects patched in place; beyond this a full reload is about as fast.</summary>
    private const int IncrementalEditLimit = 1500;
    private AssetNode? viewportBaseline;
    private AssetNode? viewportBaselineRoot;

    private void RecordViewportBaseline()
    {
        viewportBaselineRoot = document.Scene.Root;
        viewportBaseline = document.Scene.Root.Name == "level" ? new AssetNode(document.Scene.Root) : null;
    }

    private void ForgetViewportBaseline()
    {
        viewportBaseline = null;
        viewportBaselineRoot = null;
    }

    /// <summary>Applies the edits since the last sync without reloading the level; false when a full reload is needed.</summary>
    private bool TryIncrementalViewportRefresh()
    {
        if (viewport == null || uiMode || prefabMode || play != null || viewportBaseline is not { } baseline
            || !ReferenceEquals(viewportBaselineRoot, document.Scene.Root) || document.Scene.Root.Name != "level")
            return false;
        RepairPrefabInstanceTransforms();
        // An unchanged scene means something outside it asked for the reload (a saved material, texture or
        // setting), which only a full load picks up.
        if (Diff(baseline, document.Scene.Root, IncrementalEditLimit) is not { } edit || edit.Changed.Count == 0 && edit.Removed.Count == 0)
            return false;
        if (!viewport.PreviewSceneEdit(edit.Changed, edit.Removed))
            return false;
        RecordViewportBaseline();
        return true;
    }

    /// <summary>
    /// Objects added, changed and removed between two versions of a level, by entity id. Changed objects nested in a
    /// rebuilt subtree are folded into it. Null when level-wide data changed or the edit exceeds <paramref name="limit"/> objects.
    /// </summary>
    internal static (IReadOnlyList<SceneEntityEdit> Changed, IReadOnlyList<string> Removed)? Diff(AssetNode baseline, AssetNode current, int limit)
    {
        // Level-wide data (environment, lightmaps, root settings) is read when the whole level loads.
        if (!SameOwnData(baseline, current))
            return null;
        var before = Index(baseline);
        var after = Index(current);
        var removed = new List<string>();
        foreach (var id in before.Keys)
        {
            if (after.ContainsKey(id))
                continue;
            removed.Add(id);
            if (removed.Count > limit)
                return null;
        }
        var edits = new Dictionary<string, SceneEntityEdit>(StringComparer.Ordinal);
        foreach (var (id, node) in after)
        {
            if (!before.TryGetValue(id, out var old))
                edits[id] = new(node, true);
            else if (!SameOwnData(old, node))
                // A moved, re-parented or (de)activated object changes its children too.
                edits[id] = new(node, !AssetNode.DeepEquals(old.Child("transform") ?? Empty, node.Child("transform") ?? Empty)
                    || (string?)old.Property("active") != (string?)node.Property("active")
                    || ParentId(old) != ParentId(node));
            else if (ParentId(old) != ParentId(node))
                edits[id] = new(node, true);
        }
        // Objects inside a rebuilt subtree are covered by it.
        var roots = new List<SceneEntityEdit>();
        var size = removed.Count;
        foreach (var edit in edits.Values)
        {
            if (CoveredByAncestor(edit.Entity))
                continue;
            roots.Add(edit);
            if (++size > limit)
                return null;
            if (edit.Subtree)
                foreach (var _ in edit.Entity.Descendants("entity"))
                    if (++size > limit)
                        return null;
        }
        return (roots, removed);

        bool CoveredByAncestor(AssetNode entity)
        {
            for (var parent = entity.Parent; parent != null; parent = parent.Parent)
                if (parent.Name == "entity" && parent.Property("id") is { } id && edits.TryGetValue(id.Value, out var edit) && edit.Subtree)
                    return true;
            return false;
        }
        static string? ParentId(AssetNode entity) => entity.Parent?.Name == "entity" ? (string?)entity.Parent.Property("id") : null;
        static Dictionary<string, AssetNode> Index(AssetNode root)
        {
            var index = new Dictionary<string, AssetNode>(StringComparer.Ordinal);
            foreach (var entity in root.Descendants("entity"))
                if (entity.Property("id") is { } id)
                    index[id.Value] = entity;
            return index;
        }
    }

    private static readonly AssetNode Empty = new("transform");

    /// <summary>Same attributes and non-entity children (components, transform, renderers); child objects are compared separately.</summary>
    private static bool SameOwnData(AssetNode a, AssetNode b)
    {
        var left = a.PropertySpan;
        var right = b.PropertySpan;
        if (left.Length != right.Length)
            return false;
        for (var i = 0; i < left.Length; i++)
            if (left[i].Name != right[i].Name || left[i].Value != right[i].Value)
                return false;
        var x = a.FirstChild;
        var y = b.FirstChild;
        while (true)
        {
            while (x?.Name == "entity")
                x = x.NextSibling;
            while (y?.Name == "entity")
                y = y.NextSibling;
            if (x == null || y == null)
                return x == y;
            if (!AssetNode.DeepEquals(x, y))
                return false;
            x = x.NextSibling;
            y = y.NextSibling;
        }
    }
}
