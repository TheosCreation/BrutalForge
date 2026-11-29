namespace BrutalForge.Runtime.Rendering;

/// <summary>How an editor Scene view draws the world, like Unity's draw modes and Unreal's view modes.</summary>
public enum SceneViewMode
{
    /// <summary>The final render: lighting, shadows, sky and post-processing, as the game draws it.</summary>
    Lit,
    /// <summary>Material textures and colours without lighting or shadows.</summary>
    Unlit,
    /// <summary>Every triangle edge in one colour over the plain background, hidden edges included.</summary>
    Wireframe
}
