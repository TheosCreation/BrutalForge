using Brutal.VulkanApi;

namespace BrutalForge.Graphics.Vulkan;

/// <summary>
/// vkQueueSubmit and vkQueuePresentKHR run driver code on the calling thread (about 0.15 ms a frame on desktop). A submit
/// thread makes both calls instead, in submission order, while the recording thread goes on with the next frame. The queue
/// and swapchains need external synchronisation: whatever else uses them (vkDeviceWaitIdle, acquiring an image, remaking a
/// swapchain) first waits for the thread (<see cref="WaitForSubmitThread"/>, <see cref="WaitForPresents"/>), and so does
/// reading a submission's fence, which vkQueueSubmit also needs to itself (<see cref="Submitted"/>).
/// <c>BRUTALFORGE_VULKAN_SUBMIT_THREAD=0</c> submits on the recording thread (the default on Android, where presenting from
/// another thread was slower on Mali), <c>=1</c> turns it on everywhere.
/// </summary>
internal sealed unsafe partial class VulkanGpu
{
    private static readonly bool UseSubmitThread = Environment.GetEnvironmentVariable("BRUTALFORGE_VULKAN_SUBMIT_THREAD") switch
    {
        "0" => false,
        "1" => true,
        _ => !OperatingSystem.IsAndroid()
    };

    /// <summary>Closed command buffers to submit with their semaphores and fence, then optionally a present.</summary>
    private readonly record struct QueuedSubmission(ulong Serial, VkCommandBuffer First, VkCommandBuffer Second, int Count, VkSemaphore Wait, VkPipelineStageFlags WaitStage,
        VkSemaphore Signal, VkFence Fence, VkSwapchainKHR Swapchain, int ImageIndex, VulkanSwapchain? Presenter);

    /// <summary>
    /// Holds a frame's present until the recording thread begins the next frame's first render pass (or 2 ms have passed).
    /// Presenting holds a window-system lock on Windows, and the frame's first work (polling events, reading the cursor) needs
    /// it too: presenting while that ran made it 0.1 ms slower. The frame shows up to the input phase later (about 0.25 ms).
    /// <c>BRUTALFORGE_VULKAN_LATE_PRESENT=0</c> presents at once.
    /// </summary>
    private static readonly bool LatePresent = Environment.GetEnvironmentVariable("BRUTALFORGE_VULKAN_LATE_PRESENT") != "0";
    /// <summary>Presents the submit thread may make (counted like <see cref="presentsQueued"/>).</summary>
    private int presentsReleased;
    private readonly object presentGate = new();

    /// <summary>Lets every held present go (see <see cref="LatePresent"/>).</summary>
    internal void ReleasePresent()
    {
        if (Volatile.Read(ref presentsReleased) == Volatile.Read(ref presentsQueued))
            return;
        lock (presentGate)
        {
            presentsReleased = presentsQueued;
            Monitor.PulseAll(presentGate);
        }
    }

    private readonly Queue<QueuedSubmission> queuedSubmissions = new();
    private readonly SemaphoreSlim submissionsQueued = new(0);
    private readonly ManualResetEventSlim submissionsIdle = new(true);
    private Thread? submitThread;
    private volatile bool stoppingSubmitThread;
    private volatile Exception? submitFailure;
    private int presentsQueued, presentsDone;
    /// <summary>Serial of the last submission the submit thread has passed to vkQueueSubmit.</summary>
    private ulong submittedSerial;

    private void StartSubmitThread()
    {
        if (!UseSubmitThread)
            return;
        submitThread = new Thread(RunSubmissions) { IsBackground = true, Name = "Vulkan submit", Priority = ThreadPriority.AboveNormal };
        submitThread.Start();
    }

    /// <summary>Submits (and presents) on the submit thread, or here without one; returns the present's result here, else
    /// Success (an out-of-date swapchain then reaches <see cref="VulkanSwapchain.PresentOutOfDate"/>).</summary>
    private VkResult Enqueue(in QueuedSubmission submission)
    {
        ThrowSubmitFailure();
        if (submitThread == null)
            return Execute(submission);
        // Submissions run in order: a later one would wait behind a held present.
        ReleasePresent();
        lock (queuedSubmissions)
        {
            queuedSubmissions.Enqueue(submission);
            submissionsIdle.Reset();
            if (!submission.Swapchain.IsNull())
            {
                Volatile.Write(ref presentsQueued, presentsQueued + 1);
                if (!LatePresent)
                    lock (presentGate)
                        presentsReleased = presentsQueued;
            }
        }
        submissionsQueued.Release();
        return VkResult.Success;
    }

    private void RunSubmissions()
    {
        while (true)
        {
            submissionsQueued.Wait();
            QueuedSubmission submission;
            lock (queuedSubmissions)
            {
                if (queuedSubmissions.Count == 0)
                {
                    if (stoppingSubmitThread)
                        return;
                    continue;
                }
                submission = queuedSubmissions.Dequeue();
            }
            try
            {
                var result = Execute(submission);
                if (result is VkResult.ErrorOutOfDateKHR && submission.Presenter is { } presenter)
                    presenter.PresentOutOfDate = true;
            }
            catch (Exception error)
            {
                // The fence may never signal now: the recording thread throws the failure at its next submission or wait.
                submitFailure ??= error;
            }
            lock (queuedSubmissions)
            {
                if (!submission.Swapchain.IsNull())
                    presentsDone++;
                if (queuedSubmissions.Count == 0)
                    submissionsIdle.Set();
            }
        }
    }

    private VkResult Execute(in QueuedSubmission submission)
    {
        var handles = stackalloc VkCommandBuffer[2] { submission.First, submission.Second };
        var wait = submission.Wait;
        var waitStage = submission.WaitStage;
        var signal = submission.Signal;
        var info = new VkSubmitInfo
        {
            CommandBufferCount = submission.Count,
            CommandBuffers = handles,
            WaitSemaphoreCount = wait.IsNull() ? 0 : 1,
            WaitSemaphores = &wait,
            WaitDstStageMask = &waitStage,
            SignalSemaphoreCount = signal.IsNull() ? 0 : 1,
            SignalSemaphores = &signal
        };
        Queue.Submit(new Span<VkSubmitInfo>(&info, 1), submission.Fence);
        Volatile.Write(ref submittedSerial, submission.Serial);
        if (submission.Swapchain.IsNull())
            return VkResult.Success;
        var chain = submission.Swapchain;
        var index = submission.ImageIndex;
        var present = new VkPresentInfoKHR { WaitSemaphoreCount = 1, WaitSemaphores = &signal, SwapchainCount = 1, Swapchains = &chain, ImageIndices = &index };
        // Held at most 2 ms: a frame followed by a long stall (loading) is still shown.
        if (submitThread != null)
            lock (presentGate)
            {
                var held = System.Diagnostics.Stopwatch.GetTimestamp();
                while (presentsReleased <= Volatile.Read(ref presentsDone) && System.Diagnostics.Stopwatch.GetElapsedTime(held).TotalMilliseconds < 2)
                    Monitor.Wait(presentGate, 1);
            }
        try
        {
            return Queue.PresentKHR(present);
        }
        catch (VkResultError)
        {
            // The surface went away (Android pausing); SurfaceLost makes a new one.
            return VkResult.ErrorOutOfDateKHR;
        }
    }

    /// <summary>Waits until the submit thread has sent everything queued, so the queue and swapchains may be used here.</summary>
    internal void WaitForSubmitThread()
    {
        ReleasePresent();
        if (submitThread != null)
            submissionsIdle.Wait();
        ThrowSubmitFailure();
    }

    /// <summary>Whether the submission with <paramref name="serial"/> has been passed to vkQueueSubmit, so its fence may be
    /// read; with <paramref name="wait"/>, waits until it has.</summary>
    private bool Submitted(ulong serial, bool wait)
    {
        if (submitThread == null)
            return true;
        if (wait)
            ReleasePresent();
        var spin = new SpinWait();
        while (Volatile.Read(ref submittedSerial) < serial)
        {
            if (!wait)
                return false;
            ThrowSubmitFailure();
            spin.SpinOnce();
        }
        return true;
    }

    /// <summary>Waits until every queued present has been made (acquiring an image needs the swapchain to itself); later
    /// submissions may still be queued.</summary>
    internal void WaitForPresents()
    {
        if (submitThread == null)
            return;
        ReleasePresent();
        var spin = new SpinWait();
        while (Volatile.Read(ref presentsDone) != Volatile.Read(ref presentsQueued) && submitFailure == null)
            spin.SpinOnce();
        ThrowSubmitFailure();
    }

    /// <summary>vkDeviceWaitIdle, after the submit thread has sent everything (it needs every queue to itself).</summary>
    internal void WaitIdle()
    {
        WaitForSubmitThread();
        Device.WaitIdle();
    }

    private void ThrowSubmitFailure()
    {
        if (submitFailure is { } failure)
        {
            submitFailure = null;
            throw new InvalidOperationException("Sending work to the Vulkan queue failed.", failure);
        }
    }

    private void StopSubmitThread()
    {
        if (submitThread == null)
            return;
        WaitForSubmitThread();
        stoppingSubmitThread = true;
        submissionsQueued.Release();
        submitThread.Join();
        submitThread = null;
    }
}
