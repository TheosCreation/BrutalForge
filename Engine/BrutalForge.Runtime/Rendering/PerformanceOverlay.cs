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
