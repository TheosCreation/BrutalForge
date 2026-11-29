using System.Globalization;
using BrutalForge.Runtime;
using BrutalForge.Runtime.Documents;
using Brutal.ImGuiApi;
using Brutal.Numerics;
using BrutalForge.Runtime.Text;

namespace BrutalForge.Editor;

public sealed partial class EditorApp
{
    private ImInputString assetTagsInput = new(512);
    private string? assetTagsSelection;
    private BrutalForge.Runtime.Assets.GameAssetCatalog? assetTagsCatalog;
    private ContentEntry? inspectedContent;
    private bool contentInspectorActive, focusContentWindow = true;
    private int contentRevealFrames;
    private string? contentScrollTo;
    private string? pendingContentReveal;
    private string? pendingCreatedAssetInspection;
    private ContentDocument? contentDocument;
    private MaterialAssetBatch? materialBatch;
    private string? materialEditField;
    private ContentTexturePreview? contentTexturePreview;
    private string? contentReadError;
    private bool drawingContentInspector;
    private MaterialShaderCatalog.Choice[] materialShaderChoices = [];
    private readonly ImInputString materialShaderSearch = new(256);
    private DateTime contentFileStamp;
    private string? audioWaveformPath, audioGainDraftId;
    private DateTime audioWaveformStamp;
    private float[] audioWaveform = [];
    private float audioWaveformPeak, audioGainDraft = 1;
    private ImInputString customAssetJson = new(4 * 1024 * 1024);
    private string? customAssetJsonPath;
    private bool customAssetJsonDirty;
    private DateTime customAssetJsonChangedAt;
    public void SelectAsset(string reference)
    {
        EnsureContentIndex();
        var entry = FindContentReference(reference) ?? throw new FileNotFoundException("Asset is not in this project's content browser: " + reference);
        RevealContentReference(reference);
        SelectContentEntry(entry);
    }
    private string ContentFullPath(ContentEntry entry)
    {
        if (embeddedAssets?.ExternalFiles.TryGetValue(entry.PackagePath, out var inherited) == true) return inherited;
        var full = Path.GetFullPath(Path.Combine(project.AssetRoot, entry.PackagePath.Replace('/', Path.DirectorySeparatorChar)));
        var root = Path.GetFullPath(project.AssetRoot).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        if (!full.StartsWith(root, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Asset path leaves the project.");
        return full;
    }
    private void SelectContentEntry(ContentEntry entry) => SelectContentEntryCore(entry, false);
    private void SelectContentEntryPreservingBrowserSelection(ContentEntry entry) => SelectContentEntryCore(entry, true);
    private void SelectContentEntryCore(ContentEntry entry, bool preserveBrowserSelection)
    {
        ResetContentFolderSelection();
        FlushContentAsset();
        materialBatch=null;
        if (contentSearch.ToString().Trim().Length > 0)
        {
            var parent = entry.Path.Contains('/') ? entry.Path[..entry.Path.LastIndexOf('/')] : "";
            SetContentBrowserFolder(parent);
        }
        contentSelection = entry.Id ?? entry.Path;
        if (!preserveBrowserSelection)
        {
            contentAssetSelection.Clear();
            contentAssetSelection.Add(contentSelection);
            contentAssetSelectionAnchor = contentSelection;
        }
        inspectedContent = entry;
        contentInspectorActive = true;
        selected = null;
        runtimeSelected = null;
        LoadInspectedContent(entry);
        ConfigureMaterialBatch();
    }
    private void LoadInspectedContent(ContentEntry entry)
    {
        buffers.Clear();
        contentDocument = null;
        contentReadError = null;
        CancelInputActionsCapture();
        var path = ContentFullPath(entry);
        var documentPath = InputActionsDocumentPath(entry);
        customAssetJsonPath = null;
        customAssetJsonDirty = false;
        if (customAssetTypes.TryGet(entry.Type, out _) && Path.GetExtension(path).Equals(".json", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                var info = new FileInfo(path);
                if (info.Length > 4 * 1024 * 1024)
                    throw new InvalidDataException("Custom JSON asset exceeds the 4 MB Inspector limit.");
                customAssetJson.SetValue(File.ReadAllText(path).AsSpan());
                customAssetJsonPath = path;
                contentFileStamp = File.GetLastWriteTimeUtc(path);
            }
            catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException) { contentReadError = error.Message; }
        }
        else if (File.Exists(documentPath) && BrutalForge.Runtime.Documents.AssetDocument.IsSource(documentPath))
            try
            {
                contentDocument = new(documentPath);
                contentFileStamp = File.GetLastWriteTimeUtc(documentPath);
            }
            catch (Exception error) when (error is IOException or System.Text.Json.JsonException or InvalidDataException) { contentReadError = error.Message; }
    }
    private void SelectContentFolder(string folder)
    {
        FlushContentAsset();
        materialBatch=null;
        ResetContentFolderSelection(folder);
        contentFolder = folder;
        contentSelection = null;
        contentAssetSelection.Clear();
        contentAssetSelectionAnchor = null;
        inspectedContent = null;
        contentInspectorActive = false;
        selected = null;
        runtimeSelected = null;
        contentDocument = null;
        customAssetJsonPath = null;
        customAssetJsonDirty = false;
        buffers.Clear();
        contentReadError = null;
    }
    private void FlushContentAsset()
    {
        if (contentDocument?.Dirty == true) RequireWritable(contentDocument.Path);
        if(materialBatch is { } batch)
        {
            batch.Save();contentDocument=batch.Primary;contentFileStamp=File.GetLastWriteTimeUtc(contentDocument.Path);viewportDirty=true;lastEdit=DateTime.UtcNow;RefreshSelectedMaterialShaders();return;
        }
        if (ContentAssetDeletionRunning)
            return;
        if (customAssetJsonDirty && customAssetJsonPath is { } customPath)
        {
            if (File.GetLastWriteTimeUtc(customPath) != contentFileStamp)
                throw new IOException("This custom asset changed outside the editor. Revert it before editing.");
            var bytes = System.Text.Encoding.UTF8.GetBytes(customAssetJson.ToString());
            CustomAssetTypes.ValidateInstance(bytes, inspectedContent?.Type ?? "");
            WriteCustomAssetFile(customPath, bytes);
            contentFileStamp = File.GetLastWriteTimeUtc(customPath);
            customAssetJsonDirty = false;
            customAssetJsonChangedAt = DateTime.MinValue;
            return;
        }
        var document = contentDocument;
        if (document?.Dirty != true)
            return;
        var sourcePath = inspectedContent is { } entry && InputActionsBindingModel.IsAsset(document.Root)
            ? FindInputActionsSourcePath(entry)
            : null;
        byte[]? originalSource = null;
        string? temporarySource = null;
        var sourceUpdated = false;
        try
        {
            if (sourcePath != null)
            {
                originalSource = File.ReadAllBytes(sourcePath);
                var synchronized = InputActionsBindingModel.SynchronizeJson(document.Root, File.ReadAllText(sourcePath));
                temporarySource = Path.Combine(Path.GetDirectoryName(sourcePath)!, "." + Path.GetFileName(sourcePath) + "." + Guid.NewGuid().ToString("N") + ".tmp");
                File.WriteAllText(temporarySource, synchronized, new System.Text.UTF8Encoding(false));
                File.Move(temporarySource, sourcePath, true);
                sourceUpdated = true;
            }
            try
            {
                document.Save();
            }
            catch (Exception saveError) when (sourceUpdated && sourcePath != null && originalSource != null)
            {
                try
                {
                    File.WriteAllBytes(sourcePath, originalSource);
                }
                catch (Exception rollbackError) { throw new AggregateException("Saving the imported Input Actions asset failed, and its source JSON could not be restored.", saveError, rollbackError); }
                throw;
            }
            contentFileStamp = File.GetLastWriteTimeUtc(document.Path);
            viewportDirty = true;
            lastEdit = DateTime.UtcNow;
            RefreshSelectedMaterialShaders();
        }
        finally { if (temporarySource != null && File.Exists(temporarySource)) File.Delete(temporarySource); }
    }
    /// <summary>Keeps <c>shader:</c> searches current after the inspector saves materials.</summary>
    private void RefreshSelectedMaterialShaders()
    {
        foreach (var entry in contentEntries.Where(entry => entry.Type == "Engine.Material"
            && (ReferenceEquals(entry, inspectedContent) || contentAssetSelection.Contains(entry.Id ?? entry.Path))))
            entry.Shader = ReadMaterialShaderCached(Path.GetFullPath(ContentFullPath(entry)), true);
    }

    private string InputActionsDocumentPath(ContentEntry entry)
    {
        if (!Path.GetExtension(entry.PackagePath).Equals(".inputactions", StringComparison.OrdinalIgnoreCase))
            return ContentFullPath(entry);
        var fileName = Path.GetFileName(entry.PackagePath);
        var matches = contentEntries.Where(candidate => candidate.Type == InputActionsBindingModel.AssetType
            && Path.GetFileName(candidate.Source).Equals(fileName, StringComparison.OrdinalIgnoreCase)).ToArray();
        if (matches.Length > 1)
            throw new InvalidDataException("More than one imported Input Actions asset matches " + fileName + ".");
        return matches.Length == 1 ? ContentFullPath(matches[0]) : ContentFullPath(entry);
    }

    private string? FindInputActionsSourcePath(ContentEntry entry)
    {
        if (Path.GetExtension(entry.PackagePath).Equals(".inputactions", StringComparison.OrdinalIgnoreCase))
            return ContentFullPath(entry);
        if (entry.Type != InputActionsBindingModel.AssetType)
            return null;
        var fileName = Path.GetFileName(entry.Source);
        if (!Path.GetExtension(fileName).Equals(".inputactions", StringComparison.OrdinalIgnoreCase))
            return null;
        var matches = contentEntries.Where(candidate => Path.GetExtension(candidate.PackagePath).Equals(".inputactions", StringComparison.OrdinalIgnoreCase)
            && Path.GetFileName(candidate.PackagePath).Equals(fileName, StringComparison.OrdinalIgnoreCase)).ToArray();
        if (matches.Length > 1)
            throw new InvalidDataException("More than one Input Actions source file matches " + fileName + ".");
        return matches.Length == 1 ? ContentFullPath(matches[0]) : null;
    }
    private void LeaveContentInspector()
    {
        Try(FlushContentAsset);
        contentInspectorActive = false;
        materialBatch=null;
    }
    private void SaveInspectorSelection()
    {
        if (contentInspectorActive)
            FlushContentAsset();
        else
        {
            RequireWritable(document.Path);
            // Saving a prefab also brings its copies in the project's levels up to date.
            var before = document.Scene.Root.Name == "prefab" && embeddedOptions == null && File.Exists(document.Path) ? BrutalForge.Runtime.Scenes.SceneDocument.Load(document.Path).Root : null;
            document.Save();
            if (before != null)
                PropagatePrefabChange(document.Path, before);
        }
    }
    private void UndoInspectorSelection(bool redo)
    {
        if(contentInspectorActive && materialBatch is { } batch)
        {batch.Undo(redo);contentDocument=batch.Primary;buffers.Clear();viewportDirty=true;lastEdit=DateTime.UtcNow;return;}
        if (contentInspectorActive && contentDocument != null)
        {
            if (redo)
                contentDocument.Redo();
            else
                contentDocument.Undo();
            buffers.Clear();
            return;
        }
        if (play != null)
            UndoLiveEdit(redo);
        else
        {
            var revision = document.Revision;
            if (redo)
                document.Redo();
            else
                document.Undo();
            if (document.Revision == revision)
                return;
            buffers.Clear();
            // Undo restores in place, so compare against the history copy of the scene before this step.
            if (document.BeforeLastHistoryStep is not { } before || !TryPreviewUndoTransforms(before))
                viewportDirty = true;
            lastEdit = DateTime.UtcNow;
        }
    }
    private void ContentInspector()
    {
        if (ContentAssetDeletionRunning)
        {
            ImGui.Text("Content deletion in progress..."u8);
            return;
        }
        if (inspectedContent is not { } entry)
            return;
        if(materialBatch is { } batch) {batch.RefreshClean();contentDocument=batch.Primary;}
        if(!lockedContentView && contentAssetSelection.Count>1 && materialBatch==null)
        {ImGui.Text(U8.Get($"{contentAssetSelection.Count} assets selected"));ImGui.TextWrapped(U8.Get(contentReadError ?? "Select editable material assets to edit them together."));return;}
        var path = ContentFullPath(entry);
        ImGui.Text(U8.Get(materialBatch is { } selectedMaterials ? $"{selectedMaterials.Documents.Length} materials selected" : entry.Name));
        ImGui.Separator();
        FieldLabel("Type");
        ImGui.TextWrapped(U8.Get(entry.Type));
        if (entry.Id is { Length: > 0 } tagId)
        {
            Try(() =>
            {
                if (assetTagsSelection != tagId)
                {
                    assetTagsCatalog = BrutalForge.Runtime.Assets.GameAssetCatalog.ForProject(project);
                    assetTagsSelection = tagId;
                    assetTagsInput.SetValue(string.Join(", ", assetTagsCatalog.Assets.GetValueOrDefault(tagId)?.Tags ?? []).AsSpan());
                }
                ImGui.InputText("Asset tags"u8, assetTagsInput);
                if (ImGui.Button("Save tags"u8)) assetTagsCatalog!.SetTags(tagId, assetTagsInput.ToString().Split(','));
            });
        }
        FieldLabel("Path");
        ImGui.TextWrapped(U8.Get("Assets/" + entry.Path));
        try
        {
            if (!File.Exists(path))
            {
                ImGui.TextWrapped("This asset is no longer available on disk. Refresh the Content Browser or select another asset."u8);
                return;
            }
            FieldLabel("Size");
            ImGui.Text(U8.Get(new FileInfo(path).Length.ToString("N0", CultureInfo.InvariantCulture) + " bytes"));
            if (materialBatch==null && contentDocument is { Dirty: false } currentDocument && File.GetLastWriteTimeUtc(currentDocument.Path) != contentFileStamp)
            {
                contentDocument = new(currentDocument.Path);
                contentFileStamp = File.GetLastWriteTimeUtc(currentDocument.Path);
                buffers.Clear();
                contentReadError = null;
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException or System.Text.Json.JsonException)
        {
            contentReadError = error.Message;
            ImGui.TextWrapped(U8.Get(contentReadError));
            return;
        }
        if (contentReadError != null)
            ImGui.TextWrapped(U8.Get(contentReadError));
        if (entry.Type == "Model")
        {
            Try(() => DrawModelMaterialInspector(entry));
            return;
        }
        if (entry.Type == "Engine.AudioClip" && entry.Id is { Length: > 0 } audioId)
            DrawAudioClipInspector(entry, audioId);
        if (customAssetJsonPath is { } customPath)
        {
            ImGui.TextDisabled("Custom asset JSON (data is treated as untrusted JSON; no CLR types are loaded)."u8);
            if (ImGui.Button(materialBatch!=null?"Save Materials"u8:"Save Asset"u8))
                Try(FlushContentAsset);
            ImGui.SameLine();
            if (ImGui.Button("Revert"u8))
                Try(() => { customAssetJson.SetValue(File.ReadAllText(customPath).AsSpan()); customAssetJsonDirty = false; contentFileStamp = File.GetLastWriteTimeUtc(customPath); contentReadError = null; });
            ImGui.BeginChild("Custom asset JSON"u8, new Brutal.Numerics.float2(0, Math.Max(120, ImGui.GetContentRegionAvail().Y)));
            if (ImGui.InputTextMultiline("##custom-asset-json"u8, customAssetJson, ImGui.GetContentRegionAvail()))
            {
                customAssetJsonDirty = true;
                customAssetJsonChangedAt = DateTime.UtcNow;
                contentReadError = null;
            }
            ImGui.EndChild();
            if (contentReadError != null)
                ImGui.TextWrapped(U8.Get(contentReadError));
            if (customAssetJsonDirty && !ImGui.GetIO().MouseDown[0] && !ImGui.GetIO().WantTextInput
                && (DateTime.UtcNow - customAssetJsonChangedAt).TotalSeconds > .5)
                Try(FlushContentAsset);
            return;
        }
        if (contentDocument?.Root.Name == "prefab" && ImGui.Button("Open Prefab in New Window"u8))
            Try(() => OpenPrefab(path));
        if (entry.Type == "Engine.AnimationClip" && ImGui.Button("Open Animation Editor"u8))
            Try(() => OpenAnimationEditor(path));
        if (entry.Type == "Engine.Sprite" && ImGui.Button("Open Sprite Editor"u8))
            Try(() => OpenSpriteEditor(path));
        if (AnimatorControllerData.IsAsset(entry.Type, entry.Name) && ImGui.Button("Open Animator Controller"u8))
            Try(() => OpenControllerEditor(path));
        if (contentDocument != null && BrutalForge.Runtime.StateMachines.StateMachineAsset.IsState(contentDocument.Root) && entry.Id is { } stateId && ImGui.Button("Open State Machine"u8))
            Try(() => OpenStateMachine(stateId));
        if (contentDocument != null)
        {
            if (ImGui.Button(materialBatch!=null?"Save Materials"u8:"Save Asset"u8))
                Try(FlushContentAsset);
            ImGui.SameLine();
            if (ImGui.Button("Revert"u8))
                Try(() => { if(materialBatch is { } batch) {batch.Reload();contentDocument=batch.Primary;} else contentDocument = new(contentDocument.Path); contentFileStamp = File.GetLastWriteTimeUtc(contentDocument.Path); buffers.Clear(); });
            ImGui.Separator();
            if (InputActionsBindingModel.IsAsset(contentDocument.Root))
            {
                if (ImGui.Button("Open Input Actions"u8))
                {
                    inputActionsWindowOpen = true;
                }
                if (!inputActionsWindowOpen)
                {
                    InputActionsAssetEditor();
                }
            }
            else
            {
                drawingContentInspector = true;
                try
                {
                    if (DrawEventAsset(contentDocument.Root))
                    {
                    }
                    else if (BrutalForge.Runtime.StateMachines.CodeStateControllerAsset.IsAsset(contentDocument.Root))
                        DrawCodeStates(contentDocument.Root);
                    else if (!DrawCodeStateAsset(contentDocument.Root) && !DrawCodeAsset(contentDocument.Root))
                        AssetXmlFields(contentDocument.Root, "asset");
                }
                finally { drawingContentInspector = false; }
            }
            if ((materialBatch?.Dirty ?? contentDocument.Dirty) && !ImGui.GetIO().MouseDown[0] && !ImGui.GetIO().WantTextInput && (DateTime.UtcNow - (materialBatch?.ChangedAt ?? contentDocument.ChangedAt)).TotalSeconds > .5)
                Try(FlushContentAsset);
        }
        else if (contentReadError == null && File.Exists(path) && Path.GetExtension(path).ToLowerInvariant() is ".png" or ".jpg" or ".jpeg" or ".tga" or ".bmp" or ".dds")
        {
            if (IsSpriteTexture(entry) && ImGui.Button("Create Sprite..."u8))
                Try(() => RequestCreateSprite(entry));
            contentTexturePreview ??= new();
            try
            {
                contentTexturePreview.Draw(path, ImGui.GetContentRegionAvail().X);
            }
            catch (Exception error) when (error is IOException or InvalidDataException or NotSupportedException) { contentReadError = error.Message; }
        }
        else if (entry.Type == "Engine.Sprite" && contentReadError == null && File.Exists(path))
        {
            // Sprite assets use CodeAsset serialization; show preview and allow editing via Sprite Editor
            if (ImGui.Button("Open Sprite Editor"u8))
                Try(() => OpenSpriteEditor(path));
        }
    }
    private void DrawAudioClipInspector(ContentEntry entry, string id)
    {
        if (!contentCatalogs.TryGetValue(id, out var catalogPath))
        {
            ImGui.TextDisabled("This audio file is not registered in an asset catalog; its gain cannot be saved."u8);
            return;
        }
        try
        {
            var catalog = ReadCatalogDocumentCached(catalogPath, false);
            var asset = catalog.Children("asset").FirstOrDefault(candidate => (string?)candidate.Property("id") == id)
                ?? throw new InvalidDataException("The audio clip is missing from its asset catalog.");
            var gain = (float?)asset.Property("volume") ?? 1;
            gain = Math.Clamp(float.IsFinite(gain) ? gain : 1, 0, 2);
            if (audioGainDraftId != id)
            {
                audioGainDraftId = id;
                audioGainDraft = gain;
            }
            FieldLabel("Clip Volume");
            var changed = ImGui.SliderFloat("##audio-clip-volume"u8, ref audioGainDraft, 0, 2, "%.2fx"u8);
            if (ImGui.IsItemDeactivatedAfterEdit() && (changed || audioGainDraft != gain))
                SaveAudioClipVolume(catalogPath, catalog, asset, audioGainDraft);
            ImGui.SameLine();
            if (ImGui.Button("Normalize peak"u8))
            {
                LoadAudioWaveform(ContentFullPath(entry));
                audioGainDraft = audioWaveformPeak > 0 ? Math.Min(2, 1 / audioWaveformPeak) : 1;
                SaveAudioClipVolume(catalogPath, catalog, asset, audioGainDraft);
            }
            LoadAudioWaveform(ContentFullPath(entry));
            ImGui.Text(U8.Get($"Peak {audioWaveformPeak:P1} | gain-adjusted peak {audioWaveformPeak * Math.Clamp(audioGainDraft, 0, 2):P1}"));
            var size = new float2(Math.Max(80, ImGui.GetContentRegionAvail().X), 72);
            var origin = ImGui.GetCursorScreenPos();
            ImGui.Dummy(size);
            var draw = ImGui.GetWindowDrawList();
            var middle = origin.Y + size.Y * .5f;
            draw.AddLine(new(origin.X, middle), new(origin.X + size.X, middle), new ImColor8(75, 82, 92));
            for (var i = 0; i < audioWaveform.Length; i++)
            {
                var x = origin.X + size.X * i / audioWaveform.Length;
                var amplitude = Math.Min(1, audioWaveform[i] * audioGainDraft) * (size.Y * .46f);
                draw.AddLine(new(x, middle - amplitude), new(x, middle + amplitude), new ImColor8(105, 190, 255));
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException or InvalidOperationException or NotSupportedException)
        {
            ImGui.TextWrapped(U8.Get("Audio clip inspector: " + error.Message));
        }
    }
    private void LoadAudioWaveform(string path)
    {
        var stamp = File.GetLastWriteTimeUtc(path);
        if (audioWaveformPath == path && audioWaveformStamp == stamp)
            return;
        var pcm = BrutalForge.Runtime.Audio.AudioDecoder.Decode(File.ReadAllBytes(path));
        const int bars = 512;
        var channels = Math.Max(1, pcm.Channels);
        var frames = pcm.Samples.Length / channels;
        var waveform = new float[Math.Min(bars, Math.Max(1, frames))];
        var peak = 0f;
        // An empty clip draws a flat line.
        for (var bar = 0; bar < waveform.Length && frames > 0; bar++)
        {
            // Long math: bar * frames overflows int for clips longer than about 4 million sample frames.
            var start = (int)((long)bar * frames / waveform.Length);
            var end = (int)Math.Min(frames, Math.Max(start + 1, (long)(bar + 1) * frames / waveform.Length));
            var value = 0f;
            for (var frame = start; frame < end; frame++)
            for (var channel = 0; channel < channels; channel++)
            {
                var sample = Math.Abs(pcm.Samples[(long)frame * channels + channel] / 32768f);
                value = Math.Max(value, sample);
            }
            waveform[bar] = value;
            peak = Math.Max(peak, value);
        }
        audioWaveformPath = path;
        audioWaveformStamp = stamp;
        audioWaveform = waveform;
        audioWaveformPeak = peak;
    }
    private void SaveAudioClipVolume(string catalogPath, AssetNode catalog, AssetNode asset, float volume)
    {
        var info = new FileInfo(catalogPath);
        if (catalogDocumentCache.TryGetValue(catalogPath, out var cached)
            && (cached.Length != info.Length || cached.LastWriteUtc != info.LastWriteTimeUtc))
            throw new IOException("The audio asset catalog changed outside the editor. Refresh it before changing clip volume.");
        asset.SetProperty("volume", Math.Clamp(float.IsFinite(volume) ? volume : 1, 0, 2).ToString("R", CultureInfo.InvariantCulture));
        SaveContentXml(catalogPath, catalog);
        lock (contentIndexCacheGate)
            catalogDocumentCache.Remove(catalogPath);
        RefreshContentIndex();
    }
    private void AssetXmlFields(AssetNode node, string key)
    {
        if (node.Name == "material")
        {
            MaterialShaderInspector(node);
            VertexOcclusionMaterialInspector(node);
        }
        var shader = (string?)node.Property("shader") ?? "";
        var staticShader = node.Name == "material" && (shader.EndsWith("StaticShader", StringComparison.Ordinal) || shader.EndsWith("StaticCrackedShader", StringComparison.Ordinal));
        if (staticShader)
        {
            var property = node.Children("property").FirstOrDefault(p => (string?)p.Property("name") == "_UseUVs");
            var useUVs = bool.TryParse(property?.Value, out var enabled) ? enabled : float.TryParse(property?.Value, CultureInfo.InvariantCulture, out var numeric) && numeric > .5f;
            FieldLabel("Use UVs");
            if (ImGui.Checkbox("##static-use-uvs"u8, ref useUVs))
                Change(() =>
                {
                    if (property == null)
                    {
                        property = new AssetNode("property", new AssetProperty("name", "_UseUVs"));
                        node.Add(property);
                    }
                    property.SetProperty("kind", "Boolean");
                    property.Value = useUVs ? "true" : "false";
                });
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("Use mesh UVs. When disabled, static uses world-space mapping."u8);
        }
        foreach (var attribute in node.Properties().Where(a => a.Name is not ("id" or "kind" or "type" or "options" or "enumNames" or "enumValues" or "enumLabels") && !(materialBatch!=null && node.Name=="material" && a.Name=="name") && (a.Name != "name" || node.Name is not ("field" or "property" or "component"))))
        {
            if (node.Name == "material" && attribute.Name == "shader")
                continue;
            if (node.Name == "sprite" && attribute.Name == "texture")
            {
                FieldLabel("Texture");
                ReferenceControl(attribute.Value, s => Change(() => attribute.Value = s), "Engine.Texture2D");
                continue;
            }
            if (attribute.Name == "ref")
            {
                FieldLabel("Reference");
                ReferenceControl(attribute.Value, s => Change(() => attribute.Value = s));
            }
            else
                Input(key + "/@" + attribute.Name, attribute.Name, attribute.Value, s => attribute.Value = s);
        }
        var index = 0;
        foreach (var child in node.Children())
        {
            var name = (string?)child.Property("name") ?? (string?)child.Property("type") ?? child.Name;
            if (node.Name == "material" && !MaterialShaderProperties.Visible(shader, name)) continue;
            if (node.Name == "material" && name.StartsWith("_AO",StringComparison.Ordinal)) continue;
            if (staticShader && name == "_UseUVs")
                continue;
            if (InternalField(name))
                continue;
            var childKey = key + "/" + index++;
            ImGui.PushID(U8.Get(childKey));
            if (child.HasChildren)
            {
                if (ImGui.TreeNode(U8.Get(FieldName(name))))
                {
                    AssetXmlFields(child, childKey);
                    ImGui.TreePop();
                }
            }
            else if (child.Property("ref") is { } reference)
            {
                FieldLabel(name, child);
                ReferenceControl(reference.Value, s => Change(() => reference.Value = s), ReferenceAssetType(child));
                // Extracted materials often save _MainTex without a "kind"; fall back to the shader input's declared kind.
                if (node.Name == "material" && ((string?)child.Property("kind") ?? MaterialShaderProperties.Kind(name)) == "Texture")
                    MaterialTextureTransform(child);
            }
            else if (EnumField(child, name))
            {
            }
            else
            {
                var kind = ((string?)child.Property("kind") ?? (string?)child.Property("type")
                    ?? (node.Name == "material" ? MaterialShaderProperties.Kind(name) : "")).ToLowerInvariant();
                if (NativeNumericsSerialization.IntegerVectorDimension(kind) > 0)
                    XmlIntegerVector(child, name);
                else if (kind == "color" || NativeNumericsSerialization.VectorDimension(kind) > 0)
                    XmlVector(child, name);
                else if (kind is "boolean" or "bool")
                {
                    FieldLabel(name);
                    var value = bool.TryParse(child.Value, out var boolean) && boolean;
                    if (ImGui.Checkbox("##value"u8, ref value))
                        Change(() => child.Value = value.ToString().ToLowerInvariant());
                }
                else if (kind is "float" or "range" or "double" && float.TryParse(child.Value, CultureInfo.InvariantCulture, out var scalar))
                {
                    FieldLabel(name);
                    if (ImGui.DragFloat("##value"u8, ref scalar, .05f))
                        Change(() => child.Value = scalar.ToString("R", CultureInfo.InvariantCulture));
                }
                else if (kind is "integer" or "int" && int.TryParse(child.Value, CultureInfo.InvariantCulture, out var number))
                {
                    FieldLabel(name);
                    if (ImGui.InputInt("##value"u8, ref number))
                        Change(() => child.Value = number.ToString(CultureInfo.InvariantCulture));
                }
                else
                    Input(childKey, name, child.Value, s => child.Value = s, child.Value.Contains('\n'));
            }
            ImGui.PopID();
        }
        // Optional on every shader: most materials leave it out (matte). Setting it adds the property.
        if (node.Name == "material" && !node.Children("property").Any(p => (string?)p.Property("name") == "_Smoothness"))
        {
            FieldLabel("Smoothness");
            var smoothness = 0f;
            if (ImGui.SliderFloat("##smoothness"u8, ref smoothness, 0, 1))
                Change(() => node.Add(new AssetNode("property", new AssetProperty("name", "_Smoothness"), new AssetProperty("kind", "Float"))
                    { Value = smoothness.ToString("R", CultureInfo.InvariantCulture) }));
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("How strongly and sharply the surface reflects its surroundings (baked reflection probes). 0 = matte."u8);
        }
    }
    /// <summary>Tiling (scale) and offset of one material texture, as the renderer applies them to its UVs.</summary>
    private void MaterialTextureTransform(AssetNode texture)
    {
        static string Format(float2 value) => FormattableString.Invariant($"{value.X:R} {value.Y:R}");
        float2 Read(string attribute, string fallback)
        {
            var numbers = BrutalForge.Runtime.Assets.GameAssetCatalog.Numbers((string?)texture.Property(attribute) ?? fallback, 2);
            return new(numbers[0], numbers[1]);
        }
        var tiling = Read("scale", "1 1");
        FieldLabel("Texture Tiling");
        if (ImGui.DragFloat2("##tiling"u8, ref tiling, .01f))
            Change(() => texture.SetProperty("scale", Format(tiling)));
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("How many times the texture repeats across the surface, in X and Y."u8);
        var offset = Read("offset", "0 0");
        FieldLabel("Texture Offset");
        if (ImGui.DragFloat2("##offset"u8, ref offset, .01f))
            Change(() => texture.SetProperty("offset", Format(offset)));
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Shifts the texture in X and Y; 1 moves it by one whole repeat."u8);
    }
    private void MaterialShaderInspector(AssetNode material)
    {
        var current = BrutalForge.Runtime.Assets.MaterialShaderNames.Normalize((string?)material.Property("shader") ?? "");
        var outdated = (materialBatch?.Documents.Select(d => d.Root) ?? [material])
            .Count(root => !MaterialShaderProperties.Complete(root, (string?)root.Property("shader") ?? ""));
        if (outdated > 0)
        {
            ImGui.TextWrapped(U8.Get(outdated == 1 && materialBatch == null
                ? "This material uses an older layout for its shader."
                : $"{outdated} selected materials use an older layout for their shader."));
            if (ImGui.Button("Update to Current Layout"u8))
                Try(() => { RequireWritable(contentDocument!.Path); UpdateMaterialSchemas(); });
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("Carries existing values into the shader's current inputs, adds missing ones with defaults and removes old properties nothing reads. Undo restores them."u8);
        }
        FieldLabel("Shader");
        if (!ImGui.BeginCombo("##material-shader"u8, U8.Get(current.Length > 0 ? current : "None")))
            return;
        ImGui.SetNextItemWidth(-1);
        ImGui.InputTextWithHint("##shader-search"u8, "Search shaders..."u8, materialShaderSearch);
        var filter = materialShaderSearch.ToString();
        var matches = 0;
        foreach (var shader in materialShaderChoices)
        {
            if (filter.Length > 0 && !(shader.Name + " " + shader.Origin).Contains(filter, StringComparison.OrdinalIgnoreCase))
                continue;
            matches++;
            if (ImGui.Selectable(U8.Get(shader.Name), shader.Name == current))
                SetMaterialShader(shader.Name);
            if (shader.Name == current)
                ImGui.SetItemDefaultFocus();
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip(U8.Get(shader.Origin));
        }
        if (matches == 0)
            ImGui.TextDisabled("No matching shaders."u8);
        ImGui.EndCombo();
    }
    private void SetMaterialShader(string shader)
    {
        shader = BrutalForge.Runtime.Assets.MaterialShaderNames.Normalize(shader);
        if (contentDocument is not { } asset || asset.Root.Name != "material" || (string?)asset.Root.Property("shader") == shader && materialBatch?.Mixed("@shader")!=true && (materialBatch?.Documents ?? [asset]).All(d=>MaterialShaderProperties.Complete(d.Root,shader)))
            return;
        // Remember each material's previous shader, so its values move into the new shader's inputs.
        var documents = materialBatch?.Documents ?? [asset];
        var previous = documents.ToDictionary<ContentDocument, AssetNode, string>(d => d.Root, d => (string?)d.Root.Property("shader") ?? "", ReferenceEqualityComparer.Instance);
        void Migrate(AssetNode root) => AcceptRemoved(documents, root, MaterialShaderProperties.Migrate(root, previous.GetValueOrDefault(root) as string ?? shader, shader));
        if(materialBatch is { } batch) batch.Change(()=>asset.Root.SetProperty("shader",shader),false,"@shader", Migrate);
        else asset.Change(() => { asset.Root.SetProperty("shader", shader); Migrate(asset.Root); });
        viewportDirty = true;
        lastEdit = DateTime.UtcNow;
    }
    /// <summary>Upgrades the inspected materials to their own shader's current inputs, keeping their look.</summary>
    private void UpdateMaterialSchemas()
    {
        if (contentDocument is not { } asset || asset.Root.Name != "material")
            return;
        var documents = materialBatch?.Documents ?? [asset];
        void Upgrade(AssetNode root) => AcceptRemoved(documents, root, MaterialShaderProperties.Ensure(root, (string?)root.Property("shader") ?? ""));
        if (materialBatch is { } batch) batch.Change(() => { }, false, null, Upgrade);
        else asset.Change(() => Upgrade(asset.Root));
        viewportDirty = true;
        lastEdit = DateTime.UtcNow;
    }
    private static void AcceptRemoved(IEnumerable<ContentDocument> documents, AssetNode root, string[] removed)
    {
        if (removed.Length > 0 && documents.FirstOrDefault(document => ReferenceEquals(document.Root, root)) is { } owner)
            owner.AcceptRemovedMaterialProperties(removed);
    }
}
