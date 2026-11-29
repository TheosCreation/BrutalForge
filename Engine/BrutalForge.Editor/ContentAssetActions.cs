using BrutalForge.Runtime.Documents;
using Brutal.ImGuiApi;
using Brutal.Numerics;
using BrutalForge.Runtime.Projects;
using BrutalForge.Runtime.Scenes;
using BrutalForge.Runtime.Threading;
using BrutalForge.Runtime.Text;

namespace BrutalForge.Editor;

public sealed partial class EditorApp
{
    private enum ContentAssetAction
    {
        FindReferences, Delete
    }
    private sealed record AssetReferenceLocation(string FilePath, string DisplayPath, string Context);
    private sealed record AssetDocumentUpdate(string Path, byte[] Original, AssetNode Xml);
    private sealed record AssetDeletionResult(string[] ChangedPaths, Dictionary<string, AssetNode>? PrefabSourceMap);
    private ContentEntry? contentAssetActionTarget;
    private ContentEntry? contentAssetReplacement;
    private ContentAssetAction contentAssetAction;
    private bool openContentAssetAction;
    private Task<AssetReferenceLocation[]>? contentAssetReferenceTask;
    private AssetReferenceLocation[]? contentAssetReferences;
    private Exception? contentAssetReferenceError;
    private Task<AssetDeletionResult>? contentAssetDeleteTask;
    private ContentEntry? contentAssetDeleteReplacement;
    private bool contentAssetDeleteForce;
    private bool contentAssetDirectDelete;
    private Exception? contentAssetDeleteError;
    private readonly ImInputString contentAssetReplacementSearch = new(512);
    private ContentEntry? contentAssetRenameTarget;
    private string? contentRenameFolder;
    private readonly ImInputString contentAssetRenameName = new(256);
    private string? contentAssetRenameError;
    private bool openContentAssetRename;
    // Completion is applied on the UI thread; completed tasks still own their
    // files until that step has cleared the inspector and refreshed the index.
    private bool ContentAssetDeletionRunning => contentAssetDeleteTask != null || contentBatchDeleteTask != null;

    private void RequestContentAssetAction(ContentEntry target, ContentAssetAction action)
    {
        if (documentLoad != null || ContentAssetDeletionRunning)
            throw new InvalidOperationException("Wait for the current document or asset operation to finish first.");
        FlushContentAsset();
        if (document.Dirty)
            document.Save();
        contentAssetActionTarget = target;
        contentAssetAction = action;
        contentAssetReplacement = null;
        contentAssetReplacementSearch.SetValue(ReadOnlySpan<char>.Empty);
        contentAssetReferences = null;
        contentAssetReferenceError = null;
        contentAssetDeleteError = null;
        contentAssetDeleteTask = null;
        contentAssetDirectDelete = action == ContentAssetAction.Delete && !ContentAssetNeedsReferenceScan(target);
        var references = new Dictionary<string, ContentEntry>(contentReferences, StringComparer.Ordinal);
        var documentPath = document.Path;
        var contentPath = contentDocument?.Path;
        contentAssetReferenceTask = null;
        if (contentAssetDirectDelete)
            contentAssetReferences = [];
        else
            contentAssetReferenceTask = BackgroundJobs.RunAsync(() => FindAssetReferences(target, references, documentPath, contentPath), "Find asset references");
        openContentAssetAction = true;
    }

    private bool ContentAssetNeedsReferenceScan(ContentEntry target)
    {
        if (target.Id is { Length: > 0 } || IsPrefabAsset(target))
            return true;
        var path = ContentFullPath(target);
        if (!AssetDocument.IsSource(path))
            return false;
        return IsReferenceDocument(path);
    }

    private static bool IsReferenceDocument(string path) => IsReferenceDocument(File.ReadAllBytes(path));

    private static bool IsReferenceDocument(byte[] bytes)
    {
        try
        {
            return AssetDocument.IsNativeJson(bytes);
        }
        catch (System.Text.Json.JsonException)
        {
            // Ordinary broken JSON is still a file the browser can manage. A
            // broken native asset must continue to surface as a scan error.
            return System.Text.Encoding.UTF8.GetString(bytes).Contains("\"brutalforge.asset\"", StringComparison.Ordinal);
        }
    }

    private void RequestRenameContentAsset(ContentEntry target)
    {
        if (documentLoad != null || ContentAssetDeletionRunning)
            throw new InvalidOperationException("Wait for the current document or asset operation to finish first.");
        var targetPath = Path.GetFullPath(ContentFullPath(target));
        if (!File.Exists(targetPath))
            throw new FileNotFoundException("Asset file was not found.", targetPath);
        FlushContentAsset();
        if (document.Dirty)
            document.Save();
        var extension = ContentAssetExtension(target);
        var name = target.Name;
        if (extension.Length > 0 && name.EndsWith(extension, StringComparison.OrdinalIgnoreCase))
            name = name[..^extension.Length];
        contentRenameFolder = null;
        contentAssetRenameTarget = target;
        contentAssetRenameName.SetValue(name.AsSpan());
        contentAssetRenameError = null;
        openContentAssetRename = true;
    }

    private void DrawRenameContentAssetDialog()
    {
        if (openContentAssetRename)
        {
            ImGui.OpenPopup("Rename content asset"u8);
            openContentAssetRename = false;
        }
        if (!ImGui.BeginPopupModal("Rename content asset"u8, ImGuiWindowFlags.AlwaysAutoResize | ImGuiWindowFlags.NoSavedSettings))
            return;
        var target = contentAssetRenameTarget;
        if (target == null && contentRenameFolder == null)
        {
            ImGui.Text("No asset selected."u8);
            ImGui.EndPopup();
            return;
        }
        if (ImGui.IsKeyPressed(ImGuiKey.Escape))
        {
            contentRenameFolder = null;
            contentAssetRenameTarget = null;
            contentAssetRenameError = null;
            ImGui.CloseCurrentPopup();
            ImGui.EndPopup();
            return;
        }
        ImGui.TextWrapped(U8.Get("Rename " + (contentRenameFolder ?? target!.Name)));
        if (contentRenameFolder == null)
            ImGui.TextDisabled("The file extension will be kept."u8);
        if (ImGui.IsWindowAppearing())
            ImGui.SetKeyboardFocusHere();
        ImGui.SetNextItemWidth(320);
        var submit = ImGui.InputTextWithHint("##rename-content-asset-name"u8, "Name"u8, contentAssetRenameName, ImGuiInputTextFlags.EnterReturnsTrue);
        // EnterReturnsTrue reports submission, not ordinary edits. BRUTAL only
        // updates Length when that call returns true, so clicking Rename needs
        // the current null-terminated text length as well.
        contentAssetRenameName.EvaluateLength();
        if (contentAssetRenameError != null)
            ImGui.TextWrapped(U8.Get(contentAssetRenameError));
        ImGui.BeginDisabled(contentAssetRenameName.ToString().Trim().Length == 0);
        if (ImGui.Button("Rename"u8) || submit)
            try
            {
                if (contentRenameFolder is { } folder)
                    RenameContentFolder(folder, contentAssetRenameName.ToString());
                else
                    RenameContentAsset(target!, contentAssetRenameName.ToString());
                contentRenameFolder = null;
                contentAssetRenameTarget = null;
                contentAssetRenameError = null;
                ImGui.CloseCurrentPopup();
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException
                or NotSupportedException or InvalidOperationException or System.Text.Json.JsonException or AggregateException)
            {
                contentAssetRenameError = error.Message;
                status = error.Message;
                AddConsoleMessage(error.ToString(), ConsoleSeverity.Error);
            }
        ImGui.EndDisabled();
        ImGui.SameLine();
        if (ImGui.Button("Cancel"u8))
        {
            contentRenameFolder = null;
            contentAssetRenameTarget = null;
            contentAssetRenameError = null;
            ImGui.CloseCurrentPopup();
        }
        ImGui.EndPopup();
    }

    private static string ContentAssetExtension(ContentEntry entry)
    {
        var fileName = Path.GetFileName(entry.PackagePath);
        return ContentAssetExtension(fileName);
    }
    private static string ContentAssetExtension(string fileName) => new[] { ".prefab.json", ".scene.json", ".controller.json", ".material.json" }
        .FirstOrDefault(extension => fileName.EndsWith(extension, StringComparison.OrdinalIgnoreCase)) ?? Path.GetExtension(fileName);

    private void CopySelectedContentAssets()
    {
        var selected = new HashSet<string>(contentAssetSelection, StringComparer.Ordinal);
        if (selected.Count == 0 && contentSelection is { } single)
            selected.Add(single);
        var paths = contentEntries.Where(entry => selected.Contains(entry.Id ?? entry.Path)
                && !contentCatalogs.Values.Any(path => string.Equals(Path.GetFullPath(path), Path.GetFullPath(ContentFullPath(entry)), StringComparison.OrdinalIgnoreCase))
                && !Path.GetFileName(entry.PackagePath).Equals("assets.json", StringComparison.OrdinalIgnoreCase)
                && !Path.GetFileName(entry.PackagePath).Equals("assets.json", StringComparison.OrdinalIgnoreCase))
            .Select(entry => entry.PackagePath).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if (paths.Length == 0)
            return;
        var text = new ContentAssetClipboard(Path.GetFullPath(project.AssetRoot), paths).Encode();
        if (text.Length > ClipboardJson.MaxClipboardCharacters)
            throw new InvalidOperationException("The selected assets are too many to copy at once.");
        ImGui.SetClipboardText(U8.Get(text));
    }

    private void PasteContentAssets()
    {
        var clipboard = ContentAssetClipboard.Parse(System.Text.Encoding.UTF8.GetString(ImGui.GetClipboardText()));
        if (clipboard == null)
            return;
        if (!string.Equals(Path.GetFullPath(clipboard.ProjectRoot), Path.GetFullPath(project.AssetRoot), StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Content Browser assets can only be pasted into the project they were copied from.");
        if (!contentIndexReady)
            throw new InvalidOperationException("Wait for the Content Browser to finish indexing before pasting assets.");
        if (ContentAssetDeletionRunning)
            throw new InvalidOperationException("Wait for asset deletion to finish before pasting assets.");
        FlushContentAsset();
        var assetRoot = Path.GetFullPath(project.AssetRoot);
        var destination = Path.GetFullPath(Path.Combine(assetRoot, contentFolder.Replace('/', Path.DirectorySeparatorChar)));
        var rootPrefix = assetRoot.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
        if (!destination.Equals(assetRoot, StringComparison.OrdinalIgnoreCase) && !destination.StartsWith(rootPrefix, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("The paste destination must be inside the project Assets folder.");
        if (!Directory.Exists(destination))
            throw new DirectoryNotFoundException("The destination Content Browser folder no longer exists.");

        var sources = clipboard.Paths.Select(relative =>
        {
            var source = Path.GetFullPath(Path.Combine(assetRoot, relative.Replace('/', Path.DirectorySeparatorChar)));
            if (!source.StartsWith(rootPrefix, StringComparison.OrdinalIgnoreCase) || !File.Exists(source))
                throw new FileNotFoundException("A copied asset is no longer available in this project.", source);
            return source;
        }).ToArray();
        var copies = new List<(string Source, string Target, ContentEntry? Entry, string? CopyId)>();
        var plannedTargets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var source in sources)
        {
            var fileName = Path.GetFileName(source);
            var extension = ContentAssetExtension(fileName);
            var name = fileName[..^extension.Length];
            var suffix = " Copy";
            var index = 2;
            var target = Path.Combine(destination, name + suffix + extension);
            while (File.Exists(target) || Directory.Exists(target) || !plannedTargets.Add(target))
                target = Path.Combine(destination, name + suffix + " " + (index++) + extension);
            var relative = Path.GetRelativePath(assetRoot, source).Replace('\\', '/');
            var entry = contentEntries.FirstOrDefault(candidate => string.Equals(candidate.PackagePath, relative, StringComparison.OrdinalIgnoreCase));
            copies.Add((source, target, entry, entry?.Id == null ? null : Guid.NewGuid().ToString("N")));
        }
        var catalogPath = BrutalForge.Runtime.Assets.GameAssetCatalog.CatalogFilePath(assetRoot);
        var catalogExists = File.Exists(catalogPath);
        var originalCatalog = catalogExists ? File.ReadAllBytes(catalogPath) : null;
        AssetNode? catalog = null;
        var catalogSaveAttempted = false;
        var sourceCatalogs = new Dictionary<string, AssetNode>(StringComparer.OrdinalIgnoreCase);
        foreach (var (_, target, entry, id) in copies)
        {
            if (entry?.Id is not { } sourceId || id == null)
                continue;
            if (!contentCatalogs.TryGetValue(sourceId, out var sourceCatalogPath))
                throw new InvalidDataException("The copied asset is missing its catalog reference: " + entry.Path);
            if (!sourceCatalogs.TryGetValue(sourceCatalogPath, out var sourceCatalog))
                sourceCatalogs[sourceCatalogPath] = sourceCatalog = GameProject.ReadDocument(sourceCatalogPath);
            var original = sourceCatalog.Children("asset").FirstOrDefault(asset => (string?)asset.Property("id") == sourceId)
                ?? throw new InvalidDataException("The copied asset's catalog entry was not found: " + entry.Path);
            catalog ??= catalogExists ? GameProject.ReadDocument(catalogPath) : new AssetNode("assets", new AssetProperty("version", 1));
            if (catalog.Name != "assets" || (int?)catalog.Property("version") != 1)
                throw new InvalidDataException("The project asset catalog has an unsupported format.");
            var copyEntry = new AssetNode(original);
            copyEntry.SetProperty("id", id);
            copyEntry.SetProperty("name", Path.GetFileName(target)[..^ContentAssetExtension(Path.GetFileName(target)).Length]);
            copyEntry.SetProperty("path", Path.GetRelativePath(assetRoot, target).Replace('\\', '/'));
            copyEntry.Property("source")?.Remove();
            catalog.Add(copyEntry);
        }
        var written = new List<string>();
        try
        {
            foreach (var (source, target, entry, id) in copies)
            {
                written.Add(target);
                CopyContentAsset(source, target, entry, id, assetRoot, Path.GetFullPath(project.Root), written);
            }
            if (catalog != null)
            {
                catalogSaveAttempted = true;
                SaveContentXml(catalogPath, catalog);
            }
        }
        catch (Exception error)
        {
            var rollbackErrors = new List<Exception>();
            if (catalogSaveAttempted)
                try
                {
                    if (catalogExists)
                        SaveBytesAtomically(catalogPath, originalCatalog!);
                    else if (File.Exists(catalogPath))
                        File.Delete(catalogPath);
                }
                catch (Exception rollbackError) { rollbackErrors.Add(rollbackError); }
            foreach (var path in written)
                try
                {
                    if (File.Exists(path))
                        File.Delete(path);
                }
                catch (Exception rollbackError) { rollbackErrors.Add(rollbackError); }
            foreach (var directory in written.Select(Path.GetDirectoryName).Where(path => path?.Contains(".custom-asset-sources", StringComparison.OrdinalIgnoreCase) == true)
                .Distinct(StringComparer.OrdinalIgnoreCase))
                try
                {
                    if (Directory.Exists(directory) && !Directory.EnumerateFileSystemEntries(directory).Any())
                        Directory.Delete(directory);
                }
                catch (Exception rollbackError) { rollbackErrors.Add(rollbackError); }
            if (rollbackErrors.Count > 0)
                throw new AggregateException("Asset paste failed and some copied files could not be removed.", [error, .. rollbackErrors]);
            throw;
        }
        contentSearch.SetValue(ReadOnlySpan<char>.Empty);
        RefreshContentIndex();
        contentThumbnails?.Refresh(viewport as BrutalForge.Editor.Contracts.IAssetPreviewSource);
        SelectContentFolder(contentFolder);
        status = $"Pasted {copies.Count} asset(s) into {(contentFolder.Length == 0 ? "Assets" : "Assets/" + contentFolder)}.";
        AddConsoleMessage(status, ConsoleSeverity.Info);
    }

    private void CopyContentAsset(string source, string target, ContentEntry? entry, string? copyId, string assetRoot, string projectRoot, List<string> written)
    {
        if (entry == null)
        {
            File.Copy(source, target);
            return;
        }
        if (IsPrefabAsset(entry))
        {
            CopyPrefabAsset(source, target);
            return;
        }
        if (copyId != null && customAssetTypes.TryGet(entry.Type, out _))
        {
            if (!Path.GetExtension(source).Equals(".json", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Custom assets must be stored as JSON files.");
            var bytes = File.ReadAllBytes(source);
            if (!CustomAssetTypes.IsCustomAssetFile(bytes))
                throw new InvalidDataException("The custom asset instance has an invalid JSON format.");
            CustomAssetTypes.ValidateInstance(bytes, entry.Type);
            var json = System.Text.Json.Nodes.JsonNode.Parse(bytes) as System.Text.Json.Nodes.JsonObject
                ?? throw new InvalidDataException("Custom asset JSON must be an object.");
            var oldSourceDirectory = entry.Id is { Length: > 0 } oldId ? CustomAssetTypes.SourceDirectory(assetRoot, oldId) : null;
            var newSourceDirectory = CustomAssetTypes.SourceDirectory(assetRoot, copyId);
            var newReferences = new List<string>();
            foreach (var item in json["sourceFiles"]!.AsArray())
            {
                var reference = item?.GetValue<string>() ?? throw new InvalidDataException("Custom asset source references must be strings.");
                var normalized = reference.Replace('\\', '/');
                var originalPath = Path.GetFullPath(Path.Combine(projectRoot, normalized.Replace('/', Path.DirectorySeparatorChar)));
                var rootPrefix = projectRoot.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
                if (!originalPath.StartsWith(rootPrefix, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("Custom asset source path leaves the project.");
                if (oldSourceDirectory != null && originalPath.StartsWith(Path.GetFullPath(oldSourceDirectory).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                {
                    if (!File.Exists(originalPath))
                        throw new FileNotFoundException("A custom asset source file is missing.", originalPath);
                    var relative = Path.GetRelativePath(oldSourceDirectory, originalPath);
                    var copiedPath = Path.Combine(newSourceDirectory, relative);
                    Directory.CreateDirectory(Path.GetDirectoryName(copiedPath)!);
                    File.Copy(originalPath, copiedPath);
                    written.Add(copiedPath);
                    newReferences.Add(Path.GetRelativePath(projectRoot, copiedPath).Replace('\\', '/'));
                }
                else
                    newReferences.Add(normalized);
            }
            json["name"] = Path.GetFileNameWithoutExtension(target);
            json["sourceFiles"] = new System.Text.Json.Nodes.JsonArray(newReferences.Select(path => (System.Text.Json.Nodes.JsonNode?)System.Text.Json.Nodes.JsonValue.Create(path)).ToArray());
            WriteCustomAssetFile(target, System.Text.Encoding.UTF8.GetBytes(json.ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true }) + "\n"));
            return;
        }
        if (copyId != null && BrutalForge.Runtime.Documents.AssetDocument.IsSource(source))
        {
            var xml = GameProject.ReadDocument(source);
            foreach (var id in xml.DescendantsAndSelf().Properties("id"))
            if (id.Value == entry.Id)
                id.Value = copyId;
            SaveContentXml(target, xml);
            return;
        }
        File.Copy(source, target);
    }

    private static void CopyPrefabAsset(string source, string target)
    {
        var xml = SceneDocument.Load(source).Root;
        var ids = xml.DescendantsAndSelf().Properties("id").Select(attribute => attribute.Value).Distinct(StringComparer.Ordinal)
            .ToDictionary(id => id, _ => Guid.NewGuid().ToString("N"), StringComparer.Ordinal);
        foreach (var element in xml.DescendantsAndSelf())
        {
            foreach (var attribute in element.Properties())
            if (attribute.Name != "prefabSource" && ids.TryGetValue(attribute.Value, out var replacement))
                attribute.Value = replacement;
            if (!element.HasChildren && ids.TryGetValue(element.Value, out var reference))
                element.Value = reference;
        }
        new SceneDocument(xml).Save(target);
    }

    private void RenameContentAsset(ContentEntry entry, string requestedName)
    {
        RequireWritable(ContentFullPath(entry));
        if (documentLoad != null || ContentAssetDeletionRunning)
            throw new InvalidOperationException("Wait for the current document or asset operation to finish first.");
        var name = requestedName.Trim();
        if (name.Length == 0 || name is "." or ".." || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0
            || name.Contains('/') || name.Contains('\\'))
            throw new InvalidDataException("Enter a valid asset name without a file extension.");
        var source = Path.GetFullPath(ContentFullPath(entry));
        if (!File.Exists(source))
            throw new FileNotFoundException("Asset file was not found.", source);
        byte[]? originalCustomAsset = null;
        if (customAssetTypes.TryGet(entry.Type, out _) && Path.GetExtension(source).Equals(".json", StringComparison.OrdinalIgnoreCase))
        {
            var bytes = File.ReadAllBytes(source);
            if (CustomAssetTypes.IsCustomAssetFile(bytes))
            {
                CustomAssetTypes.ValidateInstance(bytes, entry.Type);
                originalCustomAsset = bytes;
            }
        }
        if (contentEntries.Any(other => !TargetEntry(other, entry)
            && string.Equals(Path.GetFullPath(ContentFullPath(other)), source, StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException("This file is shared by multiple content entries and cannot be renamed safely.");
        var extension = ContentAssetExtension(entry);
        var target = Path.Combine(Path.GetDirectoryName(source)!, name + extension);
        var samePath = string.Equals(source, target, StringComparison.OrdinalIgnoreCase);
        if (!samePath && (File.Exists(target) || Directory.Exists(target)))
            throw new IOException("An asset with that name already exists in this folder.");
        var assetRoot = Path.GetFullPath(project.AssetRoot);
        var newRelativePath = Path.GetRelativePath(assetRoot, target).Replace('\\', '/');
        var references = new Dictionary<string, ContentEntry>(contentReferences, StringComparer.Ordinal);
        var updates = new Dictionary<string, AssetDocumentUpdate>(StringComparer.OrdinalIgnoreCase);
        foreach (var path in ReferenceDocumentPaths(document.Path, contentDocument?.Path, Path.GetFileName(source)))
        {
            var fullPath = Path.GetFullPath(path);
            if (string.Equals(fullPath, source, StringComparison.OrdinalIgnoreCase))
                continue;
            var original = File.ReadAllBytes(fullPath);
            var xml = GameProject.ReadDocument(fullPath);
            var changed = false;
            foreach (var attribute in xml.DescendantsAndSelf().Properties())
            {
                if (RenamePathReference(attribute.Value, attribute.Name, fullPath, source, target, false) is not { } replacement)
                    continue;
                attribute.Value = replacement;
                changed = true;
            }
            if (changed)
                updates.Add(fullPath, new(fullPath, original, xml));
        }
        if (entry.Id is { Length: > 0 } id)
        {
            if (!contentCatalogs.TryGetValue(id, out var catalogPath))
                throw new InvalidDataException("The asset is missing its catalog reference: " + id);
            var fullPath = Path.GetFullPath(catalogPath);
            if (!updates.TryGetValue(fullPath, out var catalog))
            {
                catalog = new(fullPath, File.ReadAllBytes(fullPath), GameProject.ReadDocument(fullPath));
                updates.Add(fullPath, catalog);
            }
            var entries = catalog.Xml.Children("asset").Where(asset => (string?)asset.Property("id") == id).ToArray();
            if (entries.Length == 0)
                throw new InvalidDataException("The asset catalog entry was not found: " + id);
            foreach (var asset in entries)
            {
                asset.SetProperty("path", newRelativePath);
                asset.SetProperty("name", name);
            }
        }
        if (string.Equals(source, target, StringComparison.Ordinal) && updates.Count == 0 && (entry.Id == null || entry.Name == name))
            return;

        var moved = false;
        var customAssetUpdated = false;
        var written = new List<AssetDocumentUpdate>();
        try
        {
            if (!string.Equals(source, target, StringComparison.Ordinal))
            {
                MoveContentFile(source, target);
                moved = true;
            }
            if (originalCustomAsset != null)
            {
                WriteCustomAssetFile(target, CustomAssetTypes.RenameInstance(originalCustomAsset, entry.Type, name));
                customAssetUpdated = true;
            }
            foreach (var update in updates.Values)
            {
                SaveContentXml(update.Path, update.Xml);
                written.Add(update);
            }
        }
        catch (Exception error)
        {
            var rollbackErrors = new List<Exception>();
            foreach (var update in written.AsEnumerable().Reverse())
                try
                {
                    SaveBytesAtomically(update.Path, update.Original);
                }
                catch (Exception rollbackError) { rollbackErrors.Add(rollbackError); }
            if (moved)
                try
                {
                    MoveContentFile(target, source);
                }
                catch (Exception rollbackError) { rollbackErrors.Add(rollbackError); }
            if (customAssetUpdated)
                try
                {
                    WriteCustomAssetFile(source, originalCustomAsset!);
                }
                catch (Exception rollbackError) { rollbackErrors.Add(rollbackError); }
            if (rollbackErrors.Count > 0)
                throw new AggregateException("Asset rename failed and some changes could not be restored.", [error, .. rollbackErrors]);
            throw;
        }

        project = new(project.FilePath);
        var changedPaths = updates.Keys.ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (string.Equals(source, Path.GetFullPath(document.Path), StringComparison.OrdinalIgnoreCase))
            document.Relocate(target);
        if (changedPaths.Contains(Path.GetFullPath(document.Path)))
        {
            document.Reload(SceneDocument.Load(document.Path));
            viewportDirty = true;
            lastEdit = DateTime.UtcNow;
            Try(RefreshViewport);
        }
        if (contentDocument is { } openContent && changedPaths.Contains(openContent.Path))
        {
            contentDocument = new(openContent.Path);
            contentFileStamp = File.GetLastWriteTimeUtc(openContent.Path);
            buffers.Clear();
        }
        var currentFolder = contentFolder;
        contentDocument = null;
        contentFileStamp = default;
        buffers.Clear();
        RefreshContentIndex();
        contentThumbnails?.Refresh(viewport as BrutalForge.Editor.Contracts.IAssetPreviewSource);
        SelectContentFolder(currentFolder);
        status = $"Renamed {entry.Name} to {name + extension}.";
        viewportDirty = true;
        lastEdit = DateTime.UtcNow;
        Try(RefreshViewport);
        AddConsoleMessage(status, ConsoleSeverity.Info);
    }

    private static string? RenamedAssetPathReference(string value, ContentEntry target, string newPath)
    {
        var normalized = value.Replace('\\', '/');
        var assetsPrefix = normalized.StartsWith("Assets/", StringComparison.OrdinalIgnoreCase);
        var relative = assetsPrefix ? normalized[7..] : normalized;
        if (!string.Equals(relative, target.Path, StringComparison.OrdinalIgnoreCase)
            && !string.Equals(relative, target.PackagePath, StringComparison.OrdinalIgnoreCase))
            return null;
        var renamed = (assetsPrefix ? "Assets/" : "") + newPath;
        return value.Contains('\\') ? renamed.Replace('/', '\\') : renamed;
    }

    /// <summary>
    /// Lower-case ASCII bytes of a file name that JSON stores verbatim, or null when the default
    /// JSON encoder could escape one of its characters (non-ASCII, quotes, &lt;, &gt;, &amp;, +, `).
    /// </summary>
    private static byte[]? RawSearchableName(string? fileName)
    {
        if (string.IsNullOrEmpty(fileName))
            return null;
        var bytes = new byte[fileName.Length];
        for (var i = 0; i < fileName.Length; i++)
        {
            var c = fileName[i];
            if (c < 0x20 || c > 0x7e || c is '"' or '\\' or '\'' or '<' or '>' or '&' or '+' or '`')
                return null;
            bytes[i] = (byte)char.ToLowerInvariant(c);
        }
        return bytes;
    }

    private static bool ContainsAsciiIgnoreCase(ReadOnlySpan<byte> haystack, ReadOnlySpan<byte> lowerNeedle)
    {
        var first = lowerNeedle[0];
        var firstUpper = first is >= (byte)'a' and <= (byte)'z' ? (byte)(first - 32) : first;
        while (haystack.Length >= lowerNeedle.Length)
        {
            var index = haystack.IndexOfAny(first, firstUpper);
            if (index < 0 || haystack.Length - index < lowerNeedle.Length)
                return false;
            var candidate = haystack.Slice(index, lowerNeedle.Length);
            var match = true;
            for (var i = 1; i < lowerNeedle.Length; i++)
            {
                var b = candidate[i];
                if ((b is >= (byte)'A' and <= (byte)'Z' ? (byte)(b + 32) : b) != lowerNeedle[i])
                {
                    match = false;
                    break;
                }
            }
            if (match)
                return true;
            haystack = haystack[(index + 1)..];
        }
        return false;
    }

    private static void MoveContentFile(string source, string target)
    {
        if (!string.Equals(source, target, StringComparison.OrdinalIgnoreCase))
        {
            File.Move(source, target);
            return;
        }
        var temporary = source + ".rename-" + Guid.NewGuid().ToString("N");
        File.Move(source, temporary);
        try
        {
            File.Move(temporary, target);
        }
        catch { if (File.Exists(temporary)) File.Move(temporary, source); throw; }
    }

    private AssetReferenceLocation[] FindAssetReferences(ContentEntry target, IReadOnlyDictionary<string, ContentEntry> references, string documentPath, string? contentPath)
    {
        references = WithPrefabReferences(target, references);
        var targetPath = Path.GetFullPath(ContentFullPath(target));
        var results = new System.Collections.Concurrent.ConcurrentBag<AssetReferenceLocation>();
        // Only documents whose bytes mention the target are parsed (levels are tens of MB each), several at once.
        var paths = ReferenceDocumentPaths(documentPath, contentPath, needles: ReferenceNeedles(target, references))
            .Where(path => !string.Equals(Path.GetFullPath(path), targetPath, StringComparison.OrdinalIgnoreCase)).ToArray();
        void Scan(string path)
        {
            var xml = GameProject.ReadDocument(path);
            foreach (var attribute in xml.DescendantsAndSelf().Properties())
            {
                if (!IsAssetReferenceAttribute(attribute.Name) || !ReferencesAsset(attribute.Value, target, references))
                    continue;
                results.Add(new(path, Path.GetRelativePath(project.Root, path).Replace('\\', '/'), ReferenceContext(attribute)));
            }
        }
        try { Parallel.ForEach(paths, new ParallelOptions { MaxDegreeOfParallelism = Math.Clamp(Environment.ProcessorCount / 2, 1, 6) }, Scan); }
        catch (AggregateException error) when (error.InnerExceptions.Count > 0)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error.InnerExceptions[0]).Throw();
        }
        return results.OrderBy(reference => reference.DisplayPath, StringComparer.OrdinalIgnoreCase)
            .ThenBy(reference => reference.Context, StringComparer.OrdinalIgnoreCase).ToArray();
    }

    /// <param name="mentionedFileName">
    /// When set, documents whose raw bytes never contain this file name are skipped before parsing.
    /// Path references must end with the file name, so those documents cannot need an update.
    /// </param>
    /// <param name="needles">When set, documents whose raw bytes contain none of these (lower-case ASCII, see <see cref="ReferenceNeedles"/>) are skipped.</param>
    private string[] ReferenceDocumentPaths(string documentPath, string? contentPath, string? mentionedFileName = null, IReadOnlyList<byte[]>? needles = null)
    {
        var mention = RawSearchableName(mentionedFileName);
        var candidates = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void Add(string path)
        {
            if (!BrutalForge.Runtime.Documents.AssetDocument.IsSource(path) || !File.Exists(path))
                return;
            var fullPath = Path.GetFullPath(path);
            if (seen.Add(fullPath))
                candidates.Add(fullPath);
        }
        void Scan(string directory)
        {
            foreach (var child in Directory.EnumerateDirectories(directory))
                if (!IgnoredContentFolder(Path.GetFileName(child)))
                    Scan(child);
            foreach (var file in Directory.EnumerateFiles(directory).Where(BrutalForge.Runtime.Documents.AssetDocument.IsSource))
                Add(file);
        }
        Scan(project.AssetRoot);
        Add(project.FilePath);
        foreach (var scene in project.Scenes)
        {
            Add(scene.Path);
            Add(project.EditorDocumentPath(scene.Path));
        }
        Add(documentPath);
        if (contentPath != null)
            Add(contentPath);
        // Reading and searching tens of MB per level: several files at once.
        var keep = new bool[candidates.Count];
        // All needles in one vectorized pass; Latin-1 maps each byte to one char, so ASCII needles match UTF-8 text.
        var search = needles == null ? null : System.Buffers.SearchValues.Create(needles.Select(needle => System.Text.Encoding.ASCII.GetString(needle)).ToArray(), StringComparison.OrdinalIgnoreCase);
        bool Mentions(byte[] bytes)
        {
            var chars = System.Buffers.ArrayPool<char>.Shared.Rent(bytes.Length);
            try
            {
                var count = System.Text.Encoding.Latin1.GetChars(bytes, chars);
                return chars.AsSpan(0, count).IndexOfAny(search!) >= 0;
            }
            finally { System.Buffers.ArrayPool<char>.Shared.Return(chars); }
        }
        try
        {
            Parallel.For(0, candidates.Count, new ParallelOptions { MaxDegreeOfParallelism = Math.Clamp(Environment.ProcessorCount / 2, 1, 6) }, i =>
            {
                var bytes = File.ReadAllBytes(candidates[i]);
                if (mention != null && !ContainsAsciiIgnoreCase(bytes, mention))
                    return;
                if (search != null && !Mentions(bytes))
                {
                    // Cannot reference the target, but a corrupt asset must still fail the scan as parsing it would.
                    if (IsReferenceDocument(bytes))
                        RequireWellFormedJson(bytes, candidates[i]);
                    return;
                }
                keep[i] = IsReferenceDocument(bytes);
            });
        }
        catch (AggregateException error) when (error.InnerExceptions.Count > 0)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error.InnerExceptions[0]).Throw();
        }
        return candidates.Where((_, i) => keep[i]).Order(StringComparer.OrdinalIgnoreCase).ToArray();
    }

    private static void RequireWellFormedJson(byte[] bytes, string path)
    {
        var payload = bytes.AsSpan();
        if (payload.StartsWith(new byte[] { 0xef, 0xbb, 0xbf }))
            payload = payload[3..];
        try
        {
            var reader = new System.Text.Json.Utf8JsonReader(payload, new System.Text.Json.JsonReaderOptions { MaxDepth = 256 });
            while (reader.Read()) { }
        }
        catch (System.Text.Json.JsonException error) { throw new InvalidDataException("Malformed JSON asset " + path + ": " + error.Message, error); }
    }

    /// <summary>
    /// Text a document must contain to reference <paramref name="target"/> under <see cref="ReferencesAsset"/>: each ID that
    /// names it, the last segment of each path that names it, and (prefabs) its GUID. Needles containing a shorter needle
    /// are dropped. Null when some reference cannot be searched for as plain text, so every document is read.
    /// </summary>
    private static List<byte[]>? ReferenceNeedles(ContentEntry target, IReadOnlyDictionary<string, ContentEntry> references)
    {
        var texts = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        bool Add(string? value)
        {
            if (string.IsNullOrEmpty(value))
                return true;
            var normalized = value.Replace('\\', '/').TrimEnd('/');
            var segment = normalized[(normalized.LastIndexOf('/') + 1)..];
            if (segment.Length < 4 || RawSearchableName(segment) == null)
                return false;
            texts.Add(segment);
            return true;
        }
        foreach (var (key, entry) in references)
            if (TargetEntry(entry, target) && !Add(key))
                return null;
        if (!Add(target.Path) || !Add(target.PackagePath))
            return null;
        if (target.Id is { Length: > 0 } id && (!Add(id) || target.Type == "Engine.GameObject" && GlobalGuid(id) is { } guid && !Add(guid)))
            return null;
        var kept = new List<string>();
        foreach (var text in texts.OrderBy(text => text.Length))
            if (!kept.Any(shorter => text.Contains(shorter, StringComparison.OrdinalIgnoreCase)))
                kept.Add(text);
        return kept.Select(text => RawSearchableName(text)!).ToList();
    }

    private static bool IsAssetReferenceAttribute(string name) => name is "ref" or "mesh" or "sprite" or "texture" or "prefabSource" or "asset";

    private IReadOnlyDictionary<string, ContentEntry> WithPrefabReferences(ContentEntry target, IReadOnlyDictionary<string, ContentEntry> references)
    {
        if (!IsPrefabAsset(target))
            return references;
        var path = ContentFullPath(target);
        if (!File.Exists(path))
            return references;
        var result = new Dictionary<string, ContentEntry>(references, StringComparer.Ordinal);
        foreach (var id in GameProject.ReadDocument(path).DescendantsAndSelf().Properties("id"))
            result[id.Value] = target;
        return result;
    }

    private static bool ReferencesAsset(string value, ContentEntry target, IReadOnlyDictionary<string, ContentEntry> references)
    {
        if (string.IsNullOrEmpty(value))
            return false;
        if (TargetEntry(references.GetValueOrDefault(value), target))
            return true;
        var normalized = value.Replace('\\', '/');
        if (normalized.StartsWith("Assets/", StringComparison.OrdinalIgnoreCase))
            normalized = normalized[7..];
        if (TargetEntry(references.GetValueOrDefault(normalized), target))
            return true;
        if (string.Equals(normalized, target.Path, StringComparison.OrdinalIgnoreCase) || string.Equals(normalized, target.PackagePath, StringComparison.OrdinalIgnoreCase))
            return true;
        if (target.Id is not { Length: > 0 } targetId || target.Type != "Engine.GameObject")
            return false;
        var targetGuid = GlobalGuid(targetId);
        var valueGuid = GlobalGuid(value);
        return targetGuid != null && string.Equals(targetGuid, valueGuid, StringComparison.Ordinal);
    }

    private static bool TargetEntry(ContentEntry? candidate, ContentEntry target) => candidate != null
        && (candidate.Id is { Length: > 0 } id && id == target.Id || string.Equals(candidate.PackagePath, target.PackagePath, StringComparison.OrdinalIgnoreCase));

    private static string ReferenceContext(AssetProperty attribute)
    {
        var field = attribute.Parent!;
        var entity = field.Name == "entity" ? field : field.Ancestors("entity").FirstOrDefault();
        var component = field.Name == "component" ? field : field.Ancestors("component").FirstOrDefault();
        var owner = (string?)entity?.Property("name") ?? (string?)component?.Property("type") ?? field.Name;
        var componentName = (string?)component?.Property("type");
        var fieldName = (string?)field.Property("name") ?? attribute.Name;
        return componentName == null ? owner + " / " + fieldName : owner + " / " + componentName + " / " + fieldName;
    }

    private void DrawContentAssetActionDialog()
    {
        if (contentAssetDeleteTask is { IsCompleted: true } deletion)
        {
            contentAssetDeleteTask = null;
            try
            {
                var result = deletion.GetAwaiter().GetResult();
                if (contentAssetActionTarget is { } deleted)
                    CompleteContentAssetDeletion(deleted, contentAssetDeleteReplacement, contentAssetDeleteForce, result);
                contentAssetDeleteReplacement = null;
                openContentAssetAction = false;
            }
            catch (Exception error)
            {
                contentAssetDeleteReplacement = null;
                contentAssetDeleteError = error;
                AddConsoleMessage(error.ToString(), ConsoleSeverity.Error);
            }
        }
        if (!openContentAssetAction)
            return;
        var viewport = ImGui.GetMainViewport();
        ImGui.SetNextWindowViewport(viewport.ID);
        ImGui.SetNextWindowPos(viewport.Pos + viewport.Size * .5f, ImGuiCond.Appearing, new float2(.5f));
        ImGui.SetNextWindowSize(new float2(620, 440), ImGuiCond.FirstUseEver);
        var title = U8.Get("Asset action: " + (contentAssetActionTarget?.Name ?? "Asset") + "###ContentAssetAction");
        if (!ImGui.Begin(title, ref openContentAssetAction, ImGuiWindowFlags.AlwaysAutoResize | ImGuiWindowFlags.NoSavedSettings | ImGuiWindowFlags.NoDocking))
        {
            ImGui.End();
            return;
        }
        var target = contentAssetActionTarget;
        if (target == null)
        {
            ImGui.Text("No asset selected."u8);
            ImGui.End();
            return;
        }
        ImGui.TextWrapped(U8.Get(contentAssetAction == ContentAssetAction.Delete ? $"Delete {target.Name}?" : $"References to {target.Name}"));
        if (contentAssetReferenceTask is { IsCompleted: true } searchTask)
        {
            contentAssetReferenceTask = null;
            try
            {
                contentAssetReferences = searchTask.GetAwaiter().GetResult();
            }
            catch (Exception error) { contentAssetReferenceError = error; AddConsoleMessage(error.ToString(), ConsoleSeverity.Error); }
        }
        if (contentAssetReferenceTask is { IsCompleted: false })
            ImGui.Text("Searching project references..."u8);
        else if (contentAssetReferenceError != null)
            ImGui.TextWrapped(U8.Get("Could not search for references: " + contentAssetReferenceError.Message));
        else if (contentAssetReferences is { } matches)
        {
            if (contentAssetAction == ContentAssetAction.Delete)
            {
                if (contentAssetDirectDelete)
                    ImGui.TextWrapped("This file will be permanently deleted. Existing references will not be changed."u8);
                else if (matches.Length == 0)
                    ImGui.TextWrapped("No project references were found. The asset will be permanently deleted."u8);
                else
                {
                    ImGui.TextWrapped(U8.Get($"This asset is referenced in {matches.Length} places. Choose a replacement to update those references before deleting it."));
                    DrawContentAssetReplacementPicker(target);
                }
            }
            else
                ImGui.Text(U8.Get(matches.Length == 0 ? "No references found." : $"{matches.Length} references found."));
            if (matches.Length > 0 && ImGui.BeginChild("Asset references"u8, new float2(560, 190)))
            {
                for (var i = 0; i < matches.Length; i++)
                {
                    var match = matches[i];
                    ImGui.PushID(i);
                    if (ImGui.SmallButton("Ping"u8))
                        Try(() => PingAssetReference(match));
                    ImGui.SameLine();
                    ImGui.TextWrapped(U8.Get(match.DisplayPath + " — " + match.Context));
                    ImGui.PopID();
                }
                ImGui.EndChild();
            }
            else if (matches.Length > 0)
                ImGui.EndChild();
        }
        if (contentAssetAction == ContentAssetAction.Delete)
            DrawDeleteAssetButtons(target);
        else if (ImGui.Button("Close"u8))
            openContentAssetAction = false;
        ImGui.End();
    }

    private void PingAssetReference(AssetReferenceLocation reference)
    {
        var path = Path.GetFullPath(reference.FilePath);
        var root = Path.GetFullPath(project.AssetRoot).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        if (path.StartsWith(root, StringComparison.OrdinalIgnoreCase))
        {
            RevealContentReference(Path.GetRelativePath(project.AssetRoot, path).Replace('\\', '/'));
            return;
        }
        if (project.Scenes.FirstOrDefault(scene => string.Equals(scene.Path, path, StringComparison.OrdinalIgnoreCase)
            || string.Equals(project.EditorDocumentPath(scene.Path), path, StringComparison.OrdinalIgnoreCase)) is { } scene)
            Open(scene.Path);
    }

    private void DrawContentAssetReplacementPicker(ContentEntry target)
    {
        var candidates = contentEntries.Where(entry => entry.Type == target.Type && !TargetEntry(entry, target)).ToArray();
        ImGui.SetNextItemWidth(360);
        ImGui.InputTextWithHint("##replacement-search"u8, "Filter replacement assets..."u8, contentAssetReplacementSearch);
        var replacementName = contentAssetReplacement == null ? "Select replacement asset..." : contentAssetReplacement.Name;
        if (ImGui.BeginCombo("##replacement-asset"u8, U8.Get(replacementName)))
        {
            var filter = contentAssetReplacementSearch.ToString();
            foreach (var candidate in candidates.Where(entry => (entry.Name + " " + entry.Path).Contains(filter, StringComparison.OrdinalIgnoreCase)))
            {
                ImGui.PushID(U8.Get(candidate.Id ?? candidate.Path));
                if (ImGui.Selectable(U8.Get(candidate.Name + " — " + candidate.Path), contentAssetReplacement is { } selected && TargetEntry(candidate, selected)))
                    contentAssetReplacement = candidate;
                ImGui.PopID();
            }
            ImGui.EndCombo();
        }
        if (candidates.Length == 0)
            ImGui.TextWrapped("No other assets of the same type are available as replacements."u8);
    }

    private void DrawDeleteAssetButtons(ContentEntry target)
    {
        if (contentAssetDeleteTask is { IsCompleted: false })
        {
            ImGui.Text(contentAssetDeleteForce ? "Force deleting asset..."u8 : "Replacing references and deleting asset..."u8);
            return;
        }
        if (contentAssetDeleteError != null)
            ImGui.TextWrapped(U8.Get("Could not delete the asset: " + contentAssetDeleteError.Message));
        var scanning = contentAssetReferenceTask != null || contentAssetReferenceError != null || contentAssetReferences == null;
        var hasReferences = contentAssetReferences is { Length: > 0 };
        if (hasReferences)
        {
            ImGui.BeginDisabled(scanning || contentAssetReplacement == null);
            if (ImGui.Button("Replace References & Delete"u8))
                Try(() => StartAssetDeletion(target, false));
            ImGui.EndDisabled();
        }
        else
        {
            ImGui.BeginDisabled(scanning);
            if (ImGui.Button(contentAssetDirectDelete ? "Delete File"u8 : "Delete Asset"u8))
                Try(() => StartAssetDeletion(target, contentAssetDirectDelete));
            ImGui.EndDisabled();
        }
        if (!contentAssetDirectDelete && (scanning || hasReferences))
        {
            ImGui.SameLine();
            if (ImGui.Button("Force Delete"u8))
                Try(() => StartAssetDeletion(target, true));
            ImGui.TextWrapped("Force Delete skips reference checks and leaves existing references unchanged; they may no longer resolve."u8);
        }
        ImGui.SameLine();
        if (ImGui.Button("Cancel"u8))
            openContentAssetAction = false;
    }

    private void StartAssetDeletion(ContentEntry target, bool forceDelete)
    {
        RequireWritable(ContentFullPath(target));
        if (contentAssetReferences is { Length: > 0 } && !forceDelete && contentAssetReplacement == null)
            return;
        FlushContentAsset();
        if (document.Dirty)
            document.Save();
        var entries = contentEntries.ToArray();
        var catalogs = new Dictionary<string, string>(contentCatalogs, StringComparer.Ordinal);
        var references = new Dictionary<string, ContentEntry>(contentReferences, StringComparer.Ordinal);
        var replacement = forceDelete ? null : contentAssetReplacement;
        var documentPath = document.Path;
        var contentPath = contentDocument?.Path;
        contentAssetDeleteReplacement = replacement;
        contentAssetDeleteForce = forceDelete;
        contentAssetDeleteTask = BackgroundJobs.RunAsync(() => ReplaceReferencesAndDeleteAsset(target, replacement, entries, catalogs, references, documentPath, contentPath, forceDelete), "Delete asset");
    }

    private AssetDeletionResult ReplaceReferencesAndDeleteAsset(ContentEntry target, ContentEntry? replacement, ContentEntry[] entries, IReadOnlyDictionary<string, string> catalogs, IReadOnlyDictionary<string, ContentEntry> references, string documentPath, string? contentPath, bool forceDelete)
    {
        var targetPath = Path.GetFullPath(ContentFullPath(target));
        var assetRoot = Path.GetFullPath(project.AssetRoot).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        if (!targetPath.StartsWith(assetRoot, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Content must be inside the project Assets folder.");
        if (!File.Exists(targetPath))
            throw new FileNotFoundException("Asset file was not found.", targetPath);
        if (string.Equals(targetPath, Path.GetFullPath(documentPath), StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Close the active scene or prefab before deleting its asset file.");
        if (Path.GetFileName(targetPath).Equals("assets.json", StringComparison.OrdinalIgnoreCase)
            || catalogs.Values.Any(path => string.Equals(Path.GetFullPath(path), targetPath, StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException("An asset catalog cannot be deleted from the Content Browser.");
        if (!forceDelete)
            references = WithPrefabReferences(target, references);
        var matches = forceDelete ? [] : FindAssetReferences(target, references, documentPath, contentPath);
        if (matches.Length > 0 && replacement == null && !forceDelete)
            throw new InvalidOperationException("The asset is still referenced. Select a replacement or choose Force Delete.");
        if (replacement != null && (replacement.Type != target.Type || TargetEntry(replacement, target)))
            throw new InvalidOperationException("Choose a different replacement asset of the same type.");
        if (replacement != null && matches.Any(match => string.Equals(Path.GetFullPath(match.FilePath), Path.GetFullPath(ContentFullPath(replacement)), StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException("The replacement asset itself references the asset being deleted. Choose a different replacement.");
        var replacementValue = replacement?.Id ?? replacement?.Path ?? "";
        var updates = new Dictionary<string, AssetDocumentUpdate>(StringComparer.OrdinalIgnoreCase);
        AssetDocumentUpdate LoadUpdate(string path)
        {
            var fullPath = Path.GetFullPath(path);
            if (updates.TryGetValue(fullPath, out var existing))
                return existing;
            var original = File.ReadAllBytes(fullPath);
            var xml = GameProject.ReadDocument(fullPath);
            var update = new AssetDocumentUpdate(fullPath, original, xml);
            updates.Add(fullPath, update);
            return update;
        }
        var updatedPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (PrepareSceneDeletion(path => string.Equals(path, targetPath, StringComparison.OrdinalIgnoreCase)) is { } sceneUpdate)
        {
            updates.Add(sceneUpdate.Path, sceneUpdate);
            updatedPaths.Add(sceneUpdate.Path);
        }
        var prefabSourceMap = replacement != null && IsPrefabAsset(target) ? BuildPrefabSourceMap(targetPath, ContentFullPath(replacement)) : null;
        foreach (var path in forceDelete ? Enumerable.Empty<string>() : matches.Select(match => match.FilePath).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var update = LoadUpdate(path);
            var changed = false;
            foreach (var attribute in update.Xml.DescendantsAndSelf().Properties())
                if (IsAssetReferenceAttribute(attribute.Name) && ReferencesAsset(attribute.Value, target, references))
                {
                    attribute.Value = attribute.Name == "prefabSource"
                        ? MapPrefabSourceReference(attribute.Value, prefabSourceMap)
                        : replacementValue;
                    changed = true;
                }
            if (changed)
                updatedPaths.Add(update.Path);
        }
        if (target.Id is { Length: > 0 } id)
        {
            if (!catalogs.TryGetValue(id, out var catalogPath))
                throw new InvalidDataException("The asset is missing its catalog reference: " + id);
            var catalog = LoadUpdate(catalogPath);
            var removed = catalog.Xml.Children("asset").Where(asset => (string?)asset.Property("id") == id).ToArray();
            if (removed.Length == 0)
                throw new InvalidDataException("The asset catalog entry was not found: " + id);
            foreach (var asset in removed)
                asset.Remove();
            updatedPaths.Add(catalog.Path);
        }
        else if (target.Source.Length > 0)
            throw new InvalidDataException("An imported asset is missing its catalog ID: " + target.Path);
        var sharedPath = entries.Any(entry => !string.Equals(entry.Id, target.Id, StringComparison.Ordinal)
            && string.Equals(Path.GetFullPath(ContentFullPath(entry)), targetPath, StringComparison.OrdinalIgnoreCase));
        var written = new List<AssetDocumentUpdate>();
        try
        {
            foreach (var update in updates.Values.Where(update => updatedPaths.Contains(update.Path)))
            {
                SaveContentXml(update.Path, update.Xml);
                written.Add(update);
            }
            if (!sharedPath)
                File.Delete(targetPath);
            if (target.Id is { Length: > 0 } customId && customAssetTypes.TryGet(target.Type, out _))
            {
                var sourceDirectory = CustomAssetTypes.SourceDirectory(project.AssetRoot, customId);
                if (Directory.Exists(sourceDirectory))
                    try
                    {
                        Directory.Delete(sourceDirectory, true);
                    }
                    catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
            }
        }
        catch (Exception error)
        {
            List<Exception>? rollbackErrors = null;
            foreach (var update in written.AsEnumerable().Reverse())
            {
                try
                {
                    SaveBytesAtomically(update.Path, update.Original);
                }
                catch (Exception rollbackError) { (rollbackErrors ??= []).Add(rollbackError); }
            }
            if (rollbackErrors is { Count: > 0 })
                throw new AggregateException("Asset deletion failed and some references could not be restored.", [error, .. rollbackErrors]);
            throw;
        }
        if (!sharedPath && AssetDocument.IsSource(targetPath))
            try { File.Delete(AssetDocument.CachePath(targetPath)); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        return new(written.Select(update => update.Path).ToArray(), prefabSourceMap);
    }

    private static Dictionary<string, AssetNode> BuildPrefabSourceMap(string sourcePath, string replacementPath)
    {
        var source = GameProject.ReadDocument(sourcePath).Descendants("entity").ToArray();
        var replacements = GameProject.ReadDocument(replacementPath).Descendants("entity").ToArray();
        var byPath = replacements.GroupBy(EntityPathKey, StringComparer.Ordinal).ToDictionary(group => group.Key, group => group.First(), StringComparer.Ordinal);
        return source.ToDictionary(entity => (string)entity.Property("id")!, entity => byPath.GetValueOrDefault(EntityPathKey(entity))!, StringComparer.Ordinal);
    }

    private static string EntityPathKey(AssetNode entity)
    {
        var hierarchy = entity.AncestorsAndSelf("entity").Reverse().ToArray();
        return string.Join("/", hierarchy.Select((node, index) => (index == 0 ? "" : (string?)node.Property("name")) + "#" + node.SiblingsBefore("entity").Count()));
    }

    private static string MapPrefabSourceReference(string value, Dictionary<string, AssetNode>? sourceMap)
    {
        if (sourceMap == null)
            throw new InvalidOperationException("Prefab instances require a prefab replacement asset.");
        sourceMap.TryGetValue(value, out var replacement);
        if (replacement == null)
        {
            var fileId = GlobalFileId(value);
            if (fileId != null)
                replacement = sourceMap.FirstOrDefault(item => GlobalFileId(item.Key) == fileId).Value;
        }
        if (replacement?.Property("id") is not { } id)
            throw new InvalidOperationException("The replacement prefab does not have a matching object for a referenced prefab child.");
        return id.Value;
    }

    private void CompleteContentAssetDeletion(ContentEntry target, ContentEntry? replacement, bool forceDelete, AssetDeletionResult result)
    {
        if (result.ChangedPaths.Contains(project.FilePath, StringComparer.OrdinalIgnoreCase))
            project = new(project.FilePath);

        var targetPath = Path.GetFullPath(ContentFullPath(target));
        var changedPaths = result.ChangedPaths;
        var referenceReplacement = forceDelete ? null : replacement;
        if (contentDocument != null && string.Equals(contentDocument.Path, targetPath, StringComparison.OrdinalIgnoreCase))
        {
            contentDocument = null;
            inspectedContent = null;
            contentInspectorActive = false;
            contentSelection = null;
            buffers.Clear();
        }
        else if (contentDocument != null)
        {
            var diskChanged = changedPaths.Contains(contentDocument.Path, StringComparer.OrdinalIgnoreCase);
            if (diskChanged && !contentDocument.Dirty)
            {
                contentDocument = new(contentDocument.Path);
                contentFileStamp = File.GetLastWriteTimeUtc(contentDocument.Path);
                buffers.Clear();
                if (referenceReplacement is { } selectedReplacement && HasAssetReferences(contentDocument.Root, target))
                {
                    contentDocument.Change(() => ReplaceAssetReferences(contentDocument.Root, target, selectedReplacement, result.PrefabSourceMap));
                    contentDocument.Save();
                    contentFileStamp = File.GetLastWriteTimeUtc(contentDocument.Path);
                    buffers.Clear();
                }
            }
            else
            {
                if (diskChanged)
                    contentDocument.AcceptExternalChange();
                var replaced = false;
                if (referenceReplacement is { } selectedReplacement && HasAssetReferences(contentDocument.Root, target))
                {
                    contentDocument.Change(() => ReplaceAssetReferences(contentDocument.Root, target, selectedReplacement, result.PrefabSourceMap));
                    replaced = true;
                }
                if (diskChanged || replaced)
                {
                    contentDocument.Save();
                    contentFileStamp = File.GetLastWriteTimeUtc(contentDocument.Path);
                    buffers.Clear();
                }
            }
        }
        var documentChanged = changedPaths.Contains(Path.GetFullPath(document.Path), StringComparer.OrdinalIgnoreCase);
        if (documentChanged && !document.Dirty)
        {
            document.Reload(SceneDocument.Load(document.Path));
            if (referenceReplacement is { } selectedReplacement && HasAssetReferences(document.Scene.Root, target))
            {
                document.Change(() => ReplaceAssetReferences(document.Scene.Root, target, selectedReplacement, result.PrefabSourceMap));
                document.Save();
            }
        }
        else
        {
            if (documentChanged)
                document.AcceptExternalChange();
            var replaced = false;
            if (referenceReplacement is { } selectedReplacement && HasAssetReferences(document.Scene.Root, target))
            {
                document.Change(() => ReplaceAssetReferences(document.Scene.Root, target, selectedReplacement, result.PrefabSourceMap));
                replaced = true;
            }
            if (documentChanged || replaced)
                document.Save();
        }
        if (documentChanged || referenceReplacement != null)
        {
            viewportDirty = true;
            lastEdit = DateTime.UtcNow;
            Try(RefreshViewport);
        }
        contentAssetActionTarget = null;
        contentAssetReferences = null;
        contentAssetReferenceError = null;
        contentAssetReplacement = null;
        contentSelection = null;
        contentAssetSelection.Clear();
        contentAssetSelectionAnchor = null;
        RefreshContentIndex();
        contentThumbnails?.Refresh(viewport as BrutalForge.Editor.Contracts.IAssetPreviewSource);
    }

    private bool HasAssetReferences(AssetNode xml, ContentEntry target)
        => xml.DescendantsAndSelf().Properties().Any(attribute => IsAssetReferenceAttribute(attribute.Name)
            && ReferencesAsset(attribute.Value, target, contentReferences));

    private bool ReplaceAssetReferences(AssetNode xml, ContentEntry target, ContentEntry replacement, Dictionary<string, AssetNode>? prefabSourceMap)
    {
        var value = replacement.Id ?? replacement.Path;
        var changed = false;
        foreach (var attribute in xml.DescendantsAndSelf().Properties())
        {
            if (!IsAssetReferenceAttribute(attribute.Name) || !ReferencesAsset(attribute.Value, target, contentReferences))
                continue;
            attribute.Value = attribute.Name == "prefabSource"
                ? MapPrefabSourceReference(attribute.Value, prefabSourceMap) : value;
            changed = true;
        }
        return changed;
    }

    private static void SaveBytesAtomically(string path, byte[] bytes)
    {
        var temporary = path + ".tmp-" + Guid.NewGuid().ToString("N");
        try
        {
            File.WriteAllBytes(temporary, bytes);
            File.Move(temporary, path, true);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }
}
