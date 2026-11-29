namespace BrutalForge.Runtime.Scenes;

/// <summary>Optional callback for an attached <see cref="ISceneBehaviour"/>, once per fixed step after physics has moved the bodies.</summary>
/// <remarks>Read body poses here (a vehicle placing its wheels, say). Only started, enabled behaviours receive it.</remarks>
public interface ISceneAfterPhysics
{
    void AfterPhysics(float dt);
}
