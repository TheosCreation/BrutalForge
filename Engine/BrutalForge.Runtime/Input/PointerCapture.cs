using Brutal.Numerics;
using System.Runtime.InteropServices;
using Brutal.GlfwApi;
using Brutal.GlfwApi.Win32;

namespace BrutalForge.Runtime.Input;

/// <summary>Pointer Capture.</summary>
/// <remarks>Full reference: <seealso href="file:///C:/Users/Theo/RiderProjects/HelloBrutal/.build/ScriptReference/BrutalForge.Runtime.Input.PointerCapture.html">Open in Script Reference</seealso>.</remarks>
public sealed class PointerCapture(GlfwWindow window) : IDisposable
{
    private bool captured, embedded;
    private Point center, restore;
    private Brutal.Numerics.double2 previous;
    public void Set(bool value)
    {
        // Automated checks never take the user's mouse.
        if (value == captured || Player.PlayerHost.TestWindow)
            return;
        if (embedded)
        {
            ClipCursor(0);
            if (Player.PlayerConnection.IsWindowFocused(window))
                SetCursorPos(restore.X, restore.Y);
            embedded = false;
        }
        captured = value;
        // GLFW's Win32 disabled-cursor path requires an active top-level window.
        // The editor's child player has keyboard focus, but cannot be that window.
        embedded = value && OperatingSystem.IsWindows() && GetParent(window.GetWin32Window()) != 0;
        window.SetInputMode(GlfwInputMode.Cursor, (int)(value ? embedded ? GlfwCursorMode.Hidden : GlfwCursorMode.Disabled : GlfwCursorMode.Normal));
        if (Glfw.RawMotionSupported())
            window.SetInputMode(GlfwInputMode.RawMouseMotion, value && !embedded ? 1 : 0);
        if (embedded)
        {
            GetCursorPos(out restore);
            Confine();
            SetCursorPos(center.X, center.Y);
            SetCursor(0);
        }
        previous = window.CursorPos;
    }
    public float2 ReadDelta()
    {
        if (!captured)
            return float2.Zero;
        if (embedded)
        {
            GetCursorPos(out var cursor);
            float2 delta = new float2(cursor.X - center.X, cursor.Y - center.Y);
            Confine();
            SetCursorPos(center.X, center.Y);
            SetCursor(0);
            return delta;
        }
        var current = window.CursorPos;
        float2 result = new float2((float)(current.X - previous.X), (float)(current.Y - previous.Y));
        previous = current;
        return result;
    }
    private void Confine()
    {
        var handle = window.GetWin32Window();
        GetClientRect(handle, out var bounds);
        var origin = new Point();
        ClientToScreen(handle, ref origin);
        bounds.Right += origin.X;
        bounds.Bottom += origin.Y;
        bounds.Left = origin.X;
        bounds.Top = origin.Y;
        center = new Point { X = (bounds.Left + bounds.Right) / 2, Y = (bounds.Top + bounds.Bottom) / 2 };
        ClipCursor(ref bounds);
    }
    public void Dispose() => Set(false);
    [StructLayout(LayoutKind.Sequential)]
    private struct Point
    {
        public int X, Y;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct Rect
    {
        public int Left, Top, Right, Bottom;
    }
    [DllImport("user32.dll")] private static extern nint GetParent(nint window);
    [DllImport("user32.dll")] private static extern bool GetClientRect(nint window, out Rect rect);
    [DllImport("user32.dll")] private static extern bool ClientToScreen(nint window, ref Point point);
    [DllImport("user32.dll")] private static extern bool GetCursorPos(out Point point);
    [DllImport("user32.dll")] private static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll")] private static extern nint SetCursor(nint cursor);
    [DllImport("user32.dll")] private static extern bool ClipCursor(ref Rect rect);
    [DllImport("user32.dll")] private static extern bool ClipCursor(nint rect);
}
