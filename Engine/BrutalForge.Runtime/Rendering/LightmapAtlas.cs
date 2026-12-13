using Brutal.Numerics;
using System.Text;
using BrutalForge.Runtime.Assets;
using BrutalForge.Runtime.Rendering;

namespace BrutalForge.Runtime.Rendering;

/// <summary>Lightmap Atlas.</summary>
/// <remarks>Full reference: <seealso href="https://deviousdevs.co.nz/brutalforge/reference/BrutalForge.Runtime.Rendering.LightmapAtlas.html">Open in Script Reference</seealso>.</remarks>
public sealed record LightmapAtlas(int Width, int Height, byte[] Pixels);
