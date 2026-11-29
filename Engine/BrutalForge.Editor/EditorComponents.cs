using BrutalForge.Runtime.Documents;
using BrutalForge.Runtime.UI;
using BrutalForge.Runtime.Scenes;

namespace BrutalForge.Editor;

// Component templates are data, so games can extend the picker without an editor assembly.
internal static class EditorComponents
{
    private static readonly IReadOnlyDictionary<string, Type> engineBehaviours = new ComponentRegistry().AuthoredTypes;
    internal static Type? ResolveBehaviourType(string name) => engineBehaviours.GetValueOrDefault(name)
        ?? engineBehaviours.Values.FirstOrDefault(type => type.FullName == name || type.Name == name);
    internal static AssetNode? Template(string? name) => BuiltinComponents.Resolve(name)?.CreateTemplate()
        ?? (name != null && ResolveBehaviourType(name) is { } type ? ComponentAuthoring.Template(name, type) : null);
    internal static IEnumerable<AssetNode> Builtins() => BuiltinComponents.All.Select(component => component.CreateTemplate());
    internal static IEnumerable<AssetNode> EngineBehaviours() => engineBehaviours.Select(pair => ComponentAuthoring.Template(pair.Key, pair.Value));
    internal static IEnumerable<AssetNode> ColliderTemplates()
    {
        foreach (var type in new[] { "BoxCollider", "SphereCollider", "CapsuleCollider", "MeshCollider" })
        {
            var template = new AssetNode("collider", new AssetProperty("type", type), new AssetProperty("enabled", true),
                new AssetProperty("trigger", false), new AssetProperty("center", "0 0 0"));
            if (type == "BoxCollider") template.SetProperty("size", "1 1 1");
            if (type is "SphereCollider" or "CapsuleCollider") template.SetProperty("radius", .5f);
            if (type == "CapsuleCollider") { template.SetProperty("height", 2); template.SetProperty("axis", 1); }
            if (type == "MeshCollider") { template.SetProperty("mesh", ""); template.SetProperty("convex", false); }
            yield return template;
        }
    }
    internal static bool CanAdd(AssetNode node, string type) => node.Name == "entity"
        || node.Name == "rect" && type is "Engine.Transform" or "Engine.RectTransform";
    /// <summary>Adds independent components to every selected object that lacks the type.</summary>
    internal static int AddMissing(IEnumerable<AssetNode> nodes, AssetNode template)
    {
        var type = BuiltinComponents.Normalize((string?)template.Property("type") ?? throw new InvalidDataException("A component needs a type identifier."));
        var targets = nodes.Distinct().Where(node => !Has(node, type)).ToArray();
        if (targets.Any(node => !CanAdd(node, type)))
            throw new InvalidOperationException("This component cannot be added to every selected object.");
        foreach (var node in targets)
            Add(node, template);
        return targets.Length;
    }
    internal static bool Has(AssetNode node, string type) => type switch
    {
        "Engine.Transform" => node.Child("transform") != null && SceneObjects.RectData(node) == null,
        "Engine.RectTransform" => SceneObjects.RectData(node) != null,
        "Engine.UI.Text" when node.Name == "rect" => (string?)node.Property("kind") is "text" or "button",
        "Engine.UI.Button" when node.Name == "rect" => (string?)node.Property("kind") == "button",
        "BoxCollider" or "SphereCollider" or "CapsuleCollider" or "MeshCollider" => node.Children("collider").Any(c => (string?)c.Property("type") == type),
        _ => node.Children("component").Any(c => (string?)c.Property("type") == type)
    };
    internal static void Add(AssetNode node, AssetNode template)
    {
        var type = BuiltinComponents.Normalize((string?)template.Property("type") ?? throw new InvalidDataException("A component needs a type identifier."));
        if (type != "Engine.Renderer" && Has(node, type))
            throw new InvalidOperationException("This object already has that component.");
        if (type is "Engine.Transform" or "Engine.RectTransform")
        {
            SceneObjects.SetRectTransform(node, type == "Engine.RectTransform");
            return;
        }
        if (node.Name != "entity")
            throw new InvalidOperationException("Select a scene object.");
        var component = new AssetNode(template);
        component.SetProperty("type", type);
        component.SetProperty("id", Guid.NewGuid().ToString("N"));
        component.SetProperty("enabled", true);
        // A scene preset contributes values, never references to its old owner or assets.
        component.Children().Where(f => (string?)f.Property("name") is "m_GameObject" or "m_CorrespondingSourceObject" or "m_PrefabInstance" or "m_PrefabAsset" or "m_Script").Remove();
        foreach (var reference in component.Descendants().Properties("ref"))
            reference.Value = "";
        foreach (var identifier in component.Descendants().Properties("id"))
            identifier.Remove();
        foreach (var enabled in component.Children().Where(f => (string?)f.Property("name") == "m_Enabled"))
            enabled.Value = "true";
        node.Add(component);
        if (type == "Engine.Canvas")
            SceneObjects.SetRectTransform(node, true);
        if (type.StartsWith("Engine.UI.", StringComparison.Ordinal) && SceneObjects.CanvasFor(node) != null && node.Child("rect-transform") == null && !node.Children("component").Any(c => (string?)c.Property("type") == "Engine.RectTransform"))
        {
            var rect = new AssetNode("rect-transform");
            new RectTransform { AnchorMin = new(.5f), AnchorMax = new(.5f), SizeDelta = new(240, 80) }.Write(rect);
            node.Add(rect);
        }
    }
}
