using System.Runtime.InteropServices;
using Brutal.Numerics;
using BrutalForge.Graphics;
using static BrutalForge.Graphics.Gpu;
namespace BrutalForge.Runtime.Rendering;

public sealed partial class SceneRenderer
{
    internal readonly List<HudVertex> hud = [];
    internal void Rect(float left, float bottom, float right, float top, float3 color)
    {
        hud.Add(new(new(left, bottom, 0, 1), color));
        hud.Add(new(new(right, bottom, 0, 1), color));
        hud.Add(new(new(right, top, 0, 1), color));
        hud.Add(new(new(left, bottom, 0, 1), color));
        hud.Add(new(new(right, top, 0, 1), color));
        hud.Add(new(new(left, top, 0, 1), color));
    }
}
