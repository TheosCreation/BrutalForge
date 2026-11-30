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
        Selection = () => play == null ? HierarchySelectedNodes() : [],
        NewObjectParent = () => EditableSceneRoot
    }));

    /// <summary>
    /// The project's assets of one type, for scene tools such as the CSG material browser. The in-game editor adds the game's
    /// own assets of that type, which its content browser hides but which stay assignable (as in the object picker).
    /// </summary>
    private IReadOnlyList<EditorAssetEntry> ProjectAssets(string type)
    {
        EnsureContentIndex();
        if (!contentIndexReady)
            return [];
        var listed = contentEntries.Where(entry => entry.Type == type && entry.Id != null)
            .Select(entry => new EditorAssetEntry(entry.Id!,entry.Name,entry.Type,ContentFullPath(entry))).ToList();
        if (embeddedOptions != null && embeddedAssets != null)
        {
            var shown = listed.Select(entry => entry.Id).ToHashSet(StringComparer.Ordinal);
            listed.AddRange(embeddedAssets.Assets.Values.Where(asset => asset.Type == type && !shown.Contains(asset.Id))
                .Select(asset => new EditorAssetEntry(asset.Id,asset.Name,asset.Type,embeddedAssets.ResolveExisting(asset.Path))));
        }
        return listed;
    }

    /// <summary>Draws an asset's content-browser thumbnail at a screen rectangle; false while it is not ready.</summary>
    private bool DrawAssetThumbnail(string reference,float2 origin,float2 size)
    {
        string path,type;
        if (FindContentReference(reference) is { } entry)
            (path,type)=(ContentFullPath(entry),entry.Type);
        else if (embeddedOptions != null && embeddedAssets?.Assets.TryGetValue(reference,out var asset) == true)
            (path,type)=(embeddedAssets.ResolveExisting(asset.Path),asset.Type);
        else
            return false;
        contentThumbnails ??= new(project)
        {
            PreviewError = message => AddConsoleMessage(message,ConsoleSeverity.Warning)
        };
        return contentThumbnails.Draw(path,type,reference,origin,size,window.FramebufferSize,viewport as IAssetPreviewSource);
    }
}
