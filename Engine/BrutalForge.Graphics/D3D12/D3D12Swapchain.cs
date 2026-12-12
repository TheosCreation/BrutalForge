using System.Runtime.Versioning;
using Brutal.VulkanApi;
using Vortice.Direct3D12;
using Vortice.DXGI;

namespace BrutalForge.Graphics.D3D12;

/// <summary>
/// A window drawn with Direct3D 12: the textures OpenGL calls framebuffer 0 (colour and depth, rows bottom first) and its
/// flip-model swapchain. Presenting draws the colour texture upside down into the swapchain's current buffer.
/// </summary>
[SupportedOSPlatform("windows")]
internal sealed class D3D12Swapchain : IDisposable
{
    private const int BufferCount = 3;
    private readonly D3D12Gpu gpu;
    private readonly Func<(int Width, int Height)> framebufferSize;
    private readonly IDXGISwapChain3 swapchain;
    private D3D12Texture[] buffers = [];
    private (int Width, int Height) size;
    /// <summary>The buffer the next frame draws into. Presents happen on the submit thread, possibly after this thread has
    /// started the next frame, so the index is counted here: flip-model swapchains use their buffers in turn.</summary>
    private int nextBuffer;
    private readonly SwapChainFlags flags;
    /// <summary>Framebuffer 0.</summary>
    public D3D12Texture? Color, Depth;
    public int TargetVersion;
    public bool VSync = true;

    public D3D12Swapchain(D3D12Gpu gpu, nint window, Func<(int Width, int Height)> framebufferSize)
    {
        this.gpu = gpu;
        this.framebufferSize = framebufferSize;
        size = Clamp(framebufferSize());
        flags = gpu.AllowTearing ? SwapChainFlags.AllowTearing : SwapChainFlags.None;
        var description = new SwapChainDescription1((uint)size.Width, (uint)size.Height, Format.R8G8B8A8_UNorm, false, Usage.RenderTargetOutput, BufferCount,
            Scaling.Stretch, SwapEffect.FlipDiscard, AlphaMode.Ignore, flags);
        using var created = gpu.Factory.CreateSwapChainForHwnd(gpu.Queue, window, description);
        swapchain = created.QueryInterface<IDXGISwapChain3>();
        // The engine handles fullscreen itself (borderless windows); DXGI's Alt+Enter would fight it.
        gpu.Factory.MakeWindowAssociation(window, WindowAssociationFlags.IgnoreAltEnter);
        TakeBuffers();
        nextBuffer = (int)swapchain.CurrentBackBufferIndex;
    }

    private static (int Width, int Height) Clamp((int Width, int Height) value) => (Math.Max(1, value.Width), Math.Max(1, value.Height));

    private void TakeBuffers()
    {
        buffers = new D3D12Texture[BufferCount];
        for (uint i = 0; i < BufferCount; i++)
            buffers[i] = new D3D12Texture
            {
                Target = TextureTarget.Texture2D, Format = GpuFormat.Rgba8, Resource = swapchain.GetBuffer<ID3D12Resource>(i),
                Info = new FormatInfo(Format.R8G8B8A8_UNorm, Format.R8G8B8A8_UNorm, Format.R8G8B8A8_UNorm, VkFormat.R8G8B8A8UNorm, false, false, 0),
                Width = size.Width, Height = size.Height, Levels = 1, DefinedLevels = 1, States = [ResourceStates.Present],
                ResourceId = D3D12Gpu.NewResourceId()
            };
    }

    private void ReleaseBuffers()
    {
        foreach (var buffer in buffers)
        {
            buffer.ReleaseViews(gpu);
            gpu.ForgetTargetsOf(buffer);
            buffer.Resource?.Dispose();
            buffer.Resource = null;
        }
        buffers = [];
    }

    /// <summary>Makes the window's textures match its framebuffer size.</summary>
    public void EnsureTargets()
    {
        var (width, height) = Clamp(framebufferSize());
        Color ??= new D3D12Texture { Target = TextureTarget.Texture2D, MinFilter = TextureFilterMode.Linear };
        Depth ??= new D3D12Texture { Target = TextureTarget.Texture2D, IsRenderbuffer = true };
        if (Color.Width != width || Color.Height != height || !Color.HasImage)
        {
            gpu.EnsureImage(Color, GpuFormat.Rgba8, width, height, 1, 1);
            Color.DefinedLevels = 1;
            TargetVersion++;
        }
        if (Depth.Width != width || Depth.Height != height || !Depth.HasImage)
        {
            gpu.EnsureImage(Depth, GpuFormat.Depth24Stencil8, width, height, 1, 1);
            Depth.DefinedLevels = 1;
            TargetVersion++;
        }
    }

    /// <summary>Shows what was drawn into the window's texture this frame.</summary>
    public void Present()
    {
        var wanted = Clamp(framebufferSize());
        var (width, height) = framebufferSize();
        if (width <= 0 || height <= 0)
        {
            // Minimised: nothing to show.
            gpu.Submit();
            gpu.Throttle(2);
            return;
        }
        if (wanted != size)
        {
            // Buffers can only be resized once nothing uses them (and no present is pending).
            gpu.Finish();
            gpu.WaitForSubmitThread();
            ReleaseBuffers();
            swapchain.ResizeBuffers(BufferCount, (uint)wanted.Width, (uint)wanted.Height, Format.R8G8B8A8_UNorm, flags).CheckError();
            size = wanted;
            TakeBuffers();
            nextBuffer = (int)swapchain.CurrentBackBufferIndex;
        }
        EnsureTargets();
        var bufferIndex = nextBuffer;
        var buffer = buffers[bufferIndex];
        nextBuffer = (nextBuffer + 1) % BufferCount;
        // Framebuffer 0's rows are bottom first; the swapchain's top first.
        gpu.DrawBlit(Color!, 0, 0, buffer, 0, 0, 0, Color!.Height, Color.Width, 0, 0, 0, size.Width, size.Height, Color.Width != size.Width || Color.Height != size.Height);
        gpu.Require(buffer, ResourceStates.Present);
        gpu.Submit(swapchain, VSync ? 1u : 0u, !VSync && gpu.AllowTearing ? PresentFlags.AllowTearing : PresentFlags.None, bufferIndex);
        // At most two frames in flight.
        gpu.Throttle(2);
        gpu.FrameStats();
    }

    public void Dispose()
    {
        gpu.Finish();
        gpu.WaitForSubmitThread();
        ReleaseBuffers();
        Color?.Destroy(gpu);
        Depth?.Destroy(gpu);
        swapchain.Dispose();
    }
}
