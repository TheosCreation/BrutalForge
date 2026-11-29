using Brutal.Numerics;

namespace BrutalForge.Runtime.Scenes;

/// <summary>Scene Coordinates.</summary>
/// <remarks>Full reference: <seealso href="file:///C:/Users/Theo/RiderProjects/HelloBrutal/.build/ScriptReference/BrutalForge.Runtime.Scenes.SceneCoordinates.html">Open in Script Reference</seealso>.</remarks>
public static class SceneCoordinates
{
    public static float3 NativePosition(float3 value, float4x4 world)
    {
        value = float3.Transform(value, world);
        value.Z = -value.Z;
        return value;
    }
}
