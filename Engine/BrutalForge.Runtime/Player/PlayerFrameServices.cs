using Brutal.ImGuiApi;
using BrutalForge.Runtime.Audio;
using BrutalForge.Runtime.Input;
using BrutalForge.Runtime.Logging;
using BrutalForge.Runtime.Physics;
using BrutalForge.Runtime.Rendering;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace BrutalForge.Runtime.Player;

/// <summary>The player's immediate-mode UI: begins each frame from local or editor-forwarded input, renders at its end.</summary>
public interface IPlayerUi
{
    void BeginFrame(PlayerInputSnapshot? forwardedInput, GamepadInput gamepad, bool focused);
    void Render();
    /// <summary>Whether the UI is using the mouse this frame (a click on it must not capture the pointer).</summary>
    bool WantsMouse { get; }
}

/// <summary>
/// Reads the devices at the start of every frame: the editor's forwarded snapshot while it drives the player, otherwise the
/// window's keyboard, mouse and first gamepad. The UI begins between the gamepad and the keyboard, as it reads the wheel.
/// </summary>
public sealed class PlayerInputService(PlayerHost host, InputManager input, IPlayerUi? ui = null, TouchControls? touch = null) : IPlayerFrameBeginService
{
    public void BeginFrame(PlayerFrame frame)
    {
        var forwarded = host.Connection.InputSnapshot;
        if (touch != null && forwarded == null)
        {
            // On-screen controls stand in for a gamepad during gameplay, until a real controller is connected.
            input.Gamepad.Virtual ??= touch;
            touch.Update(host.Window, input, input.PointerCaptured, input.Gamepad.PhysicalConnected);
        }
        if (forwarded?.Gamepad is { } gamepad) input.Gamepad.Capture(gamepad);
        else input.Gamepad.Poll();
        ui?.BeginFrame(forwarded, input.Gamepad, frame.Focused);
        if (forwarded is { } remote)
            input.CaptureFrame(remote.Controls.Span, remote.MousePosition, remote.MouseDelta, remote.Scroll, frame.Focused);
        else
        {
            input.Poll(host.Window, ui == null ? 0 : ImGui.GetIO().MouseWheel, frame.Focused, pollGamepad: false);
            touch?.ApplyLook(input);
        }
    }
}

/// <summary>
/// Captures and releases the mouse pointer: locally, or through the editor while it forwards input. Gameplay input stays off
/// until the frame decides it may run, and the simulation drops its backlog so a capture never fast-forwards the game.
/// </summary>
public sealed class PlayerPointer(PlayerHost host, InputManager input, PlayerSession session)
{
    public bool Captured
    {
        get; private set;
    }

    public void Capture(bool value)
    {
        Captured = value;
        if (host.Connection.RemoteInputAvailable)
        {
            input.CaptureRemotePointer(value);
            host.Connection.SetPointerCaptureRequested(value);
        }
        else
            input.CapturePointer(host.Window, value);
        input.SetGameplayEnabled(false);
        if (value)
            ImGui.GetIO().ConfigFlags |= ImGuiConfigFlags.NoMouseCursorChange;
        else
        {
            ImGui.GetIO().ConfigFlags &= ~ImGuiConfigFlags.NoMouseCursorChange;
            if (!host.Connection.RemoteInputAvailable)
                PlayerConnection.ReleasePointerCapture();
        }
        session.ResetSimulation();
    }
}

/// <summary>Plays the frame's sound once gameplay has placed the listener: the last render phase.</summary>
public sealed class PlayerAudioService(AudioManager audio) : IPlayerRenderService
{
    public void RenderFrame(PlayerFrame frame) => audio.Update(frame.DeltaSeconds);
}

/// <summary>
/// Frame timing and the closing overlays: the GPU timer around the frame, the performance overlay (its "Performance" action
/// toggles it), the engine credits and the UI, drawn last over everything else.
/// </summary>
public sealed class PlayerFrameEndService(PlayerSession session, InputManager input, IPlayerUi? ui = null, TouchControls? touch = null,
    GraphicsAutoTune? autoTune = null)
    : IPlayerFrameBeginService, IPlayerFrameEndService, IDisposable
{
    private readonly GpuFrameTimer gpuTimer = new();
    private readonly PerformanceOverlay performance = new();
    private int gpuFrameSlot = -1;

    // BRUTALFORGE_FRAME_LOG=<seconds> logs the overlay's figures at that interval, for devices without a keyboard to open
    // it (on Android, pass it with the launch intent; see BrutalForgeActivity).
    private readonly double frameLogInterval = double.TryParse(Environment.GetEnvironmentVariable("BRUTALFORGE_FRAME_LOG"),
        System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var seconds) && seconds > 0 ? seconds : 0;
    private double nextFrameLog;

    /// <summary>Draw calls the game's renderer made this frame, shown by the performance overlay.</summary>
    public int DrawCalls
    {
        get; set;
    }
    public bool PerformanceVisible
    {
        get => performance.Visible;
        set => performance.Visible = value;
    }

    public void BeginFrame(PlayerFrame frame)
    {
        DrawCalls = 0;
        gpuFrameSlot = gpuTimer.BeginFrame(performance.Visible || frameLogInterval > 0 || autoTune?.Running == true);
        autoTune?.Sample(gpuTimer.Milliseconds, (float)(session.Statistics.FrameSeconds * 1000), session.Statistics.FrameSeconds);
    }

    private void LogFrame()
    {
        var statistics = session.Statistics;
        if (frameLogInterval <= 0 || statistics.ElapsedSeconds < nextFrameLog)
            return;
        nextFrameLog = statistics.ElapsedSeconds + frameLogInterval;
        var phases = statistics.PhaseMilliseconds;
        DebugConsole.Runtime.Info($"Frame: {statistics.FramesPerSecond:0.0} fps, {statistics.FrameMilliseconds:0.0} ms (worst {statistics.WorstFrameMilliseconds:0.0}), CPU {statistics.CpuMilliseconds:0.0} ms (update {phases[0]:0.0}, {statistics.StepsPerFrame:0.0} steps {phases[1]:0.0}, after steps {phases[2]:0.0}, render {phases[3]:0.0}, end {phases[4]:0.0}), GPU {gpuTimer.Milliseconds:0.0} ms, {DrawCalls} draws, {statistics.AllocatedBytesPerFrame:0} B/frame");
    }

    public void EndFrame(PlayerFrame frame)
    {
        if (!input.IsRebinding && !input.RebindingCompletedThisFrame && input.GetRawAction("Performance").Pressed)
            performance.Visible = !performance.Visible;
        performance.Draw(session.Statistics, gpuTimer.Milliseconds, DrawCalls);
        PerformanceOverlay.DrawFpsCounter(session.Statistics);
        BrutalForge.Runtime.Accessibility.SoundCaptions.Draw();
        LogFrame();
        RuntimeCredits.Draw();
        if (ui != null)
            touch?.Draw();
        ui?.Render();
        gpuTimer.EndFrame(gpuFrameSlot);
        gpuFrameSlot = -1;
    }

    public void Dispose() => gpuTimer.Dispose();
}

/// <summary>Registers the engine's frame services; the player adds them around the game's own (input first; audio and the frame end last).</summary>
public static class PlayerFrameServiceRegistration
{
    public static IServiceCollection AddPlayerFrameServices(this IServiceCollection services)
    {
        if (TouchControls.Supported)
            services.TryAddScoped<TouchControls>();
        services.AddScoped(sp => new PlayerInputService(sp.GetRequiredService<PlayerHost>(), sp.GetRequiredService<InputManager>(), sp.GetService<IPlayerUi>(), sp.GetService<TouchControls>()));
        services.AddScoped<PlayerPointer>();
        services.AddScoped<PlayerAudioService>();
        services.TryAddScoped(sp => new GraphicsAutoTune(sp.GetService<SceneRenderer>()));
        if (services.Any(service => service.ServiceType == typeof(SceneSimulation)))
        {
            services.AddScoped<PlayerWorldService>();
            services.TryAddScoped<IPlayerView>(sp => new SceneCameraView(sp.GetRequiredService<SceneSimulation>()));
            if (services.Any(service => service.ServiceType == typeof(SceneRenderer)))
                services.AddScoped<PlayerRenderService>();
        }
        services.AddScoped(sp => new PlayerInspectionService(sp.GetRequiredService<PlayerHost>(), sp.GetService<IRuntimeInspector>()));
        services.AddScoped(sp => new PlayerFrameEndService(sp.GetRequiredService<PlayerSession>(), sp.GetRequiredService<InputManager>(), sp.GetService<IPlayerUi>(), sp.GetService<TouchControls>(), sp.GetService<GraphicsAutoTune>()));
        return services;
    }
}
