using BrutalForge.Runtime.Projects;
using BrutalForge.Runtime.Scenes;

namespace BrutalForge.Editor.Contracts;

/// <summary>
/// A scene preview that builds a saved level's geometry the way its player loads it, for the lighting bake
/// (<see cref="Runtime.Rendering.StaticLighting"/>). Without one, the editor uses the engine's own scene loader.
/// </summary>
/// <remarks>Called on a worker thread; implementations must not access graphics or the live viewport.</remarks>
public interface ILightingBakeSource
{
    /// <summary>The level at <paramref name="levelPath"/> as the player loads it, without its current lighting bake.</summary>
    SceneGeometry LightingGeometry(GameProject project, string levelPath);
}
