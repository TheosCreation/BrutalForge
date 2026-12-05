using Brutal.ImGuiApi;
using Brutal.Numerics;
using Brutal.Strings;
using BrutalForge.Runtime.Player;

namespace BrutalForge.Runtime.Rendering;

/// <summary>Draws a persistent performance panel from shared frame statistics and renderer counters.</summary>
public sealed class PerformanceOverlay
{
    /// <summary>Whether the panel is displayed.</summary>
    public bool Visible
    {
        get; set;
    }

    /// <summary>Whether the frame rate shows in the top left corner of the screen (a player option; independent of the panel).</summary>
    public static bool FpsCounterVisible
    {
        get; set;
    }

    /// <summary>Draws the frame rate in the top left corner when <see cref="FpsCounterVisible"/>, over everything else.</summary>
    public static void DrawFpsCounter(FrameStatistics statistics)
    {
        if (!FpsCounterVisible)
            return;
        var text = new ValueStringBuilder<byte>(stackalloc byte[32]);
        text.Append($"{statistics.FramesPerSecond:0} FPS");
        var size = ImGui.CalcTextSize(text.WrittenSpan);
        var drawList = ImGui.GetForegroundDrawList();
        drawList.AddRectFilled(new float2(0, 0), new float2(size.X + 8, size.Y + 4), new ImColor8(0, 0, 0, 160));
        drawList.AddText(new float2(4, 2), new ImColor8(255, 255, 255), text.WrittenSpan);
    }

    /// <summary>Draws the panel in the current ImGui frame.</summary>
    public void Draw(FrameStatistics statistics, float gpuMilliseconds, int drawCalls)
    {
        if (!Visible)
            return;
        ImGui.SetNextWindowPos(new float2(12, 12), ImGuiCond.Always);
        ImGui.SetNextWindowBgAlpha(.8f);
        var visible = Visible;
        ImGui.Begin("PERFORMANCE (F11 to close)"u8, ref visible,
            ImGuiWindowFlags.AlwaysAutoResize | ImGuiWindowFlags.NoSavedSettings | ImGuiWindowFlags.NoFocusOnAppearing);
        var text = new ValueStringBuilder<byte>(stackalloc byte[128]);
        text.Append($"FPS: {statistics.FramesPerSecond:0}");
        ImGui.Text(text.WrittenSpan);
        text.Clear();
        text.Append($"Frame timing: {statistics.FrameMilliseconds:0.00} ms");
        ImGui.Text(text.WrittenSpan);
        text.Clear();
        text.Append($"CPU timing: {statistics.CpuMilliseconds:0.00} ms");
        ImGui.Text(text.WrittenSpan);
        text.Clear();
        if (float.IsFinite(gpuMilliseconds))
            text.Append($"GPU timing: {gpuMilliseconds:0.00} ms");
        else
            text.Append("GPU timing: N/A"u8);
        ImGui.Text(text.WrittenSpan);
        text.Clear();
        text.Append($"Game draw calls: {drawCalls}");
        ImGui.Text(text.WrittenSpan);
        text.Clear();
        text.Append($"Worst frame: {statistics.WorstFrameMilliseconds:0.00} ms");
        ImGui.Text(text.WrittenSpan);
        text.Clear();
        text.Append($"Managed: {GC.GetTotalMemory(false) / 1048576d:0.0} MB");
        ImGui.Text(text.WrittenSpan);
        text.Clear();
        text.Append($"Working: {statistics.WorkingSetMegabytes:0.0} MB");
        ImGui.Text(text.WrittenSpan);
        text.Clear();
        text.Append($"GC alloc: {statistics.AllocatedBytesPerFrame:0} B/frame");
        ImGui.Text(text.WrittenSpan);
        text.Clear();
        text.Append($"GC: {GC.CollectionCount(0)} / {GC.CollectionCount(1)} / {GC.CollectionCount(2)}");
        ImGui.Text(text.WrittenSpan);
        ImGui.End();
        Visible = visible;
    }
}
