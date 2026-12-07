using Brutal.Numerics;
using BrutalForge.Runtime.Scenes;
using BrutalForge.Graphics;

namespace BrutalForge.Runtime.Rendering;

/// <summary>One view of the scene being drawn: a camera, a view into a texture or a shadow cascade.</summary>
internal readonly record struct SceneView(IRenderWorld World, float3 Eye, float3 Forward, float3 Up, float Alpha, float4 Clip,
    float4x4 ViewProjection, float3 BillboardEye, float3 BillboardForward, int2 Size);

/// <summary>
/// Drawing a game adds to the engine's frame, such as actors posed by game code or a first-person weapon. The engine draws the
/// scene, particles, shadows and post-processing, and calls each feature at its place. Created with the renderer.
/// </summary>
public abstract class SceneRenderFeature : IDisposable
{
    internal SceneRenderer Renderer { get; }
    internal SceneRenderFeature(SceneRenderer renderer) => Renderer = renderer;

    /// <summary>
    /// Before the camera pass of a world view: draw views into textures that the pass samples (portals, mirrors), each with
    /// <see cref="SceneRenderer.DrawOffscreenView"/>. <paramref name="viewKey"/> tells apart cameras sharing the renderer
    /// (game view, editor scene view) so each keeps its own images.
    /// </summary>
    internal virtual void RenderViews(IRenderWorld world, float3 eye, float3 forward, float3 up, float4x4 projection, int2 size, float alpha, int viewKey) { }
    /// <summary>
    /// For a surface whose material uses a registered shader (<see cref="Assets.MaterialShaderNames.Register"/>): false skips
    /// drawing it (e.g. a closed doorway's opening).
    /// </summary>
    internal virtual bool DrawsSurface(SceneRenderer.GpuMesh mesh, Assets.GameMaterial material) => true;
    /// <summary>
    /// A material is being bound for any draw: set the uniforms of inputs a material reader added
    /// (<see cref="Assets.GameMaterial.Extensions"/>). <paramref name="shader"/> is its registered shader, if any.
    /// </summary>
    internal virtual void ApplyMaterial(Assets.GameMaterial material, Assets.MaterialShader? shader) { }
    /// <summary>A registered-shader surface is about to draw, its material bound: set its extra uniforms and textures.</summary>
    internal virtual void BindSurface(SceneRenderer.GpuMesh mesh, Assets.GameMaterial material) { }
    /// <summary>A registered-shader surface was drawn: reset what <see cref="BindSurface"/> set.</summary>
    internal virtual void SurfaceDrawn(SceneRenderer.GpuMesh mesh, Assets.GameMaterial material) { }
    /// <summary>After the scene's own point and spot lights were gathered for a view: add aperture lights
    /// (<see cref="SceneRenderer.AddApertureLight"/>), e.g. light through a portal.</summary>
    internal virtual void AddLights(SceneRuntimeState state, float3 eye) { }
    /// <summary>The scene's draw for one view finished (before debug gizmos), with its view-projection.</summary>
    internal virtual void SceneDrawn(float4x4 viewProjection) { }
    /// <summary>A view starts: the game's window frame, or a view to a texture.</summary>
    internal virtual void BeginView(IRenderWorld world, float alpha, bool frame) { }
    /// <summary>Opaque objects, after the scene's surfaces; also drawn into shadow maps.</summary>
    internal virtual void DrawOpaque(in SceneView view) { }
    /// <summary>Objects and effects after what the scene's behaviours draw.</summary>
    internal virtual void DrawEffects(in SceneView view) { }
    /// <summary>Last in the opaque pass: the player's body.</summary>
    internal virtual void DrawActors(in SceneView view) { }
    /// <summary>Sets lighting uniforms for a view, before the scene's own lights.</summary>
    internal virtual void ApplyLighting(IRenderWorld world) { }
    /// <summary>Wraps the scene's opaque surfaces: effects on level geometry begin and end here.</summary>
    internal virtual void BeginSurfaces(IRenderWorld world) { }
    internal virtual void EndSurfaces(IRenderWorld world) { }
    /// <summary>First in the transparent pass, before blended surfaces (e.g. a level's fog floor).</summary>
    internal virtual void BeginTransparent(IRenderWorld world, float3 eye, float4 clip, float4x4 viewProjection) { }
    /// <summary>The post-processing program is bound with the engine's uniforms set: set the game's own (<paramref name="uniform"/> finds a location).</summary>
    internal virtual void ApplyPostProcessing(BrutalForge.Graphics.GpuProgram program, Func<string, int> uniform) { }
    /// <summary>The renderer's shaders were recompiled: rebuild programs compiled from the game's shaders.</summary>
    internal virtual void ShadersReloaded() { }
    /// <summary>In the transparent pass, before particles.</summary>
    internal virtual void DrawBeforeParticles(IRenderWorld world, float3 eye) { }
    /// <summary>Last in the transparent pass, over particles and blended surfaces.</summary>
    internal virtual void DrawTransparent(IRenderWorld world, float3 eye, float3 forward) { }
    /// <summary>Into the window frame's world, before post-processing.</summary>
    internal virtual void DrawFrameWorld(IRenderWorld world, float alpha) { }
    /// <summary>Over the post-processed window frame: first-person weapon, screen effects.</summary>
    internal virtual void DrawFrameOverlay(IRenderWorld world, RenderCamera camera, int2 size) { }
    /// <summary>Shadows drawn into a view to a texture.</summary>
    internal virtual void DrawViewShadow(IRenderWorld world, float alpha) { }
    /// <summary>Actors drawn over a view to a texture.</summary>
    internal virtual void DrawViewActors(IRenderWorld world, RenderCamera camera, int2 size) { }
    /// <summary>The scene whose surroundings are drawn changed.</summary>
    internal virtual void SceneChanged(SceneGeometry? scene) { }
    /// <summary>A scene was loaded: prepare the models it will need while the load screen shows.</summary>
    internal virtual void Prepare(SceneGeometry scene, bool prepareActors) { }
    /// <summary>The model cache is being cleared: free what was made from it.</summary>
    internal virtual void ClearVisuals() { }
    public virtual void Dispose() { }
}
