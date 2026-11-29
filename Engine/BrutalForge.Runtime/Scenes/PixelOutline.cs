namespace BrutalForge.Runtime.Scenes;

/// <summary>
/// Pixel-perfect outlines for the level's opaque geometry, after Doug Valenta's "Pixel-Perfect Outline Shaders for Unity"
/// (Video Poetics, 2018): each mesh is drawn a second time with its front faces culled, every vertex pushed outward along
/// its normal in clip space by <see cref="Width"/> screen pixels, so the hull shows as a constant-width border behind the
/// object. The first-person weapon and hands are outlined too (see <see cref="Viewmodel"/>). Meshes are unchanged. Put one
/// on any object in a level; disabling the object or the component removes the outlines. The renderer reads it every
/// frame, so edits show at once in the Scene view and in play.
/// </summary>
public sealed class PixelOutline : SceneBehaviour
{
    /// <summary>The outline's colour.</summary>
    public BrutalForge.Runtime.Color Color = new(0, 0, 0);
    /// <summary>Outline thickness, in pixels of the rendered image.</summary>
    public float Width = 1;
    /// <summary>
    /// Extrude along normals averaged over vertices that share a position, so hard-edged meshes (cubes, brushes) keep
    /// closed outlines instead of splitting at their corners. Off: each vertex's own normal, as in the basic technique.
    /// </summary>
    public bool SmoothNormals = true;
    /// <summary>Also outline the first-person weapon and hands (and the third-person body's arms).</summary>
    public bool Viewmodel = true;
}
