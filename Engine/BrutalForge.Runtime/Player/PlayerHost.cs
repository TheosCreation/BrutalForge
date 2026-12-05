using Brutal.GlfwApi;
using Brutal.ImGuiApi;
using Brutal.Numerics;
using BrutalForge.Runtime.Platform;
using BrutalForge.Runtime.Plugins;
using BrutalForge.Runtime.Rendering;
using System.Diagnostics;
using static Brutal.OpenGlApi.OpenGl;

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
    private readonly RenderTarget gameFrameTarget = new();
    private readonly GpuFrameReadback gameFrameReadback = new();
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
    /// <summary>The optional editor transport and playback controls.</summary>
    public PlayerConnection Connection => connection!;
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
            var settings = host.Startup.Settings;
            host.window = GraphicsWindow.Create(new GlfwWindow.CreateInfo { Title = settings.ProductName, Size = new int2(settings.Width, settings.Height) });
            host.windowCreated = true;
            PlayerWindowIcon.Apply(host.window, host.Startup);
            host.playerCursor = PlayerWindowCursor.Apply(host.window, host.Startup);
            host.window.MakeContextCurrent();
            Glfw.SwapInterval(1);
            Trace("window and graphics context initialized");
            beforeStartupSplash?.Invoke(host.window);
            if (TestWindow)
                ShowOnSecondaryMonitor(host.window);
            else if (!host.connection.Attached)
                host.window.Visible = true;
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

    /// <summary>Updates platform integration, polls local events, and applies forwarded Game-view sizing.</summary>
    public void PollEvents()
    {
        PlatformServices.Update();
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
                BindFramebuffer(GL_READ_FRAMEBUFFER, default);
                BindFramebuffer(GL_DRAW_FRAMEBUFFER, gameFrameTarget.Framebuffer);
                BlitFramebuffer(0, 0, size.X, size.Y, 0, 0, frameWidth, frameHeight, GL_COLOR_BUFFER_BIT, GL_LINEAR);
                BindFramebuffer(GL_READ_FRAMEBUFFER, gameFrameTarget.Framebuffer);
            }
            else
                BindFramebuffer(GL_READ_FRAMEBUFFER, default);
            gameFrameReadback.TryEnqueue(frameWidth, frameHeight);
            BindFramebuffer(GL_FRAMEBUFFER, default);
            nextGameFrame = PlayerConnection.NextCaptureTime(captureTime, HostedFramePacer.FramesPerSecond);
        }
        window.SwapBuffers();
        Connection.FramePresented();
        // Hosted by the editor the window is hidden, so vsync no longer limits the loop.
        if (Connection.Attached)
            hostedPacer.Wait();
    }

    /// <summary>Releases the window and connection, terminates GLFW and ends platform sessions.</summary>
    public void Dispose()
    {
        if (disposed)
            return;
        disposed = true;
        try
        {
            gameFrameTarget.Dispose();
            gameFrameReadback.Dispose();
            hostedPacer.Dispose();
            playerCursor?.Dispose();
        }
        finally
        {
            try
            {
                if (windowCreated)
                    window.Dispose();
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
