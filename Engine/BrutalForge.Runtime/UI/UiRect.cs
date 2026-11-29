using Brutal.Numerics;

namespace BrutalForge.Runtime.UI;

public readonly record struct UiRect(float X, float Y, float Width, float Height)
{
    public float2 Position => new(X, Y);
    public float2 Size => new(Width, Height);
}
