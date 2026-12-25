using Brutal.Numerics;
using BrutalForge.Runtime.Documents;
using BrutalForge.Runtime.Rendering;
using BrutalForge.Runtime.Scenes;

namespace BrutalForge.Editor.Contracts;
public interface IEditorSceneTool
{
    void Reset() { }
    bool Supports(AssetNode component);
    void Inspector(AssetNode component);
    bool DrawGizmo(AssetNode owner,float4x4 reflect,float4x4 view,float4x4 projection,float2 origin,float2 size);
    void DrawOutline(AssetNode owner,float4x4 reflect,float4x4 view,float4x4 projection,float2 origin,float2 size);
    /// <summary>True while the tool uses left clicks in the scene view, so clicks do not change the selection.</summary>
    bool CapturesMouse() => false;
    /// <summary>Hides a supported component's raw field from the generic inspector, e.g. bulk data edited by the tool.</summary>
    bool HidesField(AssetNode component,string name) => false;
    /// <summary>
    /// Called every Scene view frame while editing (not playing), whatever is selected, before clicks change the selection:
    /// scene-wide tools such as painting brush faces. <see cref="CapturesMouse"/> keeps their clicks from selecting.
    /// </summary>
    void DrawScene(float4x4 view,float4x4 projection,float2 origin,float2 size) { }
    /// <summary>Draws the tool's own windows (e.g. a browser) every editor frame, in the standalone and in-game editors.</summary>
    void DrawWindows() { }
    /// <summary>True while the tool reads the number keys in the Scene view (e.g. element modes), so they do not set the grid size.</summary>
    bool UsesNumberKeys() => false;
    /// <summary>
    /// Draws the tool's buttons at the end of the Scene view toolbar (e.g. a mode toggle). The cursor follows the last toolbar
    /// item: call <c>ImGui.SameLine()</c> before each item, and draw nothing when there is nothing to show.
    /// </summary>
    void DrawToolbar() { }
    /// <summary>True while the tool wants the snap grid drawn on brush faces in the Scene view (e.g. a CSG editing mode).</summary>
    bool ShowsFaceGrid() => false;
    /// <summary>
    /// The tool's toolbar state (e.g. a mode toggle) to remember between sessions, or null for none. The editor stores it
    /// with its own Scene toolbar under the tool's type name and passes it back to <see cref="RestoreToolbarState"/>.
    /// </summary>
    string? ToolbarState() => null;
    /// <summary>Restores a value <see cref="ToolbarState"/> returned in an earlier session.</summary>
    void RestoreToolbarState(string state) { }
}
/// <summary>A project asset as listed by the editor's content index.</summary>
public sealed record EditorAssetEntry(string Id,string Name,string Type,string Path);
/// <summary>Undo, selection and viewport services for editor extensions.</summary>
public sealed class EditorSceneToolContext
{
    public required Func<SceneDocument> Scene { get; init; }
    public required Action<Action,bool> Change { get; init; }
    public required Action<AssetNode?> Select { get; init; }
    public required Func<bool> Playing { get; init; }
    public required Func<int> GetTransformTool { get; init; }
    public required Action<int> SetTransformTool { get; init; }
    public required Action ClearBoundsSelection { get; init; }
    public required Func<float> SnapStep { get; init; }
    public required Func<bool> SnapEnabled { get; init; }
    public required Action RefreshViewport { get; init; }
    public required Action EndGesture { get; init; }
    /// <summary>Shows rebuilt procedural geometry for an entity immediately, without a scene reload.
    /// An optional <see cref="MeshRange"/> limits the upload to what changed. False means the viewport cannot;
    /// call <see cref="RefreshViewport"/> instead.</summary>
    public Func<AssetNode,SceneVertex[],uint[],MeshRange?,bool> PreviewGeometry { get; init; } = (_,_,_,_) => false;
    /// <summary>Like <see cref="PreviewGeometry"/> for an entity drawn as several surfaces (e.g. one per painted material):
    /// replaces vertices, indices and chunk ranges of each of the entity's surfaces, in order, with the same array sizes.</summary>
    public Func<AssetNode,IReadOnlyList<MapSurface>,MeshRange?,bool> PreviewSurfaces { get; init; } = (_,_,_) => false;
    /// <summary>Draws the inspector's standard asset reference field (picker, drag and drop, ping) for an asset ID.
    /// Arguments: current ID, asset type (e.g. "Engine.Material"), and a callback receiving the newly chosen ID.</summary>
    public Action<string,string,Action<string>> AssetReference { get; init; } = (_,_,_) => { };
    /// <summary>After a <see cref="Change"/> whose result <see cref="PreviewGeometry"/> already shows, skips the scene reload it scheduled.</summary>
    public Action KeepViewport { get; init; } = () => { };
    /// <summary>The project's assets of one type (e.g. "Engine.Material"), including read-only game assets in the in-game editor.
    /// Empty while the content index is loading.</summary>
    public Func<string,IReadOnlyList<EditorAssetEntry>> Assets { get; init; } = _ => [];
    /// <summary>Loads an assignable prefab and returns a factory for fresh, detached editor instances.</summary>
    public Func<string,Func<AssetNode>>? PreparePrefabInstances { get; init; }
    /// <summary>Draws an asset's content-browser thumbnail at a screen rectangle (origin, size); false while it is not ready.</summary>
    public Func<string,float2,float2,bool> DrawAssetThumbnail { get; init; } = (_,_,_) => false;
    /// <summary>Creates a material asset in the project's Materials folder: name and optional Texture2D ID for its main texture.
    /// Returns the new material's ID.</summary>
    public Func<string,string?,string> CreateMaterial { get; init; } = (_,_) => throw new NotSupportedException("This editor cannot create materials.");
    /// <summary>Selects an asset in the content browser and shows it in the inspector.</summary>
    public Action<string> InspectAsset { get; init; } = _ => { };
    /// <summary>The selected scene objects (the hierarchy's multi-selection), empty while playing.</summary>
    public Func<IReadOnlyList<AssetNode>> Selection { get; init; } = () => [];
    /// <summary>The parent new scene objects go under: the in-game editor's editable root (only its children can be
    /// selected and saved there), or null for the scene root.</summary>
    public Func<AssetNode?> NewObjectParent { get; init; } = () => null;
}
