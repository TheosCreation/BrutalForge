using Brutal.Numerics;
using BrutalForge.Editor.Contracts;
using BrutalForge.Runtime.Assets;
using BrutalForge.Runtime.Documents;
using BrutalForge.Runtime.Scenes;

namespace BrutalForge.Editor;
public sealed partial class EditorApp
{
    private readonly List<IEditorSceneTool> sceneTools = [];
    public void RegisterSceneTool(Func<EditorSceneToolContext,IEditorSceneTool> create)
    {
        var tool = CreateSceneTool(create);
        if (userPreferences.SceneToolStates.TryGetValue(tool.GetType().FullName ?? tool.GetType().Name, out var state))
            Try(() => tool.RestoreToolbarState(state));
        sceneTools.Add(tool);
    }
    private IEditorSceneTool CreateSceneTool(Func<EditorSceneToolContext,IEditorSceneTool> create) => create(new()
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
        PreparePrefabInstances = PrepareSceneToolPrefabInstances,
        DrawAssetThumbnail = DrawAssetThumbnail,
        CreateMaterial = CreateMaterialAsset,
        InspectAsset = reference => Try(() => SelectAsset(reference)),
        Selection = () => play == null ? HierarchySelectedNodes() : [],
        NewObjectParent = () => EditableSceneRoot
    });

    private Func<AssetNode> PrepareSceneToolPrefabInstances(string reference)
    {
        if (ContentAssetDeletionRunning)
            throw new InvalidOperationException("Wait for asset deletion to finish before placing a prefab.");
        var asset = ProjectAssets("Engine.GameObject").FirstOrDefault(entry => entry.Id == reference)
            ?? throw new FileNotFoundException("The source prefab could not be found.");
        if (prefabMode && string.Equals(asset.Path, document.Path, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("A prefab cannot contain an instance of itself.");
        var source = LoadPrefabSource(asset.Path).Child("entity")
            ?? throw new InvalidDataException("The selected prefab has no root object.");
        var catalog = GameAssetCatalog.ForProject(project);
        return () =>
        {
            var instance = SceneObjects.ClonePrefab(source);
            ApplyModelMaterialRemaps(instance, catalog);
            PrefabRendering.Synchronize(instance);
            return instance;
        };
    }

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
