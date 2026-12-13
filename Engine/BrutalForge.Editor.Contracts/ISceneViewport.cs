using Brutal.Numerics;
using BrutalForge.Runtime.Documents;
using BrutalForge.Runtime.Projects;
using BrutalForge.Runtime.Rendering;
using BrutalForge.Runtime.Scenes;

namespace BrutalForge.Editor.Contracts;

public sealed record ViewCamera(float3 Eye, float3 Forward, float3 Up, float Fov = 80)
{
    public bool Orthographic { get; init; }
    public float OrthographicHeight { get; init; } = 10;
    public float NearPlane { get; init; } = .04f;
    public float FarPlane { get; init; } = 3000f;
    public float4x4 Projection(float aspect, float? near = null, float? far = null)
    {
        var planes = Camera.ClipPlanes(near ?? NearPlane, far ?? FarPlane);
        return Orthographic
            ? float4x4.CreateOrthographic(OrthographicHeight * aspect, OrthographicHeight, planes.Near, planes.Far)
            : float4x4.CreatePerspectiveFieldOfView(Fov * MathF.PI / 180, aspect, planes.Near, planes.Far);
    }
}
/// <summary>An edited scene entity: its own data changed, or (<paramref name="Subtree"/>) it and every descendant must be rebuilt.</summary>
public readonly record struct SceneEntityEdit(AssetNode Entity, bool Subtree);
// Optional project extension. The editor itself never references a game's assembly.
public interface ISceneViewport : IDisposable
{
    void Load(GameProject project, SceneDocument scene, string sourcePath);
    void SetSelectedEntity(string? id)
    {
    }
    void UpdateRuntimeScene(AssetNode hierarchy)
    {
    }
    void PreviewTransform(string id, float4x4 worldTransform)
    {
    }
    bool PreviewAuthoredTransform(AssetNode entity) => false;
    bool PreviewAuthoredColliders(AssetNode entity) => false;
    /// <summary>Hides deleted objects in place so a delete needs no full reload; false when a reload is required.</summary>
    bool PreviewDeleted(IReadOnlyList<AssetNode> removed) => false;
    /// <summary>
    /// Applies a scene edit without a full reload: <paramref name="changed"/> entities (from the edited scene) are
    /// re-imported, <paramref name="removed"/> entity ids are dropped. False when the edit needs a full <see cref="Load"/>.
    /// </summary>
    bool PreviewSceneEdit(IReadOnlyList<SceneEntityEdit> changed, IReadOnlyList<string> removed) => false;
    /// <summary>Replaces one entity's procedural surface (same vertex and index counts) in the loaded scene without
    /// reloading it, e.g. while sculpting terrain. <paramref name="changed"/> limits the copy and upload to the part that changed.
    /// Returns false when the viewport cannot, so the caller reloads instead.</summary>
    bool PreviewGeometry(string entityId, SceneVertex[] vertices, uint[] indices, MeshRange? changed = null) => false;
    /// <summary>Replaces every surface of one entity (same count and array sizes, in emission order) without reloading;
    /// <paramref name="changed"/> limits the copy and upload to a vertex and index range shared by all of them.</summary>
    bool PreviewSurfaces(string entityId, IReadOnlyList<MapSurface> surfaces, MeshRange? changed = null) => false;
    void PreviewPrefabPlacement(string? prefabId, float3 position)
    {
    }
    /// <summary>World units between the grid lines drawn on brush faces in the Scene view (the snap grid); 0 hides them.</summary>
    void SetFaceGrid(float size)
    {
    }
    /// <summary>How the Scene view draws the world: the final lit render, unlit materials, or a wireframe.</summary>
    void SetViewMode(SceneViewMode mode)
    {
    }
    bool TryGetPlacementPosition(float3 origin, float3 direction, out float3 position)
    {
        position = default;
        return false;
    }
    void ClearRuntimeScene()
    {
    }
    void PreviewParticle(string? entityId, bool playing, float dt)
    {
    }
    ViewCamera InitialCamera
    {
        get;
    }
    string? Pick(float3 origin, float3 direction) => null;
    uint Render(ViewCamera camera, int width, int height, int2 framebuffer);
    uint Render(ViewCamera camera, int width, int height, int2 framebuffer, bool grid) => Render(camera, width, height, framebuffer);
    /// <summary>
    /// Draws the scene from <paramref name="camera"/> as the game shows it (no grid, gizmos or selection) to a texture of
    /// <paramref name="width"/> x <paramref name="height"/> and returns it; used for camera renders to PNG. Viewports that
    /// draw an editor-only look in <see cref="Render(ViewCamera,int,int,int2)"/> override it.
    /// </summary>
    uint RenderGame(ViewCamera camera, int width, int height, int2 framebuffer) => Render(camera, width, height, framebuffer);
}
