using Brutal.GlfwApi;

namespace BrutalForge.Runtime.Rendering;

/// <summary>
/// Creates a core OpenGL window at the newest supported version: 4.6, then 4.3 (compute shaders), 4.1 (the newest macOS
/// offers) and 3.3. Shaders compile at the context's GLSL version (<see cref="ShaderSourceLoader.ContextVersion"/>), and
/// features that need a newer version turn themselves off on older contexts. Set BRUTALFORGE_GL_VERSION (e.g. "4.1" or
/// "3.3") to start from an older version, to test the fallbacks. On Android, and on desktop with BRUTALFORGE_GLES=1 (to
/// test the Android rendering path), it creates an OpenGL ES 3.2, 3.1 or 3.0 context instead; shaders are translated.
/// </summary>
public static class GraphicsWindow
{
    private static readonly (int Major, int Minor)[] Versions = [(4, 6), (4, 3), (4, 1), (3, 3)];
    private static readonly (int Major, int Minor)[] EsVersions = [(3, 2), (3, 1), (3, 0)];

    /// <summary>True when windows get an OpenGL ES context: always on Android, on desktop with BRUTALFORGE_GLES=1.</summary>
    public static bool UseOpenGlEs => OperatingSystem.IsAndroid() || Environment.GetEnvironmentVariable("BRUTALFORGE_GLES") is "1" or "true";

    /// <summary>Windows made without an OpenGL context, with the backend they were made for.</summary>
    private static readonly Dictionary<nint, BrutalForge.Graphics.GraphicsBackend> explicitWindows = [];

    /// <summary>True when <paramref name="window"/> was made for Vulkan (no OpenGL context: draw through its
    /// <see cref="BrutalForge.Graphics.GraphicsDevice"/>).</summary>
    public static bool UsesVulkan(GlfwWindow window) => Backend(window) == BrutalForge.Graphics.GraphicsBackend.Vulkan;

    /// <summary>True when <paramref name="window"/> has an OpenGL context (it was not made for Vulkan or Direct3D 12).</summary>
    public static bool UsesOpenGl(GlfwWindow window) => Backend(window) == BrutalForge.Graphics.GraphicsBackend.OpenGl;

    /// <summary>The backend <paramref name="window"/> was made for: OpenGL unless <see cref="Create"/> made it without a context.</summary>
    public static BrutalForge.Graphics.GraphicsBackend Backend(GlfwWindow window)
        => explicitWindows.GetValueOrDefault(window.NativeHandle, BrutalForge.Graphics.GraphicsBackend.OpenGl);

    /// <summary>
    /// Preserves caller window hints while selecting the best supported graphics context. With <paramref name="allowVulkan"/>
    /// and Vulkan or Direct3D 12 requested (<see cref="GraphicsBackendPreference.Requested"/>) and available, the window has no
    /// OpenGL context; create its <see cref="BrutalForge.Graphics.GraphicsDevice"/> with <see cref="Backend"/>.
    /// Callers that draw with OpenGL themselves (the editor's docked UI) leave it off.
    /// </summary>
    public static GlfwWindow Create(GlfwWindow.CreateInfo info, bool allowVulkan = false)
    {
        var window = CreateWindow(info, allowVulkan, out var backend);
        // Window handles are reused once a window is destroyed: a new OpenGL window may get an old Vulkan window's handle.
        if (!window.IsNull())
        {
            if (backend == BrutalForge.Graphics.GraphicsBackend.OpenGl)
                explicitWindows.Remove(window.NativeHandle);
            else
                explicitWindows[window.NativeHandle] = backend;
        }
        return window;
    }

    private static GlfwWindow CreateWindow(GlfwWindow.CreateInfo info, bool allowVulkan, out BrutalForge.Graphics.GraphicsBackend madeFor)
    {
        madeFor = BrutalForge.Graphics.GraphicsBackend.OpenGl;
        var requested = GraphicsBackendPreference.Requested;
        if (allowVulkan && requested != BrutalForge.Graphics.GraphicsBackend.OpenGl && BrutalForge.Graphics.GraphicsDevice.IsAvailable(requested))
        {
            BrutalForge.Graphics.GraphicsDevice.PrepareWindowHints(requested);
            var window = Glfw.CreateWindow(info);
            // Later windows (the editor's) choose again.
            Glfw.WindowHint(GlfwWindowHint.ClientApi, Glfw.Constants.GLFW_OPENGL_API);
            if (!window.IsNull())
            {
                madeFor = requested;
                return window;
            }
        }
        if (UseOpenGlEs)
            return CreateEs(info);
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

    private static GlfwWindow CreateEs(GlfwWindow.CreateInfo info)
    {
        Glfw.WindowHint(GlfwWindowHint.ClientApi, Glfw.Constants.GLFW_OPENGL_ES_API);
        Glfw.WindowHint(GlfwWindowHint.OpenGlProfile, Glfw.Constants.GLFW_OPENGL_ANY_PROFILE);
        foreach (var (major, minor) in EsVersions)
        {
            Glfw.WindowHint(GlfwWindowHint.ContextVersionMajor, major);
            Glfw.WindowHint(GlfwWindowHint.ContextVersionMinor, minor);
            var window = Glfw.CreateWindow(info);
            if (!window.IsNull())
                return window;
        }
        throw new InvalidOperationException("Failed to create an OpenGL ES 3.2, 3.1 or 3.0 window.");
    }
}
