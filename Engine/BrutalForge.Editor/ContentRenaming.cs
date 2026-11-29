using BrutalForge.Runtime.Documents;
using BrutalForge.Runtime.Projects;
using BrutalForge.Runtime.Scenes;

namespace BrutalForge.Editor;

public sealed partial class EditorApp
{
    private void RequestRenameContentSelection()
    {
        if (contentFolderSelection is { Length: > 0 } folder)
            RequestRenameContentFolder(folder);
        else if (contentSelection is { } selectedAsset && FindContentReference(selectedAsset) is { } entry)
            RequestRenameContentAsset(entry);
    }
    private void RequestRenameContentFolder(string folder)
    {
        if (string.IsNullOrEmpty(folder))
            throw new InvalidOperationException("The Assets root cannot be renamed.");
        if (documentLoad != null || ContentAssetDeletionRunning)
            throw new InvalidOperationException("Wait for the current asset operation to finish.");
        var source = Path.GetFullPath(Path.Combine(project.AssetRoot, folder));
        CheckRenameFolderPath(source);
        if (!Directory.Exists(source))
            throw new DirectoryNotFoundException(source);
        FlushContentAsset();
        if (document.Dirty)
            document.Save();
        contentAssetRenameTarget = null;
        contentRenameFolder = folder;
        contentAssetRenameName.SetValue(Path.GetFileName(source).AsSpan());
        contentAssetRenameError = null;
        openContentAssetRename = true;
    }
    private void CheckRenameFolderPath(string path)
    {
        var root = Path.GetFullPath(project.AssetRoot).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        if (!Path.GetFullPath(path).StartsWith(root, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Rename must stay inside the Assets folder.");
    }
    private static bool InsideRenamedPath(string path, string source, bool directory)
        => path.Equals(source, StringComparison.OrdinalIgnoreCase) || directory && path.StartsWith(source.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

    private string? RenamePathReference(string value, string name, string owner, string source, string target, bool directory)
    {
        if (name is not ("path" or "ref" or "mesh" or "sprite" or "texture" or "prefabSource" or "asset" or "prefabPath" or "source" or "document" or "previewFont"))
            return null;
        if (string.IsNullOrWhiteSpace(value))
            return null;
        // IDs and unrelated references cannot resolve to this filename.
        if (!directory && !value.EndsWith(Path.GetFileName(source), StringComparison.OrdinalIgnoreCase))
            return null;
        var normalized = value.Replace('/', Path.DirectorySeparatorChar).Replace('\\', Path.DirectorySeparatorChar);
        var absolute = Path.IsPathFullyQualified(normalized);
        foreach (var basis in new[] { project.AssetRoot, project.Root, Path.GetDirectoryName(owner)! })
        {
            string resolved;
            try
            {
                resolved = Path.GetFullPath(absolute ? normalized : Path.Combine(basis, normalized));
            }
            catch (ArgumentException) { return null; }
            if (!InsideRenamedPath(resolved, source, directory))
                continue;
            var mapped = target + resolved[source.Length..];
            var mappedBasis = InsideRenamedPath(basis, source, directory) ? target + basis[source.Length..] : basis;
            var result = absolute ? mapped : Path.GetRelativePath(mappedBasis, mapped);
            return value.Contains('\\') ? result.Replace('/', '\\') : result.Replace('\\', '/');
        }
        return null;
    }
    private void RenameContentFolder(string folder, string requestedName)
    {
        if (documentLoad != null || ContentAssetDeletionRunning)
            throw new InvalidOperationException("Wait for the current asset operation to finish.");
        var name = requestedName.Trim();
        if (name.Length == 0 || name is "." or ".." || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || name.EndsWith('.') || name.Contains('/') || name.Contains('\\'))
            throw new InvalidDataException("Enter a valid folder name.");
        var source = Path.GetFullPath(Path.Combine(project.AssetRoot, folder));
        CheckRenameFolderPath(source);
        var target = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(source)!, name));
        CheckRenameFolderPath(target);
        if (!Directory.Exists(source))
            throw new DirectoryNotFoundException(source);
        if (source.Equals(target, StringComparison.Ordinal))
            return;
        if (!source.Equals(target, StringComparison.OrdinalIgnoreCase) && (File.Exists(target) || Directory.Exists(target)))
            throw new IOException("An asset or folder with that name already exists.");
        if (prefabWindows.Any(pair => InsideRenamedPath(pair.Key, source, true) && !pair.Value.HasExited))
            throw new InvalidOperationException("Close prefab windows inside this folder before renaming it.");
        FlushContentAsset();
        if (document.Dirty)
            document.Save();
        var changes = new List<AssetDocumentUpdate>();
        foreach (var file in ReferenceDocumentPaths(document.Path, contentDocument?.Path))
        {
            var bytes = File.ReadAllBytes(file);
            var xml = GameProject.ReadDocument(file);
            var changed = false;
            void Update(AssetNode node)
            {
                foreach (var attribute in node.DescendantsAndSelf().Properties())
                {
                    var replacement = RenamePathReference(attribute.Value, attribute.Name, file, source, target, true);
                    if (replacement == null || replacement == attribute.Value)
                        continue;
                    attribute.Value = replacement;
                    changed = true;
                }
                foreach (var defaults in node.Descendants("prefab-defaults"))
                {
                    var baseline = AssetNode.Parse(defaults.Value);
                    Update(baseline);
                    var value = baseline.ToJson();
                    if (value == defaults.Value)
                        continue;
                    defaults.Value = value;
                    changed = true;
                }
            }
            Update(xml);
            if (changed)
                changes.Add(new(file, bytes, xml));
        }
        string Mapped(string path) => InsideRenamedPath(path, source, true) ? target + path[source.Length..] : path;
        void Move(string from, string to)
        {
            CheckRenameFolderPath(from);
            CheckRenameFolderPath(to);
            if (!from.Equals(to, StringComparison.OrdinalIgnoreCase))
            {
                Directory.Move(from, to);
                return;
            }
            var temporary = from + ".rename-" + Guid.NewGuid().ToString("N");
            CheckRenameFolderPath(temporary);
            Directory.Move(from, temporary);
            try
            {
                Directory.Move(temporary, to);
            }
            catch { Directory.Move(temporary, from); throw; }
        }
        var written = new List<AssetDocumentUpdate>();
        Move(source, target);
        try
        {
            foreach (var update in changes)
            {
                written.Add(update);
                SaveContentXml(Mapped(update.Path), update.Xml);
            }
        }
        catch (Exception error)
        {
            var failures = new List<Exception>();
            foreach (var update in written.AsEnumerable().Reverse())
                try
                {
                    var path = Mapped(update.Path);
                    if (!File.Exists(path) || !File.ReadAllBytes(path).SequenceEqual(update.Original))
                        SaveBytesAtomically(path, update.Original);
                }
                catch (Exception restore) { failures.Add(restore); }
            try
            {
                Move(target, source);
            }
            catch (Exception restore) { failures.Add(restore); }
            if (failures.Count > 0)
                throw new AggregateException("Folder rename could not restore every file.", [error, .. failures]);
            throw;
        }
        var previousDocument = document.Path;
        var nextDocument = Mapped(previousDocument);
        if (previousDocument != nextDocument)
            document.Relocate(nextDocument);
        if (previousDocument != nextDocument || changes.Any(c => c.Path.Equals(previousDocument, StringComparison.OrdinalIgnoreCase)))
        {
            document.Reload(SceneDocument.Load(document.Path));
            viewportDirty = true;
            lastEdit = DateTime.UtcNow;
        }
        project = new(project.FilePath);
        contentDocument = null;
        buffers.Clear();
        contentFileStamp = default;
        var relative = Path.GetRelativePath(project.AssetRoot, target).Replace('\\', '/');
        RefreshContentIndex();
        contentThumbnails?.Refresh(viewport as Contracts.IAssetPreviewSource);
        SelectContentFolder(relative);
        viewportDirty = true;
        lastEdit = DateTime.UtcNow;
        Try(RefreshViewport);
        status = "Renamed folder to " + relative + ".";
    }
}
