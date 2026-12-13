using Brutal.Numerics;
using System.Text;
using BrutalForge.Runtime.Assets;
using BrutalForge.Runtime.Rendering;

namespace BrutalForge.Runtime.Physics;

/// <summary>Scene Bounds.</summary>
/// <remarks>Full reference: <seealso href="https://deviousdevs.co.nz/brutalforge/reference/BrutalForge.Runtime.Physics.SceneBounds.html">Open in Script Reference</seealso>.</remarks>
public sealed class SceneBounds
{
    public float3 Min { get; private set; } = new(float.MaxValue);
    public float3 Max { get; private set; } = new(float.MinValue);
    public bool Valid => Min.X <= Max.X;
    public float3 Center => (Min + Max) * 0.5f;
    public float3 Size => Max - Min;
    internal void Reset()
    {
        Min = new(float.MaxValue);
        Max = new(float.MinValue);
    }
    public void Include(float3 p)
    {
        Min = float3.Min(Min, p);
        Max = float3.Max(Max, p);
    }
    public bool Intersects(float3 min, float3 max) => Valid &&
                                                        min.X <= Max.X && max.X >= Min.X && min.Y <= Max.Y && max.Y >= Min.Y && min.Z <= Max.Z && max.Z >= Min.Z;
    public bool Ray(float3 origin, float3 direction, float3 offset, float limit, out float distance)
    {
        var near = 0f;
        var far = limit;
        for (var axis = 0; axis < 3; axis++)
        {
            var min = Min[axis] + offset[axis] - origin[axis];
            var max = Max[axis] + offset[axis] - origin[axis];
            if (MathF.Abs(direction[axis]) < 1e-6f)
            {
                if (min > 0 || max < 0)
                {
                    distance = 0;
                    return false;
                }
                continue;
            }
            var a = min / direction[axis];
            var b = max / direction[axis];
            near = MathF.Max(near, MathF.Min(a, b));
            far = MathF.Min(far, MathF.Max(a, b));
            if (near > far)
            {
                distance = 0;
                return false;
            }
        }
        distance = near;
        return Valid;
    }
}
