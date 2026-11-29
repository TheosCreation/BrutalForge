using Brutal.Numerics;

namespace BrutalForge.Runtime.Player;

/// <summary>A frame of editor input forwarded to an attached player.</summary>
public readonly record struct PlayerInputSnapshot(
    ReadOnlyMemory<bool> Controls,
    float2 MousePosition,
    float2 MouseDelta,
    float Scroll,
    float2 ViewSize,
    bool Focused,
    bool ViewVisible)
{
    public BrutalForge.Runtime.Input.GamepadSnapshot? Gamepad { get; init; }
    public ReadOnlyMemory<uint> Text { get; init; }
    public long TextSequence { get; init; }

    public bool ControlDown(int control)
    {
        var index = control >= 0 && control < 349 ? control : control is >= -8 and <= -1 ? 348 - control : -1;
        return index >= 0 && index < Controls.Length && Controls.Span[index];
    }
}
