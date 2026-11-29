using Brutal.Numerics;
using System.Runtime.InteropServices;

namespace BrutalForge.Runtime.Rendering;

[StructLayout(LayoutKind.Sequential)]
/// <summary>struct.</summary>
/// <remarks>Full reference: <seealso href="file:///C:/Users/Theo/RiderProjects/HelloBrutal/.build/ScriptReference/BrutalForge.Runtime.Rendering.struct.html">Open in Script Reference</seealso>.</remarks>
public readonly record struct SceneVertex(float3 Position, float3 Normal, float2 UV, float3 Color)
{
    public float2 LightUV { get; init; } = new(-1);
    /// <summary>1 - opacity, so the default (0) is opaque. Only surfaces marked <see cref="MapSurface.VertexOpacity"/> blend with it.</summary>
    public float Transparency { get; init; }
    /// <summary>Baked ambient occlusion, 0 = open to 1 = fully enclosed. The material's AO settings turn it into shading.</summary>
    public float Occlusion { get; init; }
}
