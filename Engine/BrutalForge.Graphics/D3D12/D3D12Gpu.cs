using System.Runtime.Versioning;
using Vortice.Direct3D12;
using Vortice.Direct3D12.Debug;
using Vortice.DXGI;

namespace BrutalForge.Graphics.D3D12;

/// <summary>
/// <see cref="Gpu"/> on Direct3D 12: a state tracker like the Vulkan backend's (see GRAPHICS.md). Render state set by calls
/// becomes pipeline state objects (cached by state); the resources bound at a draw become root arguments and descriptor
/// tables written into shader-visible heaps; resource states are tracked per subresource and changed with transition
/// barriers just before the command that needs them.
/// </summary>
/// <remarks>
/// <para>Conventions are OpenGL's, as on Vulkan: every texture keeps memory rows bottom first; vertex shaders negate
/// clip-space Y (see <see cref="HlslCompiler"/>) so the rasteriser writes OpenGL's bottom row into memory row 0, which
/// mirrors the winding (pipelines take the opposite front face); vertex shaders map depth from -1..1 to 0..1. Each window
/// draws into its own texture (OpenGL's framebuffer 0), drawn upside down into the swapchain when presented.</para>
/// <para>Buffers live in GPU memory and are written by copies from upload memory recorded in order, so an update never
/// changes what earlier draws read. Buffers the CPU reads back (pixel pack, readback usage) live in cached CPU memory.</para>
/// <para>Work is recorded into one command list per submission, sent at present or when the CPU must wait for a result.</para>
/// </remarks>
[SupportedOSPlatform("windows")]
internal sealed unsafe partial class D3D12Gpu : GpuApi
{
    internal readonly IDXGIFactory4 Factory;
    internal readonly IDXGIAdapter1 Adapter;
    internal readonly ID3D12Device Device;
    internal readonly ID3D12CommandQueue Queue;
    private readonly ID3D12Fence fence;
    private readonly AutoResetEvent fenceEvent = new(false);
    internal readonly string DeviceName;
    private readonly uint vendorId;
    internal readonly bool AllowTearing;
    private readonly ID3D12InfoQueue? infoQueue;
    /// <summary>BRUTALFORGE_D3D12_DEBUG=1 turns on the Direct3D 12 debug layer (Graphics Tools must be installed) and logs its messages.</summary>
    internal static readonly bool Debug = Environment.GetEnvironmentVariable("BRUTALFORGE_D3D12_DEBUG") == "1";
    /// <summary>BRUTALFORGE_D3D12_STATS=1 logs per-frame counts (pipelines made, tables written, submissions, draws).</summary>
    internal static readonly bool Stats = Environment.GetEnvironmentVariable("BRUTALFORGE_D3D12_STATS") == "1";
    internal int StatPipelines, StatTables, StatSubmits, StatDraws, StatBarriers, StatCopies;
    internal long StatConstantBytes;
    private readonly System.Diagnostics.Stopwatch statClock = System.Diagnostics.Stopwatch.StartNew();

    public override GraphicsBackend Backend => GraphicsBackend.Direct3D12;

    /// <summary>True when this system has a Direct3D 12 GPU (feature level 11.0 or later).</summary>
    public static bool Available
    {
        get
        {
            try
            {
                return OperatingSystem.IsWindows() && Vortice.Direct3D12.D3D12.IsSupported(Vortice.Direct3D.FeatureLevel.Level_11_0);
            }
            catch (Exception error) when (error is DllNotFoundException or EntryPointNotFoundException or System.Runtime.InteropServices.SEHException)
            {
                return false;
            }
        }
    }

    public D3D12Gpu()
    {
        if (Debug && Vortice.Direct3D12.D3D12.D3D12GetDebugInterface(out ID3D12Debug? debug).Success && debug != null)
        {
            debug.EnableDebugLayer();
            debug.Dispose();
        }
        Factory = DXGI.CreateDXGIFactory2<IDXGIFactory4>(Debug);
        var preferred = Environment.GetEnvironmentVariable("BRUTALFORGE_D3D12_DEVICE");
        ID3D12Device? created = null;
        IDXGIAdapter1? chosen = null;
        var adapters = new List<IDXGIAdapter1>();
        for (uint i = 0; Factory.EnumAdapters1(i, out var adapter).Success; i++)
            adapters.Add(adapter);
        // Discrete GPUs (most dedicated memory) first; software adapters last.
        foreach (var adapter in adapters.OrderBy(a => (a.Description1.Flags & AdapterFlags.Software) != 0 ? 1 : 0)
                     .ThenByDescending(a => (ulong)(nuint)a.Description1.DedicatedVideoMemory))
        {
            var description = adapter.Description1;
            if (created != null || (description.Flags & AdapterFlags.Software) != 0
                || preferred != null && !description.Description.Contains(preferred, StringComparison.OrdinalIgnoreCase))
                continue;
            if (Vortice.Direct3D12.D3D12.D3D12CreateDevice(adapter, Vortice.Direct3D.FeatureLevel.Level_11_0, out ID3D12Device? device).Success && device != null)
            {
                created = device;
                chosen = adapter;
            }
        }
        foreach (var adapter in adapters)
            if (!ReferenceEquals(adapter, chosen))
                adapter.Dispose();
        Device = created ?? throw new PlatformNotSupportedException("No GPU can draw with Direct3D 12.");
        Adapter = chosen!;
        DeviceName = Adapter.Description1.Description.TrimEnd('\0');
        vendorId = Adapter.Description1.VendorId;
        using (var factory5 = Factory.QueryInterfaceOrNull<IDXGIFactory5>())
            AllowTearing = factory5?.PresentAllowTearing ?? false;
        if (Debug)
            infoQueue = Device.QueryInterfaceOrNull<ID3D12InfoQueue>();
        Queue = Device.CreateCommandQueue(CommandListType.Direct);
        fence = Device.CreateFence(0);
        StartSubmitThread();
        InitializeFeatures();
        InitializeDescriptors();
        BeginSubmission();
        InitializeObjects();
    }

    // ---- Submissions ----

    /// <summary>Recorded work and what it uses, released once the GPU has finished it.</summary>
    internal sealed class Submission
    {
        public ID3D12CommandAllocator Allocator = null!;
        public ID3D12GraphicsCommandList List = null!;
        public ulong Serial;
        public readonly List<Action> Releases = [];
        public readonly List<IDisposable> Disposals = [];
        public readonly List<Allocation> Transient = [];
        /// <summary>Where the descriptor rings stood when the submission was sent.</summary>
        public long ViewRingEnd, SamplerRingEnd;
    }

    private readonly Queue<Submission> idleSubmissions = new();
    private readonly List<Submission> pendingSubmissions = [];
    internal Submission Current = null!;
    /// <summary>The command list being recorded.</summary>
    internal ID3D12GraphicsCommandList Commands = null!;
    internal ulong RecordingSerial => Current.Serial;
    private ulong nextSerial = 1, completedSerial;
    internal ulong CompletedSerial => completedSerial;

    private void BeginSubmission()
    {
        if (!idleSubmissions.TryDequeue(out var submission))
        {
            submission = new Submission { Allocator = Device.CreateCommandAllocator(CommandListType.Direct) };
            submission.List = Device.CreateCommandList<ID3D12GraphicsCommandList>(0, CommandListType.Direct, submission.Allocator, null);
        }
        else
        {
            submission.Allocator.Reset();
            submission.List.Reset(submission.Allocator, null);
        }
        submission.Serial = nextSerial++;
        Current = submission;
        Commands = submission.List;
        Commands.SetDescriptorHeaps(2, [viewRing.Heap, samplerRing.Heap]);
        ResetRecordingState();
    }

    /// <summary>Sends the recorded work to the GPU and starts recording a new submission; with <paramref name="present"/>, the
    /// swapchain presents after it.</summary>
    internal void Submit(IDXGISwapChain3? present = null, uint syncInterval = 0, PresentFlags presentFlags = PresentFlags.None, int presentBuffer = 0)
    {
        ThrowSubmitFailure();
        FlushBarriers();
        StatSubmits++;
        var submission = Current;
        submission.ViewRingEnd = viewRing.Head;
        submission.SamplerRingEnd = samplerRing.Head;
        submission.List.Close();
        Enqueue(new QueuedSubmission(submission.List, submission.Serial, present, syncInterval, presentFlags, presentBuffer));
        pendingSubmissions.Add(submission);
        DrainMessages();
        Retire(false);
        BeginSubmission();
    }

    /// <summary>Recycles submissions the GPU has finished; with <paramref name="wait"/>, waits for all of them.</summary>
    internal void Retire(bool wait)
    {
        if (wait && pendingSubmissions.Count > 0)
            WaitForFence(pendingSubmissions[^1].Serial);
        var done = fence.CompletedValue;
        var retired = 0;
        for (; retired < pendingSubmissions.Count && pendingSubmissions[retired].Serial <= done; retired++)
        {
            var submission = pendingSubmissions[retired];
            Release(submission);
            completedSerial = Math.Max(completedSerial, submission.Serial);
            viewRing.Completed = submission.ViewRingEnd;
            samplerRing.Completed = submission.SamplerRingEnd;
            idleSubmissions.Enqueue(submission);
        }
        if (retired > 0)
            pendingSubmissions.RemoveRange(0, retired);
    }

    private void WaitForFence(ulong value)
    {
        if (fence.CompletedValue >= value)
            return;
        fence.SetEventOnCompletion(value, fenceEvent).CheckError();
        // The submit thread signals every serial, even after a failure; check for one now and then all the same.
        while (!fenceEvent.WaitOne(500))
            ThrowSubmitFailure();
        ThrowSubmitFailure();
    }

    /// <summary>Waits until the submission with <paramref name="serial"/> has finished (submitting it first if it is the one
    /// being recorded).</summary>
    internal void WaitFor(ulong serial)
    {
        if (serial <= completedSerial)
            return;
        if (serial >= RecordingSerial)
            Submit();
        WaitForFence(serial);
        Retire(false);
    }

    private readonly Queue<ulong> frameEnds = new();

    /// <summary>Ends a frame (just submitted) and waits while more than <paramref name="maximum"/> frames are in flight.</summary>
    internal void Throttle(int maximum)
    {
        frameEnds.Enqueue(RecordingSerial - 1);
        while (frameEnds.Count > maximum)
            WaitFor(frameEnds.Dequeue());
    }

    /// <summary>Called once per presented frame.</summary>
    internal void FrameStats()
    {
        if (!Stats)
            return;
        Console.Error.WriteLine($"[d3d12 stats] {statClock.Elapsed.TotalMilliseconds:0.0} ms: pipelines {StatPipelines}, tables {StatTables}, submits {StatSubmits}, draws {StatDraws}, barriers {StatBarriers}, copies {StatCopies}, constants {StatConstantBytes / 1024} KB");
        statClock.Restart();
        StatPipelines = StatTables = StatSubmits = StatDraws = StatBarriers = StatCopies = 0;
        StatConstantBytes = 0;
    }

    private void Release(Submission submission)
    {
        foreach (var release in submission.Releases)
            release();
        submission.Releases.Clear();
        foreach (var disposal in submission.Disposals)
            disposal.Dispose();
        submission.Disposals.Clear();
        foreach (var allocation in submission.Transient)
            FreeUpload(allocation);
        submission.Transient.Clear();
    }

    /// <summary>Runs <paramref name="release"/> once the work recorded so far has finished.</summary>
    internal void Defer(Action release) => Current.Releases.Add(release);

    /// <summary>Disposes a Direct3D object once the work recorded so far has finished.</summary>
    internal void DisposeLater(IDisposable? item)
    {
        if (item != null)
            Current.Disposals.Add(item);
    }

    private void DrainMessages()
    {
        if (infoQueue == null)
            return;
        var count = infoQueue.NumStoredMessages;
        for (ulong i = 0; i < count; i++)
        {
            var message = infoQueue.GetMessage(i);
            // Expected: clears without an optimised clear value, and shaders writing more targets than a pass attaches
            // (the world shader always declares its G-buffer outputs), as Vulkan's validation filter also allows.
            if (message.Description.Contains("clear value", StringComparison.Ordinal)
                || message.Description.Contains("indicates that none will be bound", StringComparison.Ordinal))
                continue;
            if (message.Severity is MessageSeverity.Corruption or MessageSeverity.Error or MessageSeverity.Warning)
                Console.Error.WriteLine($"[d3d12 {message.Severity}] {message.Description}");
        }
        infoQueue.ClearStoredMessages();
    }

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
        StringName.Vendor => vendorId switch { 0x10DE => "NVIDIA", 0x1002 => "AMD", 0x8086 => "Intel", 0x5143 => "Qualcomm", _ => "Direct3D 12" },
        StringName.Version => "Direct3D 12",
        StringName.ShadingLanguageVersion => "4.50 (SPIR-V, HLSL 6.0)",
        _ => ""
    };

    public override bool Supports(GpuFeature feature) => feature switch
    {
        GpuFeature.MultiDrawIndirect => true,
        GpuFeature.BaseInstance => true,
        GpuFeature.Compute => true,
        GpuFeature.TimerQueries => true,
        GpuFeature.PolygonModeLine => true,
        GpuFeature.BufferReadback => true,
        GpuFeature.S3tcTextures => true,
        GpuFeature.TextureBuffers => true,
        GpuFeature.OcclusionQueries => true,
        _ => false
    };

    private void InitializeFeatures()
    {
        // The engine's shaders need Shader Model 6.0 (DXIL); every Direct3D 12 driver of the last years has it.
        var model = new FeatureDataShaderModel { HighestShaderModel = ShaderModel.Model6_0 };
        if (!Device.CheckFeatureSupport(Vortice.Direct3D12.Feature.ShaderModel, ref model) || model.HighestShaderModel < ShaderModel.Model6_0)
            throw new PlatformNotSupportedException("The GPU's Direct3D 12 driver has no Shader Model 6.0.");
    }

    // ---- Disposal ----

    public void Dispose()
    {
        Submit();
        Retire(true);
        StopSubmitThread();
        DisposeObjects();
        // DisposeObjects queues releases on the fresh recording; the queue is idle and this recording is discarded.
        Release(Current);
        Current.List.Close();
        foreach (var submission in idleSubmissions.Append(Current))
        {
            submission.List.Dispose();
            submission.Allocator.Dispose();
        }
        idleSubmissions.Clear();
        DisposeDescriptors();
        DisposeMemory();
        infoQueue?.Dispose();
        fence.Dispose();
        fenceEvent.Dispose();
        Queue.Dispose();
        Device.Dispose();
        Adapter.Dispose();
        Factory.Dispose();
    }
}
