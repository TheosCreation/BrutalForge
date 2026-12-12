using System.Runtime.Versioning;
using Brutal.GlfwApi;

namespace BrutalForge.Graphics.D3D12;

/// <summary>
/// A window drawn with Direct3D 12 (Windows). All windows share one device (<see cref="D3D12Gpu"/>); each has its own
/// swapchain and framebuffer-0 textures.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class D3D12GraphicsDevice : GraphicsDevice
{
    private static D3D12Gpu? shared;
    private static int users;
    private readonly D3D12Gpu gpu;
    private readonly D3D12Swapchain swapchain;

    private D3D12GraphicsDevice(D3D12Gpu gpu, D3D12Swapchain swapchain)
    {
        this.gpu = gpu;
        this.swapchain = swapchain;
        users++;
    }

    /// <summary>True when this system has a GPU that can draw with Direct3D 12.</summary>
    public static bool Available => OperatingSystem.IsWindows() && D3D12Gpu.Available;

    /// <summary>A device for a GLFW window created without a client API (<see cref="GraphicsDevice.PrepareWindowHints"/>).</summary>
    internal static D3D12GraphicsDevice ForGlfw(GlfwWindow window)
    {
        if (!Available)
            throw new PlatformNotSupportedException("Direct3D 12 is not available on this system.");
        shared ??= new D3D12Gpu();
        var handle = Glfw.PInvoke.GetWin32Window(window);
        var swapchain = new D3D12Swapchain(shared, handle, () =>
        {
            var size = window.FramebufferSize;
            return (size.X, size.Y);
        });
        return new D3D12GraphicsDevice(shared, swapchain);
    }

    public override GraphicsBackend Backend => GraphicsBackend.Direct3D12;
    public override string DeviceName => gpu.DeviceName;

    public override void MakeCurrent()
    {
        Gpu.Api = gpu;
        gpu.CurrentWindow = swapchain;
        base.MakeCurrent();
    }

    public override void EndFrame()
    {
        if (gpu.CurrentWindow != swapchain)
            MakeCurrent();
        swapchain.Present();
    }

    public override bool VSync
    {
        get => swapchain.VSync;
        set => swapchain.VSync = value;
    }

    public override void Dispose()
    {
        Unregister();
        swapchain.Dispose();
        if (gpu.CurrentWindow == swapchain)
            gpu.CurrentWindow = null;
        if (--users == 0 && shared != null)
        {
            shared.Dispose();
            shared = null;
            Gpu.Api = null!;
        }
    }
}
