using System.Text;
using System.Text.Json;
using BrutalForge.Runtime.Documents;

namespace BrutalForge.Runtime.Player;

// Compact hierarchy plus full component data for one selected object. Geometry and
// unrelated component fields stay in the player rather than being copied every tick.
/// <summary>Scene Inspection Snapshot.</summary>
/// <remarks>Full reference: <seealso href="file:///C:/Users/Theo/RiderProjects/HelloBrutal/.build/ScriptReference/BrutalForge.Runtime.Player.SceneInspectionSnapshot.html">Open in Script Reference</seealso>.</remarks>
public sealed record SceneInspectionSnapshot(AssetNode Hierarchy, AssetNode? Selection)
{
    public string? EditError
    {
        get; init;
    }
    public long EditRevision
    {
        get; init;
    }
    public static SceneInspectionSnapshot Capture(AssetNode scene, string? selected, Action<AssetNode, AssetNode>? update = null, IEnumerable<AssetNode>? spawned = null, Func<AssetNode, bool>? include = null)
    {
        AssetNode? selection = null;
        // parentActive: whether every entity/rect ancestor is active (passed down instead of walking ancestors per node).
        AssetNode? Copy(AssetNode source, bool parentActive)
        {
            if (include?.Invoke(source) == false)
                return null;
            var node = new AssetNode(source.Name, source.Properties(), source.Children().Where(e => e.Name == "transform" || e.Name == "rect-transform").Select(e => new AssetNode(e)), source.Children("component").Select(c => new AssetNode("component", c.Properties())));
            var active = parentActive && (source.Name is not ("entity" or "rect") || (bool?)source.Property("active") != false);
            node.SetProperty("activeInHierarchy", active);
            update?.Invoke(source, node);
            if ((string?)source.Property("id") == selected)
            {
                selection = new AssetNode(source.Name, source.Properties(), source.Children().Where(e => e.Name == "transform" || e.Name == "rect-transform" || e.Name == "component").Select(e => new AssetNode(e)));
                selection.SetProperty("activeInHierarchy", (bool?)node.Property("activeInHierarchy"));
                update?.Invoke(source, selection);
            }
            foreach (var child in source.Children("entity"))
            if (Copy(child, active) is { } copy)
                node.Add(copy);
            return node;
        }
        static bool AncestorsActive(AssetNode node) => node.Parent?.AncestorsAndSelf().Where(e => e.Name == "entity" || e.Name == "rect").All(e => (bool?)e.Property("active") != false) ?? true;
        var hierarchy = new AssetNode("scene", new AssetProperty("version", 1), new AssetProperty("name", (string?)scene.Property("name") ?? "Runtime"));
        foreach (var root in scene.Children().Where(e => e.Name == "entity" || e.Name == "rect").Concat(spawned ?? []))
        if (Copy(root, AncestorsActive(root)) is { } node)
            hierarchy.Add(node);
        return new(hierarchy, selection);
    }
    public string Encode() => Convert.ToBase64String(Encoding.UTF8.GetBytes(new AssetNode("runtime-inspection", new AssetProperty("version", 1), new AssetProperty("editRevision", EditRevision), EditError == null ? null : new AssetProperty("editError", EditError), Hierarchy, Selection == null ? null : new AssetNode("selection", Selection)).ToJson()));
    public static SceneInspectionSnapshot Decode(string encoded)
    {
        var xml = AssetNode.Parse(Encoding.UTF8.GetString(Convert.FromBase64String(encoded)));
        if (xml.Name != "runtime-inspection" || (int?)xml.Property("version") != 1 || xml.Child("scene") == null)
            throw new InvalidDataException("Unsupported runtime inspection snapshot.");
        return new(xml.Child("scene")!, xml.Child("selection")?.Children().FirstOrDefault())
        {
            EditError = (string?)xml.Property("editError"),
            EditRevision = (long?)xml.Property("editRevision") ?? 0
        };
    }
}
