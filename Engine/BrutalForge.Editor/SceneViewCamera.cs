using Brutal.Numerics;
using BrutalForge.Editor.Contracts;

namespace BrutalForge.Editor;

internal static class SceneViewCamera
{
    internal static ViewCamera ToggleProjection(ViewCamera camera,float distance)
    {
        distance=Math.Clamp(distance,.1f,3000);
        var pivot=camera.Eye+camera.Forward*distance;
        var tangent=MathF.Tan(camera.Fov*MathF.PI/360);
        return camera.Orthographic
            ? camera with {Orthographic=false,Eye=pivot-camera.Forward*(camera.OrthographicHeight/(2*tangent))}
            : camera with {Orthographic=true,OrthographicHeight=2*distance*tangent};
    }
    internal static ViewCamera Align(ViewCamera camera,float3 direction,float distance)
    {
        var pivot=camera.Eye+camera.Forward*distance;
        direction=float3.Normalize(direction);
        var up=Math.Abs(direction.Y)>.999f?-float3.UnitZ:float3.UnitY;
        return camera with {Eye=pivot-direction*distance,Forward=direction,Up=up};
    }
    internal static ViewCamera FinishAlignment(ViewCamera camera,float distance)
    {
        var f=camera.Forward;
        var axis=float3.Normalize(new float3(Math.Abs(f.X)>.1f?Math.Sign(f.X):0,Math.Abs(f.Y)>.1f?Math.Sign(f.Y):0,Math.Abs(f.Z)>.1f?Math.Sign(f.Z):0));
        return float3.Distance(f,axis)<.005f?Align(camera,axis,distance):camera;
    }
}
