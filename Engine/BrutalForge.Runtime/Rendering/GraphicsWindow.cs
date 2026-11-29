using Brutal.GlfwApi;

namespace BrutalForge.Runtime.Rendering;

/// <summary>Creates a core OpenGL window, preferring compute support with a 4.1 fallback.</summary>
public static class GraphicsWindow
{
    /// <summary>Preserves caller window hints while selecting the best supported graphics context.</summary>
    public static GlfwWindow Create(GlfwWindow.CreateInfo info)
    {
        Glfw.WindowHint(GlfwWindowHint.ContextVersionMajor, 4);
        Glfw.WindowHint(GlfwWindowHint.ContextVersionMinor, 3);
        Glfw.WindowHint(GlfwWindowHint.OpenGlProfile, Glfw.Constants.GLFW_OPENGL_CORE_PROFILE);
        var window = Glfw.CreateWindow(info);
        if (!window.IsNull())
            return window;
        Glfw.WindowHint(GlfwWindowHint.ContextVersionMinor, 1);
        window = Glfw.CreateWindow(info);
        if (window.IsNull())
            throw new InvalidOperationException("Failed to create an OpenGL 4.3 or 4.1 window.");
        return window;
    }
}
