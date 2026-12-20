using BrutalForge.Runtime.Documents;
using BrutalForge.Runtime.Assets;
using BrutalForge.Runtime.Scenes;
using BrutalForge.Import;

namespace BrutalForge.Editor;

public sealed partial class EditorApp
{
    private readonly Dictionary<string, (DateTime Stamp, AssetNode Source)> prefabBaselines = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, (DateTime Stamp, long Length)> importedModelStamps = new(StringComparer.OrdinalIgnoreCase);
    private DateTime nextPrefabSync;

    private void RefreshPrefabInstances()
    {
        CompletePrefabPropagation();
        if (play != null || document.Scene.Root.Name is not ("level" or "scene" or "prefab") || DateTime.UtcNow < nextPrefabSync)
            return;
        nextPrefabSync = DateTime.UtcNow.AddMilliseconds(500);
        EnsureContentIndex();
        RefreshImportedModelInstances();
        ApplyPrefabUpdatesSinceBaseline();
        // The Workshop's copies are all kept current by their baselines.
        if (embeddedOptions != null)
            return;
        var linked = document.Scene.Root.Descendants("entity").Where(e => e.Property("prefabSource") != null
                && (e.Property("prefabPath") != null || !e.Ancestors("entity").Any(a => a.Property("prefabPath") != null)))
            .Select(root => (Root: root, Asset: FindPrefabAsset((string)root.Property("prefabSource")!)))
            .Where(item => item.Asset != null).ToArray();
        var assetPaths = linked.ToDictionary(item => item.Root, item => ContentFullPath(item.Asset!));
        var roots = linked.Where(item => !item.Root.Ancestors("entity").Any(parent => assetPaths.TryGetValue(parent, out var path)
            && string.Equals(path, assetPaths[item.Root], StringComparison.OrdinalIgnoreCase))).ToArray();
        foreach (var group in roots.OrderByDescending(item => item.Root.Ancestors("entity").Count())
                     .GroupBy(item => assetPaths[item.Root], StringComparer.OrdinalIgnoreCase))
        {
            var path = group.Key;
            var stamp = File.GetLastWriteTimeUtc(path);
            if (!prefabBaselines.TryGetValue(path, out var baseline))
            {
                prefabBaselines[path] = (stamp, new AssetNode(LoadPrefabSource(path)));
                continue;
            }
            if (stamp == baseline.Stamp)
                continue;
            var next = new AssetNode(LoadPrefabSource(path));
            foreach (var (root, _) in group)
            {
                var sourceId = (string)root.Property("prefabSource")!;
                var old = baseline.Source.Descendants("entity").FirstOrDefault(e => (string?)e.Property("id") == sourceId);
                var updated = next.Descendants("entity").FirstOrDefault(e => (string?)e.Property("id") == sourceId);
                if (old == null || updated == null)
                    continue;
                var replacement = new AssetNode(root);
                var changed = MergePrefabElement(replacement, old, updated);
                if (!changed)
                    continue;
                document.Change(() =>
                {
                    root.ReplaceWith(replacement);
                    PrefabRendering.Synchronize(replacement);
                    Rebuild(replacement);
                });
                viewportDirty = true;
                lastEdit = DateTime.UtcNow;
            }
            prefabBaselines[path] = (stamp, next);
            prefabOverridePath = null;
        }
    }

    private readonly Dictionary<string, (DateTime Stamp, AssetNode Source)> prefabUpdateSources = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<AssetNode, DateTime> prefabUpdateChecked = new(ReferenceEqualityComparer.Instance);

    /// <summary>The prefab file a placed copy came from: the content index, or (Workshop) any of the game's prefabs.</summary>
    private string? PrefabUpdatePath(string sourceId)
    {
        if (FindPrefabAsset(sourceId) is { } entry)
            return ContentFullPath(entry);
        return embeddedAssets?.Assets.TryGetValue(sourceId, out var asset) == true && asset.Type == "Engine.GameObject" ? embeddedAssets.PathFor(sourceId) : null;
    }

    /// <summary>
    /// Instances carrying the prefab as it was placed (<see cref="SceneObjects.PrefabBaseline"/>) take every change the
    /// prefab has had since, e.g. from a game update, merged over their own edits; the baseline then moves to the current
    /// prefab. Only the outermost copy is updated: a prefab's file already holds its nested pieces. In the Workshop,
    /// copies with no baseline (placed before baselines existed) are brought to the prefab's current state once.
    /// </summary>
    private void ApplyPrefabUpdatesSinceBaseline()
    {
        var updated = new List<string>();
        void Visit(AssetNode entity)
        {
            if (entity.Property("prefabPath") != null)
                return;
            if ((string?)entity.Property("prefabSource") is { } sourceId
                && (entity.Child(SceneObjects.PrefabBaseline) != null || embeddedOptions != null)
                && PrefabUpdatePath(sourceId) is { } path && File.Exists(path))
            {
                Update(entity, sourceId, path);
                return;
            }
            foreach (var child in entity.Children("entity").ToArray())
                Visit(child);
        }
        void Update(AssetNode root, string sourceId, string path)
        {
            var stamp = File.GetLastWriteTimeUtc(path);
            if (prefabUpdateChecked.TryGetValue(root, out var checkedStamp) && checkedStamp == stamp)
                return;
            prefabUpdateChecked[root] = stamp;
            if (!prefabUpdateSources.TryGetValue(path, out var cached) || cached.Stamp != stamp)
                prefabUpdateSources[path] = cached = (stamp, new AssetNode(LoadPrefabSource(path)));
            var current = cached.Source.DescendantsAndSelf("entity").FirstOrDefault(e => (string?)e.Property("id") == sourceId);
            if (current == null)
                return;
            RepairPrefabReferences(root, current);
            AssetNode? old;
            if (root.Child(SceneObjects.PrefabBaseline) is { } stored)
            {
                try { old = AssetNode.Parse(stored.Value).DescendantsAndSelf("entity").FirstOrDefault(e => (string?)e.Property("id") == sourceId); }
                catch (Exception error) when (error is InvalidDataException or System.Text.Json.JsonException) { return; }
            }
            else
                old = PrefabPartsTheInstanceHas(current, root);
            if (old == null || old.ToJson() == current.ToJson())
                return;
            var replacement = new AssetNode(root);
            replacement.Children(SceneObjects.PrefabBaseline).Remove();
            var changed = MergePrefabElement(replacement, old, current);
            var baseline = BaselineOf(current);
            if (!changed)
            {
                // Nothing to merge (the prefab changed only in ways the copy already matches): just move the baseline.
                root.Children(SceneObjects.PrefabBaseline).Remove();
                root.Add(baseline);
                return;
            }
            replacement.Add(baseline);
            prefabUpdateChecked[replacement] = stamp;
            document.Change(() =>
            {
                root.ReplaceWith(replacement);
                PrefabRendering.Synchronize(replacement);
                Rebuild(replacement);
            });
            updated.Add((string?)replacement.Property("name") ?? "an object");
        }
        foreach (var entity in document.Scene.Root.Children("entity").ToArray())
            Visit(entity);
        if (updated.Count == 0)
            return;
        viewportDirty = true;
        lastEdit = DateTime.UtcNow;
        // Players in an embedded creator did not ask for these updates, so only the standalone editor reports them.
        if (embeddedOptions == null)
            status = "Updated " + string.Join(", ", updated) + " to the latest version of " + (updated.Count == 1 ? "its prefab." : "their prefabs.");
    }

    /// <summary>
    /// Earlier updates could copy a prefab's own object IDs into a copy's references (e.g. the player's hand and camera
    /// transforms), which point at nothing in the level. Points each such reference back at the copy's counterpart.
    /// </summary>
    private void RepairPrefabReferences(AssetNode copy, AssetNode source)
    {
        var fixes = BrokenPrefabReferences(copy, source, document.Scene.Root);
        if (fixes.Count == 0)
            return;
        document.Change(() =>
        {
            foreach (var (reference, value) in fixes)
                reference.Value = value;
        });
        status = $"Repaired {fixes.Count} reference(s) in {(string?)copy.Property("name") ?? "an object"} that pointed at its prefab.";
    }

    private static List<(AssetProperty Reference, string Value)> BrokenPrefabReferences(AssetNode copy, AssetNode source, AssetNode scene)
    {
        var levelIds = scene.DescendantsAndSelf().Properties("id").Select(id => id.Value).ToHashSet(StringComparer.Ordinal);
        // Unity's derived hierarchy fields (m_Father, m_Children) are not used; imported levels carry stale ones.
        var broken = copy.DescendantsAndSelf().Properties("ref").Where(reference => reference.Value.Length > 0 && !levelIds.Contains(reference.Value)
            && ((string?)reference.Parent!.Property("name"))?.StartsWith("m_Father", StringComparison.Ordinal) != true
            && ((string?)reference.Parent!.Property("name"))?.StartsWith("m_Children", StringComparison.Ordinal) != true).ToArray();
        if (broken.Length == 0)
            return [];
        var toCopy = ReversePrefabIdMap(BuildInstanceSourceIdMap(MapPrefabEntities(copy, source)));
        return broken.Where(reference => toCopy.TryGetValue(reference.Value, out var mapped) && levelIds.Contains(mapped))
            .Select(reference => (reference, toCopy[reference.Value])).ToList();
    }

    /// <summary>Lets engine code that creates scenes (new levels from scene templates) bring their prefab copies up to date.</summary>
    public static void RegisterPrefabCopyUpdates() => PrefabCopies.Update = UpdatePrefabCopy;

    /// <summary>
    /// Brings a copy that is not open in an editor to its prefab's current state, as the editor does when the level is
    /// edited (merged over its own edits when it has a baseline, otherwise rebuilt from the prefab keeping its
    /// placements), and records the prefab as its baseline.
    /// </summary>
    internal static bool UpdatePrefabCopy(AssetNode copy, AssetNode source) => UpdatePrefabCopy(copy, source, null);

    /// <summary>
    /// As <see cref="UpdatePrefabCopy(AssetNode, AssetNode)"/>; for a copy with no baseline, <paramref name="before"/> (the
    /// prefab entity before its latest change) also lets that change move the copy's child objects: a child still where
    /// the earlier prefab had it takes the prefab's new transform, one the copy moved keeps its own.
    /// </summary>
    internal static bool UpdatePrefabCopy(AssetNode copy, AssetNode source, AssetNode? before)
    {
        AssetNode? old;
        if (copy.Child(SceneObjects.PrefabBaseline) is { } stored)
        {
            try { old = AssetNode.Parse(stored.Value).DescendantsAndSelf("entity").FirstOrDefault(e => (string?)e.Property("id") == (string?)source.Property("id")); }
            catch (Exception error) when (error is InvalidDataException or System.Text.Json.JsonException) { return false; }
        }
        else
        {
            old = PrefabPartsTheInstanceHas(source, copy);
            if (before != null)
                UseEarlierChildTransforms(old, source, before);
        }
        var changed = copy.Children(SceneObjects.PrefabBaseline).Count() > 1
            || copy.Descendants("entity").Any(e => e.Child(SceneObjects.PrefabBaseline) != null);
        foreach (var stray in copy.Descendants("entity").SelectMany(e => e.Children(SceneObjects.PrefabBaseline)).ToArray())
            stray.Remove();
        copy.Children(SceneObjects.PrefabBaseline).Remove();
        if (old != null && old.ToJson() != source.ToJson())
            changed = MergePrefabElement(copy, old, source);
        foreach (var (reference, value) in BrokenPrefabReferences(copy, source, copy.Ancestors().LastOrDefault() ?? copy))
        {
            reference.Value = value;
            changed = true;
        }
        copy.Add(BaselineOf(source));
        if (changed)
        {
            PrefabRendering.Synchronize(copy);
            Rebuild(copy);
        }
        return changed;
    }

    /// <summary>
    /// Writes a prefab change to every level, scene and scene template under <paramref name="assetRoot"/> that holds a
    /// copy of it, so copies in levels that are not open take the change (copies are expanded, not resolved at load).
    /// Each outermost copy is merged from <paramref name="before"/> (the prefab as it was before this change, used as the
    /// baseline of a copy that has none) to the prefab as saved now, keeping the copy's own edits; the saved prefab then
    /// becomes its baseline. <paramref name="skipPath"/> (the open document) is left to the editor's live update.
    /// Returns the files written.
    /// </summary>
    internal static List<string> PropagatePrefabChange(string assetRoot, string prefabPath, AssetNode before, string? skipPath = null)
    {
        var after = SceneDocument.Load(prefabPath).Root;
        var sources = after.DescendantsAndSelf("entity").Where(e => e.Property("id") != null)
            .GroupBy(e => (string)e.Property("id")!, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
        var previous = before.DescendantsAndSelf("entity").Where(e => e.Property("id") != null)
            .GroupBy(e => (string)e.Property("id")!, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
        var written = new List<string>();
        if (sources.Count == 0)
            return written;
        static bool IsSceneFile(string path)
        {
            var name = Path.GetFileName(path);
            return name.Equals("level.json", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".scene.json", StringComparison.OrdinalIgnoreCase)
                || name.EndsWith(".template.json", StringComparison.OrdinalIgnoreCase);
        }
        var skip = skipPath == null ? null : Path.GetFullPath(skipPath);
        var files = Directory.EnumerateFiles(assetRoot, "*.json", SearchOption.AllDirectories)
            .Where(path => IsSceneFile(path)
                // Play snapshots and other editor scratch copies are rebuilt from the levels.
                && !Path.GetRelativePath(assetRoot, path).Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar).Any(part => part.StartsWith('.'))
                && !string.Equals(Path.GetFullPath(path), skip, StringComparison.OrdinalIgnoreCase)
                && !string.Equals(Path.GetFullPath(path), Path.GetFullPath(prefabPath), StringComparison.OrdinalIgnoreCase));
        var ids = sources.Keys.Select(id => System.Text.Encoding.UTF8.GetBytes(id)).ToArray();
        // Levels are independent: several at once.
        var options = new ParallelOptions { MaxDegreeOfParallelism = Math.Clamp(Environment.ProcessorCount / 2, 1, 6) };
        Parallel.ForEach(files.ToArray(), options, path =>
        {
            byte[] bytes;
            try { bytes = File.ReadAllBytes(path); }
            catch (IOException) { return; }
            if (!ids.Any(id => bytes.AsSpan().IndexOf(id) >= 0))
                return;
            // Only the copies (and their ancestors, for world transforms) are read and rewritten, not the whole level.
            var changed = AssetSourcePatch.UpdateEntityTrees(path, attributes =>
            {
                if (attributes.ContainsKey("prefabPath"))
                    return EntityTreeVisit.Skip;
                return attributes.TryGetValue("prefabSource", out var id) && sources.ContainsKey(id) ? EntityTreeVisit.Select : EntityTreeVisit.Continue;
            }, copy =>
            {
                // A copy with no baseline is brought to the prefab as the editor does (keeping its placement and added
                // objects); its children follow this change's moves. Either way the saved prefab becomes its baseline.
                var id = (string)copy.Property("prefabSource")!;
                var hadBaseline = copy.Child(SceneObjects.PrefabBaseline) != null;
                return UpdatePrefabCopy(copy, sources[id], previous.GetValueOrDefault(id)) || !hadBaseline;
            }, bytes);
            if (!changed)
                return;
            lock (written)
                written.Add(path);
        });
        written.Sort(StringComparer.OrdinalIgnoreCase);
        return written;
    }

    private Task<string?>? prefabPropagation;

    /// <summary>
    /// Writes the change from <paramref name="before"/> to the prefab at <paramref name="prefabPath"/> to the project's other
    /// levels in the background (after any earlier one); <see cref="CompletePrefabPropagation"/> reports it.
    /// </summary>
    private void PropagatePrefabChange(string prefabPath, AssetNode before)
    {
        if (embeddedOptions != null)
            return;
        var assetRoot = project.AssetRoot;
        var skip = document.Scene.Root.Name == "prefab" ? null : document.Path;
        var previous = prefabPropagation;
        var name = Path.GetFileName(prefabPath);
        status = $"Updating {name} copies in other levels...";
        prefabPropagation = Task.Run<string?>(async () =>
        {
            if (previous != null)
                await previous.ConfigureAwait(false);
            try
            {
                var written = PropagatePrefabChange(assetRoot, prefabPath, before, skip);
                return written.Count == 0 ? $"No other level needed {name}'s change." : $"Updated {name} copies in {written.Count} other level(s): "
                    + string.Join(", ", written.Select(path => Path.GetRelativePath(assetRoot, path).Replace('\\', '/')));
            }
            catch (Exception error) { return $"Updating {name} copies in other levels failed: {error.Message}"; }
        });
    }

    private void CompletePrefabPropagation(bool wait = false)
    {
        if (prefabPropagation is not { } task || (!wait && !task.IsCompleted))
            return;
        prefabPropagation = null;
        if (task.GetAwaiter().GetResult() is not { } message)
            return;
        status = message;
        AddConsoleMessage(message, message.Contains("failed", StringComparison.Ordinal) ? ConsoleSeverity.Error : ConsoleSeverity.Info);
    }

    /// <summary>The record of <paramref name="source"/> a copy keeps; the prefab's own entity never carries one, so none is nested.</summary>
    private static AssetNode BaselineOf(AssetNode source)
    {
        var clean = new AssetNode(source);
        clean.DescendantsAndSelf().SelectMany(e => e.Children(SceneObjects.PrefabBaseline)).ToArray().ToList().ForEach(b => b.Remove());
        return new AssetNode(SceneObjects.PrefabBaseline, clean.ToJson());
    }

    /// <summary>
    /// <paramref name="old"/> (from <see cref="PrefabPartsTheInstanceHas"/>) keeps the current prefab's child transforms,
    /// so a merge never moves children. Where the earlier prefab placed a child differently, its transform becomes the old
    /// state instead, so the merge moves a child that still matches it. Children the copy rebuilt (own transform) are left.
    /// </summary>
    private static void UseEarlierChildTransforms(AssetNode old, AssetNode source, AssetNode before)
    {
        var current = source.Descendants("entity").Where(e => e.Property("id") != null).GroupBy(e => (string)e.Property("id")!, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
        var earlier = before.Descendants("entity").Where(e => e.Property("id") != null).GroupBy(e => (string)e.Property("id")!, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
        foreach (var entity in old.Descendants("entity"))
        {
            if ((string?)entity.Property("id") is not { } id || !current.TryGetValue(id, out var now) || !earlier.TryGetValue(id, out var then))
                continue;
            if (entity.Child("transform") is not { } transform || now.Child("transform") is not { } nowTransform || then.Child("transform") is not { } thenTransform
                || transform.ToJson() != nowTransform.ToJson())
                continue;
            transform.ReplaceWith(new AssetNode(thenTransform));
        }
    }

    /// <summary>
    /// For an instance with no recorded baseline: assume its prefab pieces are as the prefab was when it was placed, so
    /// the merge brings them to the prefab's current state (components, values, child objects added or removed). Every
    /// object keeps its own transform, except one the prefab rebuilt (its components are different, e.g. a ProBuilder
    /// mesh replaced by a CSG brush), which takes the prefab's; objects the creator added (no prefab source) are kept.
    /// </summary>
    private static AssetNode PrefabPartsTheInstanceHas(AssetNode source, AssetNode instance)
    {
        var old = new AssetNode(source);
        static string ComponentTypes(AssetNode entity) => string.Join(",", entity.Children("component").Select(c => (string?)c.Property("type")).Order(StringComparer.Ordinal));
        void Rebuild(AssetNode node, AssetNode match)
        {
            // As the old state, the instance's own transform: the merge then takes the prefab's.
            if (node != old && ComponentTypes(node) != ComponentTypes(match) && match.Child("transform") is { } own)
            {
                node.Children("transform").Remove();
                node.Add(new AssetNode(own));
            }
            foreach (var child in node.Children().Where(child => child.Name is not ("entity" or "transform" or "rect-transform")).ToArray())
                child.Remove();
            foreach (var child in match.Children().Where(child => child.Name is not ("entity" or "transform" or "rect-transform" or SceneObjects.PrefabBaseline)))
                node.Add(new AssetNode(child));
            var matched = new HashSet<AssetNode>();
            foreach (var child in node.Children("entity").ToArray())
            {
                if (MatchInstanceChild(match, child) is { } counterpart && matched.Add(counterpart))
                    Rebuild(child, counterpart);
                else
                    child.Remove();
            }
            // Prefab objects the prefab no longer has: listed as before so the merge removes them.
            foreach (var gone in match.Children("entity").Where(e => !matched.Contains(e) && e.Property("prefabSource") != null))
            {
                var copy = new AssetNode(gone);
                copy.SetProperty("id", (string)gone.Property("prefabSource")!);
                node.Add(copy);
            }
        }
        Rebuild(old, instance);
        return old;
    }

    private void RefreshImportedModelInstances()
    {
        var roots = document.Scene.Root.Descendants("entity").Where(entity => entity.Property("prefabSource") != null
            && !entity.Ancestors("entity").Any(ancestor => ancestor.Property("prefabSource") != null))
            .Select(entity => (Entity: entity, Asset: FindPrefabAsset((string)entity.Property("prefabSource")!)))
            .Where(item => item.Asset != null)
            .Select(item =>
            {
                var prefabPath = ContentFullPath(item.Asset!);
                var manifestPath = Path.Combine(Path.GetDirectoryName(prefabPath)!, "import.json");
                return (item.Entity, item.Asset, PrefabPath: prefabPath, ManifestPath: manifestPath);
            })
            .Where(item => File.Exists(item.ManifestPath)).ToArray();
        foreach (var group in roots.GroupBy(item => item.PrefabPath, StringComparer.OrdinalIgnoreCase))
        {
            var first = group.First();
            AssetNode manifest;
            try { manifest = GameAssetCatalog.ReadDocument(first.ManifestPath); }
            catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException)
            {
                status = "Model refresh failed: " + error.Message;
                continue;
            }
            var source = (string?)manifest.Property("source");
            if (string.IsNullOrEmpty(source) || !File.Exists(source))
                continue;
            var info = new FileInfo(source);
            var stamp = (info.LastWriteTimeUtc, info.Length);
            if (importedModelStamps.TryGetValue(source, out var checkedStamp) && checkedStamp == stamp)
                continue;
            importedModelStamps[source] = stamp;
            if (info.LastWriteTimeUtc <= File.GetLastWriteTimeUtc(first.ManifestPath) && (string?)manifest.Property("version") == ModelImporter.Version)
                continue;
            try
            {
                var catalog = GameAssetCatalog.ForProject(project);
                var scale = Path.GetExtension(source).Equals(".fbx", StringComparison.OrdinalIgnoreCase)
                    && SourceModelCatalog.IsSourceModel(catalog, source) ? .01f : 1f;
                var result = ModelImporter.Import(catalog, source, new ModelImportOptions(scale));
                if (first.Asset!.Id == result.PrefabId)
                    continue;
                var oldSource = SceneDocument.Load(first.PrefabPath).Root.Child("entity")
                    ?? throw new InvalidDataException("Imported model prefab has no root object: " + first.PrefabPath);
                var newPath = catalog.PathFor(result.PrefabId);
                var newSource = SceneDocument.Load(newPath).Root.Child("entity")
                    ?? throw new InvalidDataException("Reimported model prefab has no root object: " + newPath);
                document.Change(() =>
                {
                    foreach (var item in group)
                    {
                        var replacement = new AssetNode(item.Entity);
                        if (!MigrateImportedModelInstance(replacement, oldSource, newSource))
                            continue;
                        item.Entity.ReplaceWith(replacement);
                        PrefabRendering.Synchronize(replacement);
                        Rebuild(replacement);
                    }
                });
                document.Scene.Materials = new PrimitiveMaterialLibrary(GameAssetCatalog.ForProject(project));
                RefreshContentIndex();
                viewportDirty = true;
                lastEdit = DateTime.UtcNow;
                prefabOverridePath = null;
                status = $"Reimported {Path.GetFileName(source)}: {result.Meshes} mesh(es). Save scene to keep update.";
            }
            catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException)
            {
                status = "Model refresh failed: " + error.Message;
            }
        }
    }

    internal static bool MigrateImportedModelInstance(AssetNode instance, AssetNode oldSource, AssetNode newSource)
    {
        var newToOld = new Dictionary<string, string>(StringComparer.Ordinal);
        var oldToNewEntities = new Dictionary<string, string>(StringComparer.Ordinal);
        var changed = false;
        if ((string?)instance.Property("name") == (string?)oldSource.Property("name")
            && (string?)oldSource.Property("name") != (string?)newSource.Property("name"))
        {
            instance.SetProperty("name", (string?)newSource.Property("name"));
            changed = true;
        }
        Pair(oldSource, newSource);
        var normalized = new AssetNode(newSource);
        foreach (var id in normalized.DescendantsAndSelf().Properties("id"))
            if (newToOld.TryGetValue(id.Value, out var oldId))
                id.Value = oldId;
        foreach (var reference in normalized.DescendantsAndSelf().Properties("ref"))
            if (newToOld.TryGetValue(reference.Value, out var oldId))
                reference.Value = oldId;
        changed |= MergePrefabElement(instance, oldSource, normalized);
        foreach (var entity in instance.DescendantsAndSelf("entity"))
            if (entity.Property("prefabSource") is { } source && oldToNewEntities.TryGetValue(source.Value, out var newId))
            {
                source.Value = newId;
                changed = true;
            }
        return changed;

        void Pair(AssetNode old, AssetNode next)
        {
            if (old.Property("id") is { } oldId && next.Property("id") is { } newId)
            {
                newToOld[newId.Value] = oldId.Value;
                if (old.Name == "entity" && next.Name == "entity")
                    oldToNewEntities[oldId.Value] = newId.Value;
            }
            var unused = old.Children().ToList();
            foreach (var child in next.Children())
            {
                var match = unused.FirstOrDefault(candidate => candidate.Name == child.Name
                    && (child.Name != "entity" || (string?)candidate.Property("name") == (string?)child.Property("name"))
                    && (child.Name == "entity" || SamePrefabChildShape(candidate, child)));
                if (match == null)
                    continue;
                unused.Remove(match);
                Pair(match, child);
            }
        }
    }

    private static bool MergePrefabElement(AssetNode instance, AssetNode oldSource, AssetNode newSource)
    {
        var mapped = MapPrefabEntities(instance, oldSource);
        var sourceToInstance = ReversePrefabIdMap(BuildInstanceSourceIdMap(mapped));
        // The updated prefab's own IDs too: references it adds or changes must name the copy's objects, also where the
        // old side carries the copy's IDs (a copy without a baseline).
        foreach (var (prefabId, copyId) in ReversePrefabIdMap(BuildInstanceSourceIdMap(MapPrefabEntities(instance, newSource))))
            sourceToInstance.TryAdd(prefabId, copyId);
        // Objects the prefab added keep its saved world matrices, which are in prefab space: move them to where the copy is.
        // A world attribute that is not a 16-number matrix (e.g. a marker) is left alone.
        static Brutal.Numerics.float4x4? Matrix(string? text) => text != null && text.Split(' ', StringSplitOptions.RemoveEmptyEntries) is { Length: 16 } parts
            && parts.All(part => float.TryParse(part, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out _))
            ? GameAssetCatalog.Matrix(text) : null;
        static Brutal.Numerics.float4x4? WorldAttribute(AssetNode entity) => Matrix((string?)entity.Child("transform")?.Property("world"));
        Brutal.Numerics.float4x4? toInstance = WorldAttribute(newSource) is { } prefabWorld && WorldAttribute(instance) is { } instanceWorld
            && Brutal.Numerics.float4x4.Invert(prefabWorld, out var fromPrefab) ? fromPrefab * instanceWorld : null;
        AssetNode Placed(AssetNode clone)
        {
            if (toInstance is { } move)
                foreach (var world in clone.DescendantsAndSelf().Properties("world"))
                {
                    if (Matrix(world.Value) is not { } saved)
                        continue;
                    var m = saved * move;
                    world.Value = string.Join(' ', new[] { m.M11, m.M12, m.M13, m.M14, m.M21, m.M22, m.M23, m.M24, m.M31, m.M32, m.M33, m.M34, m.M41, m.M42, m.M43, m.M44 }
                        .Select(value => value.ToString("R", System.Globalization.CultureInfo.InvariantCulture)));
                }
            return clone;
        }
        bool Merge(AssetNode current, AssetNode old, AssetNode updated)
        {
            var changed = false;
            foreach (var name in old.Properties().Concat(updated.Properties()).Select(a => a.Name).Distinct()
                         .Where(name => !IgnoredPrefabAttribute(name) && name != "native" && !(current == instance && name == "name")))
            {
                var before = (string?)old.Property(name);
                var after = (string?)updated.Property(name);
                if (before == after)
                    continue;
                var value = (string?)current.Property(name);
                if (value != MapReference(before, sourceToInstance))
                    continue;
                current.SetProperty(name, MapReference(after, sourceToInstance));
                changed = true;
            }
            if (!old.HasChildren && !updated.HasChildren)
            {
                if (current.Value == old.Value && old.Value != updated.Value)
                {
                    current.Value = updated.Value;
                    changed = true;
                }
                return changed;
            }
            var oldChildren = old.Children().Where(e => !IsDerivedTransformComponent(e) && !(current == instance && e.Name == "transform")).ToArray();
            var newChildren = updated.Children().Where(e => !IsDerivedTransformComponent(e) && !(current == instance && e.Name == "transform")).ToArray();
            var used = new HashSet<AssetNode>();
            foreach (var oldChild in oldChildren)
            {
                var next = MatchSourceChild(oldChild, newChildren.Where(e => !used.Contains(e)));
                if (next != null)
                    used.Add(next);
                var child = MatchInstanceChild(current, oldChild);
                if (child == null)
                    continue;
                if (next == null)
                {
                    if (PrefabElementsEqual(child, oldChild, sourceToInstance))
                    {
                        child.Remove();
                        changed = true;
                    }
                }
                else
                    changed |= Merge(child, oldChild, next);
            }
            foreach (var added in newChildren.Where(e => !used.Contains(e)))
            {
                if (MatchInstanceChild(current, added) != null)
                    continue;
                current.Add(Placed(ClonePrefabNode(added, sourceToInstance)));
                changed = true;
            }
            return changed;
        }
        return Merge(instance, oldSource, newSource);
    }

    private static AssetNode? MatchSourceChild(AssetNode child, IEnumerable<AssetNode> candidates)
        => child.Name == "entity" ? candidates.FirstOrDefault(e => e.Name == "entity" && (string?)e.Property("id") == (string?)child.Property("id"))
            : MatchPrefabChild(child, candidates.Where(e => e.Name != "entity"));
    private static AssetNode? MatchInstanceChild(AssetNode parent, AssetNode source)
        => source.Name == "entity" ? parent.Children("entity").FirstOrDefault(e => (string?)e.Property("prefabSource") == (string?)source.Property("id")
            || source.Property("prefabSource") is { } linked && (string?)e.Property("prefabSource") == linked.Value)
            : MatchPrefabChild(source, parent.Children().Where(e => e.Name != "entity"));
    private static string? MapReference(string? value, Dictionary<string, string> sourceToInstance)
        => value != null && sourceToInstance.TryGetValue(value, out var mapped) ? mapped : value;
    private static AssetNode ClonePrefabNode(AssetNode source, Dictionary<string, string> sourceToInstance)
    {
        var clone = new AssetNode(source);
        foreach (var node in clone.DescendantsAndSelf())
        {
            if (node.Property("id") is { } id)
            {
                var sourceId = id.Value;
                if (!sourceToInstance.TryGetValue(sourceId, out var mapped))
                    sourceToInstance[sourceId] = mapped = Guid.NewGuid().ToString("N");
                id.Value = mapped;
                if (node.Name == "entity" && node.Property("prefabSource") == null)
                    node.SetProperty("prefabSource", sourceId);
            }
            node.Property(PrefabTemplateFieldMarker)?.Remove();
            if (node.Name == "entity")
                node.Property("activeInHierarchy")?.Remove();
            if (node.Name == "transform" && node.Property("world") == null)
                node.SetProperty("native", true);
        }
        foreach (var reference in clone.DescendantsAndSelf().Properties("ref"))
            reference.Value = MapReference(reference.Value, sourceToInstance)!;
        return clone;
    }
    private static bool PrefabElementsEqual(AssetNode current, AssetNode source, Dictionary<string, string> sourceToInstance)
    {
        foreach (var name in current.Properties().Concat(source.Properties()).Select(a => a.Name).Distinct()
                     .Where(name => !IgnoredPrefabAttribute(name) && name != "native"))
            if ((string?)current.Property(name) != MapReference((string?)source.Property(name), sourceToInstance))
                return false;
        if (!current.HasChildren && !source.HasChildren)
            return current.Value == source.Value;
        var sourceChildren = source.Children().Where(e => !IsDerivedTransformComponent(e)).ToArray();
        var currentChildren = current.Children().Where(e => !IsDerivedTransformComponent(e)).ToArray();
        if (sourceChildren.Length != currentChildren.Length)
            return false;
        return sourceChildren.All(child => MatchInstanceChild(current, child) is { } match && PrefabElementsEqual(match, child, sourceToInstance));
    }
}
