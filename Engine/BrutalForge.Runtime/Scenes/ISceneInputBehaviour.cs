namespace BrutalForge.Runtime.Scenes;

/// <summary>Optional simulation input phase for an attached <see cref="ISceneBehaviour"/>.</summary>
/// <remarks>Runs once per simulation step, before any ordinary behaviour Update callback. Use this phase to apply player movement and input that other behaviours observe.</remarks>
public interface ISceneInputBehaviour
{
    void UpdateInput(float dt);
}
