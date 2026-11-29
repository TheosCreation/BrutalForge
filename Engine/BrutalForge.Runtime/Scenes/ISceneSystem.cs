namespace BrutalForge.Runtime.Scenes;

/// <summary>Optional scene-wide orchestration such as networking, independent of gameplay components.</summary>
public interface ISceneSystem
{
    void Start(SceneWorld world);
    void FrameUpdate(float deltaTime) { }
    bool ShouldFrameUpdate(ISceneBehaviour behaviour) => true;
    void Update(float deltaTime) { }
    bool ShouldUpdate(ISceneBehaviour behaviour) => true;
    void Draw(Brutal.Numerics.float2 origin, Brutal.Numerics.float2 size) { }
    void Stop() { }
}
