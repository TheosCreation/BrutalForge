using Brutal.Numerics;
using System.Text;
using BrutalForge.Runtime.Assets;
using BrutalForge.Runtime.Rendering;

namespace BrutalForge.Runtime.Rendering;

/// <summary>Map Surface.</summary>
/// <remarks>Full reference: <seealso href="https://deviousdevs.co.nz/brutalforge/reference/BrutalForge.Runtime.Rendering.MapSurface.html">Open in Script Reference</seealso>.</remarks>
public sealed record MapSurface(string Material, SceneVertex[] Vertices, uint[] Indices)
{
    public string? Entity
    {
        get; init;
    }
    /// <summary>
    /// Per-vertex offsets of the surface's morph blend shape at full weight (one registered with
    /// <see cref="SurfaceMorphs.Register"/>), applied with the weight <see cref="Scenes.SceneRuntimeState.SurfaceMorph"/> gives.
    /// </summary>
    public float3[]? Morph
    {
        get; init;
    }
    public SourceBillboard? Billboard
    {
        get; init;
    }
    public bool Clockwise
    {
        get; init;
    }
    /// <summary>Drawn from both sides whatever its material's cull mode (procedural level geometry such as CSG).</summary>
    public bool DoubleSided
    {
        get; init;
    }
    /// <summary>Whether the surface casts sun shadows (its renderer's Cast Shadows); Shadows Only draws in shadow maps alone.</summary>
    public Scenes.RendererShadowCasting CastShadows
    {
        get; init;
    } = Scenes.RendererShadowCasting.On;
    /// <summary>Brush faces (CSG level geometry): editor scene views draw the snap grid on them, as TrenchBroom does.</summary>
    public bool Brush
    {
        get; init;
    }
    /// <summary>
    /// Blended over the opaque scene after it, in surface order, with each vertex's opacity (1 - <see cref="SceneVertex.Transparency"/>).
    /// Its geometry must match the surface it covers exactly (e.g. painted terrain layers over the base terrain).
    /// </summary>
    public bool VertexOpacity
    {
        get; init;
    }
    /// <summary>Lit by the level's lighting bake: its vertices carry lightmap coordinates (see <see cref="StaticLighting"/>).</summary>
    public bool BakedLight
    {
        get; init;
    }
    /// <summary>Optional split into separately culled (and, for grids, level-of-detail) chunks. Such a surface is never merged into a static batch.</summary>
    public SurfaceChunk[]? Chunks
    {
        get; init;
    }
}

/// <summary>
/// Blend shapes that scene loading keeps as <see cref="MapSurface.Morph"/> (e.g. a game's opening or closing doorway).
/// A surface uses the first registered name its mesh has.
/// </summary>
public static class SurfaceMorphs
{
    private static readonly List<string> names = [];
    /// <summary>The registered blend shape names, in registration order.</summary>
    public static IReadOnlyList<string> Names => names;
    /// <summary>Keeps meshes' <paramref name="blendShape"/> for morphing at runtime. Register before scenes load.</summary>
    public static void Register(string blendShape)
    {
        lock (names)
            if (!names.Contains(blendShape))
                names.Add(blendShape);
    }
}
