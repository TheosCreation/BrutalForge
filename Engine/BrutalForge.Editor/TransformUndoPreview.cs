using BrutalForge.Runtime.Documents;

namespace BrutalForge.Editor;

public sealed partial class EditorApp
{
    private bool TryPreviewUndoTransforms(AssetNode before)
    {
        if (uiMode || viewport == null)
            return false;
        var changed = new List<AssetNode>();
        bool Compare(AssetNode old, AssetNode current)
        {
            if (AssetNode.DeepEquals(old, current))
                return true;
            if (old.Name != current.Name)
                return false;
            var transformChanged = false;
            bool AttributeChanged(string name)
            {
                if ((string?)old.Property(name) == (string?)current.Property(name))
                    return true;
                // Rebuild derives these values from the local entity transforms.
                if (name == "world" && current.Name is "transform" or "render" or "spriteRender" or "collider")
                    return true;
                if (name == "activeInHierarchy" && current.Name == "entity")
                    return true;
                if (current.Name == "transform" && current.Parent?.Name == "entity" && name is "position" or "rotation" or "scale")
                {
                    transformChanged = true;
                    return true;
                }
                return false;
            }
            foreach (var attribute in old.Properties())
            if (!AttributeChanged(attribute.Name))
                return false;
            foreach (var attribute in current.Properties())
            if (old.Property(attribute.Name) == null && !AttributeChanged(attribute.Name))
                return false;
            if (transformChanged)
                changed.Add(current.Parent!);
            using var previous = old.Children().GetEnumerator();
            using var next = current.Children().GetEnumerator();
            while (previous.MoveNext())
            {
                if (!next.MoveNext())
                    return false;
                if (previous.Current is AssetNode oldChild && next.Current is AssetNode child)
                {
                    if (!Compare(oldChild, child))
                        return false;
                }
                else if (!AssetNode.DeepEquals(previous.Current, next.Current))
                    return false;
            }
            return !next.MoveNext();
        }
        if (!Compare(before, document.Scene.Root))
            return false;
        // Parents precede children, so a child's own edit wins over its inherited pose.
        foreach (var entity in changed)
        if (!viewport.PreviewAuthoredTransform(entity))
            return false;
        return true;
    }
}
