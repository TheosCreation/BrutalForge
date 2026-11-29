using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace BrutalForge.Runtime.Documents;

/// <summary>What <see cref="AssetSourcePatch.UpdateEntityTrees"/> does with an entity it reaches walking down from the scene root.</summary>
public enum EntityTreeVisit
{
    /// <summary>Not selected: look at its children.</summary>
    Continue,
    /// <summary>Neither it nor anything under it.</summary>
    Skip,
    /// <summary>Hand it (with everything under it) to the update.</summary>
    Select
}

/// <summary>
/// Changes a few entity hierarchies in a flat JSON scene source (e.g. the prefab copies in a large level) without loading
/// the whole scene: only the selected entities, their components and their ancestors (for world transforms) are read
/// into nodes, and only the selected records are rewritten; every other byte of the file is kept as it was. The result is
/// the same as loading the scene, changing those entities and saving it.
/// </summary>
public static class AssetSourcePatch
{
    private sealed record Entry(string Key, int Start, int ValueStart, int End);
    private sealed record EntityInfo(string? ParentId, Dictionary<string, string> Attributes);

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping, MaxDepth = 256, UnmappedMemberHandling = System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow };

    /// <summary>
    /// Walks the scene source at <paramref name="path"/> (whose bytes may be passed as <paramref name="source"/>) from its
    /// root entities down, asking <paramref name="visit"/> about each entity's attributes; each selected entity is passed to
    /// <paramref name="update"/> as part of a scene holding it, everything under it and its ancestors. When any update
    /// returns true, the changed records are written back. Returns whether the file changed.
    /// </summary>
    public static bool UpdateEntityTrees(string path, Func<IReadOnlyDictionary<string, string>, EntityTreeVisit> visit, Func<AssetNode, bool> update, byte[]? source = null)
    {
        var bytes = source ?? File.ReadAllBytes(path);
        var bom = bytes.AsSpan().StartsWith(new byte[] { 0xef, 0xbb, 0xbf }) ? 3 : 0;
        var payload = bytes.AsMemory(bom);
        string kind = "scene";
        Entry[] entities = [], components = [];
        (int Start, int End) entityBody = default, componentBody = default;
        var entityInfo = new Dictionary<string, EntityInfo>(StringComparer.Ordinal);
        var componentOwners = new Dictionary<string, string>(StringComparer.Ordinal);

        var reader = new Utf8JsonReader(payload.Span, new JsonReaderOptions { MaxDepth = 256 });
        if (!reader.Read() || reader.TokenType != JsonTokenType.StartObject)
            throw new InvalidDataException("Not a BrutalForge asset source: " + path);
        while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
        {
            var name = reader.GetString();
            reader.Read();
            if (name == "kind" && reader.TokenType == JsonTokenType.String)
                kind = reader.GetString()!;
            else if (name is "entities" or "components" && reader.TokenType == JsonTokenType.StartObject)
            {
                var list = new List<Entry>();
                var bodyStart = (int)reader.BytesConsumed;
                while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
                {
                    var start = (int)reader.TokenStartIndex;
                    var key = reader.GetString()!;
                    reader.Read();
                    var valueStart = (int)reader.TokenStartIndex;
                    using (var value = JsonDocument.ParseValue(ref reader))
                    {
                        var root = value.RootElement;
                        if (name == "entities")
                        {
                            var attributes = new Dictionary<string, string>(StringComparer.Ordinal);
                            if (root.TryGetProperty("attributes"u8, out var attrs) && attrs.ValueKind == JsonValueKind.Object)
                                foreach (var attribute in attrs.EnumerateObject())
                                    if (attribute.Value.ValueKind == JsonValueKind.String)
                                        attributes[attribute.Name] = attribute.Value.GetString()!;
                            var parent = root.TryGetProperty("parentId"u8, out var p) && p.ValueKind == JsonValueKind.String ? p.GetString() : null;
                            entityInfo[key] = new(parent, attributes);
                        }
                        else if (root.TryGetProperty("entityId"u8, out var owner) && owner.ValueKind == JsonValueKind.String)
                            componentOwners[key] = owner.GetString()!;
                    }
                    list.Add(new(key, start, valueStart, (int)reader.BytesConsumed));
                }
                var body = (bodyStart, (int)reader.TokenStartIndex);
                if (name == "entities") { entities = list.ToArray(); entityBody = body; }
                else { components = list.ToArray(); componentBody = body; }
            }
            else
                reader.Skip();
        }

        // Selected roots, as a walk from the scene root that stops at each selected or skipped entity.
        var children = entityInfo.GroupBy(e => e.Value.ParentId ?? "", StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.Select(e => e.Key).ToArray(), StringComparer.Ordinal);
        var roots = new List<string>();
        var pending = new Stack<string>(children.GetValueOrDefault("") ?? []);
        while (pending.Count > 0)
        {
            var id = pending.Pop();
            var decision = visit(entityInfo[id].Attributes);
            if (decision == EntityTreeVisit.Select)
                roots.Add(id);
            else if (decision == EntityTreeVisit.Continue)
                foreach (var child in children.GetValueOrDefault(id) ?? [])
                    pending.Push(child);
        }
        if (roots.Count == 0)
            return false;
        var owned = new HashSet<string>(StringComparer.Ordinal);
        foreach (var root in roots)
        {
            var stack = new Stack<string>([root]);
            while (stack.Count > 0)
            {
                var id = stack.Pop();
                if (owned.Add(id))
                    foreach (var child in children.GetValueOrDefault(id) ?? [])
                        stack.Push(child);
            }
        }
        var ancestors = new HashSet<string>(StringComparer.Ordinal);
        foreach (var root in roots)
            for (var parent = entityInfo[root].ParentId; parent != null && entityInfo.ContainsKey(parent) && ancestors.Add(parent); parent = entityInfo[parent].ParentId) { }

        FlatAsset Partial()
        {
            var partial = new FlatAsset { Kind = kind };
            foreach (var entry in entities.Where(e => owned.Contains(e.Key) || ancestors.Contains(e.Key)))
                partial.Entities.Add(entry.Key, JsonSerializer.Deserialize<FlatEntity>(payload.Span[entry.ValueStart..entry.End], JsonOptions)!);
            foreach (var entry in components.Where(c => componentOwners.TryGetValue(c.Key, out var owner) && (owned.Contains(owner) || ancestors.Contains(owner))))
                partial.Components.Add(entry.Key, JsonSerializer.Deserialize<FlatComponent>(payload.Span[entry.ValueStart..entry.End], JsonOptions)!);
            return partial;
        }
        var previous = Partial();
        var scene = Partial().ToNode();
        var changed = false;
        var nodes = scene.Descendants("entity").Where(e => e.Property("id") != null).ToDictionary(e => (string)e.Property("id")!, StringComparer.Ordinal);
        foreach (var root in roots)
            changed |= update(nodes[root]);
        if (!changed)
            return false;
        var next = FlatAsset.FromNode(scene);
        next.PreserveOrder(previous);

        // Only records of the selected hierarchies are written; their ancestors were read for context.
        var newline = payload.Span.IndexOf("\r\n"u8) >= 0 ? "\r\n" : "\n";
        var output = new MemoryStream(bytes.Length + 4096);
        output.Write(bytes, 0, bom);
        var position = 0;
        void Copy(int end) { output.Write(payload.Span[position..end]); position = end; }
        void Body(Entry[] old, (int Start, int End) body, IEnumerable<KeyValuePair<string, object>> written, Func<string, bool> replaced)
        {
            var indent = old.Length > 0 ? Encoding.UTF8.GetString(payload.Span[body.Start..old[0].Start]).TrimStart('\r', '\n') : "    ";
            var records = old.Where(e => !replaced(e.Key)).Select(e => (e.Key, Text: (string?)null, Entry: (Entry?)e))
                .Concat(written.Select(w => (w.Key, Text: (string?)Record(w.Key, w.Value), Entry: (Entry?)null)))
                .OrderBy(r => r.Key, StringComparer.Ordinal).ToArray();
            var separator = "," + newline + indent;
            Copy(body.Start);
            output.Write(Encoding.UTF8.GetBytes(newline + indent));
            for (var i = 0; i < records.Length; i++)
            {
                if (i > 0)
                    output.Write(Encoding.UTF8.GetBytes(separator));
                if (records[i].Entry is { } entry)
                    output.Write(payload.Span[entry.Start..entry.End]);
                else
                    output.Write(Encoding.UTF8.GetBytes(records[i].Text!));
            }
            var closing = old.Length > 0 ? Encoding.UTF8.GetString(payload.Span[old[^1].End..body.End]) : newline + indent[..Math.Max(0, indent.Length - 2)];
            output.Write(Encoding.UTF8.GetBytes(closing));
            position = body.End;
            string Record(string key, object value)
            {
                var json = JsonSerializer.Serialize(value, value.GetType(), JsonOptions).ReplaceLineEndings(newline + indent);
                return JsonSerializer.Serialize(key, JsonOptions) + ": " + json;
            }
        }
        var writtenComponents = next.Components.Where(c => !ancestors.Contains(c.Value.EntityId)).Select(c => new KeyValuePair<string, object>(c.Key, c.Value)).ToArray();
        var bodies = new List<(int Start, Action Write)>
        {
            (entityBody.Start, () => Body(entities, entityBody,
                next.Entities.Where(e => owned.Contains(e.Key) || !entityInfo.ContainsKey(e.Key)).Select(e => new KeyValuePair<string, object>(e.Key, e.Value)),
                key => owned.Contains(key)))
        };
        if (componentBody != default)
            bodies.Add((componentBody.Start, () => Body(components, componentBody, writtenComponents,
                key => componentOwners.TryGetValue(key, out var owner) && owned.Contains(owner))));
        else if (writtenComponents.Length > 0)
            throw new InvalidDataException("Scene source has no component records to patch: " + path);
        foreach (var (_, write) in bodies.OrderBy(b => b.Start))
            write();
        Copy(payload.Length);
        AssetDocument.AtomicWrite(path, output.ToArray());
        return true;
    }
}
