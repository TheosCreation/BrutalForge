using System.Runtime.InteropServices;
using Brutal.GlfwApi;

namespace BrutalForge.Editor;

/// <summary>
/// Background pacing. Vsync paces the editor only while Windows shows it: minimized (and often fully covered) windows
/// return from SwapBuffers at once, so the loop would spin a CPU core and the GPU on frames nobody sees. While no editor
/// window is in the foreground the loop waits for input or a short timeout instead, which keeps builds, loads and
/// console output moving. Input to any editor window wakes it at once; Play keeps full rate unless minimized.
/// </summary>
public sealed partial class EditorApp
{
    private const double BackgroundFrameSeconds = 1.0 / 20, MinimizedFrameSeconds = 1.0 / 10;

    private void PumpEvents(bool automated)
    {
        var wait = automated ? 0
            : window.GetAttribute(GlfwWindowAttribute.Iconified) != 0 ? MinimizedFrameSeconds
            : play == null && !EditorInForeground() ? BackgroundFrameSeconds
            : 0;
        if (wait > 0)
            Glfw.WaitEventsTimeout(wait);
        else
            Glfw.PollEvents();
    }

    /// <summary>True while the main window, a detached panel or an editor dialog of this process has focus.</summary>
    private bool EditorInForeground()
    {
        if (window.GetAttribute(GlfwWindowAttribute.Focused) != 0)
            return true;
        if (!OperatingSystem.IsWindows())
            return false;
        var foreground = GetForegroundWindow();
        return foreground != 0 && GetWindowThreadProcessId(foreground, out var process) != 0 && process == (uint)Environment.ProcessId;
    }

    // GetWindowThreadProcessId is declared with the cross-window prefab drag.
    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();
}
