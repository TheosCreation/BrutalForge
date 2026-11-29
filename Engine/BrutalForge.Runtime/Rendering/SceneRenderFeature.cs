using Brutal.Numerics;
using BrutalForge.Runtime.Scenes;

namespace BrutalForge.Runtime.Rendering;

/// <summary>One view of the scene being drawn: a camera, a portal or a shadow cascade.</summary>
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
