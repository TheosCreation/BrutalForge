namespace BrutalForge.Runtime.Scenes;

/// <summary>
/// A late-90s console look for the primitive presenter: the level renders at <see cref="Lines"/> rows and is scaled up
/// with hard pixels, vertices snap to that pixel grid (the wobble of fixed-point rasterizers), colours drop to
/// <see cref="ColorBits"/> per channel with an ordered dither, and distance fog fades into <see cref="FogColor"/>.
/// Put one on any active object in a level; the presenter reads it every frame, so edits show at once.
/// </summary>
public sealed class RetroLook : SceneBehaviour
{
    /// <summary>Rendered image height in pixels; the width follows the view's aspect. 0 renders at full resolution.</summary>
    public int Lines = 360;
    /// <summary>Snap projected vertices to the low-resolution pixel grid.</summary>
    public bool VertexSnap = true;
    /// <summary>Bits per colour channel, 1 to 8. 5 matches 15-bit colour; 8 leaves colour untouched.</summary>
    public int ColorBits = 5;
    /// <summary>Hide colour banding with a 4×4 ordered dither before the colour reduction.</summary>
    public bool Dither = true;
    /// <summary>Colour the scene fades to with distance; also clears the background.</summary>
    public BrutalForge.Runtime.Color FogColor = new(.02f, .06f, .075f);
    /// <summary>Distance from the eye where fog begins.</summary>
    public float FogStart = 8;
    /// <summary>Distance from the eye where fog is complete. At or below <see cref="FogStart"/> disables fog.</summary>
    public float FogEnd = 55;
}
