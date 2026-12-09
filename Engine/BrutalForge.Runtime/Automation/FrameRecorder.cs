using System.Collections.Concurrent;
using System.Diagnostics;
using BrutalForge.Runtime.Logging;
using BrutalForge.Runtime.Rendering;
using static BrutalForge.Graphics.Gpu;

namespace BrutalForge.Runtime.Automation;

/// <summary>
/// Records the window to a video file: copies each presented frame back from the GPU (in order, a few frames behind) and
/// pipes the pixels to ffmpeg on a background thread. Every captured frame becomes one video frame at <see cref="FramesPerSecond"/>,
/// so pair it with a fixed frame time (<see cref="AutomationDriver.FixedFrameSeconds"/>) for real-speed playback.
/// </summary>
/// <remarks>Needs ffmpeg on PATH (or BRUTALFORGE_FFMPEG). Sound is not recorded. Use on the window's graphics thread.</remarks>
public sealed class FrameRecorder : IDisposable
{
    private readonly GpuFrameReadback readback = new(4);
    // Each copy is written once per video frame it covers: frames longer than 1/fps repeat, shorter ones are dropped.
    private readonly BlockingCollection<(byte[] Pixels, int Repeat)> frames = new(boundedCapacity: 8);
    private readonly Queue<int> repeats = new();
    private double time;
    private long emitted;
    private readonly ConcurrentBag<byte[]> free = [];
    private readonly Process ffmpeg;
    private readonly Task writer;
    private readonly int width, height;
    private int skipped;
    private bool stopped;
    // With sound (AudioCapture), the picture goes to a temporary file and the mixed sound to raw PCM; Stop joins them.
    private readonly string videoPath;
    private readonly FileStream? audio;
    private readonly Action<ReadOnlySpan<short>>? audioSink;

    private FrameRecorder(string path, int width, int height, int framesPerSecond, int quality)
    {
        Path = System.IO.Path.GetFullPath(path);
        this.width = width;
        this.height = height;
        FramesPerSecond = framesPerSecond;
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(Path)!);
        videoPath = Audio.AudioCapture.Enabled ? Path + ".video.mp4" : Path;
        if (Audio.AudioCapture.Enabled)
        {
            audio = new FileStream(Path + ".pcm", FileMode.Create, FileAccess.Write, FileShare.Read, 1 << 16);
            audioSink = samples => audio.Write(System.Runtime.InteropServices.MemoryMarshal.AsBytes(samples));
            Audio.AudioCapture.Sink = audioSink;
        }
        var start = new ProcessStartInfo(Environment.GetEnvironmentVariable("BRUTALFORGE_FFMPEG") is { Length: > 0 } custom ? custom : "ffmpeg")
        {
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };
        foreach (var argument in new[]
        {
            "-y", "-hide_banner", "-loglevel", "error",
            "-f", "rawvideo", "-pix_fmt", "rgba", "-s", $"{width}x{height}", "-r", framesPerSecond.ToString(System.Globalization.CultureInfo.InvariantCulture), "-i", "-",
            // OpenGL rows start at the bottom; yuv420p needs even sizes.
            "-vf", "vflip,scale=trunc(iw/2)*2:trunc(ih/2)*2",
            "-c:v", "libx264", "-preset", "fast", "-crf", quality.ToString(System.Globalization.CultureInfo.InvariantCulture),
            "-pix_fmt", "yuv420p", "-movflags", "+faststart", videoPath,
        })
            start.ArgumentList.Add(argument);
        ffmpeg = Process.Start(start) ?? throw new InvalidOperationException("ffmpeg did not start.");
        ffmpeg.ErrorDataReceived += (_, line) => { if (!string.IsNullOrWhiteSpace(line.Data)) DebugConsole.Runtime.Warning($"ffmpeg: {line.Data}"); };
        ffmpeg.BeginErrorReadLine();
        writer = Task.Run(Write);
    }

    /// <summary>The output file.</summary>
    public string Path
    {
        get;
    }
    /// <summary>Video frames per second.</summary>
    public int FramesPerSecond
    {
        get;
    }
    /// <summary>Frames handed to the encoder so far.</summary>
    public int FramesWritten
    {
        get; private set;
    }
    /// <summary>Seconds of video recorded so far.</summary>
    public double Seconds => (double)FramesWritten / FramesPerSecond;

    /// <summary>
    /// Starts recording a <paramref name="width"/> x <paramref name="height"/> framebuffer to <paramref name="path"/> (.mp4).
    /// <paramref name="quality"/> is the x264 CRF: lower is better (18 is visually lossless).
    /// </summary>
    public static FrameRecorder Start(string path, int width, int height, int framesPerSecond = 60, int quality = 18)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        if (width < 2 || height < 2)
            throw new ArgumentOutOfRangeException(nameof(width), "The window is too small to record.");
        return new FrameRecorder(path, width, height, Math.Clamp(framesPerSecond, 1, 240), Math.Clamp(quality, 0, 51));
    }

    /// <summary>
    /// Queues a copy of the default framebuffer (call after everything is drawn, before presenting) and hands finished
    /// copies to the encoder. <paramref name="frameSeconds"/> is how long the frame lasted in game time: the video stays
    /// in real time whatever the frame rate. A frame of a different size than the recording is skipped.
    /// </summary>
    public void Capture(int framebufferWidth, int framebufferHeight, double frameSeconds)
    {
        if (stopped)
            return;
        // The video is a fixed-rate timeline: this frame covers as many video frames as its duration reaches.
        time += frameSeconds;
        var due = (long)Math.Floor(time * FramesPerSecond + 1e-6);
        var repeat = (int)Math.Max(0, due - emitted);
        emitted += repeat;
        if (repeat == 0)
        {
            Drain(wait: false);
            return;
        }
        if (framebufferWidth != width || framebufferHeight != height)
        {
            if (skipped++ == 0)
                DebugConsole.Runtime.Warning($"Recording skips frames while the window is {framebufferWidth}x{framebufferHeight}, not {width}x{height}.");
            return;
        }
        Drain(wait: false);
        BindFramebuffer(BrutalForge.Graphics.FramebufferTarget.Read, default);
        // Every slot busy: wait for the oldest so no frame is dropped.
        while (!readback.TryEnqueue(width, height))
            Drain(wait: true);
        repeats.Enqueue(repeat);
    }

    private void Drain(bool wait)
    {
        while (readback.TryReadOldest(wait, (w, h) => free.TryTake(out var buffer) && buffer.Length == w * h * 4 ? buffer : new byte[w * h * 4], out _, out _, out var pixels))
        {
            var repeat = repeats.Count > 0 ? repeats.Dequeue() : 1;
            frames.Add((pixels!, repeat));
            FramesWritten += repeat;
            wait = false;
        }
    }

    private void Write()
    {
        var stream = ffmpeg.StandardInput.BaseStream;
        try
        {
            foreach (var (pixels, repeat) in frames.GetConsumingEnumerable())
            {
                for (var index = 0; index < repeat; index++)
                    stream.Write(pixels);
                free.Add(pixels);
            }
            stream.Flush();
        }
        catch (IOException error) { DebugConsole.Runtime.Warning($"Recording stopped: ffmpeg closed its input ({error.Message})."); }
        finally
        {
            try { ffmpeg.StandardInput.Close(); }
            catch (IOException) { }
        }
    }

    /// <summary>Finishes the copies in flight, closes the video and waits for ffmpeg; true when the file was written.</summary>
    public bool Stop()
    {
        if (stopped)
            return File.Exists(Path);
        stopped = true;
        while (readback.AnyPending)
            Drain(wait: true);
        frames.CompleteAdding();
        writer.Wait();
        if (!ffmpeg.WaitForExit(120_000))
        {
            ffmpeg.Kill();
            return false;
        }
        var written = ffmpeg.ExitCode == 0 && File.Exists(videoPath);
        if (audio != null)
        {
            if (Audio.AudioCapture.Sink == audioSink)
                Audio.AudioCapture.Sink = null;
            audio.Dispose();
            written = written && Mux();
        }
        DebugConsole.Runtime.Info($"Recorded {FramesWritten} frames ({Seconds:0.0} s){(audio != null ? " with sound" : "")} to {Path}.");
        return written;
    }

    // Joins the picture and the mixed sound (AAC), then removes the temporary files.
    private bool Mux()
    {
        var pcm = Path + ".pcm";
        var start = new ProcessStartInfo(Environment.GetEnvironmentVariable("BRUTALFORGE_FFMPEG") is { Length: > 0 } custom ? custom : "ffmpeg")
        {
            UseShellExecute = false,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };
        foreach (var argument in new[]
        {
            "-y", "-hide_banner", "-loglevel", "error", "-i", videoPath,
            "-f", "s16le", "-ar", Audio.AudioCapture.SampleRate.ToString(System.Globalization.CultureInfo.InvariantCulture),
            "-ac", Audio.AudioCapture.Channels.ToString(System.Globalization.CultureInfo.InvariantCulture), "-i", pcm,
            "-map", "0:v", "-map", "1:a", "-c:v", "copy", "-c:a", "aac", "-b:a", "192k", "-shortest", "-movflags", "+faststart", Path,
        })
            start.ArgumentList.Add(argument);
        using var mux = Process.Start(start) ?? throw new InvalidOperationException("ffmpeg did not start.");
        var errors = mux.StandardError.ReadToEnd();
        mux.WaitForExit();
        if (mux.ExitCode != 0)
        {
            DebugConsole.Runtime.Warning($"Adding sound to the recording failed; the picture is in {videoPath}: {errors}");
            return false;
        }
        File.Delete(videoPath);
        File.Delete(pcm);
        return true;
    }

    /// <summary>Stops the recording and releases its GPU buffers.</summary>
    public void Dispose()
    {
        try { Stop(); }
        finally
        {
            readback.Dispose();
            audio?.Dispose();
            ffmpeg.Dispose();
            frames.Dispose();
        }
    }
}
