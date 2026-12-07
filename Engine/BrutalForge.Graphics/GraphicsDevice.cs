using Brutal.GlfwApi;

namespace BrutalForge.Graphics;

/// <summary>The graphics API a <see cref="GraphicsDevice"/> sends its work to.</summary>
public enum GraphicsBackend
{
    /// <summary>OpenGL 3.3+ on desktop, OpenGL ES 3.x on Android.</summary>
    OpenGl,
    /// <summary>Vulkan 1.1+ on Windows, Linux and Android.</summary>
    Vulkan
}

/// <summary>
/// The graphics layer for one window (see GRAPHICS.md): picks the backend, makes it the one <see cref="Gpu"/> draws with,
/// and shows each frame. What to draw is recorded through <see cref="Gpu"/>; framebuffer 0 is this window.
/// </summary>
public abstract class GraphicsDevice : IDisposable
{
    public abstract GraphicsBackend Backend { get; }
    /// <summary>The GPU's name, for logs and settings.</summary>
    public abstract string DeviceName { get; }
    /// <summary>The window this device draws into (none for native windows that are not GLFW's).</summary>
    public GlfwWindow? Window { get; private set; }

    /// <summary>
    /// The backend <c>BRUTALFORGE_GRAPHICS</c> names (<c>vulkan</c> or <c>opengl</c>), else <paramref name="fallback"/>.
    /// </summary>
    public static GraphicsBackend PreferredBackend(GraphicsBackend fallback = GraphicsBackend.OpenGl)
        => Environment.GetEnvironmentVariable("BRUTALFORGE_GRAPHICS")?.Trim().ToLowerInvariant() switch
        {
            "vulkan" or "vk" => GraphicsBackend.Vulkan,
            "opengl" or "gl" or "gles" => GraphicsBackend.OpenGl,
            _ => fallback
        };

    /// <summary>
    /// Sets the GLFW window hints the backend needs; call before creating the window. OpenGL windows also need a context
    /// (the engine's <c>GraphicsWindow</c> sets its version hints).
    /// </summary>
    public static void PrepareWindowHints(GraphicsBackend backend)
    {
        if (backend == GraphicsBackend.Vulkan)
            Glfw.WindowHint(GlfwWindowHint.ClientApi, Glfw.Constants.GLFW_NO_API);
    }

    /// <summary>
    /// A device drawing into <paramref name="window"/> (made with <see cref="PrepareWindowHints"/>), made current.
    /// </summary>
    /// <exception cref="PlatformNotSupportedException">The backend cannot draw into this window.</exception>
    public static GraphicsDevice Create(GraphicsBackend backend, GlfwWindow window)
    {
        GraphicsDevice device = backend switch
        {
            GraphicsBackend.Vulkan => Vulkan.VulkanGraphicsDevice.ForGlfw(window),
            _ => new OpenGl.OpenGlGraphicsDevice(window)
        };
        device.Window = window;
        lock (devices)
            devices[window.NativeHandle] = device;
        device.MakeCurrent();
        return device;
    }

    private static readonly Dictionary<nint, GraphicsDevice> devices = [];

    /// <summary>The device drawing into <paramref name="window"/>, if one was created for it.</summary>
    public static GraphicsDevice? For(GlfwWindow window)
    {
        lock (devices)
            return devices.GetValueOrDefault(window.NativeHandle);
    }

    /// <summary>The device <see cref="Gpu"/> draws with now.</summary>
    public static GraphicsDevice? Current { get; private set; }

    /// <summary>Makes <see cref="Gpu"/> draw with this device, into this window.</summary>
    public virtual void MakeCurrent() => Current = this;

    /// <summary>Shows what was drawn into the window (framebuffer 0) since the last frame.</summary>
    public abstract void EndFrame();

    /// <summary>Waits for vertical sync when presenting.</summary>
    public abstract bool VSync { get; set; }

    /// <summary>Waits until the GPU has finished all submitted work.</summary>
    public void WaitIdle() => Gpu.Finish();

    /// <summary>Forgets the window's device (called by <see cref="Dispose"/> implementations).</summary>
    protected void Unregister()
    {
        lock (devices)
            if (Window != null && devices.GetValueOrDefault(Window.NativeHandle) == this)
                devices.Remove(Window.NativeHandle);
        if (Current == this)
            Current = null;
    }

    public abstract void Dispose();
}
