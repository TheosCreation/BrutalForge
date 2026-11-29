using BrutalForge.Runtime.Navigation;
using BrutalForge.Runtime.Projects;
using BrutalForge.Runtime.Scenes;
using BrutalForge.Runtime.Spatial;

namespace BrutalForge.Editor.Contracts;

// Called on a worker with a private snapshot, including unsaved scene edits.
// Implementations must not access graphics or mutate the live viewport.
public interface INavigationBakeSource
{
    SpatialTriangle[] NavigationCollision(GameProject project, SceneDocument snapshot);
}
