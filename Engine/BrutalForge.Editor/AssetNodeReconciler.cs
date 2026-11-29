using BrutalForge.Runtime.Documents;

namespace BrutalForge.Editor;

/// <summary>
/// Turns a live record tree into a copy of another tree using ordinary edits, keeping every unchanged record (and its
/// identity) where it is. Undo/Redo use it so the Scene view can patch the objects a step changed instead of reloading
/// the whole level, and so selections, inspectors and geometry caches keep pointing at the live records.
/// </summary>
internal static class AssetNodeReconciler
{
    /// <summary>Makes <paramref name="live"/> equal to <paramref name="target"/>, including property and child order.
    /// Records are moved out of <paramref name="target"/> into the live tree, so the target is consumed.</summary>
    public static void Apply(AssetNode live, AssetNode target)
    {
        if (live.Name != target.Name)
            throw new ArgumentException("Only records of the same kind can be reconciled.", nameof(target));
        Reconcile(live, target);
    }

    private static void Reconcile(AssetNode live, AssetNode target)
    {
        if (Same(live, target))
            return;
        if (!SameProperties(live, target))
            live.ReplaceProperties(target.Properties());
        if (!target.HasChildren)
        {
            if (live.HasChildren || live.Value != target.Value)
                live.Value = target.Value;
            return;
        }
        // Pair each target child with a live record of the same kind and id, otherwise the next unpaired one in order.
        var unpaired = new Dictionary<(string Name, string? Id), Queue<AssetNode>>();
        foreach (var child in live.Children())
        {
            if (!unpaired.TryGetValue(Key(child), out var queue))
                unpaired[Key(child)] = queue = new();
            queue.Enqueue(child);
        }
        var targets = target.Children().ToArray();
        var desired = new AssetNode[targets.Length];
        for (var i = 0; i < targets.Length; i++)
        {
            if (unpaired.TryGetValue(Key(targets[i]), out var queue) && queue.TryDequeue(out var match))
            {
                Reconcile(match, targets[i]);
                desired[i] = match;
            }
            else
            {
                // Detach from the consumed snapshot so the live tree adopts the record instead of copying it.
                targets[i].Remove();
                desired[i] = targets[i];
            }
        }
        foreach (var queue in unpaired.Values)
            foreach (var stale in queue)
                stale.Remove();
        // Move only the records that are out of place.
        AssetNode? previous = null;
        foreach (var node in desired)
        {
            var expected = previous == null ? live.FirstChild : previous.NextSibling;
            if (!ReferenceEquals(expected, node))
            {
                node.Remove();
                if (previous == null)
                    live.AddFirst(node);
                else
                    previous.InsertAfter(node);
            }
            previous = node;
        }
    }

    private static (string, string?) Key(AssetNode node) => (node.Name, (string?)node.Property("id"));

    private static bool SameProperties(AssetNode left, AssetNode right)
    {
        using var x = left.Properties().GetEnumerator();
        using var y = right.Properties().GetEnumerator();
        while (true)
        {
            var more = x.MoveNext();
            if (more != y.MoveNext())
                return false;
            if (!more)
                return true;
            if (x.Current.Name != y.Current.Name || x.Current.Value != y.Current.Value)
                return false;
        }
    }

    // Unlike AssetNode.DeepEquals this compares property order too: saved documents keep it, so a restored step must.
    private static bool Same(AssetNode left, AssetNode right)
    {
        if (left.Name != right.Name || left.HasChildren != right.HasChildren || !SameProperties(left, right))
            return false;
        if (!left.HasChildren)
            return left.Value == right.Value;
        var x = left.FirstChild;
        var y = right.FirstChild;
        for (; x != null && y != null; x = x.NextSibling, y = y.NextSibling)
            if (!Same(x, y))
                return false;
        return x == null && y == null;
    }
}
