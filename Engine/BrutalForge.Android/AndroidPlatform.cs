using System.Runtime.InteropServices;

namespace BrutalForge.Android;

/// <summary>
/// Calls into the Android platform backend (libglfw.so, Engine/BrutalForge.Runtime/Native/AndroidPlatform), which
/// implements GLFW on EGL and OpenGL ES. The activity uses these from the UI thread; the backend queues the work and
/// applies it on the game thread in glfwPollEvents and glfwSwapBuffers.
/// </summary>
internal static partial class AndroidPlatform
{
    private const string Glfw = "glfw";

    [LibraryImport("android")]
    internal static partial nint ANativeWindow_fromSurface(nint env, nint surface);
    [LibraryImport("android")]
    internal static partial void ANativeWindow_release(nint window);

    [LibraryImport(Glfw, EntryPoint = "bf_android_set_window")]
    internal static partial void SetWindow(nint window, float contentScale);
    [LibraryImport(Glfw, EntryPoint = "bf_android_window_resized")]
    internal static partial void WindowResized();
    [LibraryImport(Glfw, EntryPoint = "bf_android_push_key")]
    internal static partial void PushKey(int key, int scancode, int action, int mods);
    [LibraryImport(Glfw, EntryPoint = "bf_android_push_char")]
    internal static partial void PushChar(uint codepoint, int mods);
    [LibraryImport(Glfw, EntryPoint = "bf_android_push_touch")]
    internal static partial void PushTouch(int pointerId, int action, float x, float y);
    [LibraryImport(Glfw, EntryPoint = "bf_android_push_mouse_button")]
    internal static partial void PushMouseButton(int button, int action, int mods);
    [LibraryImport(Glfw, EntryPoint = "bf_android_push_mouse_move")]
    internal static partial void PushMouseMove(double x, double y);
    [LibraryImport(Glfw, EntryPoint = "bf_android_push_scroll")]
    internal static partial void PushScroll(double x, double y);
    [LibraryImport(Glfw, EntryPoint = "bf_android_set_focus")]
    internal static partial void SetFocus(int focused);
    [LibraryImport(Glfw, EntryPoint = "bf_android_request_close")]
    internal static partial void RequestClose();
    [LibraryImport(Glfw, EntryPoint = "bf_android_set_gamepad", StringMarshalling = StringMarshalling.Utf8)]
    internal static unsafe partial void SetGamepad(int joystick, int present, string? name, byte* buttons, float* axes);

    // GLFW constants the activity produces.
    internal const int Release = 0, Press = 1, Repeat = 2;
    internal const int ModShift = 0x1, ModControl = 0x2, ModAlt = 0x4;
    internal const int TouchDown = 0, TouchMove = 1, TouchUp = 2, TouchCancel = 3;
}
