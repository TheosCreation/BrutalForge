using Brutal.Numerics;

namespace BrutalForge.Runtime.Scenes;

/// <summary>Draws game content in the player's current ImGui window after scene geometry.</summary>
public interface ISceneRenderBehaviour
{
    /// <summary>Draws within screen-space bounds in logical pixels, including paused frames.</summary>
    void Draw(float2 origin, float2 size);
}
