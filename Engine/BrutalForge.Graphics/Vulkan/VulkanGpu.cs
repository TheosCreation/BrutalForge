using System.Runtime.InteropServices;
using System.Text;
using Brutal;
using Brutal.Numerics;
using Brutal.VulkanApi;
using Brutal.VulkanApi.Abstractions;

namespace BrutalForge.Graphics.Vulkan;

/// <summary>
/// <see cref="Gpu"/> on Vulkan 1.1: a state tracker that turns the immediate API into Vulkan. Render state set by calls
/// becomes pipelines (cached by state); binding a framebuffer and drawing begins render passes (ended when something must
/// happen outside one); textures, buffers and uniforms bound at a draw become a descriptor set.
/// </summary>
/// <remarks>
/// <para>Conventions are OpenGL's. Every image keeps memory rows bottom first, as OpenGL does: viewports are not flipped,
/// which mirrors the winding (pipelines take the opposite front face). Vertex shaders map depth from -1..1 to 0..1
/// (<see cref="SpirvCompiler"/>). Each window draws into its own image (OpenGL's framebuffer 0), blitted upside down into
/// the swapchain when presented.</para>
/// <para>Synchronisation is coarse and safe: images stay in the general layout, and a full memory barrier separates render
/// passes, transfers, compute work and submissions.</para>
/// <para>Work is recorded into a submission (an upload command buffer that runs first, then the main one). Submissions are
/// sent at present, or earlier when the CPU must wait for a result (reading pixels or buffers back, <see cref="Finish"/>).</para>
/// </remarks>
internal sealed unsafe partial class VulkanGpu : GpuApi
{
    internal readonly Instance Instance;
    internal readonly PhysicalDevice Physical;
    internal readonly Device Device;
    internal readonly Queue Queue;
    internal readonly int QueueFamily;
    internal readonly VkPhysicalDeviceProperties Properties;
    internal readonly VkPhysicalDeviceFeatures Features;
    internal readonly string DeviceName;
    private readonly VkCommandPool commandPool;
    private readonly VkPipelineCache pipelineCache;
    internal readonly bool DrawParameters;
    /// <summary>BRUTALFORGE_VULKAN_TRACE=1 logs render passes and draws to stderr.</summary>
    internal static readonly bool Trace = Environment.GetEnvironmentVariable("BRUTALFORGE_VULKAN_TRACE") == "1";
    /// <summary>BRUTALFORGE_VULKAN_STATS=1 logs per-frame counts (pipelines made, descriptor sets, passes, submissions, draws).</summary>
    internal static readonly bool Stats = Environment.GetEnvironmentVariable("BRUTALFORGE_VULKAN_STATS") == "1";
    internal int StatPipelines, StatSets, StatPasses, StatSubmits, StatDraws, StatUploadsInPass, StatFrames, StatPipelineBinds, StatSetBinds, StatVertexBinds, StatBarriers;
    private readonly System.Diagnostics.Stopwatch statClock = System.Diagnostics.Stopwatch.StartNew();

    /// <summary>Called once per presented frame.</summary>
    internal void FrameStats()
    {
        StatFrames++;
        if (!Stats)
            return;
        Console.Error.WriteLine($"[vk stats] frame {StatFrames} {statClock.Elapsed.TotalMilliseconds:0.0} ms: pipelines {StatPipelines}, sets {StatSets}, passes {StatPasses}, submits {StatSubmits}, draws {StatDraws}, in-order copies {StatUploadsInPass}, binds: pipeline {StatPipelineBinds} set {StatSetBinds} vertex {StatVertexBinds}, barriers {Barriers}");
        statClock.Restart();
        StatPipelines = StatSets = StatPasses = StatSubmits = StatDraws = StatUploadsInPass = StatPipelineBinds = StatSetBinds = StatVertexBinds = Barriers = 0;
    }

    public override GraphicsBackend Backend => GraphicsBackend.Vulkan;

    /// <summary>Creates the instance and device; <paramref name="surfaceFor"/> makes a surface for a candidate GPU's
    /// present check (the first window's).</summary>
    public VulkanGpu(IEnumerable<string> instanceExtensions, Func<Instance, VkSurfaceKHR> surfaceFor, out VkSurfaceKHR firstSurface)
    {
        var extensions = new HashSet<string>(instanceExtensions);
        var layers = new HashSet<string>();
        if (Environment.GetEnvironmentVariable("BRUTALFORGE_VULKAN_VALIDATION") == "1")
        {
            if (LayerAvailable("VK_LAYER_KHRONOS_validation"))
                layers.Add("VK_LAYER_KHRONOS_validation");
            else
                Console.Error.WriteLine("Vulkan validation was asked for, but VK_LAYER_KHRONOS_validation is not installed (it comes with the Vulkan SDK).");
        }
        var name = Encoding.UTF8.GetBytes("BrutalForge\0");
        fixed (byte* namePointer = name)
            Instance = Brutal.VulkanApi.Vulkan.CreateInstance(new Instance.CreateInfo
            {
                AppInfo = new VkApplicationInfo
                {
                    ApplicationName = namePointer,
                    EngineName = namePointer,
                    ApiVersion = Brutal.VulkanApi.Vulkan.MakeApiVersion(0, 1, 1, 0)
                },
                EnabledExtensions = extensions,
                EnabledLayers = layers
            });
        firstSurface = surfaceFor(Instance);
        PhysicalDevice? chosen = null;
        var family = -1;
        var preferred = Environment.GetEnvironmentVariable("BRUTALFORGE_VULKAN_DEVICE");
        foreach (var candidate in Instance.PhysicalDevices.OrderBy(d => d.GetProperties().DeviceType == VkPhysicalDeviceType.DiscreteGpu ? 0 : 1))
        {
            if (!candidate.SupportsExtension("VK_KHR_swapchain"))
                continue;
            if (preferred != null && !Name(candidate.GetProperties()).Contains(preferred, StringComparison.OrdinalIgnoreCase))
                continue;
            var families = new VkQueueFamilyProperties[candidate.GetQueueFamilyProperties_Count()];
            candidate.GetQueueFamilyProperties_Write(families);
            for (var f = 0; f < families.Length; f++)
                if ((families[f].QueueFlags & VkQueueFlags.GraphicsBit) != 0 && (families[f].QueueFlags & VkQueueFlags.ComputeBit) != 0
                    && candidate.GetSurfaceSupportKHR(f, firstSurface))
                {
                    family = f;
                    break;
                }
            if (family >= 0)
            {
                chosen = candidate;
                break;
            }
        }
        Physical = chosen ?? throw new PlatformNotSupportedException("No GPU can draw into the window with Vulkan.");
        QueueFamily = family;
        Properties = Physical.GetProperties();
        DeviceName = Name(Properties);
        var supported = Physical.GetFeatures();
        // The features the engine's shaders and draws use, where the GPU has them.
        var enabled = new VkPhysicalDeviceFeatures
        {
            MultiDrawIndirect = supported.MultiDrawIndirect,
            DrawIndirectFirstInstance = supported.DrawIndirectFirstInstance,
            FillModeNonSolid = supported.FillModeNonSolid,
            DepthClamp = supported.DepthClamp,
            SamplerAnisotropy = supported.SamplerAnisotropy,
            TextureCompressionBC = supported.TextureCompressionBC,
            TextureCompressionETC2 = supported.TextureCompressionETC2,
            FragmentStoresAndAtomics = supported.FragmentStoresAndAtomics,
            VertexPipelineStoresAndAtomics = supported.VertexPipelineStoresAndAtomics,
            IndependentBlend = supported.IndependentBlend,
            ShaderStorageImageExtendedFormats = supported.ShaderStorageImageExtendedFormats,
            ShaderStorageImageWriteWithoutFormat = supported.ShaderStorageImageWriteWithoutFormat,
            ShaderClipDistance = supported.ShaderClipDistance,
            ImageCubeArray = supported.ImageCubeArray,
            LargePoints = supported.LargePoints,
            ShaderImageGatherExtended = supported.ShaderImageGatherExtended,
            ShaderSampledImageArrayDynamicIndexing = supported.ShaderSampledImageArrayDynamicIndexing,
        };
        Features = enabled;
        // gl_VertexID, gl_InstanceID and gl_BaseInstance (Vulkan's relaxed GLSL rules) need shader draw parameters.
        var drawParameters = new VkPhysicalDeviceShaderDrawParametersFeatures();
        var features2 = new VkPhysicalDeviceFeatures2 { Next = &drawParameters };
        Physical.GetFeatures2(ref features2);
        DrawParameters = drawParameters.ShaderDrawParameters;
        var enableDrawParameters = new VkPhysicalDeviceShaderDrawParametersFeatures { ShaderDrawParameters = DrawParameters };
        var priority = 1f;
        var queueInfo = new VkDeviceQueueCreateInfo { QueueFamilyIndex = family, QueueCount = 1, QueuePriorities = &priority };
        var deviceExtensions = new HashSet<string> { "VK_KHR_swapchain" };
        Device = Physical.CreateDevice(new Device.CreateInfo
        {
            Extensions = deviceExtensions,
            QueueCreateInfos = new ReadOnlySpan<VkDeviceQueueCreateInfo>(&queueInfo, 1),
            Features = &enabled,
            Next = &enableDrawParameters
        });
        Queue = Device.GetQueue(family, 0);
        var poolInfo = new VkCommandPoolCreateInfo { Flags = VkCommandPoolCreateFlags.ResetCommandBufferBit, QueueFamilyIndex = family };
        commandPool = Device.CreateCommandPool(ref poolInfo, null);
        pipelineCache = LoadPipelineCache();
        memoryProperties = Physical.GetMemoryProperties();
        BufferAlignment = Math.Max(256, (int)Math.Max(Properties.Limits.MinUniformBufferOffsetAlignment.Value,
            Math.Max(Properties.Limits.MinStorageBufferOffsetAlignment.Value, Properties.Limits.MinTexelBufferOffsetAlignment.Value)));
        InitializeFormats();
        BeginSubmission();
        InitializeObjects();
    }

    private static string Name(VkPhysicalDeviceProperties properties)
    {
        var bytes = new ReadOnlySpan<byte>(properties.DeviceName, 256);
        var length = bytes.IndexOf((byte)0);
        return Encoding.UTF8.GetString(length < 0 ? bytes : bytes[..length]);
    }

    private static bool LayerAvailable(string name)
    {
        var layers = new VkLayerProperties[Brutal.VulkanApi.Vulkan.EnumerateInstanceLayerProperties_Count()];
        Brutal.VulkanApi.Vulkan.EnumerateInstanceLayerProperties_Write(layers);
        foreach (var layer in layers)
        {
            var bytes = new ReadOnlySpan<byte>(layer.LayerName, 256);
            var length = bytes.IndexOf((byte)0);
            if (Encoding.UTF8.GetString(length < 0 ? bytes : bytes[..length]) == name)
                return true;
        }
        return false;
    }

    // ---- Pipeline cache (kept between runs, as drivers compile pipelines slowly) ----

    private static string PipelineCachePath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData,
        Environment.SpecialFolderOption.Create), "BrutalForge", "ShaderCache", "vulkan-pipelines.bin");

    private VkPipelineCache LoadPipelineCache()
    {
        byte[] data = [];
        try
        {
            if (File.Exists(PipelineCachePath))
                data = File.ReadAllBytes(PipelineCachePath);
        }
        catch (IOException) { }
        fixed (byte* pointer = data)
        {
            var info = new VkPipelineCacheCreateInfo { InitialDataSize = (nuint)data.Length, InitialData = data.Length > 0 ? pointer : null };
            return Device.CreatePipelineCache(ref info, null);
        }
    }

    private void SavePipelineCache()
    {
        try
        {
            var size = (int)Device.GetPipelineCacheData_Count(pipelineCache);
            if (size == 0)
                return;
            var data = new byte[size];
            Device.GetPipelineCacheData_Write(pipelineCache, data);
            Directory.CreateDirectory(Path.GetDirectoryName(PipelineCachePath)!);
            File.WriteAllBytes(PipelineCachePath, data);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }

    // ---- Submissions ----

    /// <summary>Recorded work and what it uses, released once the GPU has finished it.</summary>
    internal sealed class Submission
    {
        public CommandBuffer Upload, Main;
        public VkFence Fence;
        public ulong Serial;
        public bool UploadBegun;
        public readonly List<Action> Releases = [];
        public readonly List<VkDescriptorPool> DescriptorPools = [];
        public readonly List<Allocation> Transient = [];
        public readonly List<(VkSemaphore Wait, VkSemaphore Signal, VulkanSwapchain Swapchain)> Presents = [];
    }

    private readonly Queue<Submission> idleSubmissions = new();
    private readonly List<Submission> pendingSubmissions = [];
    internal Submission Current = null!;
    /// <summary>Serial of the submission being recorded; work up to <see cref="completedSerial"/> has finished.</summary>
    internal ulong RecordingSerial => Current.Serial;
    private ulong nextSerial = 1, completedSerial;
    internal ulong CompletedSerial => completedSerial;

    private void BeginSubmission()
    {
        if (!idleSubmissions.TryDequeue(out var submission))
        {
            submission = new Submission();
            Span<CommandBuffer> buffers = stackalloc CommandBuffer[2];
            Device.AllocateCommandBuffers(new VkCommandBufferAllocateInfo { CommandPool = commandPool, Level = VkCommandBufferLevel.Primary }, buffers);
            submission.Upload = buffers[0];
            submission.Main = buffers[1];
            var fenceInfo = new VkFenceCreateInfo();
            submission.Fence = Device.CreateFence(ref fenceInfo, null);
        }
        submission.Serial = nextSerial++;
        submission.UploadBegun = false;
        submission.Main.Reset();
        submission.Main.Begin(VkCommandBufferUsageFlags.OneTimeSubmitBit);
        // After everything earlier submissions did: submissions on one queue may overlap otherwise (the next frame's cluster
        // cull rewrote indirect commands, and its passes render targets, while the previous frame's draws still read them).
        FullBarrier(submission.Main);
        Current = submission;
        commands = submission.Main;
        ResetRecordingState();
    }

    /// <summary>The upload command buffer of the submission being recorded, run before its main one: copies into
    /// resources no recorded command has used yet go here, so they need not interrupt a render pass.</summary>
    internal CommandBuffer UploadCommands
    {
        get
        {
            if (!Current.UploadBegun)
            {
                Current.Upload.Reset();
                Current.Upload.Begin(VkCommandBufferUsageFlags.OneTimeSubmitBit);
                // After everything earlier submissions did.
                FullBarrier(Current.Upload);
                Current.UploadBegun = true;
            }
            return Current.Upload;
        }
    }

    internal static int Barriers;

    internal static void FullBarrier(CommandBuffer buffer)
    {
        Barriers++;
        var barrier = new VkMemoryBarrier
        {
            SrcAccessMask = VkAccessFlags.MemoryWriteBit,
            DstAccessMask = VkAccessFlags.MemoryReadBit | VkAccessFlags.MemoryWriteBit
        };
        buffer.PipelineBarrier(VkPipelineStageFlags.AllCommandsBit, VkPipelineStageFlags.AllCommandsBit, 0,
            new ReadOnlySpan<VkMemoryBarrier>(&barrier, 1), [], []);
    }

    /// <summary>Sends the recorded work to the GPU and starts recording a new submission.</summary>
    internal void Submit(VkSemaphore wait = default, VkSemaphore signal = default, VkPipelineStageFlags waitStage = VkPipelineStageFlags.TransferBit)
    {
        EndPass();
        StatSubmits++;
        if (Stats)
            FrameStats();
        var submission = Current;
        Span<VkCommandBuffer> handles = stackalloc VkCommandBuffer[2];
        var count = 0;
        if (submission.UploadBegun)
        {
            FullBarrier(submission.Upload);
            submission.Upload.End();
            handles[count++] = submission.Upload.Handle;
        }
        submission.Main.End();
        handles[count++] = submission.Main.Handle;
        fixed (VkCommandBuffer* handlePointer = handles)
        {
            var info = new VkSubmitInfo
            {
                CommandBufferCount = count,
                CommandBuffers = handlePointer,
                WaitSemaphoreCount = wait.IsNull() ? 0 : 1,
                WaitSemaphores = &wait,
                WaitDstStageMask = &waitStage,
                SignalSemaphoreCount = signal.IsNull() ? 0 : 1,
                SignalSemaphores = &signal
            };
            Queue.Submit(new Span<VkSubmitInfo>(&info, 1), submission.Fence);
        }
        pendingSubmissions.Add(submission);
        BeginSubmission();
        Retire(false);
    }

    /// <summary>Recycles submissions the GPU has finished; with <paramref name="wait"/>, waits for all of them.</summary>
    internal void Retire(bool wait)
    {
        for (var i = 0; i < pendingSubmissions.Count; i++)
        {
            var submission = pendingSubmissions[i];
            var fence = submission.Fence;
            if (wait)
                Device.WaitForFences(new ReadOnlySpan<VkFence>(&fence, 1), true, nint.MaxValue);
            else if (Device.GetFenceStatus(fence) != VkResult.Success)
                continue;
            Device.ResetFences(new ReadOnlySpan<VkFence>(&fence, 1));
            Release(submission);
            completedSerial = Math.Max(completedSerial, submission.Serial);
            pendingSubmissions.RemoveAt(i--);
            idleSubmissions.Enqueue(submission);
        }
    }

    /// <summary>Waits until the submission with <paramref name="serial"/> has finished (submitting it first if it is the one
    /// being recorded).</summary>
    internal void WaitFor(ulong serial)
    {
        if (serial <= completedSerial)
            return;
        if (serial >= RecordingSerial)
            Submit();
        foreach (var submission in pendingSubmissions.ToArray())
        {
            if (submission.Serial > serial)
                continue;
            var fence = submission.Fence;
            Device.WaitForFences(new ReadOnlySpan<VkFence>(&fence, 1), true, nint.MaxValue);
        }
        Retire(false);
    }

    /// <summary>Waits while more than <paramref name="maximum"/> submissions are in flight (frame pacing).</summary>
    internal void Throttle(int maximum)
    {
        while (pendingSubmissions.Count > maximum)
        {
            var fence = pendingSubmissions[0].Fence;
            Device.WaitForFences(new ReadOnlySpan<VkFence>(&fence, 1), true, nint.MaxValue);
            Retire(false);
        }
    }

    private void Release(Submission submission)
    {
        foreach (var release in submission.Releases)
            release();
        submission.Releases.Clear();
        foreach (var pool in submission.DescriptorPools)
        {
            Device.ResetDescriptorPool(pool, default);
            freeDescriptorPools.Push(pool);
        }
        submission.DescriptorPools.Clear();
        foreach (var allocation in submission.Transient)
            Free(allocation);
        submission.Transient.Clear();
    }

    /// <summary>Destroys a Vulkan object once the work recorded so far has finished.</summary>
    internal void Defer(Action release) => Current.Releases.Add(release);

    public override void Finish()
    {
        Submit();
        Retire(true);
    }

    public override void Flush()
    {
        // Recording continues into the same submission: sending it now would only split the frame.
    }

    public override bool HasExtension(string name) => false;
    public override GpuError GetError() => GpuError.None;

    public override string GetString(StringName name) => name switch
    {
        StringName.Renderer => DeviceName,
        StringName.Vendor => Properties.VendorID switch { 0x10DE => "NVIDIA", 0x1002 => "AMD", 0x8086 => "Intel", 0x13B5 => "ARM", 0x5143 => "Qualcomm", _ => "Vulkan" },
        StringName.Version => $"Vulkan {Brutal.VulkanApi.Vulkan.ApiVersionMajor(Properties.ApiVersion)}.{Brutal.VulkanApi.Vulkan.ApiVersionMinor(Properties.ApiVersion)}.{Brutal.VulkanApi.Vulkan.ApiVersionPatch(Properties.ApiVersion)}",
        StringName.ShadingLanguageVersion => "4.50 (SPIR-V)",
        _ => ""
    };

    public override bool Supports(GpuFeature feature) => feature switch
    {
        GpuFeature.MultiDrawIndirect => true,
        GpuFeature.BaseInstance => true,
        GpuFeature.Compute => Features.FragmentStoresAndAtomics || true,
        GpuFeature.TimerQueries => Properties.Limits.TimestampComputeAndGraphics,
        GpuFeature.PolygonModeLine => Features.FillModeNonSolid,
        GpuFeature.BufferReadback => true,
        GpuFeature.S3tcTextures => Features.TextureCompressionBC,
        GpuFeature.TextureBuffers => true,
        GpuFeature.OcclusionQueries => true,
        _ => false
    };

    // ---- Disposal ----

    public void Dispose()
    {
        Submit();
        Retire(true);
        Device.WaitIdle();
        SavePipelineCache();
        DisposeObjects();
        foreach (var submission in idleSubmissions)
            Device.DestroyFence(submission.Fence, null);
        foreach (var pool in freeDescriptorPools.Concat(descriptorPools))
            Device.DestroyDescriptorPool(pool, null);
        Device.DestroyPipelineCache(pipelineCache, null);
        Device.DestroyCommandPool(commandPool, null);
        DisposeMemory();
        Device.Dispose();
        Instance.Dispose();
    }
}
