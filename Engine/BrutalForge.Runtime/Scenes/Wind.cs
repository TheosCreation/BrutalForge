namespace BrutalForge.Runtime.Scenes;

/// <summary>
/// The level's wind: surfaces whose material uses the <c>Native/Foliage</c> shader (grass, leaves, hanging plants) sway
/// with it in the world shader, in rolling gusts that travel across the level plus a quick flutter. How far each surface
/// bends is its material's Wind Sway times <see cref="Strength"/>; a vertex follows by its texture V squared, so roots
/// (V = 0) stay planted and tips (V = 1) move fully. Put one on any object in a level; disabling the object or the
/// component stills the wind. The renderer reads it every frame, so edits show at once in the Scene view and in play.
/// </summary>
public sealed class Wind : SceneBehaviour
{
    /// <summary>Compass direction the wind blows towards, in degrees around the up axis (0 = +Z, 90 = +X).</summary>
    public float Direction = 30;
    /// <summary>How far a fully swaying tip bends in the strongest gust, in metres.</summary>
    public float Strength = .25f;
    /// <summary>How fast gusts travel across the level, in metres per second.</summary>
    public float Speed = 3;
    /// <summary>Distance between gust fronts, in metres; shorter makes patchier, busier waves.</summary>
    public float GustSize = 9;
    /// <summary>Quick per-blade trembling on top of the gusts, as a fraction of <see cref="Strength"/>.</summary>
    public float Flutter = .3f;
}
