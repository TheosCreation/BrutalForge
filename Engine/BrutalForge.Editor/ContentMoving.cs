using BrutalForge.Runtime.Documents;
using BrutalForge.Runtime.Projects;
using BrutalForge.Runtime.Scenes;

namespace BrutalForge.Editor;

public sealed partial class EditorApp
{
    private int contentMoveDocumentsParsed;
    private void MoveContentAssets(ContentEntry[] selected, string destination)
    {
        foreach (var entry in selected) RequireWritable(ContentFullPath(entry));
        if (documentLoad != null || ContentAssetDeletionRunning)
            throw new InvalidOperationException("Wait for the current document or asset operation to finish first.");
        if (selected.Length == 0)
            return;
        var comparer = StringComparer.OrdinalIgnoreCase;
        var assetRoot = Path.GetFullPath(project.AssetRoot).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        string Validate(string path, bool allowRoot = false)
        {
            var full = Path.GetFullPath(path);
            if (!(allowRoot && comparer.Equals(full, assetRoot)) && !full.StartsWith(assetRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Moving content must stay inside the project Assets folder.");
            return full;
        }
        var directory = Validate(Path.Combine(assetRoot, destination.Replace('/', Path.DirectorySeparatorChar)), true);
        if (!Directory.Exists(directory))
            throw new DirectoryNotFoundException("The destination folder does not exist: " + directory);
        var moves = new Dictionary<string, string>(comparer);
        var targets = new HashSet<string>(comparer);
        foreach (var entry in selected)
        {
            var source = Validate(ContentFullPath(entry));
            if (!File.Exists(source))
                throw new FileNotFoundException("Asset file was not found.", source);
            if (Path.GetFileName(source).Equals("assets.json", StringComparison.OrdinalIgnoreCase)
                || contentCatalogs.Values.Any(path => comparer.Equals(Path.GetFullPath(path), source)))
                throw new InvalidOperationException("Asset catalogs cannot be moved from the Content Browser.");
            if (moves.ContainsKey(source))
                continue;
            var target = Validate(Path.Combine(directory, Path.GetFileName(source)));
            if (!targets.Add(target))
                throw new IOException("The selected assets have the same destination filename.");
            if (!comparer.Equals(source, target) && (File.Exists(target) || Directory.Exists(target)))
                throw new IOException("An asset or folder with that name already exists in the destination folder.");
            moves.Add(source, target);
        }
        foreach (var source in moves.Where(pair => comparer.Equals(pair.Key, pair.Value)).Select(pair => pair.Key).ToArray())
            moves.Remove(source);
        if (moves.Count == 0)
            return;
        if (prefabWindows.Any(pair => moves.ContainsKey(Path.GetFullPath(pair.Key)) && !pair.Value.HasExited))
            throw new InvalidOperationException("Close the selected prefab windows before moving their files.");
        FlushContentAsset();
        if (document.Dirty)
            document.Save();
        string Mapped(string path) => moves.TryGetValue(Path.GetFullPath(path), out var target) ? target : path;
        var updates = new Dictionary<string, AssetDocumentUpdate>(comparer);
        AssetDocumentUpdate Load(string path)
        {
            path = Path.GetFullPath(path);
            if (!updates.TryGetValue(path, out var update))
            {
                update = new(path, File.ReadAllBytes(path), GameProject.ReadDocument(path));
                updates.Add(path, update);
            }
            return update;
        }
        contentMoveDocumentsParsed = 0;
        // Scan once, including native documents whose own location is changing.
        var paths = ReferenceDocumentPaths(document.Path, contentDocument?.Path).Concat(moves.Keys.Where(path => AssetDocument.IsSource(path) && IsReferenceDocument(path))).Distinct(comparer);
        foreach (var path in paths)
        {
            var original = File.ReadAllBytes(path);
            // Inspect native records without synchronizing every prefab/transform in the project.
            var text = System.Text.Encoding.UTF8.GetString(original);
            if (!moves.ContainsKey(Path.GetFullPath(path)) && !text.Contains("\\u", StringComparison.Ordinal)
                && !moves.Keys.Any(source => text.Contains(Path.GetFileName(source), StringComparison.OrdinalIgnoreCase)))
                continue;
            contentMoveDocumentsParsed++;
            var xml = AssetDocument.Read(path);
            var changed = false;
            void Rewrite(AssetNode node)
            {
                foreach (var attribute in node.DescendantsAndSelf().Properties())
                {
                    var value = attribute.Value;
                    string? replacement = null;
                    foreach (var move in moves)
                    {
                        replacement = RenamePathReference(value, attribute.Name, path, move.Key, move.Value, false);
                        if (replacement != null)
                            break;
                    }
                    // Owner-relative links need the new owner directory even when
                    // their target was not selected for this move.
                    if (moves.ContainsKey(Path.GetFullPath(path)) && attribute.Name is "path" or "ref" or "mesh" or "sprite" or "texture" or "prefabSource" or "asset" or "prefabPath" or "source" or "document" or "previewFont")
                    {
                        var normalized = value.Replace('/', Path.DirectorySeparatorChar).Replace('\\', Path.DirectorySeparatorChar);
                        if (!string.IsNullOrWhiteSpace(normalized) && !Path.IsPathFullyQualified(normalized))
                        {
                            try
                            {
                                var rooted = new[] { project.AssetRoot, project.Root }.Select(basis => Path.GetFullPath(Path.Combine(basis, normalized)));
                                var ownerTarget = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(path)!, normalized));
                                if (!rooted.Any(candidate => File.Exists(candidate) || Directory.Exists(candidate)) && (File.Exists(ownerTarget) || Directory.Exists(ownerTarget)))
                                {
                                    var relative = Path.GetRelativePath(Path.GetDirectoryName(Mapped(path))!, Mapped(ownerTarget));
                                    replacement = value.Contains('\\') ? relative.Replace('/', '\\') : relative.Replace('\\', '/');
                                }
                            }
                            catch (ArgumentException) { }
                        }
                    }
                    if (replacement == null || replacement == value)
                        continue;
                    attribute.Value = replacement;
                    changed = true;
                }
                foreach (var defaults in node.Descendants("prefab-defaults"))
                {
                    var baseline = AssetNode.Parse(defaults.Value);
                    Rewrite(baseline);
                    var value = baseline.ToJson();
                    if (value == defaults.Value)
                        continue;
                    defaults.Value = value;
                    changed = true;
                }
            }
            Rewrite(xml);
            if (changed)
                updates.Add(path, new(path, original, xml));
        }
        // A physical file may contain several catalog assets. Keep every row and ID.
        foreach (var entry in contentEntries.Concat(selected).DistinctBy(entry => entry.Id ?? entry.Path, StringComparer.Ordinal))
        {
            if (!moves.TryGetValue(Path.GetFullPath(ContentFullPath(entry)), out var target))
                continue;
            if (entry.Id is not { Length: > 0 } id)
            {
                if (entry.Source.Length > 0)
                    throw new InvalidDataException("An imported asset is missing its catalog ID: " + entry.Path);
                continue;
            }
            if (!contentCatalogs.TryGetValue(id, out var catalogPath))
                throw new InvalidDataException("The asset is missing its catalog reference: " + id);
            var records = Load(catalogPath).Xml.Children("asset").Where(asset => (string?)asset.Property("id") == id).ToArray();
            if (records.Length == 0)
                throw new InvalidDataException("The asset catalog entry was not found: " + id);
            foreach (var record in records)
                record.SetProperty("path", Path.GetRelativePath(assetRoot, target).Replace('\\', '/'));
        }
        var completed = new List<KeyValuePair<string, string>>();
        var attempted = new List<AssetDocumentUpdate>();
        try
        {
            foreach (var move in moves)
            {
                File.Move(move.Key, move.Value);
                completed.Add(move);
            }
            foreach (var update in updates.Values)
            {
                attempted.Add(update);
                SaveContentXml(Mapped(update.Path), update.Xml);
            }
        }
        catch (Exception error)
        {
            var failures = new List<Exception>();
            foreach (var update in attempted.AsEnumerable().Reverse())
                try
                {
                    var path = Mapped(update.Path);
                    if (!File.Exists(path) || !File.ReadAllBytes(path).SequenceEqual(update.Original))
                        SaveBytesAtomically(path, update.Original);
                }
                catch (Exception rollback) { failures.Add(rollback); }
            foreach (var move in completed.AsEnumerable().Reverse())
                try
                {
                    File.Move(move.Value, move.Key);
                }
                catch (Exception rollback) { failures.Add(rollback); }
            if (failures.Count > 0)
                throw new AggregateException("Moving content failed and some files could not be restored.", [error, .. failures]);
            throw;
        }
        var previousDocument = document.Path;
        var nextDocument = Mapped(previousDocument);
        if (!comparer.Equals(previousDocument, nextDocument))
            document.Relocate(nextDocument);
        if (!comparer.Equals(previousDocument, nextDocument) || updates.ContainsKey(Path.GetFullPath(previousDocument)))
            document.Reload(SceneDocument.Load(document.Path));
        if (contentDocument is { } openContent && (moves.ContainsKey(Path.GetFullPath(openContent.Path)) || updates.ContainsKey(Path.GetFullPath(openContent.Path))))
        {
            contentDocument = new(Mapped(openContent.Path));
            contentFileStamp = File.GetLastWriteTimeUtc(contentDocument.Path);
            buffers.Clear();
        }
        if (customAssetJsonPath is { } customPath)
        {
            customAssetJsonPath = Mapped(customPath);
            if (moves.ContainsKey(Path.GetFullPath(customPath)) || updates.ContainsKey(Path.GetFullPath(customPath)))
            {
                customAssetJson.SetValue(File.ReadAllText(customAssetJsonPath).AsSpan());
                contentFileStamp = File.GetLastWriteTimeUtc(customAssetJsonPath);
            }
        }
        ContentEntry Relocated(ContentEntry entry) => moves.TryGetValue(Path.GetFullPath(ContentFullPath(entry)), out var target)
            ? entry with
            {
                Path = Path.GetRelativePath(assetRoot, target).Replace('\\', '/'),
                PackagePath = Path.GetRelativePath(assetRoot, target).Replace('\\', '/')
            } : entry;
        if (inspectedContent is { } inspected)
            inspectedContent = Relocated(inspected);
        string RelocatedSelection(string value)
        {
            var entry = contentEntries.FirstOrDefault(entry => (entry.Id ?? entry.Path) == value);
            return entry == null ? value : Relocated(entry).Id ?? Relocated(entry).Path;
        }
        if (contentSelection != null)
            contentSelection = RelocatedSelection(contentSelection);
        var selection = contentAssetSelection.Select(RelocatedSelection).ToArray();
        contentAssetSelection.Clear();
        contentAssetSelection.UnionWith(selection);
        if (contentAssetSelectionAnchor != null)
            contentAssetSelectionAnchor = RelocatedSelection(contentAssetSelectionAnchor);
        var expanded = expandedContentAssets.Select(RelocatedSelection).ToArray();
        var foldersToOpen = contentFoldersToOpen.ToArray();
        project = new(project.FilePath);
        RefreshContentIndex();
        expandedContentAssets.UnionWith(expanded);
        contentFoldersToOpen.UnionWith(foldersToOpen);
        contentThumbnails?.Refresh(viewport as Contracts.IAssetPreviewSource);
        viewportDirty = true;
        lastEdit = DateTime.UtcNow;
        Try(RefreshViewport);
        status = $"Moved {moves.Count} asset file(s).";
        AddConsoleMessage(status, ConsoleSeverity.Info);
    }
}
