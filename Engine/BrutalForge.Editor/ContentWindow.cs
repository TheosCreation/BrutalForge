using BrutalForge.Runtime.Projects;
using BrutalForge.Runtime.Assets;
using BrutalForge.Runtime.Scenes;
using BrutalForge.Runtime.Text;
using BrutalForge.Runtime.Threading;
using BrutalForge.Editor.Contracts;
using Brutal.GlfwApi;
using Brutal.ImGuiApi;
using Brutal.Numerics;
using Brutal.Strings;
using BrutalForge.Runtime.Documents;
using BrutalForge.Import;

namespace BrutalForge.Editor;

public sealed partial class EditorApp
{
    private sealed class NaturalContentComparer : IComparer<string>
    {
        public int Compare(string? left, string? right)
        {
            if (ReferenceEquals(left, right))
                return 0;
            if (left is null)
                return -1;
            if (right is null)
                return 1;
            var a = 0;
            var b = 0;
            while (a < left.Length && b < right.Length)
            {
                if (char.IsAsciiDigit(left[a]) && char.IsAsciiDigit(right[b]))
                {
                    var endA = a;
                    var endB = b;
                    while (endA < left.Length && char.IsAsciiDigit(left[endA]))
                        endA++;
                    while (endB < right.Length && char.IsAsciiDigit(right[endB]))
                        endB++;
                    var significantA = a;
                    var significantB = b;
                    while (significantA < endA && left[significantA] == '0')
                        significantA++;
                    while (significantB < endB && right[significantB] == '0')
                        significantB++;
                    var lengthA = endA - significantA;
                    var lengthB = endB - significantB;
                    if (lengthA != lengthB)
                        return lengthA.CompareTo(lengthB);
                    for (var i = 0; i < lengthA; i++)
                    if (left[significantA + i] != right[significantB + i])
                        return left[significantA + i].CompareTo(right[significantB + i]);
                    a = endA;
                    b = endB;
                    continue;
                }
                var comparison = char.ToUpperInvariant(left[a]).CompareTo(char.ToUpperInvariant(right[b]));
                if (comparison != 0)
                    return comparison;
                a++;
                b++;
            }
            var remaining = (left.Length - a).CompareTo(right.Length - b);
            return remaining != 0 ? remaining : StringComparer.OrdinalIgnoreCase.Compare(left, right);
        }
    }
    private static readonly IComparer<string> ContentNameComparer = new NaturalContentComparer();
    private sealed class ContentFolder(string path, string name)
    {
        public string Path { get; } = path;
        public string Name { get; } = name;
        public SortedDictionary<string, ContentFolder> Folders { get; } = new(ContentNameComparer);
        public List<ContentEntry> Files { get; } = [];
    }
    private sealed record ContentEntry(string Path, string Name, string Type, string? Id, string Source, string PackagePath)
    {
        public string[] RootComponentTypes { get; set; } = [];
        /// <summary>The normalized shader of a material asset, for <c>shader:</c> searches.</summary>
        public string? Shader { get; set; }
    }
    private sealed record ContentIndex(ContentFolder Root, List<ContentEntry> Entries, Dictionary<string, ContentEntry> References, Dictionary<string, string> Catalogs, HashSet<string> MainAssets, CustomAssetTypes CustomTypes, Dictionary<string, ContentEntry[]> SubAssets)
    {
        public MaterialShaderCatalog.Choice[] Shaders { get; init; } = [];
    }
    private sealed record CatalogDocumentCache(long Length, DateTime LastWriteUtc, AssetNode Document);
    private sealed record SharedContentIndex(List<ContentEntry> Entries, Dictionary<string, ContentEntry> References,
        Dictionary<string, string> Catalogs, HashSet<string> MainAssets, Dictionary<string, ContentEntry[]> SubAssets,
        MaterialShaderCatalog.Choice[] Shaders);
    private sealed record PrefabIndexCache(long Length, DateTime LastWriteUtc, bool IsPrefab, string[] ObjectIds, string[] RootComponentTypes);
    private sealed record DirectorySnapshotCache(DateTime LastWriteUtc, string[] Directories, string[] Files);
    private readonly object contentIndexCacheGate = new();
    private readonly Dictionary<string, CatalogDocumentCache> catalogDocumentCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, PrefabIndexCache> prefabIndexCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, (long Length, DateTime LastWriteUtc, string Shader)> materialShaderCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, DirectorySnapshotCache> directorySnapshotCache = new(StringComparer.OrdinalIgnoreCase);
    private CustomAssetTypes customAssetTypes = null!;
    private ContentFolder contentRoot = new("", "Assets");
    private readonly List<ContentEntry> contentEntries = [];
    private readonly Dictionary<string, ContentEntry> contentReferences = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> contentCatalogs = new(StringComparer.Ordinal);
    private readonly ImInputString contentSearch = new(512);
    private readonly HashSet<string> contentFoldersToOpen = new(StringComparer.OrdinalIgnoreCase);
    private bool contentFoldersExpandedInNarrow;
    private readonly HashSet<string> contentAssetSelection = new(StringComparer.Ordinal);
    private string contentFolder = "";
    private string? contentSelection;
    private string? contentAssetSelectionAnchor;
    private string? deleteContentFolder;
    private bool openDeleteContentFolder;
    private string createContentFolderParent = "";
    private readonly ImInputString createContentFolderName = new(256);
    private string? createContentFolderError;
    private bool openCreateContentFolder;
    private bool contentIndexAttempted, contentIndexReady, contentIndexHasSnapshot, contentIndexRefreshRequested, contentIndexForceRefreshRequested;
    private Task<ContentIndex>? contentIndexTask;
    private string? contentIndexError;
    private readonly HashSet<string> contentMainAssets = new(StringComparer.Ordinal);
    private readonly Dictionary<string, ContentEntry[]> contentSubAssets = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> expandedContentAssets = new(StringComparer.OrdinalIgnoreCase);
    private sealed record PendingFileDrop(string[] Paths, float2 CursorPosition);
    internal sealed record FolderDropTarget(string Path, float2 Min, float2 Max);
    private readonly Queue<PendingFileDrop> pendingDroppedFiles = [];
    private readonly List<FolderDropTarget> contentFolderDropTargets = [];
    private (float2 Min, float2 Max)? contentDropBounds;

    private void QueueDroppedFiles(GlfwWindow droppedWindow, int count, string[] paths)
    {
        if (count <= 0 || paths.Length == 0)
            return;
        var cursor = droppedWindow.CursorPos;
        pendingDroppedFiles.Enqueue(new(paths.Take(Math.Min(count, paths.Length)).ToArray(), new((float)cursor.X, (float)cursor.Y)));
    }

    private void ProcessDroppedFiles()
    {
        while (pendingDroppedFiles.TryDequeue(out var drop))
        {
            var cursor = ImGui.GetMainViewport().Pos + drop.CursorPosition;
            if (contentDropBounds is not { } bounds || cursor.X < bounds.Min.X || cursor.Y < bounds.Min.Y || cursor.X > bounds.Max.X || cursor.Y > bounds.Max.Y)
            {
                status = "Drop files inside the Content Browser to import them.";
                continue;
            }
            var destination = ResolveDroppedFileDestination(cursor, contentFolder, contentFolderDropTargets);
            Try(() => ImportDroppedFiles(drop.Paths, destination));
        }
    }

    internal static string ResolveDroppedFileDestination(float2 position, string currentFolder, IReadOnlyList<FolderDropTarget> targets)
    {
        foreach (var target in targets)
            if (position.X >= target.Min.X && position.Y >= target.Min.Y && position.X <= target.Max.X && position.Y <= target.Max.Y)
                return target.Path;
        return currentFolder;
    }

    private void ImportDroppedFiles(string[] paths, string destination)
    {
        RequireWritable(Path.Combine(project.AssetRoot, destination, ".import"));
        if (ContentAssetDeletionRunning)
            throw new InvalidOperationException("Wait for asset deletion to finish before importing files.");
        if (!contentIndexReady)
            throw new InvalidOperationException("Wait for the Content Browser to finish indexing before importing files.");
        var assetRoot = Path.GetFullPath(project.AssetRoot);
        var destinationDirectory = Path.GetFullPath(Path.Combine(assetRoot, destination.Replace('/', Path.DirectorySeparatorChar)));
        var rootPrefix = assetRoot.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
        if (!destinationDirectory.Equals(assetRoot, StringComparison.OrdinalIgnoreCase) && !destinationDirectory.StartsWith(rootPrefix, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("The import destination must be inside the project Assets folder.");
        if (!Directory.Exists(destinationDirectory))
            throw new DirectoryNotFoundException("The destination Content Browser folder no longer exists.");

        var imports = new List<(string Source, string Target)>();
        var skipped = new List<string>();
        var targets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var customImports = new Dictionary<CustomAssetType, List<string>>();
        var customSources = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var path in paths)
        {
            var extension = Path.GetExtension(path);
            var matches = customAssetTypes.All.Where(type => type.Import?.Extensions.Contains(extension, StringComparer.OrdinalIgnoreCase) == true).ToArray();
            if (matches.Length > 1)
                throw new InvalidDataException("More than one custom asset type accepts " + extension + ": " + string.Join(", ", matches.Select(type => type.DisplayName)));
            if (matches.Length == 1 && File.Exists(path))
            {
                var type = matches[0];
                if (!customImports.TryGetValue(type, out var sources))
                    customImports[type] = sources = [];
                sources.Add(path);
                customSources.Add(Path.GetFullPath(path));
            }
        }
        foreach (var path in paths)
        {
            if (customSources.Contains(Path.GetFullPath(path)))
                continue;
            if (!File.Exists(path))
            {
                skipped.Add(Path.GetFileName(path));
                continue;
            }
            var type = ContentType(Path.GetExtension(path));
            if (type is not ("Texture" or "Model" or "Audio" or "Material" or "Shader" or "TTF" or "OTF"))
            {
                skipped.Add(Path.GetFileName(path));
                continue;
            }
            var source = Path.GetFullPath(path);
            var target = Path.Combine(destinationDirectory, Path.GetFileName(source));
            if (string.Equals(source, target, StringComparison.OrdinalIgnoreCase))
            {
                skipped.Add(Path.GetFileName(path) + " (already in this folder)");
                continue;
            }
            if (File.Exists(target) || Directory.Exists(target) || !targets.Add(target))
                throw new IOException("An asset with the name '" + Path.GetFileName(source) + "' already exists in the destination folder.");
            imports.Add((source, target));
        }
        if (imports.Count == 0 && customImports.Count == 0)
        {
            status = skipped.Count == 0 ? "No files were dropped." : "No supported files were imported. Supported types include textures, models, audio, fonts, materials, and shaders.";
            AddConsoleMessage(status, ConsoleSeverity.Warning);
            return;
        }
        FlushContentAsset();
        var copied = new List<string>();
        string? importedAssetPath = null;
        var catalogPath = GameAssetCatalog.CatalogFilePath(assetRoot);
        var catalogExisted = File.Exists(catalogPath);
        var originalCatalog = customImports.Count > 0 && catalogExisted ? File.ReadAllBytes(catalogPath) : null;
        var catalogWritten = false;
        try
        {
            foreach (var (source, target) in imports)
            {
                File.Copy(source, target);
                copied.Add(target);
                importedAssetPath = target;
            }
            // Files the game loads by id (audio clips) join the catalog, so they can be assigned to typed fields.
            var catalogued = imports.Select(import => (Path: import.Target, Type: CatalogTypeForImport(ContentType(Path.GetExtension(import.Target)))))
                .Where(import => import.Type != null)
                .Select(import => (import.Path, import.Type!, Guid.NewGuid().ToString("N"), Path.GetFileNameWithoutExtension(import.Path))).ToArray();
            if (catalogued.Length > 0)
            {
                if (originalCatalog == null && catalogExisted)
                    originalCatalog = File.ReadAllBytes(catalogPath);
                RegisterCatalogAssets(catalogued);
                catalogWritten = true;
            }
            foreach (var (type, sources) in customImports)
            {
                var groups = type.Import!.MultipleFiles ? new[] { sources.ToArray() } : sources.Select(source => new[] { source }).ToArray();
                foreach (var group in groups)
                {
                    var imported = ImportCustomAsset(type, group, destination);
                    copied.AddRange(imported);
                    importedAssetPath = imported.Last();
                    catalogWritten = true;
                }
            }
        }
        catch (Exception error)
        {
            var rollbackErrors = new List<Exception>();
            foreach (var path in copied)
                try
                {
                    if (File.Exists(path))
                        File.Delete(path);
                }
                catch (Exception rollbackError) { rollbackErrors.Add(rollbackError); }
            foreach (var directory in copied.Select(Path.GetDirectoryName).Where(path => path?.Contains(".custom-asset-sources", StringComparison.OrdinalIgnoreCase) == true)
                .Distinct(StringComparer.OrdinalIgnoreCase))
                try
                {
                    if (Directory.Exists(directory) && !Directory.EnumerateFileSystemEntries(directory).Any())
                        Directory.Delete(directory);
                }
                catch (Exception rollbackError) { rollbackErrors.Add(rollbackError); }
            if (catalogWritten)
                try
                {
                    if (catalogExisted)
                        SaveBytesAtomically(catalogPath, originalCatalog!);
                    else if (File.Exists(catalogPath))
                        File.Delete(catalogPath);
                }
                catch (Exception rollbackError) { rollbackErrors.Add(rollbackError); }
            if (rollbackErrors.Count > 0)
                throw new AggregateException("File import failed and some copied files could not be removed.", [error, .. rollbackErrors]);
            throw;
        }
        contentSearch.SetValue(ReadOnlySpan<char>.Empty);
        if (importedAssetPath != null)
            pendingContentReveal = Path.GetRelativePath(assetRoot, importedAssetPath).Replace('\\', '/');
        RefreshContentIndex();
        contentThumbnails?.Refresh(viewport as IAssetPreviewSource);
        var customCount = customImports.Sum(pair => pair.Value.Count);
        status = $"Imported {imports.Count + customCount} file(s) into {(destination.Length == 0 ? "Assets" : "Assets/" + destination)}.";
        if (skipped.Count > 0)
            status += $" Skipped {skipped.Count} unsupported or already-present file(s).";
        AddConsoleMessage(status, skipped.Count > 0 ? ConsoleSeverity.Warning : ConsoleSeverity.Info);
    }

    private void CreateCustomAsset(CustomAssetType type)
    {
        if (ContentAssetDeletionRunning)
            throw new InvalidOperationException("Wait for asset deletion to finish before creating assets.");
        if (!type.CanCreate)
            throw new InvalidOperationException("This custom asset type cannot be created in the Content Browser.");
        var directory = Path.GetFullPath(Path.Combine(project.AssetRoot, contentFolder.Replace('/', Path.DirectorySeparatorChar)));
        var root = Path.GetFullPath(project.AssetRoot).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        if (!directory.StartsWith(root, StringComparison.OrdinalIgnoreCase) || !Directory.Exists(directory))
            throw new InvalidOperationException("The current Content Browser folder no longer exists.");
        var name = SafeCustomAssetName(type.DisplayName);
        var fileName = name + ".json";
        var suffix = 1;
        while (File.Exists(Path.Combine(directory, fileName)) || Directory.Exists(Path.Combine(directory, fileName)))
            fileName = name + " " + suffix++ + ".json";
        var path = Path.Combine(directory, fileName);
        var id = Guid.NewGuid().ToString("N");
        var catalogPath = GameAssetCatalog.CatalogFilePath(project.AssetRoot);
        var catalog = File.Exists(catalogPath) ? GameProject.ReadDocument(catalogPath) : new AssetNode("assets", new AssetProperty("version", 1));
        if (catalog.Name != "assets" || (int?)catalog.Property("version") != 1)
            throw new InvalidDataException("The project asset catalog has an unsupported format.");
        var assetName = Path.GetFileNameWithoutExtension(path);
        catalog.Add(new AssetNode("asset", new AssetProperty("id", id), new AssetProperty("name", assetName), new AssetProperty("type", type.Id),
            new AssetProperty("path", Path.GetRelativePath(project.AssetRoot, path).Replace('\\', '/'))));
        FlushContentAsset();
        WriteCustomAssetFile(path, CustomAssetTypes.CreateInstance(type, assetName));
        try
        {
            SaveContentXml(catalogPath, catalog);
        }
        catch { File.Delete(path); throw; }
        RefreshContentIndex();
        contentThumbnails?.Refresh(viewport as IAssetPreviewSource);
        status = "Created " + assetName + " (" + type.DisplayName + ").";
    }

    private static string SafeCustomAssetName(string name)
    {
        var invalid = Path.GetInvalidFileNameChars().ToHashSet();
        var safe = new string(name.Select(character => invalid.Contains(character) || character is '/' or '\\' ? '_' : character).ToArray()).Trim().Trim('.');
        return safe.Length == 0 ? "Custom Asset" : safe;
    }

    private IReadOnlyList<string> ImportCustomAsset(CustomAssetType type, string[] sourcePaths, string destination)
    {
        if (type.Import == null || sourcePaths.Length == 0)
            throw new InvalidOperationException("The custom asset type does not accept imported files.");
        var assetRoot = Path.GetFullPath(project.AssetRoot);
        var destinationDirectory = Path.GetFullPath(Path.Combine(assetRoot, destination.Replace('/', Path.DirectorySeparatorChar)));
        var rootPrefix = assetRoot.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
        if (!destinationDirectory.StartsWith(rootPrefix, StringComparison.OrdinalIgnoreCase) || !Directory.Exists(destinationDirectory))
            throw new InvalidOperationException("The import destination must be inside the project Assets folder.");
        var sources = sourcePaths.Select(path => Path.GetFullPath(path)).ToArray();
        if (sources.Any(path => !File.Exists(path) || !type.Import.Extensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase)))
            throw new InvalidDataException("One or more files do not match the custom asset type's import extensions.");
        if (!type.Import.MultipleFiles && sources.Length != 1)
            throw new InvalidDataException("This custom asset type imports one file per asset.");
        var names = sources.Select(path => Path.GetFileName(path) ?? throw new InvalidDataException("An imported file has no file name.")).ToArray();
        if (names.Distinct(StringComparer.OrdinalIgnoreCase).Count() != names.Length)
            throw new IOException("Imported files must have unique file names to preserve their source references.");
        var baseName = SafeCustomAssetName(Path.GetFileNameWithoutExtension(names[0]) ?? "");
        if (baseName == "Custom Asset")
            baseName = SafeCustomAssetName(type.DisplayName) + " Import";
        var target = Path.Combine(destinationDirectory, baseName + ".json");
        var suffix = 1;
        while (File.Exists(target) || Directory.Exists(target))
            target = Path.Combine(destinationDirectory, baseName + " " + suffix++ + ".json");
        var id = Guid.NewGuid().ToString("N");
        var sourceDirectory = CustomAssetTypes.SourceDirectory(assetRoot, id);
        if (Directory.Exists(sourceDirectory) || File.Exists(sourceDirectory))
            throw new IOException("A custom asset source directory already exists for this ID.");
        var sourceNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var name in names)
        if (!sourceNames.Add(name))
            throw new IOException("Imported files must have unique file names.");
        var copied = new List<string>();
        var targetRelative = Path.GetRelativePath(assetRoot, target).Replace('\\', '/');
        var sourceReferences = new List<string>();
        for (var i = 0; i < sources.Length; i++)
        {
            var copiedSource = Path.Combine(sourceDirectory, names[i]);
            sourceReferences.Add(Path.GetRelativePath(project.Root, copiedSource).Replace('\\', '/'));
        }

        var json = CustomAssetTypes.ImportedInstance(type, baseName, sourceReferences);
        var catalogPath = GameAssetCatalog.CatalogFilePath(assetRoot);
        var catalog = File.Exists(catalogPath) ? GameProject.ReadDocument(catalogPath) : new AssetNode("assets", new AssetProperty("version", 1));
        if (catalog.Name != "assets" || (int?)catalog.Property("version") != 1)
            throw new InvalidDataException("The project asset catalog has an unsupported format.");
        catalog.Add(new AssetNode("asset", new AssetProperty("id", id), new AssetProperty("name", baseName), new AssetProperty("type", type.Id), new AssetProperty("path", targetRelative)));
        FlushContentAsset();
        try
        {
            Directory.CreateDirectory(sourceDirectory);
            for (var i = 0; i < sources.Length; i++)
            {
                var copiedSource = Path.Combine(sourceDirectory, names[i]);
                File.Copy(sources[i], copiedSource);
                copied.Add(copiedSource);
            }
            WriteCustomAssetFile(target, json);
            copied.Add(target);
            SaveContentXml(catalogPath, catalog);
            return copied;
        }
        catch
        {
            foreach (var file in copied)
            if (File.Exists(file))
                File.Delete(file);
            if (Directory.Exists(sourceDirectory) && !Directory.EnumerateFileSystemEntries(sourceDirectory).Any())
                Directory.Delete(sourceDirectory);
            throw;
        }
    }

    private void PickCustomAssetImport(CustomAssetType type)
    {
        if (type.Import == null)
            return;
        dialogs ??= new AssetDialogs();
        var path = dialogs.PickCustomAssetFile(project.AssetRoot, type.DisplayName + " source", type.Import.Extensions);
        if (path == null)
            return;
        var imported = ImportCustomAsset(type, [path], contentFolder);
        contentSearch.SetValue(ReadOnlySpan<char>.Empty);
        pendingContentReveal = Path.GetRelativePath(project.AssetRoot, imported.Last()).Replace('\\', '/');
        RefreshContentIndex();
        contentThumbnails?.Refresh(viewport as IAssetPreviewSource);
        status = $"Imported {Path.GetFileName(path)} as {type.DisplayName}.";
        AddConsoleMessage(status, ConsoleSeverity.Info);
    }

    private static void WriteCustomAssetFile(string path, byte[] bytes)
    {
        using (var parsed = System.Text.Json.JsonDocument.Parse(bytes, new System.Text.Json.JsonDocumentOptions { MaxDepth = 256 }))
        {
            if (parsed.RootElement.ValueKind != System.Text.Json.JsonValueKind.Object
                || !parsed.RootElement.TryGetProperty("format"u8, out var format) || format.ValueKind != System.Text.Json.JsonValueKind.String
                || format.GetString() != "brutalforge.custom-asset")
                throw new InvalidDataException("Custom asset JSON has an invalid format.");
        }
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllBytes(temporary, bytes);
            File.Move(temporary, path, true);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }

    private void EnsureContentIndex()
    {
        if (contentIndexTask?.IsCompleted == true)
        {
            var task = contentIndexTask;
            contentIndexTask = null;
            try
            {
                var index = task.GetAwaiter().GetResult();
                contentRoot = index.Root;
                contentEntries.Clear();
                contentEntries.AddRange(index.Entries);
                contentReferences.Clear();
                foreach (var pair in index.References)
                    contentReferences.Add(pair.Key, pair.Value);
                contentCatalogs.Clear();
                foreach (var pair in index.Catalogs)
                    contentCatalogs.Add(pair.Key, pair.Value);
                contentSubAssets.Clear();
                foreach (var pair in index.SubAssets)
                    contentSubAssets.Add(pair.Key, pair.Value);
                contentMainAssets.Clear();
                contentMainAssets.UnionWith(index.MainAssets);
                customAssetTypes = index.CustomTypes;
                contentIndexReady = true;
                contentIndexHasSnapshot = true;
                contentIndexError = null;
                materialShaderChoices = index.Shaders;
                if (!prefabMode)
                {
                    MainEditorContentSession.PublishSnapshot(System.Text.Json.JsonSerializer.Serialize(
                        new SharedContentIndex(index.Entries, index.References, index.Catalogs, index.MainAssets, index.SubAssets, index.Shaders)));
                }
                prefabAssetsBySourceId.Clear();
                prefabAssetsByGuid.Clear();
                prefabSourceIdsScanned.Clear();
                referenceNamesLoaded = false;
                referenceNames.Clear();
                expandedContentAssets.RemoveWhere(reference => !contentReferences.ContainsKey(reference));
                contentAssetSelection.RemoveWhere(reference => !contentReferences.ContainsKey(reference));
                if (contentAssetSelectionAnchor is { } anchor && !contentReferences.ContainsKey(anchor))
                    contentAssetSelectionAnchor = null;
                if (contentSelection != null && !contentReferences.ContainsKey(contentSelection))
                {
                    contentSelection = null;
                    contentAssetSelectionAnchor = null;
                }
                if (!contentIndexRefreshRequested)
                {
                    if (pendingContentReveal is { } reference)
                    {
                        pendingContentReveal = null;
                        if (FindContentReference(reference) is { } entry)
                            RevealContentEntry(entry);
                        else
                            AddConsoleMessage("Asset could not be found in the Content Browser: " + reference, ConsoleSeverity.Warning);
                    }
                    if (pendingCreatedAssetInspection is { } created)
                    {
                        pendingCreatedAssetInspection = null;
                        if (FindContentReference(created) is { } entry)
                            SelectContentEntry(entry);
                    }
                }
            }
            catch (Exception error)
            {
                if (!contentIndexRefreshRequested)
                {
                    pendingContentReveal = null;
                    pendingCreatedAssetInspection = null;
                }
                contentIndexError = error.Message;
                AddConsoleMessage(error.ToString(), ConsoleSeverity.Error);
            }
        }
        if (contentIndexTask == null && contentIndexRefreshRequested)
        {
            StartContentIndex();
            return;
        }
        if (contentIndexAttempted)
            return;
        StartContentIndex();
    }
    private void StartContentIndex()
    {
        var force = contentIndexForceRefreshRequested;
        contentIndexRefreshRequested = false;
        contentIndexForceRefreshRequested = false;
        contentIndexAttempted = true;
        contentIndexReady = false;
        contentIndexError = null;
        contentIndexTask = BackgroundJobs.RunAsync(() => prefabMode && mainEditorContentChannel is { } channel
            ? ReadMainEditorContentIndex(channel) : BuildContentIndex(force),
            prefabMode && mainEditorContentChannel != null ? "Receive main editor asset index" : "Index project assets");
    }
    private ContentIndex ReadMainEditorContentIndex(string channel)
    {
        var shared = System.Text.Json.JsonSerializer.Deserialize<SharedContentIndex>(MainEditorContentSession.ReadSnapshot(channel))
            ?? throw new IOException("Main editor has not finished indexing assets.");
        return new(new ContentFolder("", "Assets"), shared.Entries, shared.References, shared.Catalogs,
            shared.MainAssets, CustomAssetTypes.Load(project.Root), shared.SubAssets) { Shaders = shared.Shaders };
    }
    private void RefreshContentIndex() => QueueContentIndexRefresh(false);
    private void RefreshContentIndexFully() => QueueContentIndexRefresh(true);
    private void QueueContentIndexRefresh(bool force)
    {
        stateAuthoringAssets = null;
        contentIndexRefreshRequested = true;
        contentIndexForceRefreshRequested |= force;
        contentIndexReady = false;
        if (contentIndexTask is { IsCompleted: false })
            return;
        EnsureContentIndex();
    }
    private void MoveContentAsset(ContentEntry entry, string destination)
    {
        MoveContentAssets([entry], destination);
    }
    private ContentEntry[] ContentAssetsForMove(ContentEntry context)
    {
        if (!IsContentAssetSelected(context))
            return [context];
        var selected = new HashSet<string>(contentAssetSelection, StringComparer.Ordinal);
        if (selected.Count == 0 && contentSelection != null)
            selected.Add(contentSelection);
        var entries = contentEntries.Where(entry => selected.Contains(entry.Id ?? entry.Path)).ToArray();
        return entries.Length > 0 ? entries : [context];
    }
    private void MoveContentAssetSelection(ContentEntry context, string destination) => MoveContentAssets(ContentAssetsForMove(context), destination);
    private string ContentAssetDragPayload(ContentEntry context) => string.Join('\n', ContentAssetsForMove(context).Select(entry => entry.Id ?? entry.Path));
    private ContentEntry[] ResolveContentAssetPayload(string payload)
    {
        var entries = new List<ContentEntry>();
        foreach (var reference in payload.Split('\n', StringSplitOptions.RemoveEmptyEntries).Distinct(StringComparer.Ordinal))
        {
            var entry = FindContentReference(reference);
            if (entry == null)
            {
                status = "A dropped asset is no longer available in the Content Browser.";
                return [];
            }
            entries.Add(entry);
        }
        if (entries.Count == 0)
            status = "The dropped asset payload was empty.";
        return entries.ToArray();
    }
    private const string ContentAssetPayload = "BRUTAL_CONTENT_ASSET";
    private bool contentAssetDragStarted;
    private bool contentTileHoveredOnPress;
    private unsafe void BeginContentDrag(ContentEntry entry)
    {
        if (!ImGui.BeginDragDropSource(ImGuiDragDropFlags.SourceAllowNullID | ImGuiDragDropFlags.SourceNoHoldToOpenOthers))
            return;
        contentAssetDragStarted = true;
        // Uncatalogued prefabs and audio get a catalog id first, so typed fields and scenes accept the drop.
        if (entry.Id == null && (IsPrefabAsset(entry) || CatalogTypeForImport(entry.Type) != null) && EnsurePrefabRegistered(entry) != null)
            entry = FindContentReference(entry.Path) ?? entry;
        var payload = ContentAssetDragPayload(entry);
        var multiple = payload.Contains('\n');
        activeCrossWindowPrefabDrag = multiple ? null : (entry.Id ?? EnsurePrefabRegistered(entry)) ?? entry.Path;
        if (multiple)
            contentAssetDropReference = null;
        try
        {
            using var scratch = Utf8.GetBytes(payload.AsSpan(), stackalloc byte[8192], out var bytes);
            fixed (byte* memory = bytes)
                ImGui.SetDragDropPayload(ContentAssetPayload, memory, (nuint)bytes.Length, ImGuiCond.None);
            ImGui.Text(U8.Get(multiple ? $"{payload.Count(c => c == '\n') + 1} assets" : entry.Name));
        }
        finally { ImGui.EndDragDropSource(); }
    }
    private ContentEntry? AcceptContentAssetPayload()
    {
        var entries = AcceptContentAssetsPayload();
        if (entries.Length == 1)
            return entries[0];
        if (entries.Length > 1)
            status = "Drop one asset to assign a reference or place a prefab.";
        return null;
    }
    private ContentEntry[] AcceptContentAssetsPayload()
    {
        if (!ImGui.BeginDragDropTarget())
            return [];
        try
        {
            var payload = ImGui.AcceptDragDropPayload(ContentAssetPayload, ImGuiDragDropFlags.None);
            if (payload.IsNull())
                return [];
            if (!payload.Delivery)
                return [];
            contentAssetDropDelivered = true;
            if (payload.Data == IntPtr.Zero || payload.DataSize <= 0)
            {
                status = "The dropped asset payload was empty.";
                return [];
            }
            var reference = Utf8.GetString((Brutal.Pointers.Ptr<byte>)payload.Data, payload.DataSize);
            if (reference == null)
            {
                status = "The dropped asset reference could not be read.";
                return [];
            }
            return ResolveContentAssetPayload(reference);
        }
        finally { ImGui.EndDragDropTarget(); }
    }
    private bool AcceptDraggedContentAsset(Action<string> write)
    {
        if (AcceptContentAssetPayload() is not { } entry)
            return false;
        write(entry.Id ?? entry.Path);
        return true;
    }
    private bool AcceptDraggedReference(Action<string> write, string? assetType = null)
    {
        if (!ImGui.BeginDragDropTarget())
            return false;
        try
        {
            if ((assetType == null || assetType == "Engine.GameObject") && !contentInspectorActive && play == null)
            {
                var objectPayload = ImGui.AcceptDragDropPayload(HierarchyPayload, ImGuiDragDropFlags.None);
                if (!objectPayload.IsNull())
                {
                    if (!objectPayload.Delivery)
                        return false;
                    if (objectPayload.Data == IntPtr.Zero || objectPayload.DataSize <= 0)
                    {
                        status = "The dropped object payload was empty.";
                        return true;
                    }
                    var parts = Utf8.GetString((Brutal.Pointers.Ptr<byte>)objectPayload.Data, objectPayload.DataSize).Split('\n');
                    if (parts == null || parts.Length < 2)
                    {
                        status = "The dropped object reference could not be read.";
                        return true;
                    }
                    if (!parts[0].Equals(document.Path, StringComparison.OrdinalIgnoreCase))
                    {
                        status = "Objects can only be assigned from the open scene.";
                        return true;
                    }
                    var ids = parts.Skip(1).ToArray();
                    var nodes = document.Scene.Entities.Where(e => ids.Contains((string?)e.Property("id"), StringComparer.Ordinal)).ToArray();
                    if (nodes.Length != ids.Distinct(StringComparer.Ordinal).Count())
                    {
                        status = "The dropped scene object is no longer available.";
                        return true;
                    }
                    if (ids.Length != 1)
                    {
                        status = "Drop one scene object to assign this reference.";
                        return true;
                    }
                    write(ids[0]);
                    return true;
                }
            }
            var payload = ImGui.AcceptDragDropPayload(ContentAssetPayload, ImGuiDragDropFlags.None);
            if (payload.IsNull() || !payload.Delivery)
                return false;
            contentAssetDropDelivered = true;
            if (payload.Data == IntPtr.Zero || payload.DataSize <= 0)
            {
                status = "The dropped asset payload was empty.";
                return false;
            }
            var reference = Utf8.GetString((Brutal.Pointers.Ptr<byte>)payload.Data, payload.DataSize);
            if (reference == null)
            {
                status = "The dropped asset reference could not be read.";
                return false;
            }
            var entries = ResolveContentAssetPayload(reference);
            if (entries.Length != 1)
            {
                if (entries.Length > 1)
                    status = "Drop one asset to assign this reference.";
                return true;
            }
            var entry = entries[0];
            if (!ReferenceTypeMatches(entry.Type, assetType))
            {
                status = "Choose a " + ComponentName(assetType!.Split('|')[0]) + " asset for this reference.";
                return true;
            }
            write(EnsureTextureReference(entry));
            return true;
        }
        finally { ImGui.EndDragDropTarget(); }
    }
    private bool AcceptDraggedPrefab(AssetNode? parent, Func<float3>? dropPosition = null)
    {
        if (AcceptContentAssetPayload() is not { } entry)
            return false;
        // Resolved only on an actual drop: the scene raycast can rebuild pick meshes after live geometry edits.
        float3? scenePosition = dropPosition?.Invoke();
        if (entry.Type == "Model")
        {
            Try(() => InstantiatePrefabAsset(ImportPlaceableModel(entry), parent, scenePosition));
            return true;
        }
        if (!IsPrefabAsset(entry))
        {
            status = "Only prefab or model assets can be placed in a scene.";
            return true;
        }
        Try(() => InstantiatePrefabAsset(entry, parent, scenePosition));
        return true;
    }
    private ContentEntry ImportPlaceableModel(ContentEntry source)
    {
        var sourcePath = ContentFullPath(source);
        var catalog = GameAssetCatalog.ForProject(project);
        var scale = Path.GetExtension(sourcePath).Equals(".fbx", StringComparison.OrdinalIgnoreCase)
            && SourceModelCatalog.IsSourceModel(catalog, sourcePath) ? .01f : 1f;
        var result = ModelImporter.Import(catalog, sourcePath, new ModelImportOptions(scale));
        if (!catalog.Assets.TryGetValue(result.PrefabId, out var prefab))
            throw new InvalidDataException("Imported model prefab is missing from the asset catalog: " + result.PrefabId);
        document.Scene.Materials = new PrimitiveMaterialLibrary(GameAssetCatalog.ForProject(project));
        RefreshContentIndex();
        contentThumbnails?.Refresh(viewport as IAssetPreviewSource);
        status = $"{(result.Cached ? "Loaded" : "Imported")} {source.Name}: {result.Meshes} mesh(es), {result.Bones} bone binding(s), {result.Animations} clip(s).";
        return new ContentEntry(prefab.Path, prefab.Name, prefab.Type, prefab.Id, prefab.Source, prefab.Path);
    }
    private bool AcceptDraggedContentFolder(string destination)
    {
        AcceptHierarchyPrefab(destination);
        var entries = AcceptContentAssetsPayload();
        if (entries.Length == 0)
            return false;
        Try(() => MoveContentAssets(entries, destination));
        return true;
    }
    private void RequestDeleteContentFolder(string path)
    {
        if (path.Length == 0)
            return;
        deleteContentFolder = path;
        openDeleteContentFolder = true;
    }
    private void DeleteContentFolder(string path)
    {
        if (ContentAssetDeletionRunning)
            throw new InvalidOperationException("Wait for asset deletion to finish before deleting folders.");
        FlushContentAsset();
        if (FindContentFolder(path) == null)
            throw new DirectoryNotFoundException("Content folder was not found: " + path);
        var entries = contentEntries.ToArray();
        foreach (var entry in entries.Where(entry => entry.Path.StartsWith(path + "/", StringComparison.OrdinalIgnoreCase)))
            RequireWritable(ContentFullPath(entry));
        DeleteContentBatch(new([], [path]), entries, contentCatalogs, document.Path, true);
        project = new(project.FilePath);
        if (contentDocument != null && contentDocument.Path.StartsWith(Path.GetFullPath(Path.Combine(project.AssetRoot, path)) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
        {
            contentDocument = null;
            inspectedContent = null;
            contentInspectorActive = false;
            buffers.Clear();
        }
        var parent = path.Contains('/') ? path[..path.LastIndexOf('/')] : "";
        RefreshContentIndex();
        SelectContentFolder(parent);
    }
    private void RequestCreateContentFolder(string? parent = null)
    {
        if (ContentAssetDeletionRunning)
            throw new InvalidOperationException("Wait for asset deletion to finish before creating folders.");
        createContentFolderParent = parent ?? contentFolder;
        createContentFolderName.SetValue(ReadOnlySpan<char>.Empty);
        createContentFolderError = null;
        openCreateContentFolder = true;
    }
    private void CreateContentFolder(string parent, string name)
    {
        if (ContentAssetDeletionRunning)
            throw new InvalidOperationException("Wait for asset deletion to finish before creating folders.");
        name = name.Trim();
        if (name.Length == 0 || name is "." or ".." || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0
            || name.Contains('/') || name.Contains('\\') || IgnoredContentFolder(name))
            throw new InvalidDataException("Enter a valid folder name. Hidden, bin, and obj folders are not shown in the Content Browser.");
        var assetRoot = Path.GetFullPath(project.AssetRoot);
        var parentPath = Path.GetFullPath(Path.Combine(assetRoot, parent.Replace('/', Path.DirectorySeparatorChar)));
        var rootPrefix = assetRoot.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
        if (!parentPath.Equals(assetRoot, StringComparison.OrdinalIgnoreCase) && !parentPath.StartsWith(rootPrefix, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("The destination folder must be inside the project Assets folder.");
        if (!Directory.Exists(parentPath))
            throw new DirectoryNotFoundException("The current Content Browser folder no longer exists.");
        var target = Path.Combine(parentPath, name);
        if (Directory.Exists(target) || File.Exists(target))
            throw new IOException("An asset or folder with that name already exists here.");
        FlushContentAsset();
        Directory.CreateDirectory(target);
        RefreshContentIndex();
        SelectContentFolder(parent);
    }
    private static void SaveContentXml(string path, AssetNode document)
    {
        BrutalForge.Runtime.Documents.AssetDocument.Save(path, document);
    }
    private void DrawDeleteContentFolderDialog()
    {
        if (openDeleteContentFolder)
        {
            ImGui.OpenPopup("Delete content folder"u8);
            openDeleteContentFolder = false;
        }
        if (!ImGui.BeginPopupModal("Delete content folder"u8, ImGuiWindowFlags.AlwaysAutoResize | ImGuiWindowFlags.NoSavedSettings))
            return;
        var path = deleteContentFolder;
        ImGui.TextWrapped(U8.Get(path == null ? "Delete this content folder and everything inside it?" : $"Delete Assets/{path} and everything inside it?"));
        if (ImGui.Button("Delete"u8))
        {
            ImGui.CloseCurrentPopup();
            if (path != null)
                Try(() => DeleteContentFolder(path));
            deleteContentFolder = null;
        }
        ImGui.SameLine();
        if (ImGui.Button("Cancel"u8))
        {
            deleteContentFolder = null;
            ImGui.CloseCurrentPopup();
        }
        ImGui.EndPopup();
    }
    private void DrawCreateContentFolderDialog()
    {
        if (openCreateContentFolder)
        {
            ImGui.OpenPopup("Create content folder"u8);
            openCreateContentFolder = false;
        }
        var viewport = ImGui.GetMainViewport();
        ImGui.SetNextWindowViewport(viewport.ID);
        ImGui.SetNextWindowPos(viewport.Pos + viewport.Size * .5f, ImGuiCond.Appearing, new float2(.5f));
        ImGui.SetNextWindowSizeConstraints(float2.One, FitEditorWindow(new float2(float.MaxValue)));
        if (!ImGui.BeginPopupModal("Create content folder"u8, ImGuiWindowFlags.AlwaysAutoResize | ImGuiWindowFlags.NoSavedSettings))
            return;
        ImGui.TextWrapped(U8.Get("Create a folder in " + (createContentFolderParent.Length == 0 ? "Assets" : "Assets/" + createContentFolderParent)));
        if (ImGui.IsWindowAppearing())
            ImGui.SetKeyboardFocusHere();
        var horizontalMargin = ImGui.GetStyle().WindowPadding.X * 2 + ImGui.GetFrameHeight();
        var inputWidth = Math.Max(1, Math.Min(UiPixels(320), viewport.Size.X - horizontalMargin));
        ImGui.SetNextItemWidth(inputWidth);
        ImGui.InputTextWithHint("##new-content-folder-name"u8, "Folder name"u8, createContentFolderName);
        if (createContentFolderError != null)
            ImGui.TextWrapped(U8.Get(createContentFolderError));
        ImGui.BeginDisabled(createContentFolderName.ToString().Trim().Length == 0);
        if (ImGui.Button("Create"u8))
            try
            {
                CreateContentFolder(createContentFolderParent, createContentFolderName.ToString());
                createContentFolderError = null;
                ImGui.CloseCurrentPopup();
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException or NotSupportedException)
            {
                createContentFolderError = error.Message;
                status = error.Message;
                AddConsoleMessage(error.ToString(), ConsoleSeverity.Error);
            }
        ImGui.EndDisabled();
        ImGui.SameLine();
        if (ImGui.Button("Cancel"u8))
        {
            createContentFolderError = null;
            ImGui.CloseCurrentPopup();
        }
        ImGui.EndPopup();
    }
    private void DrawDeleteContentDialogButton()
    {
        if (contentFolder.Length == 0)
            return;
        ImGui.SameLine();
        if (ImGui.Button("Delete Folder"u8))
            RequestDeleteContentFolder(contentFolder);
    }
    private DirectorySnapshotCache ReadDirectorySnapshotCached(string path, bool force)
    {
        var info = new DirectoryInfo(path);
        info.Refresh();
        if (!info.Exists)
            throw new DirectoryNotFoundException("Asset directory disappeared while indexing: " + path);
        lock (contentIndexCacheGate)
            if (!force && directorySnapshotCache.TryGetValue(path, out var cached) && cached.LastWriteUtc == info.LastWriteTimeUtc)
                return cached;
        var directories = Directory.EnumerateDirectories(path).OrderBy(child => Path.GetFileName(child)!, ContentNameComparer).ToArray();
        var files = Directory.EnumerateFiles(path).OrderBy(file => Path.GetFileName(file)!, ContentNameComparer).ToArray();
        info.Refresh();
        var snapshot = new DirectorySnapshotCache(info.LastWriteTimeUtc, directories, files);
        lock (contentIndexCacheGate)
            directorySnapshotCache[path] = snapshot;
        return snapshot;
    }
    private AssetNode ReadCatalogDocumentCached(string path, bool force)
    {
        var info = new FileInfo(path);
        info.Refresh();
        if (!info.Exists)
            throw new FileNotFoundException("Asset catalog disappeared while indexing.", path);
        lock (contentIndexCacheGate)
            if (!force && catalogDocumentCache.TryGetValue(path, out var cached) && cached.Length == info.Length && cached.LastWriteUtc == info.LastWriteTimeUtc)
                return cached.Document;
        var document = GameProject.ReadDocument(path);
        info.Refresh();
        lock (contentIndexCacheGate)
            catalogDocumentCache[path] = new(info.Length, info.LastWriteTimeUtc, document);
        return document;
    }
    private PrefabIndexCache ReadPrefabIndexCached(string path, bool force)
    {
        var info = new FileInfo(path);
        info.Refresh();
        if (!info.Exists)
            throw new FileNotFoundException("Prefab disappeared while indexing.", path);
        lock (contentIndexCacheGate)
            if (!force && prefabIndexCache.TryGetValue(path, out var cached) && cached.Length == info.Length && cached.LastWriteUtc == info.LastWriteTimeUtc)
                return cached;
        var document = GameProject.ReadDocument(path);
        var isPrefab = document.Name == "prefab";
        var objectIds = document.DescendantsAndSelf().Properties("id").Select(property => property.Value).ToArray();
        var componentTypes = isPrefab
            ? document.Children("entity").SelectMany(HierarchySearch.SearchableTypes).Distinct(StringComparer.OrdinalIgnoreCase).ToArray()
            : [];
        info.Refresh();
        var indexed = new PrefabIndexCache(info.Length, info.LastWriteTimeUtc, isPrefab, objectIds, componentTypes);
        lock (contentIndexCacheGate)
            prefabIndexCache[path] = indexed;
        return indexed;
    }
    private string? ReadMaterialShaderCached(string path, bool force)
    {
        var info = new FileInfo(AssetDocument.ResolvePath(path));
        if (!info.Exists)
            return null;
        lock (contentIndexCacheGate)
            if (!force && materialShaderCache.TryGetValue(path, out var cached) && cached.Length == info.Length && cached.LastWriteUtc == info.LastWriteTimeUtc)
                return cached.Shader;
        string shader;
        try
        {
            shader = MaterialShaderNames.Normalize((string?)GameProject.ReadDocument(path).Property("shader") ?? "");
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            // An unreadable material stays searchable by name; the inspector reports the error when it is opened.
            return null;
        }
        lock (contentIndexCacheGate)
            materialShaderCache[path] = (info.Length, info.LastWriteTimeUtc, shader);
        return shader;
    }
    private ContentIndex BuildContentIndex(bool forceRefresh)
    {
        if (!Directory.Exists(project.AssetRoot))
            throw new DirectoryNotFoundException("Project assets folder was not found: " + project.AssetRoot);
        var customTypes = CustomAssetTypes.Load(project.Root);
        var root = new ContentFolder("", "Assets");
        var entries = new List<ContentEntry>();
        var references = new Dictionary<string, ContentEntry>(StringComparer.Ordinal);
        var catalogsById = new Dictionary<string, string>(StringComparer.Ordinal);
        var mainAssets = new HashSet<string>(StringComparer.Ordinal);
        var knownPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        ContentFolder GetFolder(string relative)
        {
            var folder = root;
            var path = "";
            foreach (var part in relative.Split('/', StringSplitOptions.RemoveEmptyEntries))
            {
                path = path.Length == 0 ? part : path + "/" + part;
                if (!folder.Folders.TryGetValue(part, out var child))
                    folder.Folders[part] = child = new(path, part);
                folder = child;
            }
            return folder;
        }
        void Add(ContentEntry entry)
        {
            var slash = entry.Path.LastIndexOf('/');
            if (!entry.Source.StartsWith("Assimp/", StringComparison.OrdinalIgnoreCase))
                GetFolder(slash < 0 ? "" : entry.Path[..slash]).Files.Add(entry);
            entries.Add(entry);
            if (entry.Id is { Length: > 0 } id)
                references[id] = entry;
            references.TryAdd(entry.Path, entry);
            references.TryAdd(entry.PackagePath, entry);
        }
        string CatalogPath(string raw, string name)
        {
            var path = raw.Replace('\\', '/').Trim('/');
            if (path.Length == 0)
                path = "Built-in/" + name;
            if (Path.IsPathRooted(path) || path.Split('/').Any(part => part is "." or ".."))
                throw new InvalidDataException("Asset catalog path must stay inside the project Assets folder: " + raw);
            return path;
        }
        var catalogPaths = new List<string> { GameAssetCatalog.CatalogFilePath(project.AssetRoot) };
        catalogPaths.AddRange(GameAssetCatalog.ImportedPackageDirectories(project.AssetRoot).Select(GameAssetCatalog.CatalogFilePath));
        var importedRoot = Path.Combine(project.AssetRoot, "Imported");
        if (Directory.Exists(importedRoot))
            catalogPaths.AddRange(ReadDirectorySnapshotCached(importedRoot, forceRefresh).Directories
                .Where(path => !Path.GetFileName(path).StartsWith('.')).Order(StringComparer.Ordinal).Select(GameAssetCatalog.CatalogFilePath));
        foreach (var areaName in new[] { "Enemies", "Weapons" })
        {
            var areaRoot = Path.Combine(project.AssetRoot, areaName);
            if (!Directory.Exists(areaRoot))
                continue;
            var pending = new Stack<string>(ReadDirectorySnapshotCached(areaRoot, forceRefresh).Directories);
            var areaDirectories = new List<string>();
            while (pending.TryPop(out var directory))
            {
                areaDirectories.Add(directory);
                foreach (var child in ReadDirectorySnapshotCached(directory, forceRefresh).Directories)
                    pending.Push(child);
            }
            foreach (var directory in areaDirectories.Order(StringComparer.Ordinal))
            {
                if (Path.GetRelativePath(areaRoot, directory).Split(Path.DirectorySeparatorChar).Any(part => part.StartsWith('.')))
                    continue;
                var importManifest = AssetDocument.ResolvePath(Path.Combine(directory, "import.json"));
                if (File.Exists(importManifest) && File.Exists(GameAssetCatalog.CatalogFilePath(directory)))
                    catalogPaths.Add(GameAssetCatalog.CatalogFilePath(directory));
            }
        }
        foreach (var mountName in new[] { "Imported", "Mods" })
        {
            var mountRoot = Path.Combine(project.AssetRoot, mountName);
            if (!Directory.Exists(mountRoot))
                continue;
            var pending = new Stack<string>();
            pending.Push(mountRoot);
            while (pending.TryPop(out var directory))
            {
                catalogPaths.Add(GameAssetCatalog.CatalogFilePath(directory));
                foreach (var child in ReadDirectorySnapshotCached(directory, forceRefresh).Directories)
                    if (!Path.GetRelativePath(project.AssetRoot, child).Split(Path.DirectorySeparatorChar).Any(IgnoredContentFolder))
                        pending.Push(child);
            }
        }
        var existingCatalogPaths = catalogPaths.Where(File.Exists).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        lock (contentIndexCacheGate)
        {
            var existingCatalogSet = existingCatalogPaths.ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var cachedPath in catalogDocumentCache.Keys.Where(path => !existingCatalogSet.Contains(path)).ToArray())
                catalogDocumentCache.Remove(cachedPath);
        }
        var catalogDocuments = BackgroundJobs.RunParallelAsync(existingCatalogPaths.Select(catalog => (Func<(string Path, AssetNode Xml)>)(() => (catalog, ReadCatalogDocumentCached(catalog, forceRefresh)))).ToArray(), "Read asset catalogs").GetAwaiter().GetResult();
        var importedSources = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (catalog, xml) in catalogDocuments)
        {
            var catalogRelative = Path.GetRelativePath(project.AssetRoot, catalog).Replace('\\', '/');
            var modPrefix = catalogRelative.StartsWith("Mods/", StringComparison.OrdinalIgnoreCase)
                ? Path.GetDirectoryName(catalogRelative.Replace('/', Path.DirectorySeparatorChar))?.Replace('\\', '/') + "/" : "";
            foreach (var asset in xml.Children("asset"))
            {
                if (embeddedOptions != null)
                {
                    var assetType = (string?)asset.Property("type") ?? "Asset";
                    var assetTags = (string?)asset.Property("tags") ?? "";
                    if (assetType != "Engine.GameObject" || !assetTags.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Any(tag => string.Equals(tag, "LevelObject", StringComparison.OrdinalIgnoreCase)))
                        continue;
                }
                var id = (string?)asset.Property("id");
                var name = (string?)asset.Property("name") ?? "Asset";
                var packagePath = CatalogPath(modPrefix + (string?)asset.Property("path") ?? "", name);
                var source = (string?)asset.Property("source") ?? "";
                Add(new(packagePath, name, (string?)asset.Property("type") ?? "Asset", id, source, packagePath));
                if (id is { Length: > 0 })
                    catalogsById[id] = catalog;
                knownPaths.Add(packagePath);
            }
            knownPaths.Add(catalogRelative);
            var importManifest = Path.Combine(Path.GetDirectoryName(catalog)!, "import.json");
            if (File.Exists(importManifest))
            {
                var manifest = GameProject.ReadDocument(importManifest);
                if (manifest.Name == "import" && manifest.Property("source") is { } sourcePath && File.Exists(sourcePath.Value))
                    importedSources[Path.GetFullPath(catalog)] = Path.GetFullPath(sourcePath.Value);
            }
        }
        var scannedDirectories = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void Scan(string directory)
        {
            scannedDirectories.Add(Path.GetFullPath(directory));
            var snapshot = ReadDirectorySnapshotCached(directory, forceRefresh);
            foreach (var child in snapshot.Directories)
            {
                var relative = Path.GetRelativePath(project.AssetRoot, child).Replace('\\', '/');
                if (relative.Split('/').Any(IgnoredContentFolder))
                    continue;
                GetFolder(relative);
                Scan(child);
            }
            if (embeddedOptions == null)
            foreach (var file in snapshot.Files)
            {
                var relative = Path.GetRelativePath(project.AssetRoot, file).Replace('\\', '/');
                if (relative.Split('/').Any(IgnoredContentFolder) || knownPaths.Contains(relative))
                    continue;
                var entry = new ContentEntry(relative, Path.GetFileName(file), relative.EndsWith(".prefab.json", StringComparison.OrdinalIgnoreCase) || relative.EndsWith(".prefab.json", StringComparison.OrdinalIgnoreCase) ? "Prefab" : ContentType(Path.GetExtension(file)), null, "", relative);
                Add(entry);
            }
        }
        Scan(project.AssetRoot);
        lock (contentIndexCacheGate)
            foreach (var cachedPath in directorySnapshotCache.Keys.Where(path => !scannedDirectories.Contains(path)).ToArray())
                directorySnapshotCache.Remove(cachedPath);
        if (embeddedAssets != null)
            foreach (var asset in embeddedAssets.Assets.Values.Where(asset => embeddedAssets.ExternalFiles.ContainsKey(asset.Path)
                && (embeddedOptions == null || (asset.Type == "Engine.GameObject" && asset.Tags.Contains("LevelObject", StringComparer.OrdinalIgnoreCase)))))
            {
                Add(new(embeddedOptions?.ContentPath?.Invoke(asset) ?? asset.Path, asset.Name, asset.Type, asset.Id, "", asset.Path));
                if (project.BaseAssetRoot != null) catalogsById[asset.Id] = GameAssetCatalog.CatalogFilePath(project.BaseAssetRoot);
            }
        var indexedPrefabPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in entries.Where(IsPrefabAsset))
        {
            var path = ContentFullPath(entry);
            if (!File.Exists(path))
                continue;
            var fullPath = Path.GetFullPath(path);
            indexedPrefabPaths.Add(fullPath);
            var prefab = ReadPrefabIndexCached(fullPath, forceRefresh);
            foreach (var id in prefab.ObjectIds)
                references[id] = entry;
            if (prefab.IsPrefab)
                entry.RootComponentTypes = prefab.RootComponentTypes;
        }
        lock (contentIndexCacheGate)
            foreach (var cachedPath in prefabIndexCache.Keys.Where(path => !indexedPrefabPaths.Contains(path)).ToArray())
                prefabIndexCache.Remove(cachedPath);
        var indexedMaterialPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in entries.Where(entry => entry.Type == "Engine.Material"))
        {
            var fullPath = Path.GetFullPath(ContentFullPath(entry));
            indexedMaterialPaths.Add(fullPath);
            entry.Shader = ReadMaterialShaderCached(fullPath, forceRefresh);
        }
        lock (contentIndexCacheGate)
            foreach (var cachedPath in materialShaderCache.Keys.Where(path => !indexedMaterialPaths.Contains(path)).ToArray())
                materialShaderCache.Remove(cachedPath);
        var subAssets = new Dictionary<string, ContentEntry[]>(StringComparer.OrdinalIgnoreCase);
        foreach (var group in entries.Where(entry => entry.Source.Length > 0).GroupBy(entry => entry.Source, StringComparer.OrdinalIgnoreCase))
        {
            var owner = group.FirstOrDefault(entry => entry.Type == "Engine.InputSystem.InputActionAsset");
            if (owner == null)
            {
                continue;
            }
            var children = group.Where(entry => entry.Type == "Engine.InputSystem.InputActionReference").ToArray();
            if (children.Length > 0)
            {
                subAssets[owner.Id ?? owner.Path] = children;
            }
        }
        var sourceModels = entries.Where(entry => entry.Type == "Model")
            .ToDictionary(entry => Path.GetFullPath(ContentFullPath(entry)), entry => entry, StringComparer.OrdinalIgnoreCase);
        var latestModelPackages = importedSources.GroupBy(pair => pair.Value, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => group.OrderByDescending(pair => File.GetLastWriteTimeUtc(AssetDocument.ResolvePath(Path.Combine(Path.GetDirectoryName(pair.Key)!, "import.json"))))
                .ThenBy(pair => pair.Key, StringComparer.Ordinal).First().Key, StringComparer.OrdinalIgnoreCase);
        foreach (var entry in entries.Where(entry => entry.Source.StartsWith("Assimp/", StringComparison.OrdinalIgnoreCase)))
        {
            if (entry.Id is not { } assetId || !catalogsById.TryGetValue(assetId, out var packageCatalog))
                continue;
            importedSources.TryGetValue(Path.GetFullPath(packageCatalog), out var sourcePath);
            if (sourcePath == null || !sourceModels.TryGetValue(sourcePath, out var sourceEntry))
                continue;
            if (!string.Equals(latestModelPackages.GetValueOrDefault(sourcePath), Path.GetFullPath(packageCatalog), StringComparison.OrdinalIgnoreCase)) continue;
            var key = sourceEntry.Id ?? sourceEntry.Path;
            subAssets[key] = subAssets.GetValueOrDefault(key, []).Append(entry).ToArray();
        }
        foreach (var folder in entries.Where(e => !e.Source.StartsWith("Assimp/", StringComparison.OrdinalIgnoreCase)).Select(e => GetFolder(e.Path[..Math.Max(0, e.Path.LastIndexOf('/'))])).Distinct())
            folder.Files.Sort((a, b) => ContentNameComparer.Compare(a.Name, b.Name));
        entries.Sort((a, b) => ContentNameComparer.Compare(a.Path, b.Path));
        foreach (var group in entries.Where(e => e.Source.Length > 0).GroupBy(e => e.Source, StringComparer.OrdinalIgnoreCase))
        {
            var name = Path.GetFileNameWithoutExtension(group.Key);
            var main = group.FirstOrDefault(e => e.Name == name && e.Type == "Engine.GameObject")
                ?? group.FirstOrDefault(e => e.Name == name && e.Type == "Engine.Texture2D") ?? group.FirstOrDefault(e => e.Name == name)
                ?? group.FirstOrDefault(e => e.Type == "Engine.GameObject") ?? group.First();
            mainAssets.Add(main.Id ?? main.Path);
        }
        foreach (var entry in entries.Where(e => e.Source.Length == 0))
            mainAssets.Add(entry.Id ?? entry.Path);
        return new(root, entries, references, catalogsById, mainAssets, customTypes, subAssets)
        {
            Shaders = MaterialShaderCatalog.Build(entries.Select(e => (e.Name, e.Type, ContentFullPath(e))), project.Root, BrutalForge.Runtime.EnginePaths.Shaders)
        };
    }
    private static bool IgnoredContentFolder(string name) => name.StartsWith('.') || name.EndsWith(".assets", StringComparison.OrdinalIgnoreCase) || name is "bin" or "obj" or "Imported";
    private static string ContentType(string extension) => extension.ToLowerInvariant() switch
    {
        ".mat" or ".material" => "Material",
        ".shader" or ".shadergraph" or ".glsl" => "Shader",
        ".png" or ".jpg" or ".jpeg" or ".tga" or ".bmp" or ".dds" => "Texture",
        ".fbx" or ".obj" or ".gltf" or ".glb" or ".mesh" or ".dae" or ".3ds" or ".ply" or ".stl" => "Model",
        ".wav" or ".ogg" or ".mp3" => "Audio",
        ".json" => "JSON",
        _ => extension.Length > 1 ? extension[1..].ToUpperInvariant() : "File"
    };
    private void RevealContentReference(string id)
    {
        if (prefabMode && mainEditorContentChannel is { } channel)
        {
            if (!MainEditorContentSession.SendReveal(channel, id))
                status = "Main editor content browser is unavailable.";
            return;
        }
        EnsureContentIndex();
        if (!contentIndexReady)
        {
            pendingContentReveal = id;
            focusContentWindow = true;
            contentRevealFrames = 2;
            return;
        }
        if (FindContentReference(id) is not { } entry)
            return;
        RevealContentEntry(entry);
    }
    private void RevealContentEntry(ContentEntry entry)
    {
        var ownerKey = contentSubAssets.FirstOrDefault(pair => pair.Value.Contains(entry)).Key;
        var owner = ownerKey == null ? null : FindContentReference(ownerKey);
        if (owner == null && entry.Source.StartsWith("Assimp/", StringComparison.OrdinalIgnoreCase)
            && entry.Id is { } importedId && contentCatalogs.TryGetValue(importedId, out var packageCatalog))
        {
            var manifestPath = AssetDocument.ResolvePath(Path.Combine(Path.GetDirectoryName(packageCatalog)!, "import.json"));
            if (File.Exists(manifestPath) && (string?)GameAssetCatalog.ReadDocument(manifestPath).Property("source") is { } source)
            {
                owner = contentEntries.FirstOrDefault(candidate => candidate.Type == "Model" && string.Equals(ContentFullPath(candidate), source, StringComparison.OrdinalIgnoreCase));
                if (owner != null)
                {
                    ownerKey = owner.Id ?? owner.Path;
                    contentSubAssets[ownerKey] = contentSubAssets.GetValueOrDefault(ownerKey, []).Append(entry).ToArray();
                }
            }
        }
        if (owner != null) expandedContentAssets.Add(ownerKey!);
        var visiblePath = owner?.Path ?? entry.Path;
        var parent = visiblePath.Contains('/') ? visiblePath[..visiblePath.LastIndexOf('/')] : "";
        SetContentBrowserFolder(parent);
        contentSelection = entry.Id ?? entry.Path;
        contentAssetSelection.Clear();
        contentAssetSelection.Add(contentSelection);
        contentAssetSelectionAnchor = contentSelection;
        focusContentWindow = true;
        contentRevealFrames = 2;
        contentScrollTo = entry.Id ?? entry.Path;
        contentSearch.SetValue(ReadOnlySpan<char>.Empty);
    }
    private ContentEntry? FindContentReference(string reference)
    {
        if (contentReferences.TryGetValue(reference, out var entry))
            return entry;
        var normalized = reference.Replace('\\', '/');
        if (normalized.StartsWith("Assets/", StringComparison.OrdinalIgnoreCase))
            normalized = normalized[7..];
        if (contentReferences.TryGetValue(normalized, out entry))
            return entry;
        var pieces = reference.Split('-');
        var guid = pieces.Length > 2 ? pieces[2] : "";
        if (guid.Length != 32)
            return null;
        return contentEntries.FirstOrDefault(e => e.Type == "Engine.GameObject" && e.Id?.Contains("-" + guid + "-", StringComparison.Ordinal) == true)
            ?? contentEntries.FirstOrDefault(e => Path.GetFileName(e.PackagePath).Contains(guid, StringComparison.OrdinalIgnoreCase));
    }
    private void DrawContentFolder(ContentFolder folder)
    {
        contentVisibleTreeFolders.Add(folder.Path);
        ImGui.PushID(U8.Get(folder.Path));
        if (folder.Path.Length > 0 && contentFoldersToOpen.Remove(folder.Path))
            ImGui.SetNextItemOpen(true, ImGuiCond.Always);
        var open = ImGui.TreeNodeEx(U8.Get(folder.Name), ImGuiTreeNodeFlags.OpenOnArrow | ImGuiTreeNodeFlags.SpanAvailWidth
            | (IsContentFolderSelected(folder.Path) ? ImGuiTreeNodeFlags.Selected : 0));
        contentFolderDropTargets.Add(new(folder.Path, ImGui.GetItemRectMin(), ImGui.GetItemRectMax()));
        AcceptDraggedContentFolder(folder.Path);
        if (ImGui.IsItemClicked() && !ImGui.IsItemToggledOpen())
            Try(() => SelectContentBrowserFolder(folder.Path, contentTreeSelectionOrder, ImGui.GetIO().KeyCtrl || ImGui.GetIO().KeySuper, ImGui.GetIO().KeyShift, true));
        if (ImGui.BeginPopupContextItem("Folder actions"u8, ImGuiPopupFlags.MouseButtonRight))
        {
            if (ImGui.MenuItem("Reveal in File Explorer"u8))
                Try(() => RevealContentInExplorer(Path.Combine(project.AssetRoot, folder.Path)));
            if (ImGui.MenuItem("Rename"u8))
                Try(() => RequestRenameContentFolder(folder.Path));
            DrawContentCreationMenu(folder.Path);
            if (ImGui.MenuItem("Delete Folder"u8))
                Try(() => RequestDeleteContentSelection(contextFolder: folder.Path));
            ImGui.EndPopup();
        }
        if (open)
        {
            foreach (var child in folder.Folders.Values)
                DrawContentFolder(child);
            ImGui.TreePop();
        }
        ImGui.PopID();
    }
    private void ContentWindow() => DrawContentBrowser();
    private ContentFolder? FindContentFolder(string path)
    {
        var folder = contentRoot;
        foreach (var segment in path.Split('/', StringSplitOptions.RemoveEmptyEntries))
        if (folder.Folders.TryGetValue(segment, out var child))
            folder = child;
        else
            return null;
        return folder;
    }
    private ContentEntry[] GetFolderFiles(string folder)
    {
        var node = contentRoot;
        foreach (var part in folder.Split('/', StringSplitOptions.RemoveEmptyEntries))
        if (node.Folders.TryGetValue(part, out var child))
            node = child;
        else
            return [];
        return node.Files.OrderBy(e => e.Name, ContentNameComparer).ToArray();
    }
}
