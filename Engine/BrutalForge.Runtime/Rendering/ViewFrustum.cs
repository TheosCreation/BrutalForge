using Brutal.Numerics;

namespace BrutalForge.Runtime.Rendering;

// Planes use the same -w..w clip volume as the graphics API. Bounds may straddle a plane.
/// <summary>View Frustum.</summary>
/// <remarks>Full reference: <seealso href="file:///C:/Users/Theo/RiderProjects/HelloBrutal/.build/ScriptReference/BrutalForge.Runtime.Rendering.ViewFrustum.html">Open in Script Reference</seealso>.</remarks>
public readonly struct ViewFrustum(float4x4 viewProjection)
{
    private readonly float4 left = new(viewProjection.M14 + viewProjection.M11, viewProjection.M24 + viewProjection.M21, viewProjection.M34 + viewProjection.M31, viewProjection.M44 + viewProjection.M41);
    private readonly float4 right = new(viewProjection.M14 - viewProjection.M11, viewProjection.M24 - viewProjection.M21, viewProjection.M34 - viewProjection.M31, viewProjection.M44 - viewProjection.M41);
    private readonly float4 bottom = new(viewProjection.M14 + viewProjection.M12, viewProjection.M24 + viewProjection.M22, viewProjection.M34 + viewProjection.M32, viewProjection.M44 + viewProjection.M42);
    private readonly float4 top = new(viewProjection.M14 - viewProjection.M12, viewProjection.M24 - viewProjection.M22, viewProjection.M34 - viewProjection.M32, viewProjection.M44 - viewProjection.M42);
    private readonly float4 near = new(viewProjection.M14 + viewProjection.M13, viewProjection.M24 + viewProjection.M23, viewProjection.M34 + viewProjection.M33, viewProjection.M44 + viewProjection.M43);
    private readonly float4 far = new(viewProjection.M14 - viewProjection.M13, viewProjection.M24 - viewProjection.M23, viewProjection.M34 - viewProjection.M33, viewProjection.M44 - viewProjection.M43);

    public bool Intersects(float3 min, float3 max, float4x4 world)
    {
        float3 center = (min + max) * .5f;
        float3 half = (max - min) * .5f;
        float4x4 transpose = float4x4.Transpose(world);
        return Inside(left) && Inside(right) && Inside(bottom) && Inside(top) && Inside(near) && Inside(far);
        bool Inside(float4 plane)
        {
            plane = float4.Transform(plane, transpose);
            return float3.Dot(new(plane.X, plane.Y, plane.Z), center) + plane.W
                + Math.Abs(plane.X) * half.X + Math.Abs(plane.Y) * half.Y + Math.Abs(plane.Z) * half.Z >= -.001f;
        }
    }
}
