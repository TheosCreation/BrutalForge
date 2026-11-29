using Brutal.ImGuiApi;
using Brutal.Numerics;
using BrutalForge.Runtime.Text;

namespace BrutalForge.Editor;

public sealed partial class EditorApp
{
    private bool playDiagnosticOpen;
    private ConsoleSeverity playDiagnosticSeverity;
    private string? playDiagnosticMessage;

    internal static bool ShouldShowPlayDiagnostic(ConsoleSeverity severity, string message)
        => severity != ConsoleSeverity.Info
            && !(severity == ConsoleSeverity.Warning && message.Contains("Steamworks: Steam initialization failed.", StringComparison.Ordinal));

    private void CapturePlayDiagnostic(ConsoleEntry entry)
    {
        if (play == null || !ShouldShowPlayDiagnostic(entry.Severity, entry.Message))
            return;
        playDiagnosticSeverity = entry.Severity;
        playDiagnosticMessage = entry.Message;
        playDiagnosticOpen = true;
    }

    private void DrawPlayDiagnosticOverlay()
    {
        if (!playDiagnosticOpen || playDiagnosticMessage is not { } message)
            return;
        var viewport = ImGui.GetMainViewport();
        ImGui.SetNextWindowPos(viewport.Pos + new float2(14, 48), ImGuiCond.Always);
        var flags = ImGuiWindowFlags.AlwaysAutoResize | ImGuiWindowFlags.NoDocking | ImGuiWindowFlags.NoSavedSettings | ImGuiWindowFlags.NoFocusOnAppearing;
        var title = (playDiagnosticSeverity == ConsoleSeverity.Error ? "Play Error" : "Play Warning") + "###PlayDiagnostic";
        if (ImGui.Begin(U8.Get(title), ref playDiagnosticOpen, flags))
        {
            ImGui.TextWrapped(U8.Get(message));
            if (ImGui.Button("Show Console"u8))
            {
                ImGui.SetWindowFocus("Console"u8);
                playDiagnosticOpen = false;
            }
            ImGui.SameLine();
            if (ImGui.Button("Dismiss"u8))
                playDiagnosticOpen = false;
        }
        ImGui.End();
    }
}
