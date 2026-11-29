using BrutalForge.Runtime.Documents;
using BrutalForge.Runtime.Projects;

namespace BrutalForge.Editor;

public sealed partial class EditorApp
{
    private sealed record ContentDeleteBatch(ContentEntry[] Assets, string[] Folders)
    {
        public int Count => Assets.Length + Folders.Length;
    }

    private string[] DeleteContentBatch(ContentDeleteBatch batch, ContentEntry[] entries, IReadOnlyDictionary<string, string> catalogs, string documentPath, bool forceDelete)
    {
        var comparison = StringComparison.OrdinalIgnoreCase;
        var comparer = StringComparer.OrdinalIgnoreCase;
        var assetRoot = Path.GetFullPath(project.AssetRoot).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        bool Inside(string path, string folder) => path.StartsWith(folder.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar, comparison);
        string Validate(string path)
        {
            var full = Path.GetFullPath(path);
            if (!Inside(full, assetRoot))
                throw new InvalidOperationException("Content must be inside the project Assets folder.");
            return full;
        }
        var folders = batch.Folders.Select(folder => Validate(Path.Combine(assetRoot, folder.Replace('/', Path.DirectorySeparatorChar)))).Distinct(comparer).ToArray();
        folders = folders.Where(folder => !folders.Any(parent => !parent.Equals(folder, comparison) && Inside(folder, parent))).ToArray();
        foreach (var folder in folders)
        if (!Directory.Exists(folder))
            throw new DirectoryNotFoundException("Content folder was not found: " + folder);
        bool InFolders(string path) => folders.Any(folder => path.Equals(folder, comparison) || Inside(path, folder));
        var assets = batch.Assets.Where(entry => !InFolders(Validate(ContentFullPath(entry)))).DistinctBy(entry => entry.Id ?? entry.Path, StringComparer.Ordinal).ToArray();
        var selected = assets.Concat(entries.Where(entry => InFolders(Path.GetFullPath(ContentFullPath(entry))))).DistinctBy(entry => entry.Id ?? entry.Path, StringComparer.Ordinal).ToArray();
        var ids = selected.Where(entry => entry.Id is { Length: > 0 }).Select(entry => entry.Id!).ToHashSet(StringComparer.Ordinal);
        var selectedPaths = assets.Select(entry => Validate(ContentFullPath(entry))).Concat(folders).Distinct(comparer).ToArray();
        foreach (var asset in assets)
        {
            var path = ContentFullPath(asset);
            if (!File.Exists(path))
                throw new FileNotFoundException("Asset file was not found.", path);
            if (Path.GetFileName(path).Equals("assets.json", comparison) || catalogs.Values.Any(catalog => Path.GetFullPath(catalog).Equals(path, comparison)))
                throw new InvalidOperationException("An asset catalog cannot be deleted from the Content Browser.");
        }
        bool SelectedPath(string path) => selectedPaths.Any(selectedPath => path.Equals(selectedPath, comparison) || Inside(path, selectedPath));
        foreach (var protectedPath in new[] { documentPath })
            if (SelectedPath(Path.GetFullPath(protectedPath)))
                throw new InvalidOperationException("Close the active scene or prefab before deleting its asset file.");
        if (!forceDelete && FindContentBatchReferences(batch, entries, documentPath).Length > 0)
            throw new InvalidOperationException("The selected content is still referenced. Choose Force Delete to leave those references unchanged.");

        var updates = new Dictionary<string, AssetDocumentUpdate>(comparer);
        if (PrepareSceneDeletion(SelectedPath) is { } sceneUpdate)
            updates.Add(sceneUpdate.Path, sceneUpdate);
        foreach (var entry in selected)
        {
            if (entry.Id is not { Length: > 0 } id)
            {
                if (entry.Source.Length > 0)
                    throw new InvalidDataException("An imported asset is missing its catalog ID: " + entry.Path);
                continue;
            }
            if (!catalogs.TryGetValue(id, out var catalogPath))
                throw new InvalidDataException("The asset is missing its catalog reference: " + id);
            catalogPath = Validate(catalogPath);
            if (InFolders(catalogPath))
                continue;
            if (!updates.TryGetValue(catalogPath, out var update))
            {
                update = new(catalogPath, File.ReadAllBytes(catalogPath), GameProject.ReadDocument(catalogPath));
                updates.Add(catalogPath, update);
            }
            var records = update.Xml.Children("asset").Where(asset => (string?)asset.Property("id") == id).ToArray();
            if (records.Length == 0)
                throw new InvalidDataException("The asset catalog entry was not found: " + id);
            foreach (var record in records)
                record.Remove();
        }
        var moves = new List<string>(folders);
        foreach (var asset in assets)
        {
            var path = Validate(ContentFullPath(asset));
            var shared = entries.Any(entry => !ids.Contains(entry.Id ?? "") && entry != asset && ContentFullPath(entry).Equals(path, comparison));
            if (!shared)
                moves.Add(path);
        }
        foreach (var entry in selected.Where(entry => entry.Id is { Length: > 0 } && customAssetTypes.TryGet(entry.Type, out _)))
        {
            var source = Validate(CustomAssetTypes.SourceDirectory(assetRoot, entry.Id!));
            if (Directory.Exists(source))
                moves.Add(source);
        }
        foreach (var path in moves.Where(path => AssetDocument.IsSource(path) && File.Exists(path)).ToArray())
        {
            var cache = AssetDocument.CachePath(path);
            if (File.Exists(cache)) moves.Add(cache);
        }
        var candidates = moves.Distinct(comparer).ToArray();
        var roots = candidates.Where(path => !candidates.Any(parent => !parent.Equals(path, comparison) && Inside(path, parent))).ToArray();
        foreach (var path in roots)
        {
            if (!Directory.Exists(path) && !File.Exists(path))
                throw new FileNotFoundException("Content to delete was not found.", path);
            if (new[] { documentPath }.Any(protectedPath => Path.GetFullPath(protectedPath).Equals(path, comparison) || Inside(Path.GetFullPath(protectedPath), path)))
                throw new InvalidOperationException("A selected directory contains an active document or project scene.");
        }
        var stagingRoot = Path.GetFullPath(Path.Combine(project.Root, ".build", "ContentDelete"));
        var staging = Path.GetFullPath(Path.Combine(stagingRoot, Guid.NewGuid().ToString("N")));
        void Cleanup()
        {
            if (!Inside(staging, stagingRoot))
                throw new InvalidOperationException("Deletion staging path leaves its build directory.");
            if (Directory.Exists(staging))
                Directory.Delete(staging, true);
        }
        var staged = new List<(string Source, string Target, bool Directory)>();
        var attempted = new List<AssetDocumentUpdate>();
        try
        {
            Directory.CreateDirectory(staging);
            foreach (var path in roots)
            {
                var target = Path.Combine(staging, staged.Count.ToString(System.Globalization.CultureInfo.InvariantCulture));
                var directory = Directory.Exists(path);
                if (directory)
                    Directory.Move(path, target);
                else
                    File.Move(path, target);
                staged.Add((path, target, directory));
            }
            foreach (var update in updates.Values)
            {
                attempted.Add(update);
                SaveContentXml(update.Path, update.Xml);
            }
        }
        catch (Exception error)
        {
            var rollbackErrors = new List<Exception>();
            foreach (var update in attempted.AsEnumerable().Reverse())
                try
                {
                    SaveBytesAtomically(update.Path, update.Original);
                }
                catch (Exception rollback) { rollbackErrors.Add(rollback); }
            foreach (var move in staged.AsEnumerable().Reverse())
                try
                {
                    if (move.Directory)
                        Directory.Move(move.Target, move.Source);
                    else
                        File.Move(move.Target, move.Source);
                }
                catch (Exception rollback) { rollbackErrors.Add(rollback); }
            if (rollbackErrors.Count > 0)
                throw new AggregateException("Content deletion failed and could not be completely restored; staged files remain at " + staging, [error, .. rollbackErrors]);
            Cleanup();
            throw;
        }
        // The transaction has committed. A locked staging file can be removed on a later cleanup.
        try
        {
            Cleanup();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        return selectedPaths;
    }
}
