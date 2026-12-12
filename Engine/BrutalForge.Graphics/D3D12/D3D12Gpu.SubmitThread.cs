using System.Runtime.Versioning;
using Vortice.Direct3D12;
using Vortice.DXGI;

namespace BrutalForge.Graphics.D3D12;

/// <summary>
/// Sending recorded work to the GPU and presenting cost the recording thread about 0.2 ms a frame (ExecuteCommandLists and
/// IDXGISwapChain::Present run driver code on the calling thread). A submit thread does both instead, in submission order:
/// each submission's fence value is signalled after its work (and its present), so waiting for a serial still waits for
/// everything before it. <c>BRUTALFORGE_D3D12_SUBMIT_THREAD=0</c> submits on the recording thread.
/// </summary>
[SupportedOSPlatform("windows")]
internal sealed partial class D3D12Gpu
{
    private static readonly bool UseSubmitThread = Environment.GetEnvironmentVariable("BRUTALFORGE_D3D12_SUBMIT_THREAD") != "0";

    /// <summary>A closed command list to execute, then optionally a present, then the fence signal for <see cref="Serial"/>.</summary>
    private readonly record struct QueuedSubmission(ID3D12GraphicsCommandList List, ulong Serial, IDXGISwapChain3? Swapchain, uint SyncInterval, PresentFlags Flags, int Buffer);

    private readonly Queue<QueuedSubmission> queuedSubmissions = new();
    private readonly SemaphoreSlim submissionsQueued = new(0);
    private readonly ManualResetEventSlim submissionsIdle = new(true);
    private Thread? submitThread;
    private volatile bool stoppingSubmitThread;
    private volatile Exception? submitFailure;
    private bool warnedBufferOrder;

    private void StartSubmitThread()
    {
        if (!UseSubmitThread)
            return;
        submitThread = new Thread(RunSubmissions) { IsBackground = true, Name = "Direct3D 12 submit", Priority = ThreadPriority.AboveNormal };
        submitThread.Start();
    }

    /// <summary>Executes <paramref name="submission"/> on the submit thread (or here, without one).</summary>
    private void Enqueue(in QueuedSubmission submission)
    {
        if (submitThread == null)
        {
            Execute(submission);
            return;
        }
        lock (queuedSubmissions)
        {
            queuedSubmissions.Enqueue(submission);
            submissionsIdle.Reset();
        }
        submissionsQueued.Release();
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
                Execute(submission);
            }
            catch (Exception error)
            {
                submitFailure ??= error;
                // Signal anyway, so nothing waits forever for this serial; the failure is thrown on the recording thread.
                try
                {
                    Queue.Signal(fence, submission.Serial);
                }
                catch (Exception) { }
            }
            lock (queuedSubmissions)
                if (queuedSubmissions.Count == 0)
                    submissionsIdle.Set();
        }
    }

    private void Execute(in QueuedSubmission submission)
    {
        Queue.ExecuteCommandList(submission.List);
        if (submission.Swapchain is { } swapchain)
        {
            if (swapchain.CurrentBackBufferIndex != submission.Buffer && !warnedBufferOrder)
            {
                warnedBufferOrder = true;
                Console.Error.WriteLine($"[d3d12] presenting buffer {swapchain.CurrentBackBufferIndex}, but the frame was drawn into buffer {submission.Buffer}.");
            }
            var result = swapchain.Present(submission.SyncInterval, submission.Flags);
            if (result.Failure && Debug)
                Console.Error.WriteLine($"[d3d12] present failed: {result}");
        }
        Queue.Signal(fence, submission.Serial);
    }

    /// <summary>Waits until the submit thread has executed (and presented) everything queued, so the queue and swapchains may
    /// be changed from this thread.</summary>
    internal void WaitForSubmitThread()
    {
        if (submitThread != null)
            submissionsIdle.Wait();
        ThrowSubmitFailure();
    }

    private void ThrowSubmitFailure()
    {
        if (submitFailure is { } failure)
        {
            submitFailure = null;
            throw new InvalidOperationException("Sending work to the Direct3D 12 queue failed.", failure);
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
        submissionsQueued.Dispose();
        submissionsIdle.Dispose();
    }
}
