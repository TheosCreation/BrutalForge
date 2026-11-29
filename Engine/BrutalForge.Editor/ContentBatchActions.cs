using Brutal.ImGuiApi;
using Brutal.Numerics;
using BrutalForge.Runtime.Text;
using BrutalForge.Runtime.Threading;
using BrutalForge.Runtime.Documents;
using BrutalForge.Editor.Contracts;

namespace BrutalForge.Editor;

public sealed partial class EditorApp
{
    private ContentDeleteBatch? contentDeleteBatch;
    private bool openContentDeleteBatch;
    private Task<AssetReferenceLocation[]>? contentBatchReferenceTask;
    private AssetReferenceLocation[]? contentBatchReferences;
    private Exception? contentBatchError;
    private Task<string[]>? contentBatchDeleteTask;

    private void WaitForContentOperations()
    {
        // Do not tear down the editor while a worker owns staged files or is
        // writing their catalog. Keep task ownership until UI completion too.
        Task?[] pending = [contentAssetDeleteTask, contentBatchDeleteTask, contentAssetReferenceTask, contentBatchReferenceTask, contentIndexTask];
        foreach (var task in pending)
        {
            if (task == null)
                continue;
            try
            {
                task.GetAwaiter().GetResult();
            }
            catch (Exception error) { AddConsoleMessage(error.ToString(), ConsoleSeverity.Error); }
        }
    }

    private void RequestDeleteContentSelection(ContentEntry? contextAsset = null, string? contextFolder = null)
    {
        if (documentLoad != null || ContentAssetDeletionRunning)
            throw new InvalidOperationException("Wait for the current document or asset operation to finish first.");
        ContentEntry[] assets;
        string[] folders;
        if (contextAsset != null && !IsContentAssetSelected(contextAsset))
        {
            assets = [contextAsset];
            folders = [];
        }
        else if (contextFolder != null && !IsContentFolderSelected(contextFolder))
        {
            assets = [];
            folders = [contextFolder];
        }
        else
        {
            var selectedAssets = new HashSet<string>(contentAssetSelection, StringComparer.Ordinal);
            if (selectedAssets.Count == 0 && contentSelection != null)
                selectedAssets.Add(contentSelection);
            assets = contentEntries.Where(entry => selectedAssets.Contains(entry.Id ?? entry.Path)).ToArray();
            folders = contentFolderSelections.Count > 0 ? contentFolderSelections.ToArray()
                : contentFolderSelection is { } selectedFolder ? [selectedFolder] : [];
        }
        if (folders.Contains(""))
            throw new InvalidOperationException("The project Assets folder cannot be deleted.");
        folders = folders.Where(folder => !folders.Any(parent => parent != folder && folder.StartsWith(parent + "/", StringComparison.OrdinalIgnoreCase)))
            .Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase).ToArray();
        assets = assets.Where(entry => !folders.Any(folder => entry.Path.StartsWith(folder + "/", StringComparison.OrdinalIgnoreCase)))
            .DistinctBy(entry => entry.Id ?? entry.Path).ToArray();
        var batch = new ContentDeleteBatch(assets, folders);
        if (batch.Count == 0)
            return;
        if (batch.Count == 1)
        {
            openContentDeleteBatch = false;
            contentDeleteBatch = null;
            if (assets.Length == 1)
                RequestContentAssetAction(assets[0], ContentAssetAction.Delete);
            else
                RequestDeleteContentFolder(folders[0]);
            return;
        }
        FlushContentAsset();
        if (document.Dirty)
            document.Save();
        contentDeleteBatch = batch;
        openContentDeleteBatch = true;
        openContentAssetAction = false;
        contentBatchReferences = null;
        contentBatchError = null;
        contentBatchDeleteTask = null;
        var entries = contentEntries.ToArray();
        var documentPath = document.Path;
        contentBatchReferenceTask = null;
        if (ContentBatchTargets(batch, entries).Any(ContentAssetNeedsReferenceScan))
            contentBatchReferenceTask = BackgroundJobs.RunAsync(() => FindContentBatchReferences(batch, entries, documentPath), "Find selected asset references");
        else
            contentBatchReferences = [];
    }

    private static ContentEntry[] ContentBatchTargets(ContentDeleteBatch batch, ContentEntry[] entries) =>
        batch.Assets.Concat(entries.Where(entry => batch.Folders.Any(folder => entry.Path.StartsWith(folder + "/", StringComparison.OrdinalIgnoreCase))))
            .DistinctBy(entry => entry.Id ?? entry.Path).ToArray();

    private AssetReferenceLocation[] FindContentBatchReferences(ContentDeleteBatch batch, ContentEntry[] entries, string documentPath)
    {
        var targets = ContentBatchTargets(batch, entries);
        IReadOnlyDictionary<string, ContentEntry> references = new Dictionary<string, ContentEntry>(contentReferences, StringComparer.Ordinal);
        foreach (var target in targets.Where(IsPrefabAsset))
            references = WithPrefabReferences(target, references);
        var targetPaths = targets.Select(entry => Path.GetFullPath(ContentFullPath(entry))).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var folders = batch.Folders.Select(folder => Path.GetFullPath(Path.Combine(project.AssetRoot, folder)) + Path.DirectorySeparatorChar).ToArray();
        var results = new List<AssetReferenceLocation>();
        foreach (var path in ReferenceDocumentPaths(documentPath, null))
        {
            if (targetPaths.Contains(path) || folders.Any(folder => path.StartsWith(folder, StringComparison.OrdinalIgnoreCase)))
                continue;
            var xml = BrutalForge.Runtime.Projects.GameProject.ReadDocument(path);
            foreach (var attribute in xml.DescendantsAndSelf().Properties())
                if (IsAssetReferenceAttribute(attribute.Name) && targets.Any(target => ReferencesAsset(attribute.Value, target, references)))
                    results.Add(new(path, Path.GetRelativePath(project.Root, path).Replace('\\', '/'), ReferenceContext(attribute)));
        }
        return results.ToArray();
    }

    private void StartContentBatchDeletion(bool forceDelete)
    {
        if (contentDeleteBatch is not { } batch || ContentAssetDeletionRunning)
            return;
        foreach (var entry in ContentBatchTargets(batch, contentEntries.ToArray())) RequireWritable(ContentFullPath(entry));
        FlushContentAsset();
        if (document.Dirty)
            document.Save();
        var entries = contentEntries.ToArray();
        var catalogs = new Dictionary<string, string>(contentCatalogs, StringComparer.Ordinal);
        var documentPath = document.Path;
        contentBatchError = null;
        contentBatchDeleteTask = BackgroundJobs.RunAsync(() => DeleteContentBatch(batch, entries, catalogs, documentPath, forceDelete), "Delete selected content");
    }

    private void DrawContentBatchDeleteDialog()
    {
        if (contentBatchDeleteTask is { IsCompleted: true } deletion)
        {
            contentBatchDeleteTask = null;
            try
            {
                var deleted = deletion.GetAwaiter().GetResult();
                project = new(project.FilePath);
                if (contentDocument != null && deleted.Any(path => string.Equals(contentDocument.Path, path, StringComparison.OrdinalIgnoreCase)
                    || contentDocument.Path.StartsWith(path + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)))
                {
                    contentDocument = null;
                    inspectedContent = null;
                    contentInspectorActive = false;
                    buffers.Clear();
                }
                ClearContentBrowserSelection();
                while (contentFolder.Length > 0 && !Directory.Exists(Path.Combine(project.AssetRoot, contentFolder)))
                    contentFolder = contentFolder.Contains('/') ? contentFolder[..contentFolder.LastIndexOf('/')] : "";
                RefreshContentIndex();
                contentThumbnails?.Refresh(viewport as IAssetPreviewSource);
                openContentDeleteBatch = false;
                contentDeleteBatch = null;
            }
            catch (Exception error) { contentBatchError = error; AddConsoleMessage(error.ToString(), ConsoleSeverity.Error); }
        }
        if (!openContentDeleteBatch || contentDeleteBatch is not { } batch)
            return;
        if (contentBatchReferenceTask is { IsCompleted: true } scan)
        {
            contentBatchReferenceTask = null;
            try
            {
                contentBatchReferences = scan.GetAwaiter().GetResult();
            }
            catch (Exception error) { contentBatchError = error; }
        }
        ImGui.SetNextWindowSize(new float2(560, 0), ImGuiCond.Appearing);
        if (!ImGui.Begin("Delete selected content"u8, ref openContentDeleteBatch, ImGuiWindowFlags.AlwaysAutoResize | ImGuiWindowFlags.NoSavedSettings | ImGuiWindowFlags.NoDocking))
        {
            ImGui.End();
            return;
        }
        ImGui.TextWrapped(U8.Get($"Permanently delete {batch.Count} selected items? Selected folders include everything inside them."));
        foreach (var folder in batch.Folders.Take(8))
            ImGui.Text(U8.Get(folder + "/"));
        foreach (var asset in batch.Assets.Take(Math.Max(0, 8 - batch.Folders.Length)))
            ImGui.Text(U8.Get(asset.Name));
        if (batch.Count > 8)
            ImGui.Text(U8.Get($"... and {batch.Count - 8} more"));
        if (contentBatchReferenceTask != null)
            ImGui.Text("Searching project references..."u8);
        if (contentBatchError != null)
            ImGui.TextWrapped(U8.Get(contentBatchError.Message));
        if (contentBatchReferences is { Length: > 0 } matches)
            ImGui.TextWrapped(U8.Get($"{matches.Length} references outside this selection will no longer resolve. Delete assets individually to choose replacements."));
        if (contentBatchDeleteTask != null)
            ImGui.Text("Deleting selected items..."u8);
        else
        {
            ImGui.BeginDisabled(contentBatchReferences is not { Length: 0 } || contentBatchError != null);
            if (ImGui.Button("Delete Selected"u8))
                Try(() => StartContentBatchDeletion(false));
            ImGui.EndDisabled();
            if (contentBatchReferences is not { Length: 0 } || contentBatchError != null)
            {
                ImGui.SameLine();
                if (ImGui.Button("Force Delete Selected"u8))
                    Try(() => StartContentBatchDeletion(true));
                ImGui.TextWrapped("Force Delete skips reference checks and leaves existing references unchanged."u8);
            }
            ImGui.SameLine();
            if (ImGui.Button("Cancel"u8))
                openContentDeleteBatch = false;
        }
        ImGui.End();
    }
}
