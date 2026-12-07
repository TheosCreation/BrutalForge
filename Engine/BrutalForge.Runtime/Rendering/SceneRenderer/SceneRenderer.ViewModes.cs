using Brutal.Numerics;
using BrutalForge.Graphics;
using static BrutalForge.Graphics.Gpu;
namespace BrutalForge.Runtime.Rendering;

/// <summary>
/// Editor Scene view modes (<see cref="Rendering.SceneViewMode"/>). Unlit turns <see cref="Lighting"/> off for the view.
/// Wireframe also skips the sky, textures and emission, and draws the world's triangles as edges in
/// <see cref="WireframeColor"/>.
/// </summary>
public sealed partial class SceneRenderer
{
    /// <summary>How editor Scene views draw the world. Game views, thumbnails and the player's own frame always draw Lit.</summary>
    public SceneViewMode SceneViewMode { get; set; }
    /// <summary>The mode of the view being drawn: <see cref="SceneViewMode"/> inside an editor Scene view, Lit everywhere else.</summary>
    internal SceneViewMode activeViewMode;
    internal static readonly float4 WireframeColor = new(.72f, .78f, .88f, 1);
    /// <summary>A wireframe view is drawing, and not a reflection probe bake inside it (probes are cached for Lit views).</summary>
    internal bool WireframeView => activeViewMode == SceneViewMode.Wireframe && !bakingReflections;
    /// <summary>Material textures are sampled: <see cref="UseTextures"/>, except in a wireframe view, which draws one colour.</summary>
    internal bool SampleTextures => UseTextures && !WireframeView;

    /// <summary>Rasterizes triangles as their edges (or filled again) while a wireframe view draws its geometry.</summary>
    internal unsafe void WireframeEdges(bool edges)
    {
        if (WireframeView)
            PolygonMode(PolygonFace.FrontAndBack, (PolygonFill)(edges ? PolygonFill.Line : PolygonFill.Fill));
    }
}
