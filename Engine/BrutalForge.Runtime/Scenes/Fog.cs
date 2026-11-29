namespace BrutalForge.Runtime.Scenes;

/// <summary>How fog thickens with distance; the same three modes and formulas as Unity's built-in render pipeline.</summary>
public enum FogMode
{
    /// <summary>No fog before <see cref="Fog.Start"/>, full fog from <see cref="Fog.End"/>, evenly in between.</summary>
    Linear,
    /// <summary>Fog visibility falls as e^(-density x distance).</summary>
    Exponential,
    /// <summary>Fog visibility falls as e^(-(density x distance)^2): clear close up, then thickening quickly.</summary>
    ExponentialSquared
}

/// <summary>
/// Distance fog like Unity's built-in render pipeline: every surface (opaque, transparent, sprites) blends towards
/// <see cref="Color"/> by its depth along the view, and additive glows fade out. Put it on a child of the level's Weather
/// object; disabling the object or the component clears the fog. The renderer reads it every frame, so edits show at once
/// in the Scene view and in play.
/// </summary>
public sealed class Fog : SceneBehaviour
{
    public FogMode Mode = FogMode.Linear;
    /// <summary>The fog's colour on screen.</summary>
    public BrutalForge.Runtime.Color Color = new(.5f, .5f, .5f);
    /// <summary>Distance from the camera where linear fog begins, in metres.</summary>
    [ShowIf(nameof(Mode), FogMode.Linear)]
    public new float Start = 0;
    /// <summary>Distance from the camera where linear fog becomes solid, in metres.</summary>
    [ShowIf(nameof(Mode), FogMode.Linear)]
    public float End = 300;
    /// <summary>How thick exponential fog is; higher is thicker.</summary>
    [ShowIf(nameof(Mode), FogMode.Exponential, FogMode.ExponentialSquared)]
    public float Density = .01f;
    /// <summary>How much the sky turns to fog colour: 0 leaves it as Unity's built-in pipeline does, 1 hides it in the fog.</summary>
    public float SkyFog = 1;
}
