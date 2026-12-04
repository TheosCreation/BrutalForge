using Brutal.ImGuiApi;
using BrutalForge.Runtime.Audio;
using BrutalForge.Runtime.Input;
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
public sealed class PlayerFrameEndService(PlayerSession session, InputManager input, IPlayerUi? ui = null, TouchControls? touch = null)
    : IPlayerFrameBeginService, IPlayerFrameEndService, IDisposable
{
    private readonly GpuFrameTimer gpuTimer = new();
    private readonly PerformanceOverlay performance = new();
    private int gpuFrameSlot = -1;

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
        gpuFrameSlot = gpuTimer.BeginFrame(performance.Visible);
    }

    public void EndFrame(PlayerFrame frame)
    {
        if (!input.IsRebinding && !input.RebindingCompletedThisFrame && input.GetRawAction("Performance").Pressed)
            performance.Visible = !performance.Visible;
        performance.Draw(session.Statistics, gpuTimer.Milliseconds, DrawCalls);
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
        if (services.Any(service => service.ServiceType == typeof(SceneSimulation)))
        {
            services.AddScoped<PlayerWorldService>();
            services.TryAddScoped<IPlayerView>(sp => new SceneCameraView(sp.GetRequiredService<SceneSimulation>()));
            if (services.Any(service => service.ServiceType == typeof(SceneRenderer)))
                services.AddScoped<PlayerRenderService>();
        }
        services.AddScoped(sp => new PlayerInspectionService(sp.GetRequiredService<PlayerHost>(), sp.GetService<IRuntimeInspector>()));
        services.AddScoped(sp => new PlayerFrameEndService(sp.GetRequiredService<PlayerSession>(), sp.GetRequiredService<InputManager>(), sp.GetService<IPlayerUi>(), sp.GetService<TouchControls>()));
        return services;
    }
}
