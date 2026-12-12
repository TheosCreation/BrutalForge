using Brutal.GlfwApi;
using Brutal.ImGuiApi;
using Brutal.Numerics;
using BrutalForge.Runtime.Platform;
using BrutalForge.Runtime.Plugins;
using BrutalForge.Runtime.Rendering;
using System.Diagnostics;
using static BrutalForge.Graphics.Gpu;
using BrutalForge.Graphics;
namespace BrutalForge.Runtime.Player;

/// <summary>Owns a standalone player's window, platform sessions and editor connection.</summary>
/// <remarks>Dispose scene services and graphics resources before disposing their host.</remarks>
public sealed class PlayerHost : IDisposable
{
    private IDisposable? steam, discord;
    private bool glfwInitialized, windowCreated, disposed;
    private PlayerConnection? connection;
    private GlfwWindow window = null!;
    private PlayerWindowCursor? playerCursor;
    private RenderTarget gameFrameTarget = new();
    private GpuFrameReadback gameFrameReadback = new();
    /// <summary>A host kept between runs while the game switches graphics backend (<see cref="PlayerApplication.RequestRestart"/>).</summary>
    private static PlayerHost? retained;
    private readonly HostedFramePacer hostedPacer = new();
    private long nextGameFrame;

    private PlayerHost(StartupConfiguration startup) => Startup = startup;

    /// <summary>
    /// Automated checks (environment variable BRUTALFORGE_TEST_WINDOW=1): the window opens without taking focus on a
    /// secondary monitor, or stays hidden when there is none, skips the startup splash, and never captures the mouse.
    /// </summary>
    public static bool TestWindow { get; } = Environment.GetEnvironmentVariable("BRUTALFORGE_TEST_WINDOW") == "1";

    /// <summary>Puts a test window on a monitor other than the primary one, without focus; false when there is no other monitor.</summary>
    private static bool ShowOnSecondaryMonitor(GlfwWindow window)
    {
        var primary = Glfw.PrimaryMonitor;
        foreach (var monitor in Glfw.GetMonitors())
        {
            if (monitor.Equals(primary))
                continue;
            monitor.GetMonitorWorkArea(out var position, out var area);
            var size = window.Size;
            window.Size = new int2(Math.Min(size.X, area.X), Math.Min(size.Y, Math.Max(200, area.Y - 40)));
            window.Position = position + (area - window.Size) / 2;
            window.Visible = true;
            return true;
        }
        return false;
    }

    /// <summary>The project settings used to create the window and startup sequence.</summary>
    public StartupConfiguration Startup
    {
        get;
    }
    /// <summary>The graphics window, whose context remains current for the host's lifetime.</summary>
    public GlfwWindow Window => window;
    /// <summary>
    /// The window's graphics device (GRAPHICS.md): presents frames and draws the UI. Null on contexts older than OpenGL 4.3
    /// / ES 3.1, which draw and present through OpenGL directly.
    /// </summary>
    public BrutalForge.Graphics.GraphicsDevice? Graphics { get; private set; }
    /// <summary>The optional editor transport and playback controls.</summary>
    public PlayerConnection Connection => connection!;
    /// <summary>Scripted control of this player (<c>--automation [port]</c>; see AUTOMATION.md), or null.</summary>
    public Automation.AutomationDriver? Automation { get; private set; }
    private Automation.FrameRecorder? recorder;
    /// <summary>The input demo being recorded (<c>--record-demo file</c>), or null.</summary>
    public Automation.InputDemo.Writer? DemoWriter { get; private set; }
    private string? pendingVideo;
    private string? pendingScreenshot;
    private int savedScreenshots;
    /// <summary>Whether the window has focus and the platform overlay is closed.</summary>
    public bool Focused => (Connection.InputSnapshot is { } input ? input.Focused : PlayerConnection.IsWindowFocused(window))
        && !PlatformServices.OverlayActive;

    /// <summary>Creates a player host, returning null when platform restart or startup cancellation ends the launch.</summary>
    /// <param name="projectPath">The game project file used as the startup configuration fallback.</param>
    /// <param name="args">Player command line, including optional editor connection arguments.</param>
    /// <param name="showStartup">Whether to play the configured startup sequence.</param>
    /// <param name="startupWork">Optional initialization performed alongside host and startup-sequence setup.</param>
    /// <param name="startupTrace">Optional timings for player-host startup phases.</param>
    public static PlayerHost? Open(string projectPath, string[] args, bool showStartup = true, Action<GlfwWindow>? beforeStartupSplash = null,
        Func<Task>? startupWork = null, Action<string>? startupTrace = null)
    {
        var timer = startupTrace == null ? null : System.Diagnostics.Stopwatch.StartNew();
        void Trace(string phase)
        {
            if (timer == null)
                return;
            startupTrace?.Invoke($"{phase} ({timer.ElapsedMilliseconds} ms)");
            timer.Restart();
        }
        Task? initializationWork = null;
        void ObserveStartupWork()
        {
            if (initializationWork is { IsFaulted: true })
                _ = initializationWork.Exception;
            else if (initializationWork is { IsCompleted: false })
                _ = initializationWork.ContinueWith(task => _ = task.Exception,
                    TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously);
        }
        if (retained is { } kept)
        {
            // A restart (graphics backend switch): the platform sessions and GLFW carry on; only the window is new.
            retained = null;
            try
            {
                kept.OpenWindow(beforeStartupSplash);
                Trace("window and graphics context reopened");
                startupWork?.Invoke().GetAwaiter().GetResult();
                Trace("startup work completed");
                return kept;
            }
            catch { kept.Dispose(); throw; }
        }
        var host = new PlayerHost(StartupConfiguration.Find(projectPath));
        Trace("player startup configuration loaded");
        try
        {
            host.steam = PlatformServices.StartSession(host.Startup.Root);
            Trace("Platform services initialized");
            if (PlatformServices.RestartRequested)
            {
                host.Dispose();
                return null;
            }
            host.connection = new PlayerConnection(args);
            if (Array.IndexOf(args, "--record-demo") is >= 0 and var demoIndex && demoIndex + 1 < args.Length)
                host.DemoWriter = new Automation.InputDemo.Writer(args[demoIndex + 1],
                    string.Join(' ', args.Where((_, index) => index != demoIndex && index != demoIndex + 1)));
            host.Automation = BrutalForge.Runtime.Automation.AutomationDriver.FromArguments(args, "player");
            if (host.Automation != null)
            {
                // Recordings carry the game's sound, mixed offline in step with the video; --live-audio plays it instead.
                Audio.AudioCapture.Enabled = !args.Contains("--live-audio");
                host.connection.UseAutomation(host.Automation);
                host.RegisterAutomationCommands(host.Automation);
                host.StartDemoReplay(args, host.Automation);
            }
            host.discord = DiscordServices.StartSession(host.Startup.Settings, host.connection.Attached);
            Trace("platform connections initialized");
            initializationWork = showStartup ? startupWork?.Invoke() : null;
            if (!Glfw.Init())
                throw new InvalidOperationException("GLFW initialization failed.");
            host.glfwInitialized = true;
            Trace("GLFW initialized");
            Glfw.WindowHint(GlfwWindowHint.Visible, 0);
            if (TestWindow)
            {
                Glfw.WindowHint(GlfwWindowHint.FocusOnShow, 0);
                showStartup = false;
            }
            host.OpenWindow(beforeStartupSplash);
            Trace("window and graphics context initialized");
            if (showStartup && !host.connection.Attached && !StartupSplash.Play(host.window, host.Startup, host.connection, initializationWork))
            {
                ObserveStartupWork();
                host.Dispose();
                return null;
            }
            Trace("startup splash finished");
            initializationWork?.GetAwaiter().GetResult();
            Trace("startup sequence and background work completed");
            return host;
        }
        catch { ObserveStartupWork(); host.Dispose(); throw; }
    }

    /// <summary>Makes the window and its graphics device (backend from <see cref="GraphicsBackendPreference.Requested"/>) and shows it.</summary>
    private void OpenWindow(Action<GlfwWindow>? beforeShow)
    {
        var settings = Startup.Settings;
        // Cached facts about the previous context (shader version, OpenGL ES) do not hold for a new one.
        ShaderSourceLoader.ResetContext();
        window = GraphicsWindow.Create(new GlfwWindow.CreateInfo { Title = settings.ProductName, Size = new int2(settings.Width, settings.Height) }, allowVulkan: true);
        windowCreated = true;
        PlayerWindowIcon.Apply(window, Startup);
        playerCursor = PlayerWindowCursor.Apply(window, Startup);
        if (GraphicsWindow.UsesOpenGl(window))
        {
            window.MakeContextCurrent();
            Glfw.SwapInterval(1);
        }
        Graphics = CreateGraphics(window);
        GraphicsBackendPreference.Active = Graphics?.Backend ?? BrutalForge.Graphics.GraphicsBackend.OpenGl;
        beforeShow?.Invoke(window);
        if (TestWindow)
            ShowOnSecondaryMonitor(window);
        else if (!connection!.Attached)
            window.Visible = true;
    }

    /// <summary>
    /// Ends a run for a restart: releases the window and everything drawn with its graphics device, keeping the platform
    /// sessions, the editor connection and GLFW for the next <see cref="Open"/>.
    /// </summary>
    internal void RetainForRestart()
    {
        CloseWindow();
        gameFrameTarget = new();
        gameFrameReadback = new();
        retained = this;
    }

    /// <summary>Releases a host kept for a restart that did not happen.</summary>
    internal static void ReleaseRetained()
    {
        var kept = retained;
        retained = null;
        kept?.Dispose();
    }

    private void CloseWindow()
    {
        try
        {
            // The recording's GPU copies belong to this window's context.
            StopRecording();
            gameFrameTarget.Dispose();
            gameFrameReadback.Dispose();
            Graphics?.Dispose();
            Graphics = null;
            playerCursor?.Dispose();
            playerCursor = null;
        }
        finally
        {
            if (windowCreated)
                window.Dispose();
            windowCreated = false;
        }
    }

    /// <summary>Updates platform integration, polls local events, and applies forwarded Game-view sizing.</summary>
    public void PollEvents()
    {
        PlatformServices.Update();
        if (Automation != null)
        {
            var framebuffer = window.FramebufferSize;
            var windowSize = window.Size;
            Automation.FramebufferSize = framebuffer;
            Automation.PixelScale = windowSize.X > 0 && windowSize.Y > 0
                ? new float2((float)framebuffer.X / windowSize.X, (float)framebuffer.Y / windowSize.Y) : float2.One;
        }
        Connection.PollEvents(window);
        if (Connection.InputSnapshot is { ViewVisible: true } input)
        {
            var requested = new int2(Math.Clamp((int)MathF.Round(input.ViewSize.X), 1, PlayerConnection.MaxFrameWidth),
                Math.Clamp((int)MathF.Round(input.ViewSize.Y), 1, PlayerConnection.MaxFrameHeight));
            if (window.Size != requested)
                window.Size = requested;
        }
    }

    /// <summary>Presents a drawable framebuffer and notifies an attached editor.</summary>
    public unsafe void Present()
    {
        var size = window.FramebufferSize;
        if (size.X <= 0 || size.Y <= 0)
            return;
        var context = ImGui.GetCurrentContext();
        if (!Connection.RemoteInputAvailable && !context.IsNull() && window.GetInputMode(GlfwInputMode.Cursor) == (int)GlfwCursorMode.Normal
            && (ImGui.GetIO().ConfigFlags & ImGuiConfigFlags.NoMouseCursorChange) == 0)
            playerCursor?.UpdateFromImGui();
        var captureTime = Stopwatch.GetTimestamp();
        if (Connection.Attached)
            hostedPacer.Update();
        if (Connection.Attached && Connection.GameViewVisible)
        {
            if (gameFrameReadback.TryReadLatest(out var readyWidth, out var readyHeight, out var readyPixels))
                Connection.PublishGameFrame(readyWidth, readyHeight, readyPixels!);
        }
        else
            gameFrameReadback.DiscardPending();
        if (Connection.Attached && Connection.GameViewVisible && captureTime >= nextGameFrame)
        {
            var scale = Math.Min(1, Math.Min((float)PlayerConnection.MaxFrameWidth / size.X, (float)PlayerConnection.MaxFrameHeight / size.Y));
            var frameWidth = Math.Max(1, (int)MathF.Round(size.X * scale));
            var frameHeight = Math.Max(1, (int)MathF.Round(size.Y * scale));
            if (frameWidth != size.X || frameHeight != size.Y)
            {
                gameFrameTarget.Resize(frameWidth, frameHeight);
                BindFramebuffer(FramebufferTarget.Read, default);
                BindFramebuffer(FramebufferTarget.Draw, gameFrameTarget.Framebuffer);
                BlitFramebuffer(0, 0, size.X, size.Y, 0, 0, frameWidth, frameHeight, ClearMask.Color, TextureFilterMode.Linear);
                BindFramebuffer(FramebufferTarget.Read, gameFrameTarget.Framebuffer);
            }
            else
                BindFramebuffer(FramebufferTarget.Read, default);
            gameFrameReadback.TryEnqueue(frameWidth, frameHeight);
            BindFramebuffer(FramebufferTarget.Framebuffer, default);
            nextGameFrame = PlayerConnection.NextCaptureTime(captureTime, hostedPacer.FramesPerSecond);
        }
        CaptureScreenshot(size);
        if (pendingScreenshot != null)
        {
            SaveFrame(pendingScreenshot, size);
            pendingScreenshot = null;
            savedScreenshots++;
        }
        if (pendingVideo != null)
        {
            recorder = BrutalForge.Runtime.Automation.FrameRecorder.Start(pendingVideo, size.X, size.Y);
            pendingVideo = null;
        }
        recorder?.Capture(size.X, size.Y, Automation?.DeltaSeconds ?? 1.0 / 60);
        if (Graphics != null)
            Graphics.EndFrame();
        else
            window.SwapBuffers();
        Connection.FramePresented();
        // Hosted by the editor the window is hidden, so vsync no longer limits the loop: the pacer stands in for it while
        // the game's vsync is on, and the loop runs unlimited while it is off.
        if (Connection.Attached)
            hostedPacer.Wait(Graphics?.VSync ?? true);
    }

    private int presentedFrames;

    /// <summary>
    /// BRUTALFORGE_SCREENSHOT=file.png saves the window's frame once, after BRUTALFORGE_SCREENSHOT_FRAME frames (240 by
    /// default): what the player showed, for comparing renderers and backends.
    /// </summary>
    private unsafe void CaptureScreenshot(int2 size)
    {
        presentedFrames++;
        if (Environment.GetEnvironmentVariable("BRUTALFORGE_SCREENSHOT") is not { Length: > 0 } path)
            return;
        var frame = int.TryParse(Environment.GetEnvironmentVariable("BRUTALFORGE_SCREENSHOT_FRAME"), out var wanted) && wanted > 0 ? wanted : 240;
        if (presentedFrames != frame)
            return;
        SaveFrame(path, size);
    }

    /// <summary>Saves the default framebuffer as a PNG.</summary>
    private unsafe void SaveFrame(string path, int2 size)
    {
        var pixels = new byte[size.X * size.Y * 4];
        BindFramebuffer(FramebufferTarget.Read, default);
        PixelStorei(PixelStore.PackAlignment, 1);
        fixed (byte* pointer = pixels)
            ReadPixels(0, 0, size.X, size.Y, PixelLayout.Rgba, PixelType.UnsignedByte, pointer);
        PixelStorei(PixelStore.PackAlignment, 4);
        // OpenGL's rows start at the bottom; PNG's at the top.
        var flipped = new byte[pixels.Length];
        var row = size.X * 4;
        for (var y = 0; y < size.Y; y++)
            pixels.AsSpan(y * row, row).CopyTo(flipped.AsSpan((size.Y - 1 - y) * row, row));
        for (var i = 3; i < flipped.Length; i += 4)
            flipped[i] = 255;
        if (Path.GetDirectoryName(Path.GetFullPath(path)) is { } directory)
            Directory.CreateDirectory(directory);
        File.WriteAllBytes(path, Projects.PlayerSettings.Png(flipped, size.X, size.Y));
        Logging.DebugConsole.Runtime.Info($"Saved frame {presentedFrames} to {path}.");
    }

    /// <summary>
    /// The window's graphics device: Vulkan or Direct3D 12 when the window was made for it (BRUTALFORGE_GRAPHICS=vulkan or
    /// d3d12, or the player's choice), otherwise the window's OpenGL context.
    /// </summary>
    private static BrutalForge.Graphics.GraphicsDevice? CreateGraphics(GlfwWindow window)
    {
        if (!GraphicsWindow.UsesOpenGl(window))
        {
            var device = BrutalForge.Graphics.GraphicsDevice.Create(GraphicsWindow.Backend(window), window);
            Logging.DebugConsole.Renderer.Info($"Drawing with {device.Backend} on {device.DeviceName}.");
            return device;
        }
        if (!GlesCompatibility.Load())
            throw new InvalidOperationException("OpenGL entry points are unavailable.");
        try
        {
            return BrutalForge.Graphics.GraphicsDevice.Create(BrutalForge.Graphics.GraphicsBackend.OpenGl, window);
        }
        catch (PlatformNotSupportedException error)
        {
            Logging.DebugConsole.Renderer.Warning($"Drawing without the graphics layer: {error.Message}");
            return null;
        }
    }

    private System.Text.Json.Nodes.JsonObject? StopRecording()
    {
        if (recorder == null)
            return null;
        var finished = recorder;
        recorder = null;
        if (Automation != null)
            Automation.FixedFrameSeconds = null;
        var written = false;
        try { written = finished.Stop(); }
        finally { finished.Dispose(); }
        return new() { ["path"] = finished.Path, ["frames"] = finished.FramesWritten, ["seconds"] = Math.Round(finished.Seconds, 3), ["written"] = written };
    }

    /// <summary>
    /// <c>--play-demo file</c> replays an input demo from the first frame; with <c>--record-video file.mp4</c> the replay is
    /// recorded (fixed 60 fps timeline, with sound) and the player closes when it ends.
    /// </summary>
    private void StartDemoReplay(string[] args, Automation.AutomationDriver driver)
    {
        if (Array.IndexOf(args, "--play-demo") is not (>= 0 and var index) || index + 1 >= args.Length)
            return;
        var demo = BrutalForge.Runtime.Automation.InputDemo.Load(args[index + 1]);
        Logging.DebugConsole.Runtime.Info($"Replaying {demo.Frames.Count} demo frames ({demo.Seconds:0.0} s) recorded with: {demo.Arguments}");
        driver.PlayDemo(demo);
        if (Array.IndexOf(args, "--record-video") is >= 0 and var videoIndex && videoIndex + 1 < args.Length)
        {
            pendingVideo = System.IO.Path.GetFullPath(args[videoIndex + 1]);
            driver.DemoFinished += () =>
            {
                StopRecording();
                window.ShouldClose = true;
            };
        }
    }

    /// <summary>The player's own automation commands: screenshots, recording, window size, frame time and quitting.</summary>
    private void RegisterAutomationCommands(Automation.AutomationDriver driver)
    {
        static string RequiredPath(System.Text.Json.Nodes.JsonObject arguments)
            => System.IO.Path.GetFullPath((string?)arguments["path"] ?? throw new InvalidOperationException("\"path\" is required."));
        static double? Number(System.Text.Json.Nodes.JsonObject arguments, string name)
            => arguments[name] is System.Text.Json.Nodes.JsonValue value && value.TryGetValue<double>(out var number) ? number : null;
        driver.DescribeState = state =>
        {
            state["window"] = new System.Text.Json.Nodes.JsonArray(window.Size.X, window.Size.Y);
            state["recording"] = recorder?.Path;
            state["recordedSeconds"] = recorder == null ? null : Math.Round(recorder.Seconds, 3);
        };
        driver.Register("screenshot", "Saves the next presented frame as a PNG at {path}.", arguments =>
        {
            var path = RequiredPath(arguments);
            var target = savedScreenshots + 1;
            pendingScreenshot = path;
            return BrutalForge.Runtime.Automation.AutomationStep.Until(() => savedScreenshots >= target,
                () => new System.Text.Json.Nodes.JsonObject { ["path"] = path, ["width"] = window.FramebufferSize.X, ["height"] = window.FramebufferSize.Y });
        });
        driver.Register("record", "Records the window to {path} (.mp4) at {fps} (60) and x264 {quality} (18). Frame time is fixed unless {realtime}.", arguments =>
        {
            if (recorder != null)
                throw new InvalidOperationException($"Already recording to {recorder.Path}.");
            var fps = (int)(Number(arguments, "fps") ?? 60);
            var size = window.FramebufferSize;
            recorder = BrutalForge.Runtime.Automation.FrameRecorder.Start(RequiredPath(arguments), size.X, size.Y, fps, (int)(Number(arguments, "quality") ?? 18));
            var realtime = arguments["realtime"] is System.Text.Json.Nodes.JsonValue flag && flag.TryGetValue<bool>(out var value) && value;
            driver.FixedFrameSeconds = realtime ? null : 1.0 / recorder.FramesPerSecond;
            return BrutalForge.Runtime.Automation.AutomationStep.Done(new System.Text.Json.Nodes.JsonObject
                { ["path"] = recorder.Path, ["width"] = size.X, ["height"] = size.Y, ["fps"] = recorder.FramesPerSecond });
        });
        driver.Register("stop_recording", "Finishes the recording and reports its file, frames and length.", _ =>
            BrutalForge.Runtime.Automation.AutomationStep.Done(StopRecording() ?? throw new InvalidOperationException("Not recording.")));
        driver.Register("window", "Resizes the window to {width, height} (window units) and reports the framebuffer.", arguments =>
        {
            var width = (int)(Number(arguments, "width") ?? window.Size.X);
            var height = (int)(Number(arguments, "height") ?? window.Size.Y);
            window.Size = new int2(width, height);
            if (Number(arguments, "x") is { } x && Number(arguments, "y") is { } y)
                window.Position = new int2((int)x, (int)y);
            var until = driver.Frame + 3;
            return BrutalForge.Runtime.Automation.AutomationStep.Until(() => driver.Frame >= until, () => new System.Text.Json.Nodes.JsonObject
            {
                ["window"] = new System.Text.Json.Nodes.JsonArray(window.Size.X, window.Size.Y),
                ["framebuffer"] = new System.Text.Json.Nodes.JsonArray(window.FramebufferSize.X, window.FramebufferSize.Y),
            });
        });
        driver.Register("frame_time", "Fixes every frame to {seconds} (repeatable timing); omit it to return to real time.", arguments =>
        {
            driver.FixedFrameSeconds = Number(arguments, "seconds") is > 0 and var seconds ? seconds : null;
            return BrutalForge.Runtime.Automation.AutomationStep.Done();
        });
        driver.Register("quit", "Closes the player.", _ =>
        {
            window.ShouldClose = true;
            return BrutalForge.Runtime.Automation.AutomationStep.Done();
        });
    }

    /// <summary>Releases the window and connection, terminates GLFW and ends platform sessions.</summary>
    public void Dispose()
    {
        if (disposed)
            return;
        disposed = true;
        try
        {
            hostedPacer.Dispose();
            Automation?.Dispose();
            DemoWriter?.Dispose();
            DemoWriter = null;
        }
        finally
        {
            try
            {
                CloseWindow();
            }
            finally
            {
                try
                {
                    if (glfwInitialized)
                        Glfw.Terminate();
                }
                finally
                {
                    try
                    {
                        discord?.Dispose();
                    }
                    finally { try { connection?.Dispose(); } finally { steam?.Dispose(); } }
                }
            }
        }
    }
}
