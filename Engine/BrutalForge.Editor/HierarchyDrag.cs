using Brutal.Strings;
using BrutalForge.Runtime.Assets;
using BrutalForge.Runtime.Documents;
using Brutal.ImGuiApi;
using Brutal.Numerics;
using BrutalForge.Runtime.Scenes;
using BrutalForge.Runtime.Text;

namespace BrutalForge.Editor;

public sealed partial class EditorApp
{
    private const string HierarchyPayload = "BRUTAL_SCENE_OBJECT";
    private unsafe void BeginHierarchyDrag(AssetNode node)
    {
        if (node.Name != "entity" || IsPrefabRoot(node))
            return;
        if (!ImGui.BeginDragDropSource(ImGuiDragDropFlags.SourceAllowNullID))
            return;
        var id = (string)node.Property("id")!;
        var ids = IsHierarchySelected(id) ? HierarchySelectedIds() : [id];
        if (hierarchyPendingPlainClick == id)
            hierarchyPendingClickDragged = true;
        try
        {
            var payload = document.Path + "\n" + string.Join('\n', ids);
            using var scratch = Utf8.GetBytes(payload.AsSpan(), stackalloc byte[1024], out var bytes);
            fixed (byte* memory = bytes)
                ImGui.SetDragDropPayload(HierarchyPayload, memory, (nuint)bytes.Length, ImGuiCond.None);
            ImGui.Text(U8.Get(ids.Length == 1 ? HierarchyName(node) : $"{ids.Length} objects"));
        }
        finally { ImGui.EndDragDropSource(); }
    }
    private string[]? AcceptHierarchyIds(out bool delivery, bool allowPreview = false)
    {
        delivery = false;
        if (play != null || !ImGui.BeginDragDropTarget())
            return null;
        try
        {
            var payload = ImGui.AcceptDragDropPayload(HierarchyPayload, ImGuiDragDropFlags.None);
            delivery = !payload.IsNull() && payload.Delivery;
            if (payload.IsNull() || !allowPreview && !payload.Delivery || payload.Data == IntPtr.Zero || payload.DataSize <= 0)
                return null;
            var parts = Utf8.GetString((Brutal.Pointers.Ptr<byte>)payload.Data, payload.DataSize).Split('\n');
            if (parts?.Length < 2 || parts == null || !parts[0].Equals(document.Path, StringComparison.OrdinalIgnoreCase))
                return null;
            var ids = parts.Skip(1).ToArray();
            var nodes = document.Scene.Entities.Where(e => ids.Contains((string)e.Property("id")!, StringComparer.Ordinal)).ToArray();
            if (nodes.Length != ids.Distinct(StringComparer.Ordinal).Count())
                return null;
            return ids;
        }
        finally { ImGui.EndDragDropTarget(); }
    }
    private AssetNode? AcceptHierarchyObject()
    {
        if (AcceptHierarchyIds(out _) is not { } ids)
            return null;
        SetHierarchySelection(ids);
        return document.Scene.Entities.FirstOrDefault(e => (string?)e.Property("id") == ids[0]);
    }
    private void AcceptHierarchyParent(AssetNode? parent)
    {
        if (AcceptHierarchyObject() == null)
            return;
        ReparentHierarchySelection(parent);
    }
    private void AcceptHierarchyDrop(AssetNode target, List<(float2 Start, float2 End)> insertionIndicators)
    {
        var min = ImGui.GetItemRectMin();
        var max = ImGui.GetItemRectMax();
        if (AcceptHierarchyIds(out var delivery, true) is not { } ids)
            return;
        if (document.Scene.Root.Name == "prefab" && target.Parent == document.Scene.Root)
        {
            ImGui.GetWindowDrawList().AddRect(min, max, new ImColor8(90, 200, 255), 0, ImDrawFlags.None, 2);
            if (delivery)
            {
                SetHierarchySelection(ids);
                ReparentHierarchySelection(target);
            }
            return;
        }
        var height = max.Y - min.Y;
        var relativeY = height <= 0 ? .5f : (ImGui.GetIO().MousePos.Y - min.Y) / height;
        if (relativeY < .25f || relativeY > .75f)
        {
            var lineY = relativeY < .25f ? min.Y : max.Y;
            if (!delivery)
                insertionIndicators.Add((new(min.X, lineY), new(max.X, lineY)));
            if (!delivery)
                return;
            SetHierarchySelection(ids);
            var parent = target.Parent?.Name == "entity" ? target.Parent : null;
            MoveHierarchySelection(parent, target, relativeY > .75f);
        }
        else
        {
            ImGui.GetWindowDrawList().AddRect(min, max, new ImColor8(90, 200, 255), 0, ImDrawFlags.None, 2);
            if (delivery)
            {
                SetHierarchySelection(ids);
                ReparentHierarchySelection(target);
            }
        }
    }
    private void AcceptHierarchyPrefab(string folder)
    {
        if (AcceptHierarchyObject() is { } node)
            Try(() => SaveHierarchyPrefab(node, folder, false));
    }
    private void SaveHierarchyPrefab(AssetNode node, string destination, bool open)
    {
        if (ContentAssetDeletionRunning)
            throw new InvalidOperationException("Wait for asset deletion to finish before creating a prefab.");
        var folder = Path.GetFullPath(Path.Combine(project.AssetRoot, destination));
        var root = Path.GetFullPath(project.AssetRoot);
        if (folder != root && !folder.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Prefab destination must be inside Assets.");
        Directory.CreateDirectory(folder);
        var name = new string(HierarchyName(node).Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c).ToArray());
        var path = Path.Combine(folder, name + ".prefab.json");
        for (var suffix = 1; File.Exists(path); suffix++)
            path = Path.Combine(folder, name + " " + suffix + ".prefab.json");
        var clone = new AssetNode(node);
        var ids = clone.DescendantsAndSelf().Properties("id").Select(a => a.Value).Distinct(StringComparer.Ordinal)
            .ToDictionary(id => id, _ => Guid.NewGuid().ToString("N"), StringComparer.Ordinal);
        foreach (var id in clone.DescendantsAndSelf().Properties("id"))
            id.Value = ids[id.Value];
        foreach (var reference in clone.DescendantsAndSelf().Properties("ref"))
            if (ids.TryGetValue(reference.Value, out var replacement))
                reference.Value = replacement;
        // The saved object becomes a new prefab source. Preserve nested instance links.
        clone.Property("prefabSource")?.Remove();
        var prefab = new SceneDocument(new AssetNode("prefab", new AssetProperty("version", 1), new AssetProperty("name", HierarchyName(node)), clone));
        prefab.Save(path);
        // Register it like every other prefab (id, Engine.GameObject type, asset tags), so it can be placed and tagged.
        var assetId = RegisterPrefabAsset(path, prefab.Root);
        Change(() =>
        {
            foreach (var entity in node.DescendantsAndSelf("entity"))
                entity.SetProperty("prefabSource", ids[(string)entity.Property("id")!]);
        });
        RefreshContentIndex();
        // Make Open/Ping/overrides available immediately, before background indexing finishes.
        var relative = Path.GetRelativePath(project.AssetRoot, path).Replace('\\', '/');
        var entry = new ContentEntry(relative, HierarchyName(node), "Engine.GameObject", assetId, "", relative);
        contentReferences[relative] = entry;
        foreach (var id in prefab.Root.DescendantsAndSelf().Properties("id"))
            contentReferences[id.Value] = entry;
        // The scene view's catalog was loaded before this prefab existed; reload so it can be placed straight away.
        viewportDirty = true;
        foreach (var entity in node.DescendantsAndSelf("entity"))
            prefabAssetsBySourceId[(string)entity.Property("prefabSource")!] = entry;
        prefabBaselines[path] = (File.GetLastWriteTimeUtc(path), new AssetNode(prefab.Root));
        prefabOverridePath = null;
        status = "Created and linked prefab: " + relative;
        if (open)
            OpenPrefab(path);
    }
    /// <summary>
    /// Adds a prefab file to the game's asset catalog, keyed by its root entity id (as Create > Prefab does), and returns
    /// that id. Prefabs saved without a catalog entry had no type or tags and could not be placed.
    /// </summary>
    private string? RegisterPrefabAsset(string path, AssetNode prefabRoot)
    {
        if ((string?)prefabRoot.Child("entity")?.Property("id") is not { Length: > 0 } id)
            return null;
        var name = (string?)prefabRoot.Property("name") ?? Path.GetFileName(path).Replace(".prefab.json", "", StringComparison.OrdinalIgnoreCase);
        return RegisterCatalogAssets([(path, "Engine.GameObject", id, name)])[0];
    }
    /// <summary>
    /// Adds files to the game's asset catalog with the given type, id and name, in one catalog write. A file already in
    /// the catalog keeps its entry; the returned ids follow the input order (null when there is no catalog).
    /// </summary>
    private string?[] RegisterCatalogAssets(IReadOnlyList<(string Path, string Type, string Id, string Name)> files)
    {
        var catalogPath = GameAssetCatalog.CatalogFilePath(project.AssetRoot);
        if (!File.Exists(catalogPath) || files.Count == 0)
            return new string?[files.Count];
        var catalog = GameAssetCatalog.ReadDocument(catalogPath);
        var byPath = catalog.Children("asset").Where(asset => asset.Property("path") != null)
            .GroupBy(asset => (string)asset.Property("path")!, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        var ids = new string?[files.Count];
        var changed = false;
        for (var i = 0; i < files.Count; i++)
        {
            var (path, type, id, name) = files[i];
            var relative = Path.GetRelativePath(project.AssetRoot, path).Replace(Path.DirectorySeparatorChar, '/');
            if (byPath.TryGetValue(relative, out var existing))
            {
                ids[i] = (string?)existing.Property("id");
                continue;
            }
            var entry = new AssetNode("asset", new AssetProperty("id", id), new AssetProperty("name", name),
                new AssetProperty("type", type), new AssetProperty("path", relative));
            catalog.Add(entry);
            byPath[relative] = entry;
            ids[i] = id;
            changed = true;
        }
        if (changed)
        {
            SaveContentXml(catalogPath, catalog);
            lock (contentIndexCacheGate)
                catalogDocumentCache.Remove(catalogPath);
        }
        return ids;
    }
    /// <summary>Catalog type for a plain imported file the game loads by id, or null.</summary>
    private static string? CatalogTypeForImport(string contentType) => contentType switch
    {
        "Audio" => "Engine.AudioClip",
        _ => null
    };
    /// <summary>Registers an uncatalogued prefab when it is dragged out of the content browser; returns its asset id.</summary>
    private readonly Dictionary<string, string> registeredPrefabs = new(StringComparer.OrdinalIgnoreCase);
    private string? EnsurePrefabRegistered(ContentEntry entry)
    {
        if (entry.Id == null && CatalogTypeForImport(entry.Type) is { } catalogType)
            return EnsureFileRegistered(entry, catalogType);
        if (entry.Id != null || !IsPrefabAsset(entry))
            return entry.Id;
        // Drags call this every frame; the catalog is read once per prefab.
        if (registeredPrefabs.TryGetValue(entry.Path, out var known))
            return known;
        var path = Path.GetFullPath(Path.Combine(project.AssetRoot, entry.Path.Replace('/', Path.DirectorySeparatorChar)));
        if (!File.Exists(path))
            return null;
        var id = RegisterPrefabAsset(path, SceneDocument.Load(path).Root);
        if (id == null)
            return null;
        registeredPrefabs[entry.Path] = id;
        var registered = entry with { Id = id, Type = "Engine.GameObject" };
        contentReferences[entry.Path] = registered;
        contentReferences[id] = registered;
        RefreshContentIndex();
        viewportDirty = true;
        status = "Registered prefab in the asset catalog: " + entry.Path;
        return id;
    }
    /// <summary>Registers an uncatalogued file (for example audio imported before imports registered it) when it is dragged.</summary>
    private string? EnsureFileRegistered(ContentEntry entry, string catalogType)
    {
        if (registeredPrefabs.TryGetValue(entry.Path, out var known))
            return known;
        var path = Path.GetFullPath(Path.Combine(project.AssetRoot, entry.Path.Replace('/', Path.DirectorySeparatorChar)));
        if (!File.Exists(path) || RegisterCatalogAssets([(path, catalogType, Guid.NewGuid().ToString("N"), Path.GetFileNameWithoutExtension(path))])[0] is not { } id)
            return null;
        registeredPrefabs[entry.Path] = id;
        var registered = entry with { Id = id, Type = catalogType };
        contentReferences[entry.Path] = registered;
        contentReferences[id] = registered;
        RefreshContentIndex();
        status = "Registered in the asset catalog as " + catalogType + ": " + entry.Path;
        return id;
    }
}
