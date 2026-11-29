using BrutalForge.Runtime.Documents;
using BrutalForge.Runtime.Assets;
using BrutalForge.Runtime.StateMachines;

namespace BrutalForge.Editor;

internal sealed class StateMachineGraphDocument
{
    internal sealed record Asset(string Id, string Name, string Type, string Path);
    private readonly string root;
    private readonly Dictionary<string, DateTime> stamps = new(StringComparer.Ordinal);
    private readonly Stack<ContentDocument> undo = [], redo = [];
    private ContentDocument? gesture;
    internal Dictionary<string, ContentDocument> Documents { get; } = new(StringComparer.Ordinal);
    internal Dictionary<string, Asset> Assets { get; } = new(StringComparer.Ordinal);
    internal string Initial
    {
        get;
    }
    internal bool Dirty => Documents.Values.Any(document => document.Dirty);
    internal IEnumerable<KeyValuePair<string, ContentDocument>> States => Documents.Where(pair => StateMachineAsset.IsState(pair.Value.Root));
    internal StateMachineGraphDocument(string assetRoot, string initial)
    {
        root = Path.GetFullPath(assetRoot);
        Initial = initial;
        var catalogPath = GameAssetCatalog.CatalogFilePath(root);
        var catalog = File.Exists(catalogPath) ? new GameAssetCatalog(root) : null;
        foreach (var entry in catalog?.Assets.Values ?? Enumerable.Empty<GameAsset>())
        {
            var id = entry.Id;
            var path = Path.GetFullPath(Path.Combine(root, entry.Path));
            if (!path.StartsWith(root.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                continue;
            Assets.TryAdd(id, new(id, entry.Name, entry.Type, path));
        }
        Include(initial);
    }
    internal ContentDocument Get(string id)
    {
        if (Documents.TryGetValue(id, out var document))
            return document;
        if (!Assets.TryGetValue(id, out var asset))
            throw new InvalidDataException("Missing state-machine asset: " + id);
        document = new(asset.Path);
        Documents.Add(id, document);
        stamps.Add(id, File.GetLastWriteTimeUtc(document.Path));
        return document;
    }
    internal GameComponentData? Resolve(string id) => Assets.ContainsKey(id) ? new(Get(id).Root) : null;
    internal void Change(ContentDocument document, Action edit, bool dragging = false)
    {
        if (!dragging || gesture != document)
        {
            gesture?.EndGesture();
            document.EndGesture();
            undo.Push(document);
            redo.Clear();
        }
        document.Change(edit, dragging);
        gesture = dragging ? document : null;
    }
    internal void EndGesture()
    {
        gesture?.EndGesture();
        gesture = null;
    }
    internal void Undo(bool forward)
    {
        EndGesture();
        var source = forward ? redo : undo;
        var target = forward ? undo : redo;
        if (!source.TryPop(out var document))
            return;
        if (forward)
            document.Redo();
        else
            document.Undo();
        target.Push(document);
    }
    internal void Include(string initial)
    {
        var pending = new Queue<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        pending.Enqueue(initial);
        while (pending.TryDequeue(out var id))
        {
            if (!seen.Add(id) || !Assets.TryGetValue(id, out var asset) || !StateMachineAsset.IsStateType(asset.Type))
                continue;
            var state = Get(id);
            if (!StateMachineAsset.IsState(state.Root))
                continue;
            foreach (var transition in StateMachineAsset.Transitions(new(state.Root)))
                pending.Enqueue(transition.Target);
            foreach (var field in state.Root.Children("field").Where(field => ((string?)field.Property("name"))?.StartsWith("candidates.Array.data[", StringComparison.Ordinal) == true && ((string?)field.Property("name"))?.EndsWith(".state", StringComparison.Ordinal) == true))
                if ((string?)field.Property("ref") is { Length: > 0 } target)
                    pending.Enqueue(target);
        }
    }
    internal string[] Validate()
    {
        var errors = new List<string>();
        foreach (var (id, document) in States.ToArray())
        foreach (var transition in StateMachineAsset.Transitions(new(document.Root)))
        {
            if (!Assets.TryGetValue(transition.Target, out var target) || !StateMachineAsset.IsStateType(target.Type))
                errors.Add($"{Assets[id].Name}: transition {transition.Index + 1} has no valid target state.");
            foreach (var condition in transition.Conditions)
            if (!Assets.TryGetValue(condition, out var asset) || !asset.Type.EndsWith("ConditionSO", StringComparison.Ordinal))
                errors.Add($"{Assets[id].Name}: transition {transition.Index + 1} has a missing condition.");
        }
        foreach (var (id, document) in States.ToArray())
        foreach (var candidate in StateMachineAsset.Candidates(new(document.Root)))
        {
            if (!Assets.TryGetValue(candidate.Target, out var target) || !StateMachineAsset.IsStateType(target.Type))
                errors.Add($"{Assets[id].Name}: choice {candidate.Index + 1} has no valid target state.");
            foreach (var condition in candidate.Conditions)
            if (!Assets.TryGetValue(condition, out var asset) || !asset.Type.EndsWith("ConditionSO", StringComparison.Ordinal))
                errors.Add($"{Assets[id].Name}: choice {candidate.Index + 1} has a missing condition.");
        }
        return errors.ToArray();
    }
    internal void Save()
    {
        var changed = Documents.Where(pair => pair.Value.Dirty).ToArray();
        foreach (var (id, document) in changed)
        if (File.GetLastWriteTimeUtc(document.Path) != stamps[id])
            throw new IOException("This state changed outside the graph editor: " + Assets[id].Name);
        var errors = Validate();
        if (errors.Length > 0)
            throw new InvalidDataException(string.Join(Environment.NewLine, errors));
        foreach (var (id, document) in changed)
        {
            document.Save();
            stamps[id] = File.GetLastWriteTimeUtc(document.Path);
        }
    }
    internal string Create(string type, string name)
    {
        var state = StateMachineAsset.IsStateType(type);
        if (!state && !type.EndsWith("ConditionSO", StringComparison.Ordinal))
            throw new InvalidDataException("Choose a state behaviour or condition type.");
        var template = Assets.Values.FirstOrDefault(asset => asset.Type == type);
        var xml = template != null ? new AssetNode(Documents.TryGetValue(template.Id, out var existing) ? existing.Root : AssetDocument.Read(template.Path)) : new AssetNode("data", new AssetProperty("type", type));
        if (template == null && !state)
        {
            StateMachineAsset.Set(xml, "op", "3", "Enum");
            StateMachineAsset.Set(xml, "threshold", "1", "Float");
            if (type == "MemoryIntCompareConditionSO")
                StateMachineAsset.Set(xml, "key", "Health");
            if (type == "StageConditionSO")
                StateMachineAsset.Set(xml, "stage", "1", "Integer");
            if (type == "AxisConditionSO")
            {
                StateMachineAsset.Set(xml, "useX", "true", "Boolean");
                StateMachineAsset.Set(xml, "useY", "false", "Boolean");
                StateMachineAsset.Set(xml, "useZ", "true", "Boolean");
            }
        }
        xml.Children("field").Where(field => ((string?)field.Property("name"))?.StartsWith("transitions.", StringComparison.Ordinal) == true || ((string?)field.Property("name"))?.StartsWith("candidates.", StringComparison.Ordinal) == true).Remove();
        if (state)
            StateMachineAsset.Set(xml, "transitions.Array.size", "0", "ArraySize");
        if (type == "ContextSelectStateSO")
            StateMachineAsset.Set(xml, "candidates.Array.size", "0", "ArraySize");
        xml.Property("editorX")?.Remove();
        xml.Property("editorY")?.Remove();
        var directory = Path.Combine(root, "AI", state ? "States" : "Conditions");
        Directory.CreateDirectory(directory);
        name = new string(name.Select(character => Path.GetInvalidFileNameChars().Contains(character) ? '_' : character).ToArray()).Trim();
        if (name.Length == 0)
            name = state ? "State" : "Condition";
        var path = Path.Combine(directory, name + ".json");
        var suffix = 1;
        while (File.Exists(path))
            path = Path.Combine(directory, name + " " + suffix++ + ".json");
        name = Path.GetFileNameWithoutExtension(path);
        var id = Guid.NewGuid().ToString("N");
        var catalogPath = GameAssetCatalog.CatalogFilePath(root);
        var catalog = File.Exists(catalogPath) ? GameAssetCatalog.ReadDocument(catalogPath) : new AssetNode("assets", new AssetProperty("version", 1));
        catalog.Add(new AssetNode("asset", new AssetProperty("id", id), new AssetProperty("name", name), new AssetProperty("type", type), new AssetProperty("path", Path.GetRelativePath(root, path).Replace('\\', '/'))));
        AssetDocument.Save(path, xml);
        try
        {
            AssetDocument.Save(catalogPath, catalog);
        }
        catch { File.Delete(path); throw; }
        Assets.Add(id, new(id, name, type, path));
        Get(id);
        return id;
    }
}
