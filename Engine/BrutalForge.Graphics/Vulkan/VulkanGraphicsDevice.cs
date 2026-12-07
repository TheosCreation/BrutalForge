using System.Runtime.InteropServices;
using Brutal.GlfwApi;
using Brutal.VulkanApi;

namespace BrutalForge.Graphics.Vulkan;

/// <summary>
/// A window drawn with Vulkan. All windows share one Vulkan device (<see cref="VulkanGpu"/>); each has its own swapchain
/// and framebuffer-0 images.
/// </summary>
public sealed class VulkanGraphicsDevice : GraphicsDevice
{
    private static VulkanGpu? shared;
    private static int users;
    internal readonly VulkanGpu Gpu;
    internal readonly VulkanSwapchain Swapchain;

    private VulkanGraphicsDevice(VulkanGpu gpu, VulkanSwapchain swapchain)
    {
        Gpu = gpu;
        Swapchain = swapchain;
        users++;
    }

    /// <summary>A device for a GLFW window created without a client API (<see cref="GraphicsDevice.PrepareWindowHints"/>).</summary>
    internal static unsafe VulkanGraphicsDevice ForGlfw(GlfwWindow window)
    {
        if (!Glfw.VulkanSupported())
            throw new PlatformNotSupportedException("Vulkan is not available on this system.");
        VkSurfaceKHR Surface(Instance instance)
        {
            if (Glfw.CreateWindowSurface(instance.VkHandle, window, out ulong handle) != 0)
                throw new PlatformNotSupportedException("Vulkan could not draw into the window.");
            return new VkSurfaceKHR((nint)handle);
        }
        VkSurfaceKHR surface;
        if (shared == null)
        {
            var required = Glfw.GetRequiredInstanceExtensions(out uint count);
            var extensions = new List<string>();
            for (var i = 0; i < count; i++)
                extensions.Add(Marshal.PtrToStringUTF8((nint)required[i])!);
            shared = new VulkanGpu(extensions, Surface, out surface);
        }
        else
            surface = Surface(shared.Instance);
        var swapchain = new VulkanSwapchain(shared, surface, () =>
        {
            var size = window.FramebufferSize;
            return (size.X, size.Y);
        });
        var gpu = shared;
        swapchain.RecreateSurface = () => Surface(gpu.Instance);
        return new VulkanGraphicsDevice(shared, swapchain) { glfwWindow = window, surfaceGeneration = AndroidSurfaceGeneration() };
    }

    /// <summary>
    /// A device for a native window that is not GLFW's (Android's ANativeWindow): <paramref name="createSurface"/> makes its
    /// surface; <paramref name="size"/> reports its size in pixels.
    /// </summary>
    public static VulkanGraphicsDevice ForNativeWindow(IEnumerable<string> instanceExtensions, Func<nint, nint> createSurface, Func<(int Width, int Height)> size)
    {
        VkSurfaceKHR Surface(Instance instance) => new(createSurface(instance.VkHandle));
        VkSurfaceKHR surface;
        if (shared == null)
            shared = new VulkanGpu(instanceExtensions, Surface, out surface);
        else
            surface = Surface(shared.Instance);
        var device = new VulkanGraphicsDevice(shared, new VulkanSwapchain(shared, surface, size));
        device.MakeCurrent();
        return device;
    }

    public override GraphicsBackend Backend => GraphicsBackend.Vulkan;
    public override string DeviceName => Gpu.DeviceName;

    public override void MakeCurrent()
    {
        Graphics.Gpu.Api = Gpu;
        Gpu.CurrentWindow = Swapchain;
        base.MakeCurrent();
    }

    private GlfwWindow? glfwWindow;
    private int surfaceGeneration;

    public override void EndFrame()
    {
        if (Gpu.CurrentWindow != Swapchain)
            MakeCurrent();
        Swapchain.Present();
        if (OperatingSystem.IsAndroid() && glfwWindow != null)
        {
            // The engine's Android GLFW applies surface changes here, and waits while the app is in the background.
            glfwWindow.SwapBuffers();
            var generation = AndroidSurfaceGeneration();
            if (generation != surfaceGeneration)
            {
                surfaceGeneration = generation;
                Swapchain.SurfaceLost();
            }
        }
    }

    private static int AndroidSurfaceGeneration() => OperatingSystem.IsAndroid() ? bf_android_surface_generation() : 0;

    [System.Runtime.InteropServices.DllImport("glfw")]
    private static extern int bf_android_surface_generation();

    public override bool VSync
    {
        get => Swapchain.VSync;
        set => Swapchain.VSync = value;
    }

    public override void Dispose()
    {
        Unregister();
        Gpu.Submit();
        Swapchain.Dispose();
        if (Gpu.CurrentWindow == Swapchain)
            Gpu.CurrentWindow = null;
        if (--users == 0 && shared != null)
        {
            shared.Dispose();
            shared = null;
            Graphics.Gpu.Api = null!;
        }
    }
}
