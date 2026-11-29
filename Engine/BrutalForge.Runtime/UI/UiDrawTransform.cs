using Brutal.Numerics;
using Brutal.ImGuiApi;

namespace BrutalForge.Runtime.UI;

/// <summary>Ui Draw Transform.</summary>
/// <remarks>Full reference: <seealso href="file:///C:/Users/Theo/RiderProjects/HelloBrutal/.build/ScriptReference/BrutalForge.Runtime.UI.UiDrawTransform.html">Open in Script Reference</seealso>.</remarks>
public static class UiDrawTransform
{
    public static float3x2 ScreenMatrix(float3x2 canvas, float2 origin, float scale, bool bottomLeft = false)
    {
        float3x2 screen = float3x2.CreateScale(scale, bottomLeft ? -scale : scale) * float3x2.CreateTranslation(origin.X, origin.Y);
        float3x2.Invert(screen, out float3x2 inverse);
        return inverse * canvas * screen;
    }
    public static unsafe void Apply(ImDrawListPtr draw, int first, float3x2 matrix)
    {
        if (matrix == float3x2.Identity)
            return;
        for (var i = first; i < draw.VtxBuffer.Count; i++)
        {
            ref var v = ref draw.VtxBuffer.Data[i];
            float2 point = float2.Transform(new(v.pos.X, v.pos.Y), matrix);
            v.pos = new(point.X, point.Y);
        }
    }
}
