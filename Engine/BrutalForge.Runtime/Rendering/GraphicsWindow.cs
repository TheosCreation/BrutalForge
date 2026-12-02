using Brutal.GlfwApi;

namespace BrutalForge.Runtime.Rendering;

/// <summary>
/// Creates a core OpenGL window at the newest supported version: 4.6, then 4.3 (compute shaders), 4.1 (the newest macOS
/// offers) and 3.3. Shaders compile at the context's GLSL version (<see cref="ShaderSourceLoader.ContextVersion"/>), and
/// features that need a newer version turn themselves off on older contexts. Set BRUTALFORGE_GL_VERSION (e.g. "4.1" or
/// "3.3") to start from an older version, to test the fallbacks.
/// </summary>
public static class GraphicsWindow
{
    private static readonly (int Major, int Minor)[] Versions = [(4, 6), (4, 3), (4, 1), (3, 3)];

    /// <summary>Preserves caller window hints while selecting the best supported graphics context.</summary>
    public static GlfwWindow Create(GlfwWindow.CreateInfo info)
    {
        Glfw.WindowHint(GlfwWindowHint.OpenGlProfile, Glfw.Constants.GLFW_OPENGL_CORE_PROFILE);
        var cap = Environment.GetEnvironmentVariable("BRUTALFORGE_GL_VERSION") is { } text && Version.TryParse(text, out var parsed)
            ? parsed.Major * 10 + Math.Max(0, parsed.Minor) : int.MaxValue;
        foreach (var (major, minor) in Versions)
        {
            if (major * 10 + minor > cap)
                continue;
            Glfw.WindowHint(GlfwWindowHint.ContextVersionMajor, major);
            Glfw.WindowHint(GlfwWindowHint.ContextVersionMinor, minor);
            var window = Glfw.CreateWindow(info);
            if (!window.IsNull())
                return window;
        }
        throw new InvalidOperationException("Failed to create an OpenGL 4.6, 4.3, 4.1 or 3.3 core window.");
    }
}
