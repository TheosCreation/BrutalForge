using Brutal.Numerics;
using BrutalForge.Editor.Contracts;
using BrutalForge.Runtime.Documents;
using BrutalForge.Runtime.Scenes;

namespace BrutalForge.Editor;
public sealed partial class EditorApp
{
    private readonly List<IEditorSceneTool> sceneTools = [];
    public void RegisterSceneTool(Func<EditorSceneToolContext,IEditorSceneTool> create) => sceneTools.Add(create(new()
    {
        Scene = () => document.Scene,
        Change = (edit,gesture) => Change(edit,gesture),
        Select = Select,
        Playing = () => play != null,
        GetTransformTool = () => transformTool,
        SetTransformTool = value => transformTool = value,
        ClearBoundsSelection = () => colliderGizmoOwnerId = probeGizmoOwnerId = null,
        SnapStep = () => moveSnapStep,
        SnapEnabled = () => moveSnap,
        RefreshViewport = () => { viewportDirty = true; },
        EndGesture = () => document.EndGesture(),
        PreviewGeometry = (entity,vertices,indices,changed) => !uiMode && entity.Property("id") is { } id && viewport?.PreviewGeometry(id.Value,vertices,indices,changed) == true,
        PreviewSurfaces = (entity,surfaces,changed) => !uiMode && entity.Property("id") is { } id && viewport?.PreviewSurfaces(id.Value,surfaces,changed) == true,
        KeepViewport = () => viewportDirty = viewportDirtyBeforeChange,
        AssetReference = (value,assetType,write) => ReferenceControl(value,write,assetType),
        Assets = ProjectAssets,
        DrawAssetThumbnail = DrawAssetThumbnail,
        CreateMaterial = CreateMaterialAsset,
        InspectAsset = reference => Try(() => SelectAsset(reference)),
        Selection = () => play == null ? HierarchySelectedNodes() : []
    }));

    /// <summary>The content index's assets of one type, for scene tools such as the CSG material browser.</summary>
    private IReadOnlyList<EditorAssetEntry> ProjectAssets(string type)
    {
        EnsureContentIndex();
        if (!contentIndexReady)
            return [];
        return contentEntries.Where(entry => entry.Type == type && entry.Id != null)
            .Select(entry => new EditorAssetEntry(entry.Id!,entry.Name,entry.Type,ContentFullPath(entry))).ToArray();
    }

    /// <summary>Draws an asset's content-browser thumbnail at a screen rectangle; false while it is not ready.</summary>
    private bool DrawAssetThumbnail(string reference,float2 origin,float2 size)
    {
        if (FindContentReference(reference) is not { } entry)
            return false;
        contentThumbnails ??= new(project)
        {
            PreviewError = message => AddConsoleMessage(message,ConsoleSeverity.Warning)
        };
        return contentThumbnails.Draw(ContentFullPath(entry),entry.Type,entry.Id,origin,size,window.FramebufferSize,viewport as IAssetPreviewSource);
    }
}
