using BrutalForge.Runtime.Assets;
using BrutalForge.Runtime.Scenes;

namespace BrutalForge.Runtime.Rendering;

/// <summary>How a render pipeline lights opaque geometry.</summary>
public enum RenderingPath
{
    /// <summary>Each surface is lit while it is drawn.</summary>
    Forward,
    /// <summary>Opaque surfaces write a G-buffer that one full-screen pass lights; transparent and special passes stay forward.</summary>
    Deferred
}

/// <summary>
/// A render pipeline: which rendering path and shading model a scene uses, how many real-time lights it takes, and its
/// real-time sun shadows (cascaded shadow maps).
/// It is an ordinary asset that the project's Player Settings select (Rendering > Render Pipeline), so projects can keep
/// several (for example a fast one and a high-quality one) and switch between them; the game and the editor's Scene view
/// use the same one. Without one, scenes render forward with the built-in Lambert shading model.
/// </summary>
public sealed class RenderPipelineAsset : CodeAsset
{
    public override string AssetType => "RenderPipeline";
    public RenderingPath RenderingPath { get; set; } = RenderingPath.Forward;
    /// <summary>The lighting equation. Empty: the built-in Lambert model.</summary>
    [AssetReference]
    public ShadingModelAsset? ShadingModel { get; set; }
    /// <summary>Most point and spot lights lighting a view at once (nearest to the camera first); 0 turns them off.</summary>
    public int MaxLights { get; set; } = 16;
    /// <summary>Real-time shadows from the level's sun (directional light) on surfaces without baked lighting.</summary>
    public bool Shadows { get; set; } = true;
    /// <summary>How far from the camera shadows reach, in world units (5–1000); they fade out just before it.</summary>
    public float ShadowDistance { get; set; } = 200;
    /// <summary>
    /// Slices (cascades) the shadow distance is split into, 1–<see cref="MaxShadowCascades"/>; each has its own shadow
    /// map, so near slices are sharp and far ones cover more ground. Each one redraws the shadow casters.
    /// </summary>
    public int ShadowCascades { get; set; } = 4;
    /// <summary>
    /// Where the slices split, 0–1: 0 makes them equally deep; towards 1 they split logarithmically, giving small, sharp
    /// slices near the camera and long, coarse ones far away.
    /// </summary>
    public float ShadowCascadeSplit { get; set; } = .9f;
    /// <summary>Each slice's shadow map size in texels: 512, 1024, 2048 or 4096.</summary>
    public int ShadowResolution { get; set; } = 2048;
    /// <summary>Normal offset in shadow-map texels (0–8); raise it if lit surfaces show striped self-shadowing (acne).</summary>
    public float ShadowBias { get; set; } = 1.5f;
    /// <summary>PCF filter radius in shadow-map texels, 0–2 (0 = hard edges).</summary>
    public int ShadowSoftness { get; set; } = 1;
    /// <summary>How dark shadows are, 0–1.</summary>
    public float ShadowStrength { get; set; } = 1;
    /// <summary>
    /// Level of detail distance in world units; 0 turns it off. Beyond it, camera-facing billboards stop turning every frame
    /// (they re-face the camera when the view onto them has turned a few degrees) and are merged into one draw per material
    /// and area, and Retro textures sample the smaller mip level that matches how many texels a pixel covers.
    /// </summary>
    public float LodDistance { get; set; } = 40;
    /// <summary>
    /// Static level geometry is drawn GPU-driven: it is held in one buffer as small clusters of triangles that a compute pass
    /// culls (view and shadow frustums, back-facing clusters) before one indirect draw per material. Cuts the CPU cost of
    /// many static objects and shadow cascades. Needs OpenGL 4.3; otherwise geometry draws batch by batch.
    /// </summary>
    public bool GpuDrivenRendering { get; set; } = true;
    /// <summary>
    /// Two-pass occlusion culling for GPU-driven static geometry in the main view: clusters visible last frame are drawn,
    /// a depth pyramid is built from them, and the rest are tested against it so only newly uncovered clusters are added.
    /// Saves GPU work where geometry hides other geometry (interiors, dense levels); costs a little GPU time otherwise.
    /// </summary>
    public bool OcclusionCulling { get; set; } = true;

    /// <summary>The real-time light limit the shaders support.</summary>
    public const int LightLimit = 32;
    /// <summary>The most shadow cascades the shaders support.</summary>
    public const int MaxShadowCascades = 4;
}

/// <summary>
/// A shading model: a GLSL file implementing the lighting equation for one light, so projects can add their own
/// (toon, wrap lighting, ...) without engine changes. The file defines
/// <c>vec3 shadingNormal(vec3 normal, vec3 position)</c> and <c>vec2 shadingDirect(vec3 normal, vec3 toEye, vec3 toLight)</c>
/// (diffuse and specular factors, all vectors unit length), and may <c>#define SHADING_PER_VERTEX</c> to be evaluated per
/// vertex (Gouraud). <c>uShininess</c> and <c>uSpecularStrength</c> carry this asset's values.
/// </summary>
public sealed class ShadingModelAsset : CodeAsset
{
    public override string AssetType => "ShadingModel";
    /// <summary>The model's GLSL file, relative to the asset root (for example <c>Rendering/Shading/BlinnPhong.glsl</c>).</summary>
    public string Shader { get; set; } = "";
    /// <summary>Specular exponent; higher is a smaller, sharper highlight.</summary>
    public float Shininess { get; set; } = 32;
    /// <summary>Specular highlight brightness; 0 for purely diffuse models.</summary>
    public float SpecularStrength { get; set; } = .5f;
}
