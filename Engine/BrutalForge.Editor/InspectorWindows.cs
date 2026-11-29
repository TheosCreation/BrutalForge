using BrutalForge.Runtime.Documents;

namespace BrutalForge.Editor;

internal sealed class InspectorWindowState
{
    public int Id
    {
        get; init;
    }
    public bool Locked;
    public bool Open = true;
    public string? TargetDocumentPath
    {
        get; set;
    }
    public string? TargetSelection
    {
        get; set;
    }
    public string? RuntimeTarget
    {
        get; set;
    }
    public bool RuntimeMode;
    public string? TargetAnchor
    {
        get; set;
    }
    /// <summary>Content Browser asset (ID or path) a locked Inspector shows instead of a scene object.</summary>
    public string? TargetContent
    {
        get; set;
    }
    public HashSet<string> TargetSelectionIds { get; } = new(StringComparer.Ordinal);
    public uint DockId
    {
        get; set;
    }
    public Dictionary<string, Brutal.ImGuiApi.ImInputString> Buffers { get; set; } = [];
    public int LastSelectionRevision { get; set; } = -1;

    public string WindowLabel => Id == 1 ? "Inspector" : $"Inspector {Id}###Inspector-{Id}";

    public void Capture(string documentPath, string? selection, string? runtimeTarget, bool runtimeMode, IEnumerable<string> selectionIds, string? anchor)
    {
        TargetDocumentPath = documentPath;
        TargetSelection = selection;
        RuntimeTarget = runtimeTarget;
        RuntimeMode = runtimeMode;
        TargetSelectionIds.Clear();
        TargetSelectionIds.UnionWith(selectionIds);
        TargetAnchor = anchor;
        TargetContent = null;
    }

    public InspectorWindowPreference ToPreference() => new()
    {
        Id = Id,
        Locked = Locked,
        TargetDocumentPath = TargetDocumentPath,
        TargetSelection = TargetSelection,
        RuntimeTarget = RuntimeTarget,
        RuntimeMode = RuntimeMode,
        TargetAnchor = TargetAnchor,
        TargetContent = TargetContent,
        TargetSelectionIds = TargetSelectionIds.ToArray()
    };

    public static InspectorWindowState FromPreference(InspectorWindowPreference preference)
    {
        var state = new InspectorWindowState
        {
            Id = preference.Id,
            Locked = preference.Locked,
            TargetDocumentPath = preference.TargetDocumentPath,
            TargetSelection = preference.TargetSelection,
            RuntimeTarget = preference.RuntimeTarget,
            RuntimeMode = preference.RuntimeMode,
            TargetAnchor = preference.TargetAnchor,
            TargetContent = preference.TargetContent
        };
        state.TargetSelectionIds.UnionWith(preference.TargetSelectionIds ?? []);
        return state;
    }
}

public sealed partial class EditorApp
{
    private readonly List<InspectorWindowState> inspectorWindows = [];
    private int nextInspectorId = 2;

    private sealed record InspectorContext(
        string? Selected, AssetNode? SelectedNode, AssetNode? SelectedNodeRoot, string? RuntimeSelected,
        string? HierarchyAnchor, string[] HierarchySelection, Dictionary<string, Brutal.ImGuiApi.ImInputString> Buffers,
        bool ContentInspectorActive);

    private void InitializeInspectorWindows()
    {
        foreach (var saved in preferences.Inspectors.OrderBy(window => window.Id))
            if (saved.Id > 0 && inspectorWindows.All(window => window.Id != saved.Id))
                inspectorWindows.Add(InspectorWindowState.FromPreference(saved));
        if (inspectorWindows.All(window => window.Id != 1))
            inspectorWindows.Insert(0, new InspectorWindowState { Id = 1 });
        nextInspectorId = Math.Max(2, inspectorWindows.Max(window => window.Id) + 1);
    }

    private InspectorContext CaptureInspectorContext() => new(
        selected, selectedNode, selectedNodeRoot, runtimeSelected, hierarchySelectionAnchor,
        hierarchySelection.ToArray(), buffers, contentInspectorActive);

    private void RestoreInspectorContext(InspectorContext context)
    {
        selected = context.Selected;
        selectedNode = context.SelectedNode;
        selectedNodeRoot = context.SelectedNodeRoot;
        runtimeSelected = context.RuntimeSelected;
        hierarchySelectionAnchor = context.HierarchyAnchor;
        hierarchySelection.Clear();
        hierarchySelection.UnionWith(context.HierarchySelection);
        buffers = context.Buffers;
        contentInspectorActive = context.ContentInspectorActive;
    }

    private void ApplyInspectorTarget(InspectorWindowState inspector)
    {
        var sameDocument = string.Equals(inspector.TargetDocumentPath, document.Path, StringComparison.OrdinalIgnoreCase);
        selected = sameDocument && play == null && !inspector.RuntimeMode ? inspector.TargetSelection : null;
        selectedNode = null;
        selectedNodeRoot = null;
        runtimeSelected = sameDocument && play != null
            ? (inspector.RuntimeMode ? inspector.RuntimeTarget : inspector.TargetSelection)
            : null;
        hierarchySelection.Clear();
        if (sameDocument && play == null && !inspector.RuntimeMode)
            hierarchySelection.UnionWith(inspector.TargetSelectionIds);
        hierarchySelectionAnchor = sameDocument && play == null && !inspector.RuntimeMode ? inspector.TargetAnchor : null;
        contentInspectorActive = false;
    }

    private void CaptureInspectorTarget(InspectorWindowState inspector)
    {
        var runtimeMode = play != null;
        inspector.Capture(document.Path, runtimeMode ? null : selected, runtimeMode ? runtimeSelected : null, runtimeMode,
            runtimeMode ? [] : hierarchySelection, hierarchySelectionAnchor);
    }

    private void CaptureInspectorPreferences()
    {
        preferences.Inspectors.Clear();
        preferences.Inspectors.AddRange(inspectorWindows.OrderBy(window => window.Id).Select(window => window.ToPreference()));
    }

    private bool InspectorPreferencesMatch()
    {
        if (preferences.Inspectors.Count != inspectorWindows.Count)
            return false;
        foreach (var inspector in inspectorWindows)
        {
            var saved = preferences.Inspectors.FirstOrDefault(candidate => candidate.Id == inspector.Id);
            if (saved == null || saved.Locked != inspector.Locked || saved.TargetDocumentPath != inspector.TargetDocumentPath
                || saved.TargetSelection != inspector.TargetSelection || saved.RuntimeTarget != inspector.RuntimeTarget
                || saved.RuntimeMode != inspector.RuntimeMode || saved.TargetAnchor != inspector.TargetAnchor
                || saved.TargetContent != inspector.TargetContent
                || !saved.TargetSelectionIds.Order(StringComparer.Ordinal).SequenceEqual(inspector.TargetSelectionIds.Order(StringComparer.Ordinal)))
                return false;
        }
        return true;
    }

    private void DuplicateAndLockInspector(InspectorWindowState source)
    {
        var duplicate = new InspectorWindowState { Id = nextInspectorId++, Locked = true, DockId = source.DockId };
        if (source.Locked && source.TargetContent != null)
        {
            duplicate.Capture(source.TargetDocumentPath ?? document.Path, null, null, false, [], null);
            duplicate.TargetContent = source.TargetContent;
        }
        else if (!source.Locked && contentInspectorActive)
            CaptureInspectorContent(duplicate);
        else if (source.Locked)
            duplicate.Capture(source.TargetDocumentPath ?? document.Path, source.TargetSelection, source.RuntimeTarget, source.RuntimeMode,
                source.TargetSelectionIds, source.TargetAnchor);
        else
            CaptureInspectorTarget(duplicate);
        inspectorWindows.Add(duplicate);
    }
}
