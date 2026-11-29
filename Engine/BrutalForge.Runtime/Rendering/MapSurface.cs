using Brutal.Numerics;
using System.Text;
using BrutalForge.Runtime.Assets;
using BrutalForge.Runtime.Rendering;

namespace BrutalForge.Runtime.Rendering;

/// <summary>Map Surface.</summary>
/// <remarks>Full reference: <seealso href="file:///C:/Users/Theo/RiderProjects/HelloBrutal/.build/ScriptReference/BrutalForge.Runtime.Rendering.MapSurface.html">Open in Script Reference</seealso>.</remarks>
public sealed record MapSurface(string Material, SceneVertex[] Vertices, uint[] Indices)
{
    public string? Entity
    {
        get; init;
    }
    public float3[]? RiftMorph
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
    /// <summary>Optional split into separately culled (and, for grids, level-of-detail) chunks. Such a surface is never merged into a static batch.</summary>
    public SurfaceChunk[]? Chunks
    {
        get; init;
    }
}
