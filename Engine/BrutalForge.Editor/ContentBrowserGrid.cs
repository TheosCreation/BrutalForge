using System.Diagnostics;
using BrutalForge.Runtime.Documents;
using Brutal.ImGuiApi;
using Brutal.Numerics;
using BrutalForge.Editor.Contracts;
using BrutalForge.Runtime.Scenes;
using BrutalForge.Runtime.Text;

namespace BrutalForge.Editor;

public sealed partial class EditorApp
{
    private ContentThumbnails? contentThumbnails;
    private string? contentFolderSelection;
    private readonly HashSet<string> contentFolderSelections = new(StringComparer.Ordinal);
    private string? contentFolderSelectionAnchor;
    private readonly List<string> contentVisibleTreeFolders = [];
    private string[] contentTreeSelectionOrder = [];
    private bool IsContentFolderSelected(string folder) => contentFolderSelections.Contains(folder)
        || contentFolderSelections.Count == 0 && contentFolderSelection == folder;
    private void ResetContentFolderSelection(string? folder = null)
    {
        contentFolderSelections.Clear();
        contentFolderSelection = folder;
        contentFolderSelectionAnchor = folder;
        if (folder != null)
            contentFolderSelections.Add(folder);
    }
    private void SelectContentBrowserFolder(string folder, string[] visible, bool toggle, bool range, bool navigate = false)
    {
        var selection = new HashSet<string>(contentFolderSelections, StringComparer.Ordinal);
        if (selection.Count == 0 && contentFolderSelection != null)
            selection.Add(contentFolderSelection);
        var anchor = contentFolderSelectionAnchor ?? contentFolderSelection ?? folder;
        var start = Array.IndexOf(visible, anchor);
        var end = Array.IndexOf(visible, folder);
        var selectingRange = range && start >= 0 && end >= 0;
        if (selectingRange)
        {
            if (!toggle)
                selection.Clear();
            selection.UnionWith(visible.Skip(Math.Min(start, end)).Take(Math.Abs(start - end) + 1));
        }
        else if (toggle)
        {
            if (!selection.Add(folder))
                selection.Remove(folder);
        }
        else
        {
            selection.Clear();
            selection.Add(folder);
        }
        if (navigate && !toggle && !range)
            SelectContentFolder(folder);
        else
            InspectContentFolder(folder);
        contentFolderSelections.Clear();
        contentFolderSelections.UnionWith(selection);
        contentFolderSelection = selection.Contains(folder) ? folder : selection.FirstOrDefault();
        contentFolderSelectionAnchor = selectingRange ? anchor : folder;
    }
    private string contentTypeAhead = "";
    private double contentTypeAheadTime;
    private static readonly (ImGuiKey Key, char Character)[] ContentTypeAheadKeys = [
        (ImGuiKey.A,'a'),(ImGuiKey.B,'b'),(ImGuiKey.C,'c'),(ImGuiKey.D,'d'),(ImGuiKey.E,'e'),(ImGuiKey.F,'f'),
        (ImGuiKey.G,'g'),(ImGuiKey.H,'h'),(ImGuiKey.I,'i'),(ImGuiKey.J,'j'),(ImGuiKey.K,'k'),(ImGuiKey.L,'l'),
        (ImGuiKey.M,'m'),(ImGuiKey.N,'n'),(ImGuiKey.O,'o'),(ImGuiKey.P,'p'),(ImGuiKey.Q,'q'),(ImGuiKey.R,'r'),
        (ImGuiKey.S,'s'),(ImGuiKey.T,'t'),(ImGuiKey.U,'u'),(ImGuiKey.V,'v'),(ImGuiKey.W,'w'),(ImGuiKey.X,'x'),
        (ImGuiKey.Y,'y'),(ImGuiKey.Z,'z')
    ];
    private sealed record BrowserItem(ContentFolder? Folder, ContentEntry? Asset, bool SubAsset = false)
    {
        public string Key => Folder is { } folder ? "folder/" + folder.Path : (SubAsset ? "sub/" : "") + (Asset!.Id ?? Asset!.Path);
        public string Name => Folder?.Name ?? (Asset!.Name.EndsWith(".prefab.json", StringComparison.OrdinalIgnoreCase) ? Asset.Name[..^11] : Asset.Name.EndsWith(".prefab.json", StringComparison.OrdinalIgnoreCase) ? Asset.Name[..^12] : Asset.Name);
    }
    private IEnumerable<ContentFolder> AllContentFolders(ContentFolder parent)
    {
        foreach (var folder in parent.Folders.Values)
        {
            yield return folder;
            foreach (var child in AllContentFolders(folder))
                yield return child;
        }
    }
    private BrowserItem[] BrowserItems(string filter)
    {
        var search = ParseContentSearch(filter);
        var searching = filter.Trim().Length > 0;
        var folders = !searching ? FindContentFolder(contentFolder)?.Folders.Values.AsEnumerable() ?? []
            : (search.Types.Length > 0 || search.Shaders.Length > 0) && search.Text.Length == 0 ? []
            : AllContentFolders(contentRoot).Where(folder => search.Shaders.Length == 0 && search.Text.Length > 0 && (folder.Name + " " + folder.Path).Contains(search.Text, StringComparison.OrdinalIgnoreCase));
        var assets = !searching
            ? GetFolderFiles(contentFolder)
            : contentEntries.Where(entry => search.Types.All(type => entry.Type.Contains(type, StringComparison.OrdinalIgnoreCase)
                    || entry.RootComponentTypes.Any(component => component.Contains(type, StringComparison.OrdinalIgnoreCase)))
                && search.Shaders.All(shader => entry.Shader?.Contains(shader, StringComparison.OrdinalIgnoreCase) == true)
                && (search.Text.Length == 0 || (entry.Name + " " + entry.Type + " " + entry.Path).Contains(search.Text, StringComparison.OrdinalIgnoreCase)));
        var items = new List<BrowserItem>();
        items.AddRange(folders.OrderBy(f => f.Name, ContentNameComparer).Select(f => new BrowserItem(f, null)));
        foreach (var asset in assets.OrderBy(e => e.Name, ContentNameComparer))
        {
            if (!searching
                && contentSubAssets.Values.Any(children => children.Contains(asset)))
            {
                continue;
            }
            items.Add(new(null, asset));
            var key = asset.Id ?? asset.Path;
            if (expandedContentAssets.Contains(key) && contentSubAssets.TryGetValue(key, out var children))
                items.AddRange(children.OrderBy(child => child.Name, ContentNameComparer).Select(child => new BrowserItem(null, child, true)));
        }
        return items.ToArray();
    }
    private static (string[] Types, string Text, string[] Shaders) ParseContentSearch(string query)
    {
        var terms = query.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var types = new List<string>();
        var shaders = new List<string>();
        var text = new List<string>();
        for (var i = 0; i < terms.Length; i++)
        {
            if (terms[i].Equals("shader:", StringComparison.OrdinalIgnoreCase) && i + 1 < terms.Length)
            {
                shaders.Add(terms[++i]);
                continue;
            }
            if (terms[i].StartsWith("shader:", StringComparison.OrdinalIgnoreCase) && terms[i].Length > 7)
            {
                shaders.Add(terms[i][7..]);
                continue;
            }
            if (terms[i].Equals("t:", StringComparison.OrdinalIgnoreCase) && i + 1 < terms.Length)
            {
                types.Add(terms[++i]);
                continue;
            }
            if (terms[i].StartsWith("t:", StringComparison.OrdinalIgnoreCase) && terms[i].Length > 2)
            {
                types.Add(terms[i][2..]);
                continue;
            }
            text.Add(terms[i]);
        }
        return (types.ToArray(), string.Join(' ', text), shaders.ToArray());
    }
    private void UpdateContentTypeAhead(BrowserItem[] items)
    {
        var io = ImGui.GetIO();
        if (!ImGui.IsWindowFocused(ImGuiFocusedFlags.RootAndChildWindows) || io.WantTextInput || io.KeyCtrl
            || contentSelection == null && contentFolderSelection == null)
            return;
        var character = ContentTypeAheadKeys.FirstOrDefault(key => ImGui.IsKeyPressed(key.Key, false));
        if (character.Character == '\0')
            return;
        var now = ImGui.GetTime();
        if (now - contentTypeAheadTime > .8)
            contentTypeAhead = "";
        contentTypeAhead = contentTypeAhead.Length > 0 && contentTypeAhead.All(value => value == character.Character)
            ? character.Character.ToString() : contentTypeAhead + character.Character;
        contentTypeAheadTime = now;
        var current = Array.FindIndex(items, item => item.Folder is { } folder
            ? folder.Path == contentFolderSelection
            : item.Asset is { } asset && (asset.Id ?? asset.Path) == contentSelection);
        BrowserItem? FindMatch()
        {
            for (var offset = 1; offset <= items.Length; offset++)
            {
                var index = (current + offset) % items.Length;
                if (items[index].Name.StartsWith(contentTypeAhead, StringComparison.OrdinalIgnoreCase))
                    return items[index];
            }
            return null;
        }
        var match = FindMatch();
        if (match == null && contentTypeAhead.Length > 1)
        {
            contentTypeAhead = character.Character.ToString();
            match = FindMatch();
        }
        if (match?.Folder is { } targetFolder)
            InspectContentFolder(targetFolder.Path);
        else if (match?.Asset is { } targetAsset)
            SelectContentEntry(targetAsset);
    }
    private bool contentPreferencesRestored;
    /// <summary>Reopens the Content folder and the inspected asset from the last session, once the index exists.
    /// Missing folders and assets are skipped.</summary>
    private void RestoreContentPreferences()
    {
        if (contentPreferencesRestored)
            return;
        contentPreferencesRestored = true;
        if (!persistPreferences)
            return;
        if (preferences.ContentFolder.Length > 0 && FindContentFolder(preferences.ContentFolder) != null)
            SetContentBrowserFolder(preferences.ContentFolder);
        if (preferences.InspectedContent is { } reference && FindContentReference(reference) is { } entry)
        {
            SelectContentEntry(entry);
            contentScrollTo = entry.Id ?? entry.Path;
        }
    }
    private void SetContentBrowserFolder(string folder)
    {
        ResetContentFolderSelection();
        contentFolder = folder;
        for (var slash = folder.IndexOf('/'); slash >= 0; slash = folder.IndexOf('/', slash + 1))
            contentFoldersToOpen.Add(folder[..slash]);
        if (folder.Length > 0)
            contentFoldersToOpen.Add(folder);
    }
    private void InspectContentFolder(string folder)
    {
        FlushContentAsset();
        materialBatch=null;
        if (contentSearch.ToString().Trim().Length > 0)
        {
            var parent = folder.Contains('/') ? folder[..folder.LastIndexOf('/')] : "";
            SetContentBrowserFolder(parent);
        }
        ResetContentFolderSelection(folder);
        contentSelection = null;
        contentAssetSelection.Clear();
        contentAssetSelectionAnchor = null;
        inspectedContent = null;
        contentInspectorActive = false;
        selected = null;
        runtimeSelected = null;
        contentDocument = null;
        buffers.Clear();
        contentReadError = null;
    }
    private void ClearContentAssetSelection()
    {
        if (contentSelection == null && inspectedContent == null && contentAssetSelection.Count == 0)
            return;
        LeaveContentInspector();
        contentSelection = null;
        contentAssetSelection.Clear();
        contentAssetSelectionAnchor = null;
        inspectedContent = null;
        contentDocument = null;
        contentReadError = null;
        buffers.Clear();
    }
    private void ClearContentBrowserSelection()
    {
        ClearContentAssetSelection();
        ResetContentFolderSelection();
        if (selected != null)
            Select(null);
        runtimeSelected = null;
    }
    private void SelectContentBrowserAsset(ContentEntry entry, BrowserItem[] items, bool toggle, bool range)
    {
        var key = entry.Id ?? entry.Path;
        var selectedAssets = new HashSet<string>(contentAssetSelection, StringComparer.Ordinal);
        if (selectedAssets.Count == 0 && contentSelection != null)
            selectedAssets.Add(contentSelection);
        var visible = items.Where(item => item.Asset != null).Select(item => item.Asset!.Id ?? item.Asset.Path).ToArray();
        var anchor = contentAssetSelectionAnchor ?? contentSelection ?? key;
        var start = Array.IndexOf(visible, anchor);
        var end = Array.IndexOf(visible, key);
        if (range && start >= 0 && end >= 0)
        {
            if (!toggle)
                selectedAssets.Clear();
            selectedAssets.UnionWith(visible.Skip(Math.Min(start, end)).Take(Math.Abs(start - end) + 1));
        }
        else if (toggle)
        {
            if (!selectedAssets.Add(key))
                selectedAssets.Remove(key);
        }
        else
        {
            selectedAssets.Clear();
            selectedAssets.Add(key);
        }
        if (selectedAssets.Count == 0)
        {
            ClearContentAssetSelection();
            return;
        }
        contentAssetSelection.Clear();
        contentAssetSelection.UnionWith(selectedAssets);
        contentAssetSelectionAnchor = range && start >= 0 && end >= 0 ? anchor : key;
        var activeKey = selectedAssets.Contains(key) ? key : selectedAssets.Contains(contentSelection ?? "") ? contentSelection! : selectedAssets.First();
        var active = contentEntries.FirstOrDefault(asset => (asset.Id ?? asset.Path) == activeKey);
        if (active != null)
            SelectContentEntryPreservingBrowserSelection(active);
    }
    private bool IsContentAssetSelected(ContentEntry entry) => contentAssetSelection.Contains(entry.Id ?? entry.Path)
        || contentAssetSelection.Count == 0 && contentSelection == (entry.Id ?? entry.Path);
    private void ActivateBrowserItem(BrowserItem item)
    {
        if (item.Folder is { } folder)
        {
            SelectContentFolder(folder.Path);
            contentSearch.SetValue(ReadOnlySpan<char>.Empty);
            return;
        }
        var path = ContentFullPath(item.Asset!);
        var scene = project.Scenes.FirstOrDefault(s => string.Equals(s.Path, path, StringComparison.OrdinalIgnoreCase));
        if (scene != null)
            Open(scene.Path);
        else if (IsPrefabAsset(item.Asset!))
            OpenPrefab(path);
        // Scene files not yet listed in the project's scenes (added outside the editor) still open.
        else if (path.EndsWith("level.json", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".scene.json", StringComparison.OrdinalIgnoreCase))
            Open(path);
        else if (item.Asset!.Type == BrutalForge.Runtime.StateMachines.CodeStateControllerAsset.AssetType)
            SelectContentEntry(item.Asset);
        else if (item.Asset!.Type == "Engine.AnimationClip")
            OpenAnimationEditor(path);
        else if (item.Asset!.Type == "Engine.Sprite")
            OpenSpriteEditor(path);
        else if (AnimatorControllerData.IsAsset(item.Asset!.Type, item.Asset.Name))
            OpenControllerEditor(path);
        else if (BrutalForge.Runtime.StateMachines.StateMachineAsset.IsStateType(item.Asset!.Type) && item.Asset.Id is { } stateId)
            OpenStateMachine(stateId);
        else if (!Path.GetExtension(path).Equals(".json", StringComparison.OrdinalIgnoreCase))
            OpenExternalAsset(path);
    }
    private static void OpenExternalAsset(string path)
    {
        if (!File.Exists(path))
            throw new FileNotFoundException("Asset file was not found.", path);
        Process.Start(new ProcessStartInfo { FileName = path, UseShellExecute = true });
    }
    private static ProcessStartInfo ContentExplorerStartInfo(string path)
    {
        path = Path.GetFullPath(path);
        var folder = Directory.Exists(path);
        if (!folder && !File.Exists(path))
            throw new FileNotFoundException("Content was not found.", path);
        if (OperatingSystem.IsWindows())
            return new ProcessStartInfo("explorer.exe", folder ? "\"" + path + "\"" : "/select,\"" + path + "\"") { UseShellExecute = false };
        var info = new ProcessStartInfo(OperatingSystem.IsMacOS() ? "open" : "xdg-open") { UseShellExecute = false };
        if (OperatingSystem.IsMacOS() && !folder)
            info.ArgumentList.Add("-R");
        info.ArgumentList.Add(folder || OperatingSystem.IsMacOS() ? path : Path.GetDirectoryName(path)!);
        return info;
    }
    private static void RevealContentInExplorer(string path) => Process.Start(ContentExplorerStartInfo(path))?.Dispose();

    private void DrawContentBrowser()
    {
        contentFolderDropTargets.Clear();
        contentDropBounds = null;
        contentTileHoveredOnPress = false;
        EnsureContentIndex();
        RestoreContentPreferences();
        contentThumbnails ??= new(project)
        {
            PreviewError = message => { AddConsoleMessage(message, ConsoleSeverity.Warning); if (captureEditorLoading) System.Console.WriteLine(message); }
        };
        var source = viewport as IAssetPreviewSource;
        contentThumbnails.BeginFrame(source);
        if (focusContentWindow || contentRevealFrames > 0)
        {
            ImGui.SetNextWindowFocus();
            focusContentWindow = false;
            if (contentRevealFrames > 0)
                contentRevealFrames--;
        }
        var contentVisible = ImGui.Begin("Content###Project"u8);
        if (contentVisible)
        {
            DeleteSelectionShortcut(true);
            if (ImGui.IsWindowFocused(ImGuiFocusedFlags.RootAndChildWindows) && !ImGui.GetIO().WantTextInput && !ImGui.IsAnyItemActive()
                && ImGui.IsKeyPressed(ImGuiKey.F2, false))
                Try(RequestRenameContentSelection);
            if (ImGui.IsWindowFocused(ImGuiFocusedFlags.RootAndChildWindows) && !ImGui.GetIO().WantTextInput && !ImGui.IsAnyItemActive()
                && (ImGui.GetIO().KeyCtrl || ImGui.GetIO().KeySuper))
            {
                if (ImGui.IsKeyPressed(ImGuiKey.C, false))
                    Try(CopySelectedContentAssets);
                if (ImGui.IsKeyPressed(ImGuiKey.V, false))
                    Try(PasteContentAssets);
            }
            var windowPosition = ImGui.GetWindowPos();
            contentDropBounds = (windowPosition, windowPosition + ImGui.GetWindowSize());
            var contentIo = ImGui.GetIO();
            if (contentIo.KeyCtrl && contentIo.MouseWheel != 0 && ImGui.IsWindowHovered(ImGuiHoveredFlags.RootAndChildWindows))
            {
                preferences.ContentIconSize = Math.Clamp(preferences.ContentIconSize * MathF.Pow(1.12f, contentIo.MouseWheel), 20, 128);
                contentIo.MouseWheel = 0;
            }
            var hasSearchText = contentSearch.ToString().Length > 0;
            var toolbarWidth = Math.Max(1, ImGui.GetContentRegionAvail().X);
            var itemSpacing = ImGui.GetStyle().ItemSpacing.X;
            var clearButtonWidth = hasSearchText
                ? ImGui.CalcTextSize("×"u8).X + ImGui.GetStyle().FramePadding.X * 2
                : 0;
            var refreshButtonWidth = ImGui.CalcTextSize("Refresh"u8).X + ImGui.GetStyle().FramePadding.X * 2;
            var minSearchWidth = Math.Min(ImGui.GetFrameHeight() * 5, toolbarWidth);
            var wrappedToolbar = toolbarWidth < minSearchWidth + refreshButtonWidth + itemSpacing * (hasSearchText ? 2 : 1) + clearButtonWidth;
            var searchWidth = wrappedToolbar
                ? toolbarWidth
                : Math.Max(minSearchWidth, toolbarWidth - refreshButtonWidth - itemSpacing - clearButtonWidth - (hasSearchText ? itemSpacing : 0));
            var sceneNavigationActive = contentIo.MouseDown[1] && (sceneMouseCaptured || canvasPanning
                || !ImGui.IsWindowHovered(ImGuiHoveredFlags.RootAndChildWindows));
            if (sceneNavigationActive)
                ImGui.Dummy(new float2(searchWidth, ImGui.GetFrameHeight()));
            else
            {
                ImGui.SetNextItemWidth(searchWidth);
                ImGui.InputTextWithHint("##content-search"u8, "Search assets... (t: Material, shader: Retro)"u8, contentSearch);
                if (ImGui.IsItemHovered() && ImGui.IsMouseClicked(ImGuiMouseButton.Right))
                    contentSearch.SetValue(ReadOnlySpan<char>.Empty);
            }
            if (!wrappedToolbar)
                ImGui.SameLine();
            if (hasSearchText)
            {
                if (ImGui.SmallButton("×"u8))
                    contentSearch.SetValue(ReadOnlySpan<char>.Empty);
                if (ImGui.IsItemHovered())
                    ImGui.SetTooltip("Clear search"u8);
                if (!wrappedToolbar || toolbarWidth >= clearButtonWidth + refreshButtonWidth + itemSpacing)
                    ImGui.SameLine();
            }
            ImGui.BeginDisabled(contentIndexTask is { IsCompleted: false } || ContentAssetDeletionRunning);
            if (ImGui.Button("Refresh"u8))
            {
                RefreshContentIndexFully();
                contentThumbnails.Refresh(source);
            }
            ImGui.EndDisabled();
            if (contentIndexTask is { IsCompleted: false })
            {
                if (!wrappedToolbar)
                    ImGui.SameLine();
                ImGui.TextDisabled("Refreshing in background..."u8);
            }
            ImGui.Separator();
            if (!contentIndexHasSnapshot)
                ImGui.TextWrapped(U8.Get(contentIndexError == null ? "Indexing project assets..." : "Could not load project assets: " + contentIndexError));
            else
            {
                if (!contentIndexReady)
                    ImGui.TextDisabled(U8.Get(contentIndexError == null ? "Showing the last index while refreshing; asset actions are temporarily paused." : "Refresh failed; showing the previous index: " + contentIndexError));
                var available = ImGui.GetContentRegionAvail();
                var compactFolders = available.X < ImGui.GetFrameHeight() * 24;
                if (compactFolders)
                {
                    var hideFoldersLabel = ImGui.CalcTextSize("Hide Folders"u8).X + ImGui.GetStyle().FramePadding.X * 2;
                    var folderToggle = contentFoldersExpandedInNarrow && available.X < hideFoldersLabel ? "Hide"u8 : contentFoldersExpandedInNarrow ? "Hide Folders"u8 : "Folders"u8;
                    if (ImGui.SmallButton(folderToggle))
                        contentFoldersExpandedInNarrow = !contentFoldersExpandedInNarrow;
                    if (contentFoldersExpandedInNarrow)
                        DrawContentFolderTree(0, Math.Max(0, Math.Min(available.Y * .4f, ImGui.GetFrameHeight() * 8)));
                }
                else
                {
                    var spacing = ImGui.GetStyle().ItemSpacing.X;
                    var treeWidth = Math.Clamp(available.X * .23f, Math.Min(ImGui.GetFrameHeight() * 6, available.X * .3f),
                        Math.Min(ImGui.GetFrameHeight() * 12, available.X - Math.Min(ImGui.GetFrameHeight() * 11, available.X * .4f) - spacing));
                    DrawContentFolderTree(treeWidth, 0);
                    ImGui.SameLine();
                }
                if (ImGui.BeginChild("Content right pane"u8, new float2(0, 0)))
                {
                    DrawContentBreadcrumbs();
                    var filter = contentSearch.ToString();
                    var items = BrowserItems(filter);
                    var countLabel = $"{items.Count(i => i.Folder != null)} folders, {items.Count(i => i.Asset != null)} assets";
                    var footer = ImGui.GetFrameHeightWithSpacing() + UiPixels(4);
                    if (ImGui.GetContentRegionAvail().X < ImGui.CalcTextSize(U8.Get(countLabel)).X + ImGui.GetStyle().ItemSpacing.X + UiPixels(70))
                        footer += ImGui.GetFrameHeightWithSpacing();
                    if (ImGui.BeginChild("Content files"u8, new float2(0, Math.Max(40, ImGui.GetContentRegionAvail().Y - footer))))
                    {
                        DrawContentItems(items, source);
                        var dropSpace = ImGui.GetContentRegionAvail();
                        if (dropSpace.X > 0 && dropSpace.Y > 0)
                        {
                            ImGui.InvisibleButton("##prefab-create-drop"u8, dropSpace);
                            KeepDefaultCursorForLastItem();
                            AcceptHierarchyPrefab(contentFolder);
                            if (ImGui.IsItemHovered() && ImGui.IsMouseReleased(ImGuiMouseButton.Right))
                                ImGui.OpenPopup("##content-empty-actions"u8);
                        }
                        if (ImGui.BeginPopupContextWindow("##content-empty-actions"u8, ImGuiPopupFlags.NoOpenOverItems | ImGuiPopupFlags.MouseButtonRight))
                        {
                            DrawContentCreationMenu(contentFolder);
                            ImGui.EndPopup();
                        }
                    }
                    ImGui.EndChild();
                    AcceptHierarchyPrefab(contentFolder);
                    ImGui.Text(U8.Get(countLabel));
                    ToolbarNext(UiPixels(70));
                    ImGui.SetNextItemWidth(Math.Min(UiPixels(150), Math.Max(1, ImGui.GetContentRegionAvail().X - UiPixels(8))));
                    ImGui.SliderFloat("##asset-icon-size"u8, ref preferences.ContentIconSize, 20, 128, ""u8);
                }
                ImGui.EndChild();
            }
            DrawDeleteContentDialogButton();
            DrawDeleteContentFolderDialog();
            DrawCreateContentFolderDialog();
            DrawSpriteCreationDialog();
            DrawRenameContentAssetDialog();
        }
        ProcessDroppedFiles();
        ImGui.End();
        DrawContentAssetActionDialog();
        DrawContentBatchDeleteDialog();
    }

    private void DrawContentFolderTree(float width, float height)
    {
        contentVisibleTreeFolders.Clear();
        contentVisibleTreeFolders.Add("");
        if (ImGui.BeginChild("Content folders"u8, new float2(width, height)))
        {
            ImGui.SetNextItemOpen(true, contentScrollTo != null ? ImGuiCond.Always : ImGuiCond.FirstUseEver);
            var open = ImGui.TreeNodeEx("Assets"u8, ImGuiTreeNodeFlags.OpenOnArrow | ImGuiTreeNodeFlags.SpanAvailWidth | (IsContentFolderSelected("") ? ImGuiTreeNodeFlags.Selected : 0));
            contentFolderDropTargets.Add(new("", ImGui.GetItemRectMin(), ImGui.GetItemRectMax()));
            AcceptDraggedContentFolder("");
            if (ImGui.IsItemClicked() && !ImGui.IsItemToggledOpen())
                Try(() => SelectContentBrowserFolder("", contentTreeSelectionOrder, ImGui.GetIO().KeyCtrl || ImGui.GetIO().KeySuper, ImGui.GetIO().KeyShift, true));
            if (ImGui.BeginPopupContextItem("Folder actions"u8, ImGuiPopupFlags.MouseButtonRight))
            {
                DrawContentCreationMenu("");
                ImGui.EndPopup();
            }
            if (open)
            {
                foreach (var folder in contentRoot.Folders.Values)
                    DrawContentFolder(folder);
                ImGui.TreePop();
            }
        }
        ImGui.EndChild();
        contentTreeSelectionOrder = contentVisibleTreeFolders.ToArray();
    }
    private void DrawContentCreationMenu(string folder)
    {
        void Create(Action action) => Try(() => { SelectContentFolder(folder); action(); });
        ImGui.BeginDisabled(ContentAssetDeletionRunning || !contentIndexReady);
        if (ImGui.MenuItem("New Folder"u8))
            Try(() => RequestCreateContentFolder(folder));
        if (ImGui.BeginMenu("New Scene"u8))
        {
            if (ImGui.MenuItem("Blank Scene"u8))
                Create(() => CreateBuiltinSceneAsset(null));
            var templates = AvailableSceneTemplates();
            if (templates.Length > 0) ImGui.Separator();
            foreach (var template in templates)
                if (ImGui.MenuItem(U8.Get(Path.GetFileName(template).Replace(".template.json", "") + "##" + template)))
                    Create(() => CreateBuiltinSceneAsset(template));
            ImGui.EndMenu();
        }
        if (ImGui.BeginMenu("New Prefab"u8))
        {
            if (ImGui.MenuItem("Empty GameObject"u8))
                Create(() => CreatePrefabKind("Empty"));
            if (ImGui.BeginMenu("3D Object"u8))
            {
                foreach (var kind in new[] { "Cube", "Sphere", "Cylinder", "Capsule", "Stairs", "Plane", "Quad" })
                if (ImGui.MenuItem(U8.Get(kind)))
                    Create(() => CreatePrefabKind(kind));
                ImGui.EndMenu();
            }
            if (ImGui.MenuItem("Sprite"u8))
                Create(() => CreatePrefabKind("Sprite"));
            if (ImGui.MenuItem("Camera"u8))
                Create(() => CreatePrefabKind("Camera"));
            if (ImGui.MenuItem("UI Canvas"u8))
                Create(() => CreatePrefabKind("Canvas"));
            ImGui.EndMenu();
        }
        if (ImGui.BeginMenu("New Asset"u8))
        {
            if (ImGui.MenuItem("Event"u8))
                Create(() => CreateContentEventAsset());
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("A reusable signal. Assign it to a button and subscribe to it from code."u8);
            foreach (var (type, label) in new[]{("Engine.Material","Material"),("Engine.AnimationClip","Animation Clip"),
                    ("Engine.AnimatorController","Animator Controller"),("Engine.AnimatorOverrideController","Animator Override Controller")})
                if (ImGui.MenuItem(U8.Get(label)))
                    Create(() => CreateBuiltinAsset(type));
            ImGui.Separator();
            var codeAssets = CodeAssetImplementations();
            foreach (var implementation in codeAssets.Where(t => ((BrutalForge.Runtime.Assets.CodeAsset)Activator.CreateInstance(t)!).AssetType is not ("Attack" or "AttackEmitter" or "Weapon")))
                if (ImGui.MenuItem(U8.Get(FieldName(implementation.Name))))
                    Create(() => CreateCodeAsset(implementation));
            if (ImGui.MenuItem("Sprite..."u8))
                Create(() => RequestCreateSprite());
            if (ImGui.BeginMenu("State Controller"u8))
            {
                var controllers = CodeControllerImplementations();
                foreach (var implementation in controllers)
                    if (ImGui.MenuItem(U8.Get(FieldName(implementation.Name))))
                        Create(() => CreateCodeStateControllerAsset(implementation.Name));
                if (controllers.Length == 0)
                    ImGui.TextDisabled("Build the game module to discover controller types."u8);
                ImGui.EndMenu();
            }
            if (ImGui.BeginMenu("Weapons"u8))
            {
                foreach (var implementation in codeAssets.Where(t => ((BrutalForge.Runtime.Assets.CodeAsset)Activator.CreateInstance(t)!).AssetType == "Weapon"))
                    if (ImGui.MenuItem(U8.Get(FieldName(implementation.Name))))
                        Create(() => CreateCodeAsset(implementation));
                ImGui.EndMenu();
            }
            if (ImGui.BeginMenu("Enemy"u8))
            {
                if (ImGui.BeginMenu("StateMachine"u8))
                {
                    var implementations = CodeControllerImplementations();
                    foreach (var implementation in implementations)
                    if (ImGui.MenuItem(U8.Get(FieldName(implementation.Name))))
                        Create(() => CreateCodeStateControllerAsset(implementation.Name));
                    if (implementations.Length == 0)
                        ImGui.TextDisabled("Build the game module to discover controller types."u8);
                    ImGui.EndMenu();
                }
                if (ImGui.BeginMenu("Attacks"u8))
                {
                    var attacks = codeAssets.Where(t => ((BrutalForge.Runtime.Assets.CodeAsset)Activator.CreateInstance(t)!).AssetType == "Attack").ToArray();
                    foreach (var implementation in attacks)
                        if (ImGui.MenuItem(U8.Get(FieldName(implementation.Name))))
                            Create(() => CreateCodeAsset(implementation));
                    if (attacks.Length == 0)
                        ImGui.TextDisabled("Build the game module to discover attack types."u8);
                    if (ImGui.BeginMenu("Patterns"u8))
                    {
                        foreach (var implementation in codeAssets.Where(t => ((BrutalForge.Runtime.Assets.CodeAsset)Activator.CreateInstance(t)!).AssetType == "AttackEmitter"))
                            if (ImGui.MenuItem(U8.Get(FieldName(implementation.Name))))
                                Create(() => CreateCodeAsset(implementation));
                        ImGui.EndMenu();
                    }
                    ImGui.EndMenu();
                }
                ImGui.EndMenu();
            }
            var creatable = customAssetTypes.All.Where(type => type.CanCreate).OrderBy(type => type.DisplayName, StringComparer.OrdinalIgnoreCase).ToArray();
            if (creatable.Length > 0)
            {
                ImGui.TextDisabled("Create"u8);
                foreach (var type in creatable)
                if (ImGui.MenuItem(U8.Get(type.DisplayName)))
                    Create(() => CreateCustomAsset(type));
            }
            var importable = customAssetTypes.All.Where(type => type.Import != null).OrderBy(type => type.DisplayName, StringComparer.OrdinalIgnoreCase).ToArray();
            if (importable.Length > 0)
            {
                if (creatable.Length > 0)
                    ImGui.Separator();
                ImGui.TextDisabled("Import"u8);
                foreach (var type in importable)
                if (ImGui.MenuItem(U8.Get(type.DisplayName + "...")))
                    Create(() => PickCustomAssetImport(type));
                ImGui.TextDisabled("Drop multiple matching files together to create one multi-file asset."u8);
            }
            if (creatable.Length == 0 && importable.Length == 0 && codeAssets.Length == 0)
                ImGui.TextDisabled("Define types in ProjectSettings/AssetTypes."u8);
            ImGui.EndMenu();
        }
        ImGui.EndDisabled();
    }
    private void DrawContentBreadcrumbs()
    {
        if (contentFolder.Length > 0)
        {
            if (ImGui.SmallButton("Up"u8))
                SelectContentFolder(contentFolder.Contains('/') ? contentFolder[..contentFolder.LastIndexOf('/')] : "");
            ImGui.SameLine();
        }
        if (ImGui.SmallButton("Assets"u8))
            SelectContentFolder("");
        var path = "";
        foreach (var part in contentFolder.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            path = path.Length == 0 ? part : path + "/" + part;
            ImGui.SameLine();
            ImGui.Text(">"u8);
            ImGui.SameLine();
            ImGui.PushID(U8.Get(path));
            if (ImGui.SmallButton(U8.Get(part)))
                SelectContentFolder(path);
            ImGui.PopID();
        }
        ImGui.Separator();
    }
    private void DrawContentItems(BrowserItem[] items, IAssetPreviewSource? source)
    {
        UpdateContentTypeAhead(items);
        var list = preferences.ContentIconSize <= 26;
        var icon = UiPixels(list ? 20 : preferences.ContentIconSize);
        var tileWidth = icon + UiPixels(20);
        var columns = list ? 1 : Math.Max(1, (int)(ImGui.GetContentRegionAvail().X / (tileWidth + UiPixels(20))));
        var height = list ? ImGui.GetTextLineHeight() + UiPixels(8) : icon + ImGui.GetTextLineHeight() * 2 + UiPixels(14);
        var width = list ? Math.Max(1, ImGui.GetContentRegionAvail().X - UiPixels(20)) : Math.Min(tileWidth, Math.Max(1, ImGui.GetContentRegionAvail().X / columns - UiPixels(20)));
        ImGui.PushStyleVar(ImGuiStyleVar.CellPadding, new float2(UiPixels(10), UiPixels(list ? 4 : 9)));
        if (ImGui.BeginTable("Assets grid"u8, columns, ImGuiTableFlags.SizingStretchSame))
        {
            for (var index = 0; index < items.Length; index++)
            {
                if (index % columns == 0)
                    ImGui.TableNextRow(ImGuiTableRowFlags.None, height + UiPixels(list ? 8 : 18));
                var item = items[index];
                ImGui.TableNextColumn();
                ImGui.PushID(U8.Get(item.Key));
                var selected = item.Folder is { } folder ? IsContentFolderSelected(folder.Path) : IsContentAssetSelected(item.Asset!);
                if (item.Asset is { } expandable && !item.SubAsset && contentSubAssets.TryGetValue(expandable.Id ?? expandable.Path, out var subAssets) && subAssets.Length > 0)
                {
                    var key = expandable.Id ?? expandable.Path;
                    var expanded = expandedContentAssets.Contains(key);
                    if (ImGui.SmallButton(U8.Get(expanded ? "v" : ">")))
                    {
                        if (expanded)
                            expandedContentAssets.Remove(key);
                        else
                            expandedContentAssets.Add(key);
                    }
                    ImGui.SameLine();
                }
                else if (item.SubAsset)
                {
                    ImGui.TextDisabled("↳"u8);
                    ImGui.SameLine();
                }
                var origin = ImGui.GetCursorScreenPos();
                var clicked = ImGui.Selectable("##asset-tile"u8, selected, ImGuiSelectableFlags.AllowDoubleClick
                    | (ImGuiSelectableFlags)Brutal.ImGuiApi.Internal.ImGuiSelectableFlagsPrivate.NoPadWithHalfSpacing, new float2(width, height));
                if (item.Folder is { } dropTarget)
                    contentFolderDropTargets.Add(new(dropTarget.Path, origin, origin + new float2(width, height)));
                var hovered = ImGui.IsItemHovered();
                var doubleClick = hovered && !ImGui.GetIO().KeyShift && !ImGui.GetIO().KeyCtrl && !ImGui.GetIO().KeySuper && ImGui.IsMouseDoubleClicked(ImGuiMouseButton.Left);
                if (hovered && ImGui.IsMouseClicked(ImGuiMouseButton.Left))
                    contentTileHoveredOnPress = true;
                if (item.Asset is { } dragged)
                    BeginContentDrag(dragged);
                if (item.Asset != null)
                    AcceptHierarchyPrefab(contentFolder);
                if (item.Folder is { } dropFolder)
                    AcceptDraggedContentFolder(dropFolder.Path);
                if ((clicked || doubleClick) && !contentAssetDragStarted)
                    Try(() =>
                    {
                        if (item.Folder is { } target)
                            SelectContentBrowserFolder(target.Path, items.Where(value => value.Folder != null).Select(value => value.Folder!.Path).ToArray(),
                            !doubleClick && (ImGui.GetIO().KeyCtrl || ImGui.GetIO().KeySuper), !doubleClick && ImGui.GetIO().KeyShift);
                        else
                            SelectContentBrowserAsset(item.Asset!, items, doubleClick ? false : ImGui.GetIO().KeyCtrl || ImGui.GetIO().KeySuper, ImGui.GetIO().KeyShift);
                        if (doubleClick)
                        {
                            ActivateBrowserItem(item);
                            ImGui.SetScrollY(0);
                        }
                    });
                if (ImGui.BeginPopupContextItem("Asset actions"u8, ImGuiPopupFlags.MouseButtonRight))
                {
                    if (item.Folder != null)
                    {
                        if (ImGui.MenuItem("Open Folder"u8))
                            ActivateBrowserItem(item);
                        if (ImGui.MenuItem("Reveal in File Explorer"u8))
                            Try(() => RevealContentInExplorer(Path.Combine(project.AssetRoot, item.Folder.Path)));
                        if (ImGui.MenuItem("Rename"u8))
                            Try(() => RequestRenameContentFolder(item.Folder.Path));
                        DrawContentCreationMenu(item.Folder.Path);
                        if (ImGui.MenuItem("Delete Folder"u8))
                            Try(() => RequestDeleteContentSelection(contextFolder: item.Folder.Path));
                    }
                    else
                    {
                        if (embeddedOptions != null && !Writable(ContentFullPath(item.Asset!)) && ImGui.MenuItem("Make editable copy"u8))
                            Try(() => CopyBuiltInAsset(item.Asset!));
                        if (item.Asset!.Type == "Engine.AnimationClip" && ImGui.MenuItem("Open Animation"u8))
                            Try(() => OpenAnimationEditor(ContentFullPath(item.Asset)));
                        if (item.Asset!.Type == "Engine.Sprite" && ImGui.MenuItem("Open Sprite Editor"u8))
                            Try(() => OpenSpriteEditor(ContentFullPath(item.Asset)));
                        if (AnimatorControllerData.IsAsset(item.Asset!.Type, item.Asset.Name)
                            && ImGui.MenuItem("Open Animation Controller"u8))
                            Try(() => OpenControllerEditor(ContentFullPath(item.Asset)));
                        if (IsSpriteTexture(item.Asset!) && ImGui.MenuItem("Create Sprite..."u8))
                            Try(() => RequestCreateSprite(item.Asset));
                        if (ImGui.MenuItem("Rename"u8))
                            Try(() => RequestRenameContentAsset(item.Asset!));
                        if (ImGui.MenuItem("Open"u8))
                            Try(() => ActivateBrowserItem(item));
                        if (ImGui.MenuItem("Reveal in File Explorer"u8))
                            Try(() => RevealContentInExplorer(ContentFullPath(item.Asset!)));
                        if (ImGui.MenuItem("Find References"u8))
                            Try(() => RequestContentAssetAction(item.Asset!, ContentAssetAction.FindReferences));
                        if (ImGui.MenuItem("Delete"u8))
                            Try(() => RequestDeleteContentSelection(item.Asset!));
                        if (ImGui.BeginMenu("Move to..."u8))
                        {
                            if (ImGui.MenuItem("Assets"u8))
                                Try(() => MoveContentAssetSelection(item.Asset!, ""));
                            foreach (var destinationFolder in AllContentFolders(contentRoot).OrderBy(f => f.Path, ContentNameComparer))
                            {
                                if (ImGui.MenuItem(U8.Get(destinationFolder.Path)))
                                    Try(() => MoveContentAssetSelection(item.Asset!, destinationFolder.Path));
                            }
                            ImGui.EndMenu();
                        }
                    }
                    ImGui.EndPopup();
                }
                if (ImGui.IsItemVisible())
                {
                    var previewOrigin = origin + new float2(list ? 2 : (width - icon) * .5f, 3);
                    var previewSize = new float2(icon);
                    var kind = item.Folder != null ? "Folder" : customAssetTypes.TryGet(item.Asset!.Type, out _) ? "Custom" : AssetIconKind(item.Asset!);
                    var draw = ImGui.GetWindowDrawList();
                    if (!list)
                        draw.AddRect(origin, origin + new float2(width, height), new ImColor8(72, 78, 88, 110), 4);
                    draw.AddRectFilled(previewOrigin, previewOrigin + previewSize, new ImColor8(38, 42, 49), 4);
                    if (kind == "Texture" && !list)
                    for (var y = 0f; y < icon; y += 10)
                    for (var x = 0f; x < icon; x += 10)
                        draw.AddRectFilled(previewOrigin + new float2(x, y), previewOrigin + new float2(Math.Min(icon, x + 10), Math.Min(icon, y + 10)), ((int)(x / 10) + (int)(y / 10)) % 2 == 0 ? new ImColor8(65, 65, 65) : new ImColor8(90, 90, 90));
                    var rendered = false;
                    if (item.Asset is { } custom && customAssetTypes.IconFullPath(custom.Type) is { } customIcon)
                        rendered = contentThumbnails!.Draw(customIcon, "Texture", null, previewOrigin, previewSize, window.FramebufferSize, source);
                    if (!rendered && item.Asset is { } asset && !list && kind is not ("Shader" or "Script" or "Font" or "Scene"))
                        rendered = contentThumbnails!.Draw(ContentFullPath(asset), asset.Type, asset.Id, previewOrigin, previewSize, window.FramebufferSize, source);
                    if (!rendered)
                        DrawAssetIcon(kind, previewOrigin, previewSize);
                    var labelOrigin = list ? origin + new float2(icon + 12, 3) : origin + new float2(3, icon + 9);
                    var end = origin + new float2(width, height);
                    draw.PushClipRect(origin, end, true);
                    if (list)
                        draw.AddText(labelOrigin, new ImColor8(224, 226, 231), U8.Get(item.Name)[..^1]);
                    else
                    {
                        var text = item.Name;
                        var line = "";
                        var y = labelOrigin.Y;
                        var lines = 0;
                        foreach (var character in text)
                        {
                            if (ImGui.CalcTextSize(U8.Get(line + character)).X > width - 6 && line.Length > 0)
                            {
                                draw.AddText(new(labelOrigin.X, y), new ImColor8(224, 226, 231), U8.Get(line)[..^1]);
                                line = "";
                                y += ImGui.GetTextLineHeight();
                                if (++lines == 2)
                                    break;
                            }
                            line += character;
                        }
                        if (lines < 2 && line.Length > 0)
                            draw.AddText(new(labelOrigin.X, y), new ImColor8(224, 226, 231), U8.Get(line)[..^1]);
                    }
                    draw.PopClipRect();
                }
                if (hovered)
                {
                    ImGui.BeginTooltip();
                    ImGui.Text(U8.Get(item.Name));
                    ImGui.TextWrapped(U8.Get(item.Folder?.Path ?? item.Asset!.Path));
                    ImGui.EndTooltip();
                }
                if (contentScrollTo != null && (contentScrollTo == item.Key || item.SubAsset && "sub/" + contentScrollTo == item.Key))
                {
                    ImGui.SetScrollHereY(.5f);
                    contentScrollTo = null;
                }
                ImGui.PopID();
            }
            ImGui.EndTable();
        }
        if (!ImGui.GetIO().MouseDown[0])
            contentAssetDragStarted = false;
        if (ImGui.IsWindowHovered(ImGuiHoveredFlags.RootAndChildWindows) && ImGui.IsMouseClicked(ImGuiMouseButton.Left)
            && !ImGui.GetIO().KeyCtrl && !ImGui.GetIO().KeySuper && !ImGui.GetIO().KeyShift && !contentTileHoveredOnPress)
            ClearContentBrowserSelection();
        ImGui.PopStyleVar();
    }
    private static string AssetIconKind(ContentEntry asset)
    {
        var type = asset.Type;
        var ext = Path.GetExtension(asset.PackagePath).ToLowerInvariant();
        if (type.Contains("GameObject", StringComparison.Ordinal) || type == "Prefab" || asset.PackagePath.EndsWith(".prefab.json", StringComparison.OrdinalIgnoreCase) || asset.PackagePath.EndsWith(".prefab.json", StringComparison.OrdinalIgnoreCase))
            return "Prefab";
        if (type.Contains("Shader", StringComparison.Ordinal) || ext is ".shader" or ".glsl" or ".hlsl" or ".shadergraph")
            return "Shader";
        if (type.Contains("Material", StringComparison.Ordinal))
            return "Material";
        if (type.Contains("Script", StringComparison.Ordinal) || ext == ".cs")
            return "Script";
        if (type.Contains("Texture", StringComparison.Ordinal) || type.Contains("Sprite", StringComparison.Ordinal) || type == "Texture")
            return "Texture";
        if (type.Contains("Mesh", StringComparison.Ordinal) || type == "Model")
            return "Model";
        if (type.Contains("Audio", StringComparison.Ordinal) || type == "Audio")
            return "Audio";
        if (type.Contains("Font", StringComparison.Ordinal) || ext is ".ttf" or ".otf")
            return "Font";
        if (type.Contains("Anim", StringComparison.Ordinal))
            return "Animation";
        if (asset.PackagePath.EndsWith("level.json", StringComparison.OrdinalIgnoreCase) || asset.PackagePath.EndsWith(".scene.json", StringComparison.OrdinalIgnoreCase) || asset.PackagePath.EndsWith("level.json", StringComparison.OrdinalIgnoreCase) || asset.PackagePath.EndsWith(".scene.json", StringComparison.OrdinalIgnoreCase))
            return "Scene";
        return "File";
    }
    private static void DrawAssetIcon(string kind, float2 origin, float2 size)
    {
        var draw = ImGui.GetWindowDrawList();
        var scale = size.X;
        float2 P(float x, float y) => origin + new float2(x, y) * scale;
        var color = kind switch
        {
            "Prefab" => new ImColor8(86, 162, 239),
            "Model" => new ImColor8(159, 184, 211),
            "Folder" => new ImColor8(213, 181, 101),
            "Shader" => new ImColor8(229, 162, 72),
            "Script" => new ImColor8(111, 188, 133),
            "Custom" => new ImColor8(154, 128, 205),
            _ => new ImColor8(176, 186, 201)
        };
        if (kind == "Folder")
        {
            draw.AddRectFilled(P(.12f, .24f), P(.48f, .4f), color, 3);
            draw.AddRectFilled(P(.08f, .34f), P(.92f, .8f), color, 4);
            draw.AddLine(P(.13f, .39f), P(.86f, .39f), new ImColor8(242, 221, 169), Math.Max(1, scale * .025f));
            return;
        }
        if (kind is "Prefab" or "Model" or "Scene")
        {
            var top = P(.5f, .13f);
            var left = P(.15f, .32f);
            var right = P(.85f, .32f);
            var mid = P(.5f, .53f);
            var bottom = P(.5f, .9f);
            draw.AddQuadFilled(top, right, mid, left, color);
            draw.AddQuadFilled(left, mid, bottom, P(.15f, .68f), kind == "Prefab" ? new ImColor8(62, 117, 172) : new ImColor8(114, 133, 152));
            draw.AddQuadFilled(mid, right, P(.85f, .68f), bottom, kind == "Prefab" ? new ImColor8(43, 81, 120) : new ImColor8(80, 92, 106));
            return;
        }
        if (kind == "Material")
        {
            draw.AddCircleFilled(P(.5f, .5f), scale * .34f, color);
            draw.AddCircleFilled(P(.4f, .37f), scale * .13f, new ImColor8(218, 224, 235));
            return;
        }
        draw.AddRect(P(.19f, .12f), P(.81f, .88f), color, 2, ImDrawFlags.None, Math.Max(1, scale * .035f));
        var label = kind switch
        {
            "Shader" => "<>",
            "Script" => "C#",
            "Font" => "Aa",
            "Audio" => "~",
            "Animation" => ">",
            "Texture" => "IMG",
            "Custom" => "JSON",
            _ => "..."
        };
        var fontSize = scale * .23f;
        var extent = ImGui.CalcTextSize(U8.Get(label));
        var ratio = fontSize / Math.Max(1, ImGui.GetFontSize());
        draw.AddText(ImGui.GetFont(), fontSize, P(.5f, .5f) - extent * ratio * .5f, color, U8.Get(label)[..^1]);
    }
}
