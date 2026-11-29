using Brutal.ImGuiApi;

namespace BrutalForge.Editor;

// A locked Inspector can pin a Content Browser asset. The content inspector keeps its editing state in EditorApp fields,
// so each locked window owns a copy of that state and swaps it in only while that window draws.
public sealed partial class EditorApp
{
    private sealed class ContentInspectorState
    {
        public ContentEntry? Entry;
        public ContentDocument? Document;
        public MaterialAssetBatch? MaterialBatch;
        public string? MaterialEditField, ReadError, CustomJsonPath, TagsSelection, WaveformPath, GainDraftId;
        public ContentTexturePreview? TexturePreview;
        public DateTime FileStamp, CustomJsonChangedAt, WaveformStamp;
        public ImInputString CustomJson = null!, TagsInput = null!;
        public bool CustomJsonDirty, Active;
        public BrutalForge.Runtime.Assets.GameAssetCatalog? TagsCatalog;
        public float[] Waveform = [];
        public float WaveformPeak, GainDraft = 1;
        public Dictionary<string, ImInputString> Buffers = [];
    }

    private readonly Dictionary<int, ContentInspectorState> lockedContentInspectors = [];
    private bool lockedContentView;

    private ContentInspectorState CaptureContentInspectorState() => new()
    {
        Entry = inspectedContent, Document = contentDocument, MaterialBatch = materialBatch, MaterialEditField = materialEditField,
        ReadError = contentReadError, CustomJsonPath = customAssetJsonPath, TagsSelection = assetTagsSelection,
        WaveformPath = audioWaveformPath, GainDraftId = audioGainDraftId, TexturePreview = contentTexturePreview,
        FileStamp = contentFileStamp, CustomJsonChangedAt = customAssetJsonChangedAt, WaveformStamp = audioWaveformStamp,
        CustomJson = customAssetJson, TagsInput = assetTagsInput, CustomJsonDirty = customAssetJsonDirty,
        Active = contentInspectorActive, TagsCatalog = assetTagsCatalog, Waveform = audioWaveform,
        WaveformPeak = audioWaveformPeak, GainDraft = audioGainDraft, Buffers = buffers
    };

    private void RestoreContentInspectorState(ContentInspectorState state)
    {
        inspectedContent = state.Entry;
        contentDocument = state.Document;
        materialBatch = state.MaterialBatch;
        materialEditField = state.MaterialEditField;
        contentReadError = state.ReadError;
        customAssetJsonPath = state.CustomJsonPath;
        assetTagsSelection = state.TagsSelection;
        audioWaveformPath = state.WaveformPath;
        audioGainDraftId = state.GainDraftId;
        contentTexturePreview = state.TexturePreview;
        contentFileStamp = state.FileStamp;
        customAssetJsonChangedAt = state.CustomJsonChangedAt;
        audioWaveformStamp = state.WaveformStamp;
        customAssetJson = state.CustomJson;
        assetTagsInput = state.TagsInput;
        customAssetJsonDirty = state.CustomJsonDirty;
        contentInspectorActive = state.Active;
        assetTagsCatalog = state.TagsCatalog;
        audioWaveform = state.Waveform;
        audioWaveformPeak = state.WaveformPeak;
        audioGainDraft = state.GainDraft;
        buffers = state.Buffers;
    }

    /// <summary>Pins the asset the global content inspector shows to <paramref name="inspector"/>.</summary>
    private void CaptureInspectorContent(InspectorWindowState inspector)
    {
        if (inspectedContent is not { } entry)
            return;
        Try(FlushContentAsset);
        ReleaseLockedContent(inspector.Id, false);
        inspector.Capture(document.Path, null, null, false, [], null);
        inspector.TargetContent = entry.Id ?? entry.Path;
    }

    /// <summary>Loads the pinned asset state for a locked content Inspector, creating it on first use.</summary>
    private ContentInspectorState? LockedContentState(InspectorWindowState inspector)
    {
        if (inspector.TargetContent is not { } reference)
            return null;
        if (lockedContentInspectors.TryGetValue(inspector.Id, out var state))
        {
            if (state.Entry is { } current && !File.Exists(ContentFullPath(current)) && FindContentReference(reference) is { } moved)
                state.Entry = moved;
            return state;
        }
        EnsureContentIndex();
        if (FindContentReference(reference) is not { } entry)
            return null;
        state = new ContentInspectorState
        {
            Entry = entry, Active = true,
            CustomJson = customAssetTypes.TryGet(entry.Type, out _) ? new ImInputString(4 * 1024 * 1024) : new ImInputString(16),
            TagsInput = new ImInputString(512)
        };
        var global = CaptureContentInspectorState();
        RestoreContentInspectorState(state);
        try
        {
            LoadInspectedContent(entry);
        }
        finally
        {
            state = CaptureContentInspectorState();
            RestoreContentInspectorState(global);
        }
        lockedContentInspectors[inspector.Id] = state;
        return state;
    }

    /// <summary>Saves every locked content Inspector on shutdown; their pinned assets stay in preferences.</summary>
    private void FlushLockedContentInspectors()
    {
        foreach (var id in lockedContentInspectors.Keys.ToArray())
            ReleaseLockedContent(id);
    }

    /// <summary>Saves pending edits of a locked content Inspector and forgets its state.</summary>
    private void ReleaseLockedContent(int inspectorId, bool flush = true)
    {
        if (!lockedContentInspectors.Remove(inspectorId, out var state))
            return;
        if (flush)
        {
            var global = CaptureContentInspectorState();
            RestoreContentInspectorState(state);
            try { Try(FlushContentAsset); }
            finally { RestoreContentInspectorState(global); }
        }
        state.TexturePreview?.Dispose();
    }
}
