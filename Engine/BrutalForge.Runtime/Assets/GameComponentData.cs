using System.Globalization;
using Brutal.Numerics;
using BrutalForge.Runtime.Documents;
using BrutalForge.Runtime.Scenes;

namespace BrutalForge.Runtime.Assets;

/// <summary>Game Component Data.</summary>
/// <remarks>Full reference: <seealso href="https://deviousdevs.co.nz/brutalforge/reference/BrutalForge.Runtime.Assets.GameComponentData.html">Open in Script Reference</seealso>.</remarks>
public sealed class GameComponentData(AssetNode element)
{
    public AssetNode Element { get; } = element;
    public string Type => (string?)Element.Property("type") ?? "";
    public bool IsType(string type) => MatchesType(Type, type);
    public static bool MatchesType(string actual, string expected) => actual == expected
        || !expected.Contains('.') && actual.Length > expected.Length && actual[^(expected.Length + 1)] == '.'
        && actual.AsSpan().EndsWith(expected, StringComparison.Ordinal);
    private readonly Dictionary<string, AssetNode> fields = element.Children("field").ToDictionary(f => (string)f.Property("name")!, StringComparer.Ordinal);
    // Property records by name (null for names the element lacks), shared by every wrapper of the element and cleared when
    // it or anything in it changes. Particles look up dozens of mostly optional properties per particle every frame; a scan
    // of every child each time cost milliseconds per frame on phones.
    private sealed class PropertyIndex
    {
        public readonly Dictionary<string, AssetNode?> Nodes = new(StringComparer.Ordinal);
    }
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<AssetNode, PropertyIndex> propertyIndexes = new();
    private AssetNode? FindField(string name)
    {
        if (fields.TryGetValue(name, out var field))
            return field;
        var index = propertyIndexes.GetValue(Element, static element =>
        {
            var created = new PropertyIndex();
            element.Changed += (_, _) =>
            {
                lock (created)
                    created.Nodes.Clear();
            };
            return created;
        });
        lock (index)
        {
            if (index.Nodes.TryGetValue(name, out var cached))
                return cached;
            AssetNode? found = null;
            for (var node = Element.FirstChild; node != null; node = node.NextSibling)
                if (node is AssetNode property && property.Name == "property" && (string?)property.Property("name") == name)
                {
                    found = property;
                    break;
                }
            index.Nodes[name] = found;
            return found;
        }
    }
    public string Text(string name, string fallback = "") => FindField(name) is { } field ? field.Value : fallback;
    public string Reference(string name) => FindField(name) is { } field ? (string?)field.Property("ref") ?? "" : "";
    public float Number(string name, float fallback = 0) => float.TryParse(Text(name), CultureInfo.InvariantCulture, out var value) && float.IsFinite(value) ? value : fallback;
    public int Integer(string name, int fallback = 0) => int.TryParse(Text(name), out var value) ? value : fallback;
    public bool Boolean(string name, bool fallback = false) => bool.TryParse(Text(name), out var value) ? value : fallback;
    public float3 Vector(string name, float3 fallback) => fields.TryGetValue(name, out var f) ? GameAssetCatalog.Vector(f.Value) : fallback;
    public static GameComponentData? Find(AssetNode? entity, string type)
    {
        for (var child = entity?.FirstChild; child != null; child = child.NextSibling)
            if (child.Name == "component" && MatchesType((string?)child.Property("type") ?? "", type))
                return new(child);
        return null;
    }
    public static GameComponentData? FindInChildren(AssetNode? entity, string type, bool includeInactive = false)
    {
        if (entity == null)
            return null;
        foreach (var candidate in entity.DescendantsAndSelf("entity"))
        {
            if (!includeInactive && !ReferenceEquals(candidate, entity) && !ActiveInHierarchy(candidate))
                continue;
            if (Find(candidate, type) is { } component)
                return component;
        }
        return null;
    }
    public static GameComponentData? FindInParent(AssetNode? entity, string type, bool includeInactive = false)
    {
        for (var candidate = entity; candidate != null; candidate = candidate.Parent?.Name == "entity" ? candidate.Parent : null)
        {
            if (!includeInactive && !ReferenceEquals(candidate, entity) && !ActiveInHierarchy(candidate))
                continue;
            if (Find(candidate, type) is { } component)
                return component;
        }
        return null;
    }
    public static GameComponentData? FindFirst(SceneDocument scene, string type, bool includeInactive = false)
    {
        ArgumentNullException.ThrowIfNull(scene);
        foreach (var entity in scene.Entities)
        {
            if (!includeInactive && !ActiveInHierarchy(entity))
                continue;
            if (Find(entity, type) is { } component)
                return component;
        }
        return null;
    }
    public static GameComponentData[] FindAll(SceneDocument scene, string type, bool includeInactive = false)
    {
        ArgumentNullException.ThrowIfNull(scene);
        var found = new List<GameComponentData>();
        foreach (var entity in scene.Entities)
        {
            if (!includeInactive && !ActiveInHierarchy(entity))
                continue;
            if (Find(entity, type) is { } component)
                found.Add(component);
        }
        return found.ToArray();
    }
    private static bool ActiveInHierarchy(AssetNode entity) => entity.AncestorsAndSelf("entity").All(e => (bool?)e.Property("active") != false);
}
