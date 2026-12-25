using BrutalForge.Runtime.Documents;
using BrutalForge.Runtime.Scenes;

namespace BrutalForge.Editor;

public sealed class EditorDocument
{
    public SceneDocument Scene
    {
        get; private set;
    }
    public string Path
    {
        get; private set;
    }
    public bool Dirty
    {
        get; private set;
    }
    public int Revision
    {
        get; private set;
    }
    /// <summary>Undo steps kept per document. Each step is a full scene snapshot, so an unbounded history
    /// grows by the scene's size on every edit and eventually exhausts memory in long sessions.</summary>
    public const int UndoLimit = 50;
    private readonly SnapshotHistory undo = new(UndoLimit), redo = new(UndoLimit);
    /// <summary>Newest-last snapshot stack that forgets its oldest entries past the limit.</summary>
    private sealed class SnapshotHistory(int limit)
    {
        private readonly LinkedList<AssetNode> items = new();
        public int Count => items.Count;
        public void Push(AssetNode snapshot)
        {
            items.AddLast(snapshot);
            while (items.Count > limit)
                items.RemoveFirst();
        }
        public bool TryPop(out AssetNode snapshot)
        {
            if (items.Last is not { } last)
            {
                snapshot = null!;
                return false;
            }
            items.RemoveLast();
            snapshot = last.Value;
            return true;
        }
        public void Clear() => items.Clear();
    }
    internal int UndoCount => undo.Count;
    private bool gesture;
    private DateTime diskWrite;
    public EditorDocument(string path) : this(path, SceneDocument.Load(path)) { }
    public EditorDocument(string path, SceneDocument scene)
    {
        Path = BrutalForge.Runtime.Documents.AssetDocument.ResolvePath(path);
        Scene = scene;
        diskWrite = File.GetLastWriteTimeUtc(Path);
        NormalizePrefabRoot();
    }
    private void NormalizePrefabRoot()
    {
        if (Scene.Root.Name != "prefab" || Scene.Root.Child("entity")?.Child("transform") is not { } transform)
            return;
        foreach (var (key, value) in new[] { ("position", "0 0 0"), ("rotation", "0 0 0 1"), ("scale", "1 1 1") })
            if ((string?)transform.Property(key) != value)
            {
                transform.SetProperty(key, value);
                Dirty = true;
            }
        if (transform.Property("world") is { } world && world.Value != "1 0 0 0 0 1 0 0 0 0 1 0 0 0 0 1")
        {
            world.Value = "1 0 0 0 0 1 0 0 0 0 1 0 0 0 0 1";
            Dirty = true;
        }
        if (transform.Parent is { } root)
        foreach (var component in root.Children("component").Where(c => (string?)c.Property("type") == "Engine.Transform"))
            foreach (var (key, field) in new[] { ("position", "m_LocalPosition"), ("rotation", "m_LocalRotation"), ("scale", "m_LocalScale") })
                if (component.Children().FirstOrDefault(e => (string?)e.Property("name") == field) is { } value && value.Value != (string?)transform.Property(key))
                {
                    value.Value = (string)transform.Property(key)!;
                    Dirty = true;
                }
    }
    internal void Relocate(string path)
    {
        Path = System.IO.Path.GetFullPath(path);
        diskWrite = File.GetLastWriteTimeUtc(Path);
    }
    public void Change(Action edit, bool dragging = false)
    {
        if (!dragging || !gesture)
            RecordAppliedChange(new(Scene.Root), dragging);
        else
        {
            Dirty = true;
            Revision++;
        }
        edit();
        NormalizePrefabRoot();
    }
    internal void RecordAppliedChange(AssetNode before, bool dragging = false)
    {
        if (!dragging || !gesture)
        {
            undo.Push(before);
            redo.Clear();
        }
        gesture = dragging;
        Dirty = true;
        Revision++;
    }
    public void EndGesture() => gesture = false;
    /// <summary>
    /// Applies an edit that only completes data the editor derives itself (a component's schema fields at their defaults):
    /// no undo step and the document stays clean, so viewing objects never asks to save. Revision advances for caches.
    /// </summary>
    internal void Normalize(Action edit)
    {
        edit();
        Revision++;
    }
    internal AssetNode[] ObjectRoots(IEnumerable<string> ids)
    {
        var selected = ids.ToHashSet(StringComparer.Ordinal);
        var objects = Scene.Root.Descendants().Where(e => e.Name == "entity" || e.Name == "rect").ToArray();
        var index = objects.ToDictionary(e => (string)e.Property("id")!, StringComparer.Ordinal);
        bool HasSelectedParent(AssetNode node)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            while (true)
            {
                var parent = node.Name == "rect" ? index.GetValueOrDefault((string?)node.Property("parent") ?? "") : node.Parent?.Name == "entity" ? node.Parent : null;
                if (parent == null)
                    return false;
                var id = (string)parent.Property("id")!;
                if (selected.Contains(id))
                    return true;
                if (!seen.Add(id))
                    return false;
                node = parent;
            }
        }
        return objects.Where(e => selected.Contains((string)e.Property("id")!) && !HasSelectedParent(e)).ToArray();
    }
    private void ValidatePrefabRoots(AssetNode[] nodes)
    {
        if (Scene.Root.Name == "prefab" && nodes.Any(e => e.Parent == Scene.Root))
            throw new InvalidOperationException("The prefab root must remain at the root and cannot be deleted or duplicated.");
    }
    private AssetNode[] WithFlatChildren(AssetNode[] roots)
    {
        var ids = roots.SelectMany(e => e.DescendantsAndSelf()).Properties("id").Select(a => a.Value).ToHashSet(StringComparer.Ordinal);
        var nodes = roots.ToList();
        bool added;
        do
        {
            added = false;
            foreach (var rect in Scene.Root.Children("rect"))
            if (ids.Contains((string?)rect.Property("parent") ?? "") && ids.Add((string)rect.Property("id")!))
            {
                nodes.Add(rect);
                added = true;
            }
        } while (added);
        return nodes.ToArray();
    }
    internal HierarchyClipboard SnapshotObjects(IEnumerable<string> ids)
    {
        var roots = ObjectRoots(ids);
        if (roots.Length == 0)
            return new(Path, [], [], []);
        ValidatePrefabRoots(roots);
        var parents = roots.Select(root => root.Name == "entity" ? (string?)root.Parent?.Property("id") : (string?)root.Property("parent")).ToArray();
        return new(Path, roots.Select(root => new AssetNode(root)).ToArray(), WithFlatChildren(roots).Select(node => new AssetNode(node)).ToArray(), parents);
    }
    internal AssetNode[] PasteObjects(HierarchyClipboard clipboard)
    {
        if (clipboard.Roots.Length == 0 || clipboard.ParentIds.Length != clipboard.Roots.Length
            || clipboard.Nodes.Length < clipboard.Roots.Length)
            return [];
        var copies = CloneObjects(clipboard.Nodes);
        var remappedIds = copies.SelectMany(node => node.DescendantsAndSelf().Properties("id")).Select(attribute => attribute.Value).ToHashSet(StringComparer.Ordinal);
        var sceneIds = Scene.Root.DescendantsAndSelf().Properties("id").Select(attribute => attribute.Value).ToHashSet(StringComparer.Ordinal);
        var roots = copies.Take(clipboard.Roots.Length).ToArray();
        var prefabRoot = Scene.Root.Name == "prefab" ? Scene.Root.Child("entity") : null;
        var rectParentFallback = (string?)prefabRoot?.Property("id")
            ?? (string?)Scene.Entities.FirstOrDefault(SceneObjects.Canvas)?.Property("id") ?? "";
        var sameDocument = string.Equals(System.IO.Path.GetFullPath(clipboard.SourceDocument), System.IO.Path.GetFullPath(Path), StringComparison.OrdinalIgnoreCase);
        var taken = new HashSet<(AssetNode? Parent, string Name)>();
        Change(() =>
        {
            for (var i = 0; i < roots.Length; i++)
            {
                var root = roots[i];
                if (root.Name == "entity")
                {
                    var parentId = clipboard.ParentIds[i];
                    var parent = !sameDocument || parentId == null ? null : Scene.Entities.FirstOrDefault(entity => (string?)entity.Property("id") == parentId);
                    var target = parent ?? prefabRoot ?? Scene.Root;
                    // A paste keeps its name where nothing shares it (into another scene); otherwise it is numbered.
                    var siblings = target.Children("entity").Select(e => (string?)e.Property("name") ?? "").ToArray();
                    var name = (string?)root.Property("name") ?? (string)root.Property("id")!;
                    if (siblings.Contains(name, StringComparer.Ordinal) || taken.Contains((target, name)))
                        root.SetProperty("name", CopyName(root, siblings, taken, target));
                    else
                        taken.Add((target, name));
                    target.Add(root);
                }
                else
                {
                    var parentId = (string?)root.Property("parent");
                    if (parentId != null && (!sameDocument || !sceneIds.Contains(parentId)) && !remappedIds.Contains(parentId))
                        root.SetProperty("parent", rectParentFallback);
                    Scene.Root.Add(root);
                }
            }
            foreach (var rect in copies.Skip(clipboard.Roots.Length))
                Scene.Root.Add(rect);
        });
        return roots;
    }
    private static AssetNode[] CloneObjects(IEnumerable<AssetNode> nodes) => SceneObjects.CloneHierarchy(nodes);
    private static readonly System.Text.RegularExpressions.Regex CopySuffix = new(@"(?:\s\((?:Copy|\d+)\))+$", System.Text.RegularExpressions.RegexOptions.CultureInvariant);
    /// <summary>Names of the objects that share <paramref name="node"/>'s parent (UI rects: the same parent id).</summary>
    private string[] SiblingNames(AssetNode node) => (node.Name == "entity"
            ? node.Parent?.Children("entity") ?? []
            : Scene.Root.Children(node.Name).Where(other => (string?)other.Property("parent") == (string?)node.Property("parent")))
        .Select(other => (string?)other.Property("name") ?? "").ToArray();
    /// <summary>
    /// A copy's name, numbered as Unity does: "Tyre" becomes "Tyre (1)", the next copy of either "Tyre (2)". Older
    /// " (Copy)" suffixes are folded into the number. <paramref name="taken"/> holds names given earlier in one batch.
    /// </summary>
    private static string CopyName(AssetNode node, IEnumerable<string> siblings, HashSet<(AssetNode? Parent, string Name)> taken, AssetNode? parent = null)
    {
        parent ??= node.Name == "entity" ? node.Parent : null;
        var name = (string?)node.Property("name") ?? (string)node.Property("id")!;
        var stem = CopySuffix.Replace(name, "");
        if (stem.Length == 0) stem = name;
        var highest = 0;
        foreach (var sibling in siblings.Concat(taken.Where(entry => entry.Parent == parent).Select(entry => entry.Name)))
        {
            if (!sibling.StartsWith(stem, StringComparison.Ordinal)) continue;
            var suffix = sibling[stem.Length..];
            if (suffix.Length > 3 && suffix.StartsWith(" (", StringComparison.Ordinal) && suffix.EndsWith(')')
                && int.TryParse(suffix.AsSpan(2, suffix.Length - 3), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var number))
                highest = Math.Max(highest, number);
        }
        var result = $"{stem} ({highest + 1})";
        taken.Add((parent, result));
        return result;
    }
    public bool DeleteObject(string id) => DeleteObjects([id]);
    public bool DeleteObjects(IEnumerable<string> ids)
    {
        var roots = ObjectRoots(ids);
        if (roots.Length == 0)
            return false;
        ValidatePrefabRoots(roots);
        var nodes = WithFlatChildren(roots);
        Change(() => { foreach (var node in nodes) node.Remove(); });
        return true;
    }
    public AssetNode? DuplicateObject(string id) => DuplicateObjects([id]).FirstOrDefault();
    public AssetNode[] DuplicateObjects(IEnumerable<string> selectedIds)
    {
        var roots = ObjectRoots(selectedIds);
        if (roots.Length == 0)
            return [];
        ValidatePrefabRoots(roots);
        var originals = WithFlatChildren(roots);
        var copies = CloneObjects(originals);
        var taken = new HashSet<(AssetNode? Parent, string Name)>();
        for (var i = 0; i < roots.Length; i++)
            copies[i].SetProperty("name", CopyName(roots[i], SiblingNames(roots[i]), taken));
        Change(() => { for (var i = 0; i < originals.Length; i++) originals[i].InsertAfter(copies[i]); });
        return copies.Take(roots.Length).ToArray();
    }
    public bool ReparentObjects(IEnumerable<string> ids, string? parentId)
    {
        var roots = ObjectRoots(ids);
        if (roots.Length == 0)
            return false;
        ValidatePrefabRoots(roots);
        var parent = parentId == null ? null : Scene.Entities.FirstOrDefault(e => (string?)e.Property("id") == parentId) ?? throw new InvalidOperationException("The parent object no longer exists.");
        if (roots.Any(e => e.Name != "entity" || e == parent || parent?.Ancestors().Contains(e) == true))
            throw new InvalidOperationException("An object cannot be parented to itself or its descendants.");
        if (Scene.Root.Name == "prefab" && parent == null)
            throw new InvalidOperationException("Prefab children must stay below the prefab root.");
        roots = roots.Where(e => e.Parent != (parent ?? Scene.Root)).ToArray();
        if (roots.Length == 0)
            return false;
        // Validate the entire batch on a copy before changing anything or recording undo.
        var candidate = new SceneDocument(new AssetNode(Scene.Root)) { Materials = Scene.Materials };
        var target = parentId == null ? null : candidate.Entities.Single(e => (string?)e.Property("id") == parentId);
        foreach (var root in roots)
            SceneObjects.Reparent(candidate.Entities.Single(e => (string?)e.Property("id") == (string?)root.Property("id")), target, candidate.Root);
        Change(() => { foreach (var root in roots) SceneObjects.Reparent(root, parent, Scene.Root); });
        return true;
    }
    public bool MoveObjects(IEnumerable<string> ids, string? parentId, string? siblingId, bool after)
    {
        var roots = ObjectRoots(ids);
        if (roots.Length == 0)
            return false;
        ValidatePrefabRoots(roots);
        var parent = parentId == null ? null : Scene.Entities.FirstOrDefault(e => (string?)e.Property("id") == parentId) ?? throw new InvalidOperationException("The parent object no longer exists.");
        if (roots.Any(e => e.Name != "entity" || e == parent || parent?.Ancestors().Contains(e) == true))
            throw new InvalidOperationException("An object cannot be parented to itself or its descendants.");
        if (Scene.Root.Name == "prefab" && parent == null)
            throw new InvalidOperationException("Prefab children must stay below the prefab root.");
        var destination = parent ?? Scene.Root;
        AssetNode? sibling = siblingId == null ? null : Scene.Entities.FirstOrDefault(e => (string?)e.Property("id") == siblingId) ?? throw new InvalidOperationException("The sibling object no longer exists.");
        if (sibling != null && (sibling.Parent != destination || roots.Contains(sibling)))
            return false;
        var candidate = new SceneDocument(new AssetNode(Scene.Root)) { Materials = Scene.Materials };
        var candidateParent = parentId == null ? null : candidate.Entities.Single(e => (string?)e.Property("id") == parentId);
        var candidateRoots = roots.Select(root => candidate.Entities.Single(e => (string?)e.Property("id") == (string?)root.Property("id"))).ToArray();
        ApplyMove(candidate.Root, candidateRoots, candidateParent, siblingId, after);
        if (AssetNode.DeepEquals(Scene.Root, candidate.Root))
            return false;
        Change(() => ApplyMove(Scene.Root, roots, parent, siblingId, after));
        return true;
    }
    private static void ApplyMove(AssetNode scene, AssetNode[] roots, AssetNode? parent, string? siblingId, bool after)
    {
        var destination = parent ?? scene;
        foreach (var root in roots)
        if (root.Parent != destination)
            SceneObjects.Reparent(root, parent, scene);
        var sibling = siblingId == null ? null : scene.Descendants("entity").Single(e => (string?)e.Property("id") == siblingId);
        if (sibling == null)
        {
            foreach (var root in roots)
            {
                root.Remove();
                destination.Add(root);
            }
        }
        else if (after)
        {
            var anchor = sibling;
            foreach (var root in roots)
            {
                root.Remove();
                anchor.InsertAfter(root);
                anchor = root;
            }
        }
        else
        {
            foreach (var root in roots)
            {
                root.Remove();
                sibling.InsertBefore(root);
            }
        }
    }
    /// <summary>The scene as it was before the last <see cref="Undo"/> or <see cref="Redo"/>; read-only history data.</summary>
    internal AssetNode? BeforeLastHistoryStep { get; private set; }
    public void Undo()
    {
        if (!undo.TryPop(out var xml))
            return;
        var before = new AssetNode(Scene.Root);
        redo.Push(before);
        Restore(xml, before);
    }
    public void Redo()
    {
        if (!redo.TryPop(out var xml))
            return;
        var before = new AssetNode(Scene.Root);
        undo.Push(before);
        Restore(xml, before);
    }
    // Snapshots are applied to the live tree in place: the document, its root and every unchanged object keep their
    // identity, so the Scene view patches only what the step changed instead of reloading the whole level.
    private void Restore(AssetNode snapshot, AssetNode before)
    {
        if (snapshot.Name != Scene.Root.Name)
        {
            var previous = Scene;
            var restored = new SceneDocument(snapshot) { Materials = previous.Materials };
            PrimitiveSceneGeometry.TransferCache(previous.Root, restored.Root);
            SceneGeometryExtensions.TransferCache(previous.Root, restored.Root);
            Scene = restored;
        }
        else
            AssetNodeReconciler.Apply(Scene.Root, snapshot);
        BeforeLastHistoryStep = before;
        NormalizePrefabRoot();
        Dirty = true;
        Revision++;
        gesture = false;
    }
    public bool ReloadIfChanged()
    {
        if (Dirty || File.GetLastWriteTimeUtc(Path) == diskWrite)
            return false;
        Scene = SceneDocument.Load(Path);
        NormalizePrefabRoot();
        diskWrite = File.GetLastWriteTimeUtc(Path);
        undo.Clear();
        redo.Clear();
        Revision++;
        return true;
    }
    public bool ExternalChangePending => !Dirty && File.GetLastWriteTimeUtc(Path) != diskWrite;
    public void AcceptExternalChange() => diskWrite = File.GetLastWriteTimeUtc(Path);
    public void Reload(SceneDocument scene)
    {
        Scene = scene;
        NormalizePrefabRoot();
        diskWrite = File.GetLastWriteTimeUtc(Path);
        undo.Clear();
        redo.Clear();
        Revision++;
    }
    /// <summary>
    /// Scenes the editor draws with a game renderer instead of the primitive scene preview: saving them skips the
    /// preview's background lighting bake, which on large levels takes gigabytes of memory for an unused result.
    /// </summary>
    public static Func<SceneDocument, bool>? SkipsPrimitiveBake { get; set; }
    public void Save()
    {
        if (Scene.Root.Name == "prefab" && File.GetLastWriteTimeUtc(Path) != diskWrite)
            throw new IOException("This prefab changed in another window. Reopen it before saving to avoid overwriting those changes.");
        NormalizePrefabRoot();
        if (Scene.Root.Name == "prefab")
            PrefabRendering.Synchronize(Scene.Root);
        Scene.Save(Path);
        if (SkipsPrimitiveBake?.Invoke(Scene) != true) PrimitiveSceneGeometry.Get(Scene, backgroundUpdates: true);
        diskWrite = File.GetLastWriteTimeUtc(Path);
        Dirty = false;
    }
    public void SaveAs(string path)
    {
        NormalizePrefabRoot();
        Scene.Save(path);
        if (SkipsPrimitiveBake?.Invoke(Scene) != true) PrimitiveSceneGeometry.Get(Scene, backgroundUpdates: true);
        Path = System.IO.Path.GetFullPath(path);
        diskWrite = File.GetLastWriteTimeUtc(Path);
        Dirty = false;
    }
}
