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
    internal string StatWaitSites = "";
    internal double StatWaitMs;
    internal int StatPipelines, StatSets, StatPasses, StatSubmits, StatDraws, StatUploadsInPass, StatFrames, StatPipelineBinds, StatSetBinds, StatVertexBinds, StatBarriers;
    private readonly System.Diagnostics.Stopwatch statClock = System.Diagnostics.Stopwatch.StartNew();

    /// <summary>Called once per presented frame.</summary>
    internal void FrameStats()
    {
        StatFrames++;
        if (!Stats)
            return;
        Console.Error.WriteLine($"[vk stats] frame {StatFrames} {statClock.Elapsed.TotalMilliseconds:0.0} ms: pipelines {StatPipelines}, sets {StatSets}, passes {StatPasses}, submits {StatSubmits}, draws {StatDraws}, in-order copies {StatUploadsInPass}, binds: pipeline {StatPipelineBinds} set {StatSetBinds} vertex {StatVertexBinds}, barriers {Barriers}, waits {StatWaitMs:0.0} ms:{StatWaitSites}");
        StatWaitSites = "";
        StatWaitMs = 0;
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
            {
                layers.Add("VK_LAYER_KHRONOS_validation");
                // The world shader always declares its G-buffer outputs; forward passes attach only colour 0. Unattached
                // outputs are discarded, as in OpenGL, so this report says nothing about a bug.
                if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("VK_LAYER_MESSAGE_ID_FILTER")))
                    Environment.SetEnvironmentVariable("VK_LAYER_MESSAGE_ID_FILTER", "Undefined-Value-ShaderOutputNotConsumed");
            }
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
            if (!candidate.SupportsExtension("VK_KHR_swapchain"u8))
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
        commandPool = Device.CreateCommandPool(in poolInfo, null);
        pipelineCache = LoadPipelineCache();
        memoryProperties = Physical.GetMemoryProperties();
        BufferAlignment = Math.Max(256, (int)Math.Max(Properties.Limits.MinUniformBufferOffsetAlignment.Value,
            Math.Max(Properties.Limits.MinStorageBufferOffsetAlignment.Value, Properties.Limits.MinTexelBufferOffsetAlignment.Value)));
        InitializeFormats();
        BeginSubmission();
        InitializeObjects();
        StartSubmitThread();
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
            return Device.CreatePipelineCache(in info, null);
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
        /// <summary>The upload command buffer holds copies: it starts with a full barrier (after earlier submissions' use of
        /// their destinations) and ends with one (before this submission's use).</summary>
        public bool UploadCopies;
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
            submission.Fence = Device.CreateFence(in fenceInfo, null);
        }
        submission.Serial = nextSerial++;
        submission.UploadBegun = submission.UploadCopies = false;
        submission.Main.Reset();
        submission.Main.Begin(VkCommandBufferUsageFlags.OneTimeSubmitBit);
        // After everything earlier submissions did: submissions on one queue may overlap otherwise (the next frame's cluster
        // cull rewrote indirect commands, and its passes render targets, while the previous frame's draws still read them).
        // Vertex work is left out, so tile-based GPUs shade the next frame's vertices while the last frame's fragments
        // finish, as OpenGL drivers do. It only reads: what earlier dispatches, copies and storage writes made is behind a
        // full barrier already, and attachments a vertex stage samples go through ResolveVertexHazard.
        PassEndBarrier(submission.Main);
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
            var upload = QueryResetCommands;
            if (!Current.UploadCopies)
            {
                // After everything earlier submissions did.
                FullBarrier(upload);
                Current.UploadCopies = true;
            }
            return upload;
        }
    }

    /// <summary>The upload command buffer for query resets, which need no barrier.</summary>
    internal CommandBuffer QueryResetCommands
    {
        get
        {
            if (!Current.UploadBegun)
            {
                Current.Upload.Reset();
                Current.Upload.Begin(VkCommandBufferUsageFlags.OneTimeSubmitBit);
                Current.UploadBegun = true;
            }
            return Current.Upload;
        }
    }

    internal static int Barriers;
    /// <summary>Full barriers recorded so far (never reset, unlike <see cref="Barriers"/>).</summary>
    internal static long FullBarrierSerial;

    internal static void FullBarrier(CommandBuffer buffer)
    {
        Barriers++;
        FullBarrierSerial++;
        var barrier = new VkMemoryBarrier
        {
            SrcAccessMask = VkAccessFlags.MemoryWriteBit,
            DstAccessMask = VkAccessFlags.MemoryReadBit | VkAccessFlags.MemoryWriteBit
        };
        buffer.PipelineBarrier(VkPipelineStageFlags.AllCommandsBit, VkPipelineStageFlags.AllCommandsBit, 0,
            new ReadOnlySpan<VkMemoryBarrier>(&barrier, 1), [], []);
    }

    /// <summary>Sends the recorded work to the GPU and starts recording a new submission.</summary>
    /// <summary>A semaphore the next submission waits for (a swapchain image acquired mid-frame, drawn into directly).</summary>
    internal VkSemaphore PendingWait;
    internal VkPipelineStageFlags PendingWaitStage;

    /// <param name="present">A swapchain to present <paramref name="imageIndex"/> of after the work (waiting for
    /// <paramref name="signal"/>); the result is the present's when it was made here (see <see cref="Enqueue"/>).</param>
    internal VkResult Submit(VkSemaphore wait = default, VkSemaphore signal = default, VkPipelineStageFlags waitStage = VkPipelineStageFlags.TransferBit,
        VkSwapchainKHR present = default, int imageIndex = 0, VulkanSwapchain? presenter = null)
    {
        EndPass();
        if (wait.IsNull() && !PendingWait.IsNull())
            (wait, waitStage) = (PendingWait, PendingWaitStage);
        PendingWait = default;
        StatSubmits++;
        if (Stats)
            FrameStats();
        var submission = Current;
        Span<VkCommandBuffer> handles = stackalloc VkCommandBuffer[2];
        var count = 0;
        if (submission.UploadBegun)
        {
            // The barrier at the start of Main leaves vertex input out: copies are made visible here.
            if (submission.UploadCopies)
                FullBarrier(submission.Upload);
            submission.Upload.End();
            handles[count++] = submission.Upload.Handle;
        }
        submission.Main.End();
        handles[count++] = submission.Main.Handle;
        var submitStarted = Stats ? System.Diagnostics.Stopwatch.GetTimestamp() : 0;
        var presented = Enqueue(new QueuedSubmission(submission.Serial, handles[0], handles[1], count, wait, waitStage, signal, submission.Fence, present, imageIndex, presenter));
        if (Stats)
            StatWaitSites += $" submit{(present.IsNull() ? "" : "+present")} {System.Diagnostics.Stopwatch.GetElapsedTime(submitStarted).TotalMilliseconds:0.0}";
        pendingSubmissions.Add(submission);
        Retire(false);
        var beginStarted = Stats ? System.Diagnostics.Stopwatch.GetTimestamp() : 0;
        BeginSubmission();
        if (Stats)
            StatWaitSites += $" begin {System.Diagnostics.Stopwatch.GetElapsedTime(beginStarted).TotalMilliseconds:0.0}";
        return presented;
    }

    /// <summary>Recycles submissions the GPU has finished; with <paramref name="wait"/>, waits for all of them.</summary>
    internal void Retire(bool wait)
    {
        var retired = 0;
        for (; retired < pendingSubmissions.Count; retired++)
        {
            var submission = pendingSubmissions[retired];
            var fence = submission.Fence;
            if (!Submitted(submission.Serial, wait))
                break;
            if (wait)
                Device.WaitForFences(new ReadOnlySpan<VkFence>(&fence, 1), true, nint.MaxValue);
            else if (Device.GetFenceStatus(fence) != VkResult.Success)
                break;
            Device.ResetFences(new ReadOnlySpan<VkFence>(&fence, 1));
            Release(submission);
            completedSerial = Math.Max(completedSerial, submission.Serial);
            idleSubmissions.Enqueue(submission);
        }
        if (retired > 0)
            pendingSubmissions.RemoveRange(0, retired);
    }

    /// <summary>Waits until the submission with <paramref name="serial"/> has finished (submitting it first if it is the one
    /// being recorded).</summary>
    internal void WaitFor(ulong serial, [System.Runtime.CompilerServices.CallerMemberName] string caller = "")
    {
        if (serial <= completedSerial)
            return;
        var started = Stats ? System.Diagnostics.Stopwatch.GetTimestamp() : 0;
        if (serial >= RecordingSerial)
        {
            if (Stats)
                StatWaitSites += $" {caller}(submit)";
            Submit();
        }
        if (Stats)
            StatWaitSites += $" {caller}";
        // A queue fence covers earlier submissions on the same queue. Wait once for the newest required fence.
        for (var i = pendingSubmissions.Count - 1; i >= 0; i--)
        {
            var submission = pendingSubmissions[i];
            if (submission.Serial > serial)
                continue;
            var fence = submission.Fence;
            Submitted(submission.Serial, true);
            Device.WaitForFences(new ReadOnlySpan<VkFence>(&fence, 1), true, nint.MaxValue);
            break;
        }
        Retire(false);
        if (Stats)
            StatWaitMs += System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds;
    }

    /// <summary>The last submission of each frame still in flight (see <see cref="Throttle"/>).</summary>
    private readonly Queue<ulong> frameEnds = new();

    /// <summary>Ends a frame (just submitted) and waits while more than <paramref name="maximum"/> frames are in flight
    /// (frame pacing). A frame may take several submissions (reads back, for one).</summary>
    internal void Throttle(int maximum)
    {
        frameEnds.Enqueue(RecordingSerial - 1);
        while (frameEnds.Count > maximum)
            WaitFor(frameEnds.Dequeue());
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
        WaitIdle();
        StopSubmitThread();
        SavePipelineCache();
        DisposeProfile();
        DisposeBlitDraw();
        DisposeObjects();
        // DisposeObjects queues releases on the fresh recording. The queue is idle and this recording is discarded.
        Release(Current);
        Device.DestroyFence(Current.Fence, null);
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
