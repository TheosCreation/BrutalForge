using Brutal;
using Brutal.VulkanApi;

namespace BrutalForge.Graphics.Vulkan;

/// <summary>
/// A window drawn with Vulkan: the images OpenGL calls framebuffer 0 (colour and depth, rows bottom first), and the
/// swapchain they are blitted into, upside down, when presented.
/// </summary>
internal sealed unsafe class VulkanSwapchain
{
    private readonly VulkanGpu gpu;
    private readonly Func<(int Width, int Height)> framebufferSize;
    internal VkSurfaceKHR Surface;
    /// <summary>Makes a new surface when the window's native surface was replaced (Android pauses and resumes).</summary>
    internal Func<VkSurfaceKHR>? RecreateSurface;
    private VkSwapchainKHR swapchain;
    private VkImage[] images = [];
    private VkSemaphore[] acquired = [], finished = [];
    private int acquireIndex;
    private VkExtent2D extent;
    private VkFormat format;
    private bool stale = true;
    public TextureObject? Color, Depth;
    public int TargetVersion;
    private bool vsync = true;

    /// <summary>Presents with vertical sync (FIFO) when true; otherwise mailbox or immediate. A change remakes the swapchain
    /// at the next present.</summary>
    public bool VSync
    {
        get => vsync;
        set
        {
            if (vsync == value)
                return;
            vsync = value;
            stale = true;
        }
    }

    public VulkanSwapchain(VulkanGpu gpu, VkSurfaceKHR surface, Func<(int Width, int Height)> framebufferSize)
    {
        this.gpu = gpu;
        Surface = surface;
        this.framebufferSize = framebufferSize;
    }

    /// <summary>Makes the window's images match its framebuffer size.</summary>
    public void EnsureTargets()
    {
        var (width, height) = framebufferSize();
        width = Math.Max(1, width);
        height = Math.Max(1, height);
        if (Color != null && Color.Width == width && Color.Height == height)
            return;
        Color ??= new TextureObject { Target = TextureTarget.Texture2D, MinFilter = TextureFilterMode.Linear };
        Depth ??= new TextureObject { Target = TextureTarget.Texture2D, IsRenderbuffer = true };
        gpu.EnsureImage(Color, GpuFormat.Rgba8, width, height, 1, 1);
        gpu.EnsureImage(Depth, GpuFormat.Depth24Stencil8, width, height, 1, 1);
        Color.DefinedLevels = Depth.DefinedLevels = 1;
        TargetVersion++;
    }

    private void Recreate()
    {
        gpu.Device.WaitIdle();
        gpu.Retire(true);
        var capabilities = gpu.Physical.GetSurfaceCapabilitiesKHR(Surface);
        var formats = new VkSurfaceFormatKHR[gpu.Physical.GetSurfaceFormatsKHR_Count(Surface)];
        gpu.Physical.GetSurfaceFormatsKHR_Write(Surface, formats);
        var chosen = formats.FirstOrDefault(f => f.Format is VkFormat.B8G8R8A8UNorm or VkFormat.R8G8B8A8UNorm, formats[0]);
        format = chosen.Format;
        var (width, height) = framebufferSize();
        extent = capabilities.CurrentExtent.Width > 0 && capabilities.CurrentExtent.Width != -1
            ? capabilities.CurrentExtent
            : new VkExtent2D(Math.Clamp(width, capabilities.MinImageExtent.Width, capabilities.MaxImageExtent.Width),
                Math.Clamp(height, capabilities.MinImageExtent.Height, capabilities.MaxImageExtent.Height));
        if (extent.Width <= 0 || extent.Height <= 0)
            return;
        var count = capabilities.MaxImageCount > 0 ? Math.Min(capabilities.MinImageCount + 1, capabilities.MaxImageCount) : capabilities.MinImageCount + 1;
        var modes = new VkPresentModeKHR[gpu.Physical.GetSurfacePresentModesKHR_Count(Surface)];
        gpu.Physical.GetSurfacePresentModesKHR_Write(Surface, modes);
        var mode = VSync ? VkPresentModeKHR.FifoKHR
            : modes.Contains(VkPresentModeKHR.MailboxKHR) ? VkPresentModeKHR.MailboxKHR
            : modes.Contains(VkPresentModeKHR.ImmediateKHR) ? VkPresentModeKHR.ImmediateKHR : VkPresentModeKHR.FifoKHR;
        // The compositor rotates (phones in landscape) rather than every draw.
        var transform = (capabilities.SupportedTransforms & VkSurfaceTransformFlagsKHR.IdentityBitKHR) != 0 ? VkSurfaceTransformFlagsKHR.IdentityBitKHR : capabilities.CurrentTransform;
        var composite = (capabilities.SupportedCompositeAlpha & VkCompositeAlphaFlagsKHR.OpaqueBitKHR) != 0 ? VkCompositeAlphaFlagsKHR.OpaqueBitKHR : VkCompositeAlphaFlagsKHR.InheritBitKHR;
        var info = new VkSwapchainCreateInfoKHR
        {
            Surface = Surface,
            MinImageCount = count,
            ImageFormat = format,
            ImageColorSpace = chosen.ColorSpace,
            ImageExtent = extent,
            ImageArrayLayers = 1,
            ImageUsage = VkImageUsageFlags.TransferDstBit | VkImageUsageFlags.ColorAttachmentBit,
            ImageSharingMode = VkSharingMode.Exclusive,
            PreTransform = transform,
            CompositeAlpha = composite,
            PresentMode = mode,
            Clipped = true,
            OldSwapchain = swapchain
        };
        var next = gpu.Device.CreateSwapchainKHR(ref info, null);
        if (!swapchain.IsNull())
            gpu.Device.DestroySwapchainKHR(swapchain, null);
        swapchain = next;
        images = new VkImage[gpu.Device.GetSwapchainImagesKHR_Count(swapchain)];
        gpu.Device.GetSwapchainImagesKHR_Write(swapchain, images);
        DestroySemaphores();
        acquired = new VkSemaphore[images.Length + 1];
        finished = new VkSemaphore[images.Length];
        var semaphoreInfo = new VkSemaphoreCreateInfo();
        for (var i = 0; i < acquired.Length; i++)
            acquired[i] = gpu.Device.CreateSemaphore(ref semaphoreInfo, null);
        for (var i = 0; i < finished.Length; i++)
            finished[i] = gpu.Device.CreateSemaphore(ref semaphoreInfo, null);
        stale = false;
    }

    /// <summary>The window's native surface was replaced: a new Vulkan surface (and swapchain) is made at the next present.</summary>
    public void SurfaceLost()
    {
        if (RecreateSurface == null)
            return;
        gpu.Device.WaitIdle();
        gpu.Retire(true);
        DestroySemaphores();
        if (!swapchain.IsNull())
            gpu.Device.DestroySwapchainKHR(swapchain, null);
        swapchain = default;
        gpu.Instance.DestroySurfaceKHR(Surface, null);
        Surface = RecreateSurface();
        stale = true;
    }

    /// <summary>Shows what was drawn into the window's image this frame.</summary>
    public void Present()
    {
        EnsureTargets();
        var (width, height) = framebufferSize();
        if (width <= 0 || height <= 0)
        {
            gpu.Submit();
            return;
        }
        if (stale || swapchain.IsNull() || extent.Width != width || extent.Height != height)
            Recreate();
        if (swapchain.IsNull())
        {
            gpu.Submit();
            return;
        }
        var semaphore = acquired[acquireIndex];
        acquireIndex = (acquireIndex + 1) % acquired.Length;
        var result = gpu.Device.AcquireNextImageKHR(swapchain, nint.MaxValue, semaphore, default, out var index);
        if (result is VkResult.ErrorOutOfDateKHR)
        {
            stale = true;
            gpu.Submit();
            return;
        }
        var commands = gpu.OutsidePass();
        var image = images[index];
        var range = new VkImageSubresourceRange { AspectMask = VkImageAspectFlags.ColorBit, LevelCount = 1, LayerCount = 1 };
        var toTransfer = new VkImageMemoryBarrier
        {
            SrcAccessMask = 0, DstAccessMask = VkAccessFlags.TransferWriteBit,
            OldLayout = VkImageLayout.Undefined, NewLayout = VkImageLayout.TransferDstOptimal,
            SrcQueueFamilyIndex = -1, DstQueueFamilyIndex = -1, Image = image, SubresourceRange = range
        };
        commands.PipelineBarrier(VkPipelineStageFlags.TransferBit, VkPipelineStageFlags.TransferBit, 0, [], [], new ReadOnlySpan<VkImageMemoryBarrier>(&toTransfer, 1));
        // Rows of the window's image start at the bottom; the swapchain's at the top.
        var blit = new VkImageBlit
        {
            SrcSubresource = new VkImageSubresourceLayers { AspectMask = VkImageAspectFlags.ColorBit, LayerCount = 1 },
            DstSubresource = new VkImageSubresourceLayers { AspectMask = VkImageAspectFlags.ColorBit, LayerCount = 1 }
        };
        blit.SrcOffsets[0] = new VkOffset3D(0, 0, 0);
        blit.SrcOffsets[1] = new VkOffset3D(Color!.Width, Color.Height, 1);
        blit.DstOffsets[0] = new VkOffset3D(0, extent.Height, 0);
        blit.DstOffsets[1] = new VkOffset3D(extent.Width, 0, 1);
        commands.BlitImage(Color.Image, VkImageLayout.General, image, VkImageLayout.TransferDstOptimal, new ReadOnlySpan<VkImageBlit>(&blit, 1),
            Color.Width == extent.Width && Color.Height == extent.Height ? VkFilter.Nearest : VkFilter.Linear);
        var toPresent = new VkImageMemoryBarrier
        {
            SrcAccessMask = VkAccessFlags.TransferWriteBit, DstAccessMask = 0,
            OldLayout = VkImageLayout.TransferDstOptimal, NewLayout = VkImageLayout.PresentSrcKHR,
            SrcQueueFamilyIndex = -1, DstQueueFamilyIndex = -1, Image = image, SubresourceRange = range
        };
        commands.PipelineBarrier(VkPipelineStageFlags.TransferBit, VkPipelineStageFlags.BottomOfPipeBit, 0, [], [], new ReadOnlySpan<VkImageMemoryBarrier>(&toPresent, 1));
        Color.LastUse = gpu.RecordingSerial;
        var signal = finished[index];
        gpu.Submit(semaphore, signal, VkPipelineStageFlags.TransferBit);
        var chain = swapchain;
        var present = new VkPresentInfoKHR { WaitSemaphoreCount = 1, WaitSemaphores = &signal, SwapchainCount = 1, Swapchains = &chain, ImageIndices = &index };
        result = gpu.Queue.PresentKHR(present);
        if (result is VkResult.ErrorOutOfDateKHR or VkResult.SuboptimalKHR)
            stale = true;
        // At most two frames in flight.
        gpu.Throttle(2);
        gpu.FrameStats();
    }

    private void DestroySemaphores()
    {
        foreach (var semaphore in acquired.Concat(finished))
            gpu.Device.DestroySemaphore(semaphore, null);
        acquired = finished = [];
    }

    public void Dispose()
    {
        gpu.Device.WaitIdle();
        DestroySemaphores();
        if (!swapchain.IsNull())
            gpu.Device.DestroySwapchainKHR(swapchain, null);
        swapchain = default;
        Color?.Destroy(gpu);
        Depth?.Destroy(gpu);
        gpu.Instance.DestroySurfaceKHR(Surface, null);
    }
}
