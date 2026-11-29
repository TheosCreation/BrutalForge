using System.Text.Json;
using System.Text.Json.Serialization;
using BrutalForge.Runtime.Documents;

namespace BrutalForge.Runtime.Documents;

// The disk hierarchy is expressed by IDs, never by nesting entities inside entities.
internal sealed class FlatAsset
{
    public string Format { get; set; } = "brutalforge.asset";
    public int Version { get; set; } = 1;
    public string Kind { get; set; } = "scene";
    public SortedDictionary<string, string> Attributes { get; set; } = new(StringComparer.Ordinal);
    public SortedDictionary<string, FlatEntity> Entities { get; set; } = new(StringComparer.Ordinal);
    public SortedDictionary<string, FlatComponent> Components { get; set; } = new(StringComparer.Ordinal);
    public SortedDictionary<string, FlatElement> Data { get; set; } = new(StringComparer.Ordinal);

    internal static FlatAsset FromNode(AssetNode root)
    {
        var asset = new FlatAsset { Kind = root.Name.ToString(), Attributes = Attrs(root) };
        void Walk(AssetNode parent, string? parentId, SortedDictionary<string, FlatElement> data)
        {
            var index = 0;
            foreach (var child in parent.Children())
            {
                var order = index++;
                if (child.Name == "entity")
                {
                    var id = (string?)child.Property("id") ?? throw new InvalidDataException("An entity has no stable ID.");
                    var entity = new FlatEntity { ParentId = parentId, Order = order, Attributes = Attrs(child, "id") };
                    if (!asset.Entities.TryAdd(id, entity))
                        throw new InvalidDataException("Duplicate entity ID: " + id);
                    Walk(child, id, entity.Data);
                }
                else if (child.Name == "component" && parentId != null)
                {
                    var attrs = Attrs(child);
                    var type = attrs.GetValueOrDefault("type", "");
                    var key = attrs.GetValueOrDefault("id", parentId + "/" + type);
                    if (asset.Components.ContainsKey(key))
                    {
                        if (attrs.ContainsKey("id"))
                            throw new InvalidDataException("Duplicate component ID: " + key);
                        var suffix = 2;
                        while (asset.Components.ContainsKey(key + "#" + suffix))
                            suffix++;
                        key += "#" + suffix;
                    }
                    var component = new FlatComponent { EntityId = parentId, Order = order, Attributes = attrs, Data = Children(child) };
                    asset.Components.Add(key, component);
                }
                else
                    Add(data, child, order);
            }
        }
        Walk(root, null, asset.Data);
        return asset;
    }
    internal AssetNode ToNode()
    {
        if (Format != "brutalforge.asset" || Version != 1)
            throw new InvalidDataException("Unsupported asset source format/version.");
        if (Attributes == null || Entities == null || Components == null || Data == null || Data.Values.Any(n => n == null) || Entities.Values.Any(e => e == null || e.Attributes == null || e.Data == null || e.Data.Values.Any(n => n == null)) || Components.Values.Any(c => c == null || c.Attributes == null || c.Data == null || c.EntityId == null || c.Data.Values.Any(n => n == null)))
            throw new InvalidDataException("An asset source contains null object records.");
        if (Entities.Count > 500_000 || Components.Count > 2_000_000)
            throw new InvalidDataException("Asset exceeds object limits.");
        var root = new AssetNode((Kind), Attributes.Select(a => new AssetProperty(a.Key, a.Value)));
        var nodes = new Dictionary<string, AssetNode>(StringComparer.Ordinal);
        var children = new Dictionary<string, List<(double Order, AssetNode Node)>>(StringComparer.Ordinal) { [""] = [] };
        foreach (var (id, entity) in Entities)
        {
            if (string.IsNullOrWhiteSpace(id) || entity.Attributes.ContainsKey("id"))
                throw new InvalidDataException("Invalid entity ID: " + id);
            nodes[id] = new AssetNode("entity", entity.Attributes.Append(new KeyValuePair<string, string>("id", id)).OrderBy(a => a.Key, StringComparer.Ordinal).Select(a => new AssetProperty(a.Key, a.Value)));
            children[id] = entity.Data.Values.Select(n => (n.Order, n.ToNode())).ToList();
        }
        // Validate the parent graph before constructing an AssetNode hierarchy.
        var checkedIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var id in Entities.Keys)
        {
            var visiting = new HashSet<string>(StringComparer.Ordinal);
            var current = id;
            while (!checkedIds.Contains(current))
            {
                if (!visiting.Add(current))
                    throw new InvalidDataException("Cyclic entity parenting: " + current);
                if (visiting.Count > 512)
                    throw new InvalidDataException("Entity hierarchy exceeds 512 levels.");
                var parent = Entities[current].ParentId;
                if (parent == null)
                    break;
                if (!Entities.ContainsKey(parent))
                    throw new InvalidDataException("Missing parent entity: " + parent);
                current = parent;
            }
            checkedIds.UnionWith(visiting);
        }
        children[""].AddRange(Data.Values.Select(n => (n.Order, n.ToNode())));
        foreach (var (id, entity) in Entities)
            children[entity.ParentId ?? ""].Add((entity.Order, nodes[id]));
        var componentIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (key, component) in Components)
        {
            if (!children.TryGetValue(component.EntityId, out var list) || component.EntityId.Length == 0)
                throw new InvalidDataException("Missing component owner: " + component.EntityId);
            if (component.Attributes.TryGetValue("id", out var id) && (id != key || !componentIds.Add(id)))
                throw new InvalidDataException("Conflicting component ID: " + key);
            list.Add((component.Order, new AssetNode("component", component.Attributes.Select(a => new AssetProperty(a.Key, a.Value)), component.Data.Values.OrderBy(n => n.Order).Select(n => n.ToNode()))));
        }
        foreach (var (id, list) in children)
        {
            if (list.Any(n => !double.IsFinite(n.Order)))
                throw new InvalidDataException("Invalid sibling order under " + id);
            if (list.Select(n => n.Order).Distinct().Count() != list.Count)
                throw new InvalidDataException("Conflicting sibling order under " + id + ". Resolve the merged order explicitly.");
            (id.Length == 0 ? root : nodes[id]).Add(list.OrderBy(n => n.Order).Select(n => n.Node));
        }
        return root;
    }
    // Keep existing sibling ranks across deletion/insertion/reparenting. New or moved
    // records receive a rank between their neighbors, so unrelated records don't churn.
    internal void PreserveOrder(FlatAsset previous)
    {
        var entities = Entities.ToLookup(p => p.Value.ParentId ?? "", StringComparer.Ordinal);
        var oldEntities = previous.Entities.ToLookup(p => p.Value.ParentId ?? "", StringComparer.Ordinal);
        var components = Components.ToLookup(p => p.Value.EntityId, StringComparer.Ordinal);
        var oldComponents = previous.Components.ToLookup(p => p.Value.EntityId, StringComparer.Ordinal);
        void Container(string? owner, SortedDictionary<string, FlatElement> data, SortedDictionary<string, FlatElement> oldData)
        {
            var items = new List<(string Key, double Rank, Action<double> Set)>();
            var old = new Dictionary<string, double>(StringComparer.Ordinal);
            foreach (var (id, e) in entities[owner ?? ""])
                items.Add(("e:" + id, e.Order, n => e.Order = n));
            foreach (var (id, e) in oldEntities[owner ?? ""])
                old["e:" + id] = e.Order;
            if (owner != null)
            {
                foreach (var (id, c) in components[owner])
                    items.Add(("c:" + id, c.Order, n => c.Order = n));
                foreach (var (id, c) in oldComponents[owner])
                    old["c:" + id] = c.Order;
            }
            foreach (var (key, d) in data)
                items.Add(("d:" + key, d.Order, n => d.Order = n));
            foreach (var (key, d) in oldData)
                old["d:" + key] = d.Order;
            Rank(items.OrderBy(i => i.Rank).ToArray(), old);
            foreach (var (key, node) in data)
            if (oldData.TryGetValue(key, out var prior))
                PreserveData(node.Children, prior.Children);
        }
        Container(null, Data, previous.Data);
        foreach (var (id, e) in Entities)
            Container(id, e.Data, previous.Entities.GetValueOrDefault(id)?.Data ?? new(StringComparer.Ordinal));
        foreach (var (id, c) in Components)
            PreserveData(c.Data, previous.Components.GetValueOrDefault(id)?.Data ?? new(StringComparer.Ordinal));
    }
    private static void PreserveData(SortedDictionary<string, FlatElement> data, SortedDictionary<string, FlatElement> previous)
    {
        Rank(data.OrderBy(p => p.Value.Order).Select(p => (p.Key, p.Value.Order, (Action<double>)(n => p.Value.Order = n))).ToArray(), previous.ToDictionary(p => p.Key, p => p.Value.Order, StringComparer.Ordinal));
        foreach (var (key, node) in data)
        if (previous.TryGetValue(key, out var old))
            PreserveData(node.Children, old.Children);
    }
    private static void Rank((string Key, double Rank, Action<double> Set)[] items, Dictionary<string, double> old)
    {
        // Longest increasing subsequence keeps the maximum number of existing ranks
        // even when a sibling is moved to the beginning or middle of its container.
        var tails = new List<int>();
        var predecessors = Enumerable.Repeat(-1, items.Length).ToArray();
        for (var i = 0; i < items.Length; i++)
        {
            if (!old.TryGetValue(items[i].Key, out var rank) || !double.IsFinite(rank))
                continue;
            var lo = 0;
            var hi = tails.Count;
            while (lo < hi)
            {
                var mid = (lo + hi) / 2;
                if (old[items[tails[mid]].Key] < rank)
                    lo = mid + 1;
                else
                    hi = mid;
            }
            if (lo > 0)
                predecessors[i] = tails[lo - 1];
            if (lo == tails.Count)
                tails.Add(i);
            else
                tails[lo] = i;
        }
        var anchors = new SortedDictionary<int, double>();
        for (var i = tails.Count == 0 ? -1 : tails[^1]; i >= 0; i = predecessors[i])
            anchors[i] = old[items[i].Key];
        var ranks = new double[items.Length];
        var prior = -1;
        var before = 0d;
        foreach (var (index, rank) in anchors)
        {
            var start = prior < 0 ? rank - 1024 * (index + 1) : before;
            for (var i = prior + 1; i < index; i++)
                ranks[i] = start + (rank - start) * (i - prior) / (index - prior);
            ranks[index] = rank;
            prior = index;
            before = rank;
        }
        for (var i = prior + 1; i < items.Length; i++)
            ranks[i] = before + 1024 * (i - prior);
        if (ranks.Any(n => !double.IsFinite(n)) || ranks.Distinct().Count() != ranks.Length)
        for (var i = 0; i < ranks.Length; i++)
            ranks[i] = i * 1024d;
        for (var i = 0; i < items.Length; i++)
            items[i].Set(ranks[i]);
    }
    internal static SortedDictionary<string, string> Attrs(AssetNode e, string? except = null)
        => new(e.Properties().Where(a => a.Name.ToString() != except).ToDictionary(a => a.Name.ToString(), a => a.Value), StringComparer.Ordinal);
    internal static SortedDictionary<string, FlatElement> Children(AssetNode e)
    {
        var result = new SortedDictionary<string, FlatElement>(StringComparer.Ordinal);
        var i = 0;
        foreach (var child in e.Children())
            Add(result, child, i++);
        return result;
    }
    private static void Add(SortedDictionary<string, FlatElement> data, AssetNode e, int order)
    {
        var name = (string?)e.Property("name") ?? (string?)e.Property("id") ?? (string?)e.Property("property");
        var key = e.Name + (name == null ? "" : ":" + name);
        if (e.Property("path") is { } path)
            key += "@" + path.Value;
        var candidate = key;
        var suffix = 2;
        while (data.ContainsKey(candidate))
            candidate = key + "#" + suffix++;
        data.Add(candidate, FlatElement.FromNode(e, order));
    }
    internal static void CheckDuplicateProperties(JsonElement node)
    {
        if (node.ValueKind == JsonValueKind.Object)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var property in node.EnumerateObject())
            {
                if (!seen.Add(property.Name))
                    throw new InvalidDataException("Duplicate JSON property/ID: " + property.Name);
                CheckDuplicateProperties(property.Value);
            }
        }
        else if (node.ValueKind == JsonValueKind.Array)
        foreach (var item in node.EnumerateArray())
            CheckDuplicateProperties(item);
    }
}
internal sealed class FlatEntity
{
    public string? ParentId
    {
        get; set;
    }
    public double Order
    {
        get; set;
    }
    public SortedDictionary<string, string> Attributes { get; set; } = new(StringComparer.Ordinal);
    public SortedDictionary<string, FlatElement> Data { get; set; } = new(StringComparer.Ordinal);
}
internal sealed class FlatComponent
{
    public string EntityId { get; set; } = "";
    public double Order
    {
        get; set;
    }
    public SortedDictionary<string, string> Attributes { get; set; } = new(StringComparer.Ordinal);
    public SortedDictionary<string, FlatElement> Data { get; set; } = new(StringComparer.Ordinal);
}
internal sealed class FlatElement
{
    public string Tag { get; set; } = "";
    public double Order
    {
        get; set;
    }
    public SortedDictionary<string, string> Attributes { get; set; } = new(StringComparer.Ordinal);
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Value
    {
        get; set;
    }
    public SortedDictionary<string, FlatElement> Children { get; set; } = new(StringComparer.Ordinal);
    internal static FlatElement FromNode(AssetNode node, int order)
    {
        return new()
        {
            Tag = node.Name.ToString(),
            Order = order,
            Attributes = FlatAsset.Attrs(node),
            Value = node.HasChildren ? null : node.Value,
            Children = FlatAsset.Children(node)
        };
    }
    internal AssetNode ToNode()
    {
        if (string.IsNullOrWhiteSpace(Tag) || Attributes == null || Children == null || !double.IsFinite(Order) || Children.Values.Any(n => n == null))
            throw new InvalidDataException("Malformed extension/property record.");
        if (Value != null && Children.Count > 0)
            throw new InvalidDataException("A property cannot have both a scalar value and child records.");
        if (Children.Values.Select(n => n.Order).Distinct().Count() != Children.Count)
            throw new InvalidDataException("Conflicting property/keyframe order in " + Tag);
        return new((Tag), Attributes.Select(a => new AssetProperty(a.Key, a.Value)), string.IsNullOrEmpty(Value) ? null : Value, Children.Values.OrderBy(n => n.Order).Select(n => n.ToNode()));
    }
}
