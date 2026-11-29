namespace BrutalForge.Runtime.Scenes;

/// <summary>Optional render-frame callback for an attached <see cref="ISceneBehaviour"/>.</summary>
/// <remarks>The host calls <see cref="SceneWorld.UpdateFrame"/> once per rendered frame, independently of simulation steps. Only started, enabled behaviours receive callbacks.</remarks>
public interface ISceneFrameBehaviour
{
    void FrameUpdate(float dt);
}
