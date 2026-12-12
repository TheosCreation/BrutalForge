using Brutal;
using Brutal.VulkanApi;

namespace BrutalForge.Graphics.Vulkan;

/// <summary>
/// A window drawn with Vulkan: the images OpenGL calls framebuffer 0 (colour and depth, rows bottom first) and its
/// swapchain. Where the presentation engine can flip images (Android), framebuffer 0's colour is the swapchain image
/// itself, acquired when the frame first draws into it, and the compositor shows it the right way up (and turned to
/// the display). Elsewhere framebuffer 0 is an image of its own, copied into the swapchain by <see cref="VulkanPresenter"/>.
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
    /// <summary>Framebuffer 0: <see cref="Color"/> is the swapchain image in direct mode, else <see cref="offscreen"/>.</summary>
    public TextureObject? Color, Depth;
    public int TargetVersion;
    private bool vsync = true;
    private VkPresentModeKHR mode;
    private (int Width, int Height) requestedSize;
    private VkSurfaceTransformFlagsKHR transform;
    private readonly VulkanPresenter presenter;

    /// <summary>Framebuffer 0 is drawn straight into swapchain images (see the class summary).</summary>
    private bool direct;
    /// <summary>The swapchain images as textures, for drawing into them directly.</summary>
    private TextureObject[] imageTextures = [];
    /// <summary>The swapchain image acquired for this frame (direct mode), or -1.</summary>
    private int acquiredImage = -1;
    private TextureObject? offscreen;

    /// <summary>BRUTALFORGE_VULKAN_PRE_ROTATE=0 leaves rotation to the compositor in copy mode (for comparisons).</summary>
    private static readonly bool PreRotate = Environment.GetEnvironmentVariable("BRUTALFORGE_VULKAN_PRE_ROTATE") != "0";
    /// <summary>BRUTALFORGE_VULKAN_DIRECT=0 keeps framebuffer 0 an image of its own, copied when presented.</summary>
    private static readonly bool AllowDirect = Environment.GetEnvironmentVariable("BRUTALFORGE_VULKAN_DIRECT") != "0";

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
        presenter = new VulkanPresenter(gpu);
    }

    /// <summary>Makes the window's images match its framebuffer size; in direct mode, acquires this frame's image.</summary>
    public void EnsureTargets()
    {
        var (width, height) = framebufferSize();
        width = Math.Max(1, width);
        height = Math.Max(1, height);
        Depth ??= new TextureObject { Target = TextureTarget.Texture2D, IsRenderbuffer = true };
        if (acquiredImage < 0 && direct && (stale || requestedSize != (width, height)))
            Recreate();
        if (direct && acquiredImage < 0 && !swapchain.IsNull() && !stale)
            AcquireForDrawing();
        if (acquiredImage >= 0)
        {
            // The acquired image stays this frame's framebuffer 0 even if the window was resized meanwhile.
            var image = imageTextures[acquiredImage];
            EnsureDepth(image.Width, image.Height);
            if (!ReferenceEquals(Color, image))
            {
                Color = image;
                TargetVersion++;
            }
            return;
        }
        offscreen ??= new TextureObject { Target = TextureTarget.Texture2D, MinFilter = TextureFilterMode.Linear };
        if (!ReferenceEquals(Color, offscreen) || offscreen.Width != width || offscreen.Height != height || offscreen.Image.IsNull())
        {
            gpu.EnsureImage(offscreen, GpuFormat.Rgba8, width, height, 1, 1);
            offscreen.DefinedLevels = 1;
            Color = offscreen;
            TargetVersion++;
        }
        EnsureDepth(width, height);
    }

    private void EnsureDepth(int width, int height)
    {
        if (Depth!.Width == width && Depth.Height == height && !Depth.Image.IsNull())
            return;
        gpu.EnsureImage(Depth, GpuFormat.Depth24Stencil8, width, height, 1, 1);
        Depth.DefinedLevels = 1;
        TargetVersion++;
    }

    /// <summary>Acquires the next swapchain image for this frame's drawing; the submission that draws into it waits until
    /// the compositor has let go of it.</summary>
    private void AcquireForDrawing()
    {
        var semaphore = acquired[acquireIndex];
        acquireIndex = (acquireIndex + 1) % acquired.Length;
        var result = Acquire(semaphore, out var index);
        if (result is VkResult.ErrorOutOfDateKHR or VkResult.ErrorSurfaceLostKHR || result < 0)
        {
            // This frame draws into the image of its own; the swapchain is remade at the present.
            stale = true;
            return;
        }
        acquiredImage = index;
        var texture = imageTextures[index];
        var commands = gpu.OutsidePass();
        // Waited for at colour output (PendingWaitStage): the layout change starts there, discarding the old contents.
        var barrier = VulkanGpu.ImageBarrier(texture, VkImageLayout.Undefined, VkImageLayout.General);
        barrier.SrcAccessMask = 0;
        commands.PipelineBarrier(VkPipelineStageFlags.ColorAttachmentOutputBit, VkPipelineStageFlags.AllCommandsBit, 0, [], [],
            new ReadOnlySpan<VkImageMemoryBarrier>(&barrier, 1));
        gpu.PendingWait = semaphore;
        gpu.PendingWaitStage = VkPipelineStageFlags.ColorAttachmentOutputBit;
        texture.ContentsUndefined = true;
        texture.LastUse = gpu.RecordingSerial;
    }

    /// <summary>Presents so far; a failed remake is not retried before the next one.</summary>
    private int presentCount, failedRecreateAt = -1;

    private void Recreate()
    {
        if (failedRecreateAt == presentCount)
            return;
        if (VulkanGpu.Stats)
            gpu.StatWaitSites += " swapchain-remade";
        gpu.WaitIdle();
        gpu.Retire(true);
        PresentOutOfDate = false;
        try
        {
            RecreateSwapchain();
        }
        catch (VkResultError)
        {
            // The window's surface went away (Android pausing) before the change reached SurfaceLost: this frame draws
            // into an image of its own, and the remake is tried again after the next present.
            failedRecreateAt = presentCount;
            stale = true;
        }
    }

    private void RecreateSwapchain()
    {
        var capabilities = gpu.Physical.GetSurfaceCapabilitiesKHR(Surface);
        var formats = new VkSurfaceFormatKHR[gpu.Physical.GetSurfaceFormatsKHR_Count(Surface)];
        gpu.Physical.GetSurfaceFormatsKHR_Write(Surface, formats);
        var chosen = formats.FirstOrDefault(f => f.Format is VkFormat.B8G8R8A8UNorm or VkFormat.R8G8B8A8UNorm, formats[0]);
        format = chosen.Format;
        var (width, height) = framebufferSize();
        requestedSize = (width, height);
        // Direct mode: framebuffer 0's rows are bottom first, so the compositor flips the image vertically (a mirror
        // turned half a turn) and also turns it to the display. Otherwise the present pass turns the picture to the
        // display's orientation (phones in landscape), so the compositor need not.
        const VkSurfaceTransformFlagsKHR flip = VkSurfaceTransformFlagsKHR.HorizontalMirrorRotate180BitKHR;
        const VkSurfaceTransformFlagsKHR turns = VkSurfaceTransformFlagsKHR.IdentityBitKHR | VkSurfaceTransformFlagsKHR.Rotate90BitKHR
            | VkSurfaceTransformFlagsKHR.Rotate180BitKHR | VkSurfaceTransformFlagsKHR.Rotate270BitKHR;
        const VkImageUsageFlags directUsage = VkImageUsageFlags.ColorAttachmentBit | VkImageUsageFlags.TransferSrcBit
            | VkImageUsageFlags.TransferDstBit | VkImageUsageFlags.SampledBit;
        direct = AllowDirect && (capabilities.SupportedTransforms & flip) != 0 && (capabilities.SupportedUsageFlags & directUsage) == directUsage;
        transform = direct ? flip
            : (capabilities.CurrentTransform & turns) != 0 && PreRotate ? capabilities.CurrentTransform
            : (capabilities.SupportedTransforms & VkSurfaceTransformFlagsKHR.IdentityBitKHR) != 0 ? VkSurfaceTransformFlagsKHR.IdentityBitKHR : capabilities.CurrentTransform;
        // Android reports the extent the way the display is turned now; images turned a quarter take the swapped size.
        extent = capabilities.CurrentExtent.Width > 0 && capabilities.CurrentExtent.Width != -1
            ? capabilities.CurrentExtent
            : new VkExtent2D(Math.Clamp(width, capabilities.MinImageExtent.Width, capabilities.MaxImageExtent.Width),
                Math.Clamp(height, capabilities.MinImageExtent.Height, capabilities.MaxImageExtent.Height));
        if ((transform & (VkSurfaceTransformFlagsKHR.Rotate90BitKHR | VkSurfaceTransformFlagsKHR.Rotate270BitKHR)) != 0)
            extent = new VkExtent2D(extent.Height, extent.Width);
        // Drawn into directly, the images must be the window's size.
        if (direct && (extent.Width != width || extent.Height != height))
        {
            direct = false;
            transform = (capabilities.CurrentTransform & turns) != 0 && PreRotate ? capabilities.CurrentTransform : VkSurfaceTransformFlagsKHR.IdentityBitKHR;
            if ((transform & (VkSurfaceTransformFlagsKHR.Rotate90BitKHR | VkSurfaceTransformFlagsKHR.Rotate270BitKHR)) != 0)
                extent = new VkExtent2D(extent.Height, extent.Width);
        }
        if (extent.Width <= 0 || extent.Height <= 0)
            return;
        var count = capabilities.MaxImageCount > 0 ? Math.Min(capabilities.MinImageCount + 1, capabilities.MaxImageCount) : capabilities.MinImageCount + 1;
        var modes = new VkPresentModeKHR[gpu.Physical.GetSurfacePresentModesKHR_Count(Surface)];
        gpu.Physical.GetSurfacePresentModesKHR_Write(Surface, modes);
        mode = VSync ? VkPresentModeKHR.FifoKHR
            : modes.Contains(VkPresentModeKHR.MailboxKHR) ? VkPresentModeKHR.MailboxKHR
            : modes.Contains(VkPresentModeKHR.ImmediateKHR) ? VkPresentModeKHR.ImmediateKHR : VkPresentModeKHR.FifoKHR;
        if (VulkanGpu.Stats)
            Console.Error.WriteLine($"[vk stats] surface current {capabilities.CurrentTransform} supported {capabilities.SupportedTransforms} extent {capabilities.CurrentExtent.Width}x{capabilities.CurrentExtent.Height}; swapchain {extent.Width}x{extent.Height} {transform} {mode}{(direct ? " direct" : "")} images {count} (min {capabilities.MinImageCount})");
        var composite = (capabilities.SupportedCompositeAlpha & VkCompositeAlphaFlagsKHR.OpaqueBitKHR) != 0 ? VkCompositeAlphaFlagsKHR.OpaqueBitKHR : VkCompositeAlphaFlagsKHR.InheritBitKHR;
        var info = new VkSwapchainCreateInfoKHR
        {
            Surface = Surface,
            MinImageCount = count,
            ImageFormat = format,
            ImageColorSpace = chosen.ColorSpace,
            ImageExtent = extent,
            ImageArrayLayers = 1,
            ImageUsage = direct ? directUsage : VkImageUsageFlags.TransferDstBit | VkImageUsageFlags.ColorAttachmentBit,
            ImageSharingMode = VkSharingMode.Exclusive,
            PreTransform = transform,
            CompositeAlpha = composite,
            PresentMode = mode,
            Clipped = true,
            OldSwapchain = swapchain
        };
        var next = gpu.Device.CreateSwapchainKHR(in info, null);
        presenter.DestroyTargets();
        ReleaseImageTextures();
        if (!swapchain.IsNull())
            gpu.Device.DestroySwapchainKHR(swapchain, null);
        swapchain = next;
        images = new VkImage[gpu.Device.GetSwapchainImagesKHR_Count(swapchain)];
        gpu.Device.GetSwapchainImagesKHR_Write(swapchain, images);
        if (direct)
            imageTextures = [.. images.Select(image => new TextureObject
            {
                Target = TextureTarget.Texture2D, Image = image, Format = GpuFormat.Rgba8, VkFormat = format,
                Aspect = VkImageAspectFlags.ColorBit, Width = extent.Width, Height = extent.Height, Levels = 1, DefinedLevels = 1,
                MinFilter = TextureFilterMode.Linear
            })];
        else
            presenter.SwapchainChanged(images, format, extent);
        DestroySemaphores();
        acquired = new VkSemaphore[images.Length + 1];
        finished = new VkSemaphore[images.Length];
        var semaphoreInfo = new VkSemaphoreCreateInfo();
        for (var i = 0; i < acquired.Length; i++)
            acquired[i] = gpu.Device.CreateSemaphore(in semaphoreInfo, null);
        for (var i = 0; i < finished.Length; i++)
            finished[i] = gpu.Device.CreateSemaphore(in semaphoreInfo, null);
        stale = false;
    }

    /// <summary>Forgets the textures over the swapchain's images (their views and framebuffers; the images are the
    /// swapchain's).</summary>
    private void ReleaseImageTextures()
    {
        foreach (var texture in imageTextures)
        {
            gpu.ForgetFramebuffersOf(texture);
            var views = texture.AttachmentViews.Values.Concat(texture.StorageViews.Values).Append(texture.SampleView).Where(view => !view.IsNull()).ToArray();
            texture.AttachmentViews.Clear();
            texture.StorageViews.Clear();
            texture.SampleView = default;
            texture.Image = default;
            texture.Version++;
            foreach (var view in views)
                gpu.Device.DestroyImageView(view, null);
            if (views.Length > 0)
                gpu.DescriptorGeneration++;
        }
        if (imageTextures.Any(texture => ReferenceEquals(texture, Color)))
            Color = null;
        imageTextures = [];
        acquiredImage = -1;
        TargetVersion++;
    }

    /// <summary>The window's native surface was replaced: a new Vulkan surface (and swapchain) is made at the next present.</summary>
    public void SurfaceLost()
    {
        if (RecreateSurface == null)
            return;
        gpu.WaitIdle();
        gpu.Retire(true);
        gpu.PendingWait = default;
        DestroySemaphores();
        presenter.DestroyTargets();
        ReleaseImageTextures();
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
        presentCount++;
        var (width, height) = framebufferSize();
        if (acquiredImage < 0 && (width <= 0 || height <= 0))
        {
            gpu.Submit();
            return;
        }
        if (acquiredImage < 0 && PresentOutOfDate)
        {
            PresentOutOfDate = false;
            stale = true;
        }
        // Compared with the size the swapchain was made for: the surface's own extent can differ (rotated displays), and
        // remaking the swapchain waits for the GPU to go idle.
        if (acquiredImage < 0 && (stale || swapchain.IsNull() || requestedSize != (width, height)))
            Recreate();
        if (swapchain.IsNull())
        {
            gpu.Submit();
            return;
        }
        // A frame that drew nothing still shows an image (acquired here in direct mode).
        EnsureTargets();
        var commands = gpu.OutsidePass();
        gpu.ProfileMark("present");
        int index;
        var wait = default(VkSemaphore);
        if (acquiredImage >= 0)
        {
            index = acquiredImage;
            var texture = imageTextures[acquiredImage];
            var barrier = VulkanGpu.ImageBarrier(texture, VkImageLayout.General, VkImageLayout.PresentSrcKHR);
            barrier.DstAccessMask = 0;
            commands.PipelineBarrier(VkPipelineStageFlags.AllCommandsBit, VkPipelineStageFlags.BottomOfPipeBit, 0, [], [],
                new ReadOnlySpan<VkImageMemoryBarrier>(&barrier, 1));
            texture.LastUse = gpu.RecordingSerial;
            acquiredImage = -1;
        }
        else
        {
            if (direct)
            {
                // Direct mode without an image (acquiring failed): nothing to show; the swapchain is remade next frame.
                stale = true;
                gpu.Submit();
                return;
            }
            wait = acquired[acquireIndex];
            acquireIndex = (acquireIndex + 1) % acquired.Length;
            var result = Acquire(wait, out index);
            if (result is VkResult.ErrorOutOfDateKHR or VkResult.ErrorSurfaceLostKHR || result < 0)
            {
                stale = true;
                gpu.Submit();
                return;
            }
            presenter.Record(commands, Color!, (int)index, extent, transform);
            Color!.LastUse = gpu.RecordingSerial;
        }
        // Like EGL's default swap behaviour: after a present the window's images hold nothing the next frame may rely on.
        Color!.ContentsUndefined = Depth!.ContentsUndefined = true;
        var signal = finished[index];
        gpu.ProfileFrameEnd();
        var presentCpuStarted = VulkanGpu.Stats ? ThreadCpuMilliseconds() : 0;
        // Submitted and presented on the submit thread where there is one.
        var presented = gpu.Submit(wait, signal, VkPipelineStageFlags.ColorAttachmentOutputBit, swapchain, index, this);
        if (VulkanGpu.Stats)
            gpu.StatWaitSites += $" (cpu {ThreadCpuMilliseconds() - presentCpuStarted:0.0})";
        // Only out-of-date remakes the swapchain. Android reports SUBOPTIMAL whenever the pre-transform does not match the
        // display's (the compositor then turns the image), which a remake would not change, and each remake waits for the GPU.
        if (presented is VkResult.ErrorOutOfDateKHR)
            stale = true;
        // At most two frames in flight.
        gpu.Throttle(2);
        gpu.FrameStats();
    }

    [System.Runtime.InteropServices.DllImport("libc", EntryPoint = "clock_gettime")]
    private static extern int ClockGetTime(int clock, out TimeSpec time);

    private struct TimeSpec
    {
        public long Seconds, Nanoseconds;
    }

    /// <summary>CPU time the calling thread has used (Linux and Android; 0 elsewhere), for telling a blocked call from a busy one.</summary>
    private static double ThreadCpuMilliseconds()
    {
        if (!OperatingSystem.IsLinux() && !OperatingSystem.IsAndroid())
            return 0;
        // CLOCK_THREAD_CPUTIME_ID
        return ClockGetTime(3, out var time) == 0 ? time.Seconds * 1e3 + time.Nanoseconds / 1e6 : 0;
    }

    /// <summary>A present on the submit thread found the swapchain out of date: it is remade before the next image.</summary>
    internal volatile bool PresentOutOfDate;

    /// <summary>Acquires the next image; a lost surface (Android pausing) comes back as an error result, not an exception.</summary>
    private VkResult Acquire(VkSemaphore semaphore, out int index)
    {
        try
        {
            var started = VulkanGpu.Stats ? System.Diagnostics.Stopwatch.GetTimestamp() : 0;
            // The swapchain is the submit thread's while it presents; an out-of-date present remakes it first.
            gpu.WaitForPresents();
            if (PresentOutOfDate)
            {
                PresentOutOfDate = false;
                stale = true;
                index = -1;
                return VkResult.ErrorOutOfDateKHR;
            }
            var result = gpu.Device.AcquireNextImageKHR(swapchain, nint.MaxValue, semaphore, default, out index);
            if (VulkanGpu.Stats)
                gpu.StatWaitSites += $" acquire {System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds:0.0}";
            return result;
        }
        catch (VkResultError)
        {
            index = -1;
            return VkResult.ErrorSurfaceLostKHR;
        }
    }

    private void DestroySemaphores()
    {
        foreach (var semaphore in acquired.Concat(finished))
            gpu.Device.DestroySemaphore(semaphore, null);
        acquired = finished = [];
    }

    public void Dispose()
    {
        gpu.WaitIdle();
        gpu.PendingWait = default;
        DestroySemaphores();
        presenter.Dispose();
        ReleaseImageTextures();
        if (!swapchain.IsNull())
            gpu.Device.DestroySwapchainKHR(swapchain, null);
        swapchain = default;
        offscreen?.Destroy(gpu);
        Depth?.Destroy(gpu);
        gpu.Instance.DestroySurfaceKHR(Surface, null);
    }
}
