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
    private bool automationRegistered;

    public void BeginFrame(PlayerFrame frame)
    {
        if (!automationRegistered && host.Automation is { } automation)
        {
            automationRegistered = true;
            RegisterAutomation(automation);
        }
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
        {
            input.CaptureFrame(remote.Controls.Span, remote.MousePosition, remote.MouseDelta, remote.Scroll, frame.Focused);
            // Scripted runs can be kept as demos too (not while replaying one).
            if (host.Automation?.PlayingDemo != true)
                host.DemoWriter?.Write(frame.DeltaSeconds, input.Focused, input.MousePosition, input.MouseDelta, input.Scroll, input.ControlDown);
        }
        else
        {
            input.Poll(host.Window, ui == null ? 0 : ImGui.GetIO().MouseWheel, frame.Focused, pollGamepad: false);
            touch?.ApplyLook(input);
            // A person playing with --record-demo: keep exactly what the input layer saw this frame.
            host.DemoWriter?.Write(frame.DeltaSeconds, input.Focused, input.MousePosition, input.MouseDelta, input.Scroll, input.ControlDown);
        }
    }

    // Input actions by name, so scripts survive rebinding: the controls of the action's chosen binding are pressed.
    private void RegisterAutomation(Automation.AutomationDriver automation)
    {
        int[] Controls(System.Text.Json.Nodes.JsonObject arguments)
        {
            var name = (string?)arguments["name"] ?? throw new InvalidOperationException("\"name\" is required.");
            var bindings = input.GetActionBindings(name);
            if (bindings.Count == 0)
                throw new InvalidOperationException($"Input action \"{name}\" has no bindings. Actions: {string.Join(", ", input.Actions.Select(action => action.Name))}.");
            var index = arguments["binding"] is System.Text.Json.Nodes.JsonValue value && value.TryGetValue<int>(out var chosen) ? chosen : 0;
            return bindings[Math.Clamp(index, 0, bindings.Count - 1)];
        }
        automation.Register("action", "Presses input action {name} (binding index {binding}, 0) for {seconds}; with {down} it stays pressed or released.", arguments =>
        {
            var controls = Controls(arguments);
            if (arguments["down"] is System.Text.Json.Nodes.JsonValue flag && flag.TryGetValue<bool>(out var down))
            {
                foreach (var control in controls)
                    automation.SetControl(control, down);
                return Automation.AutomationStep.Done();
            }
            var seconds = arguments["seconds"] is System.Text.Json.Nodes.JsonValue time && time.TryGetValue<double>(out var given) ? given : .06;
            return Automation.AutomationStep.Run(_ => Hold(automation, controls, seconds));
        });
        automation.Register("actions", "Lists the input actions and their bindings.", _ =>
        {
            var list = new System.Text.Json.Nodes.JsonObject();
            foreach (var action in input.Actions)
                list[action.Name] = new System.Text.Json.Nodes.JsonArray(input.GetActionBindings(action.Name)
                    .Select(binding => (System.Text.Json.Nodes.JsonNode)string.Join("+", binding.Select(control => InputManager.ControlName(control)))).ToArray());
            return Automation.AutomationStep.Done(list);
        });
    }

    private static System.Collections.IEnumerable Hold(Automation.AutomationDriver automation, int[] controls, double seconds)
    {
        foreach (var control in controls)
            automation.SetControl(control, true);
        var until = automation.Frame + 2;
        foreach (var _ in automation.Wait(seconds))
            yield return null;
        while (automation.Frame < until)
            yield return null;
        foreach (var control in controls)
            automation.SetControl(control, false);
        yield return null;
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
    public void RenderFrame(PlayerFrame frame)
    {
        AudioCapture.Advance(frame.DeltaSeconds);
        audio.Update(frame.DeltaSeconds);
    }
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

    private bool perfRegistered;
    private PerfSampler? perfSampler;

    // Collects per-frame timings for the "perf" automation command.
    private sealed class PerfSampler(double seconds)
    {
        public readonly double Until = seconds;
        public readonly List<float> Frame = [], Cpu = [], Gpu = [], Draws = [], Allocated = [];
        public readonly List<float>[] Phases = [[], [], [], [], []];
        public bool Done;
    }

    public void BeginFrame(PlayerFrame frame)
    {
        if (!perfRegistered && Automation.AutomationDriver.Active is { } automation)
        {
            perfRegistered = true;
            automation.Register("perf", "Samples frame timings for {seconds} (3): median and 95th percentile frame, CPU phases (update, steps, after steps, render, end), GPU, draw calls and allocations.", arguments =>
            {
                var seconds = arguments["seconds"] is System.Text.Json.Nodes.JsonValue value && value.TryGetValue<double>(out var given) ? given : 3;
                var sampler = perfSampler = new PerfSampler(session.Statistics.ElapsedSeconds + seconds);
                return Automation.AutomationStep.Until(() => sampler.Done, () =>
                {
                    static System.Text.Json.Nodes.JsonObject Summary(List<float> values)
                    {
                        var sorted = values.Where(float.IsFinite).Order().ToList();
                        float At(double q) => sorted.Count == 0 ? float.NaN : sorted[Math.Clamp((int)(q * (sorted.Count - 1)), 0, sorted.Count - 1)];
                        return new() { ["median"] = MathF.Round(At(.5), 3), ["p95"] = MathF.Round(At(.95), 3), ["max"] = MathF.Round(At(1), 3) };
                    }
                    var median = Summary(sampler.Frame)["median"]!.GetValue<float>();
                    return new System.Text.Json.Nodes.JsonObject
                    {
                        ["frames"] = sampler.Frame.Count,
                        ["fps"] = median > 0 ? MathF.Round(1000 / median, 1) : null,
                        ["frameMs"] = Summary(sampler.Frame),
                        ["cpuMs"] = Summary(sampler.Cpu),
                        ["updateMs"] = Summary(sampler.Phases[0]),
                        ["stepsMs"] = Summary(sampler.Phases[1]),
                        ["afterStepsMs"] = Summary(sampler.Phases[2]),
                        ["renderMs"] = Summary(sampler.Phases[3]),
                        ["endMs"] = Summary(sampler.Phases[4]),
                        ["gpuMs"] = Summary(sampler.Gpu),
                        ["drawCalls"] = Summary(sampler.Draws),
                        ["allocatedBytes"] = Summary(sampler.Allocated),
                    };
                });
            });
        }
        if (perfSampler is { Done: false } sampling)
        {
            var statistics = session.Statistics;
            sampling.Frame.Add((float)(statistics.FrameSeconds * 1000));
            sampling.Cpu.Add(statistics.CpuMilliseconds);
            for (var phase = 0; phase < sampling.Phases.Length && phase < statistics.PhaseMilliseconds.Length; phase++)
                sampling.Phases[phase].Add(statistics.PhaseMilliseconds[phase]);
            sampling.Gpu.Add(gpuTimer.Milliseconds);
            sampling.Draws.Add(DrawCalls);
            sampling.Allocated.Add((float)statistics.AllocatedBytesPerFrame);
            sampling.Done = statistics.ElapsedSeconds >= sampling.Until;
        }
        DrawCalls = 0;
        gpuFrameSlot = gpuTimer.BeginFrame(performance.Visible || frameLogInterval > 0 || autoTune?.Running == true || perfSampler is { Done: false });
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
        if (ReadProcessMemory(out var anonymousKb, out var swapKb))
            DebugConsole.Runtime.Info($"Memory: {(anonymousKb + swapKb) / 1024} MB (anonymous RSS {anonymousKb / 1024} MB + swap {swapKb / 1024} MB), managed heap {GC.GetTotalMemory(false) / 1048576} MB");
    }

    // Anonymous RSS + swap from /proc/self/status (Linux and Android): the dynamic memory figure Google Play's
    // memory usage threshold is measured on. False where the file does not exist.
    private static bool ReadProcessMemory(out long anonymousKb, out long swapKb)
    {
        anonymousKb = swapKb = 0;
        if (!OperatingSystem.IsLinux() && !OperatingSystem.IsAndroid())
            return false;
        try
        {
            var found = false;
            foreach (var line in File.ReadLines("/proc/self/status"))
            {
                if (line.StartsWith("RssAnon:", StringComparison.Ordinal))
                    found = long.TryParse(line.AsSpan(8).Trim().TrimEnd("kB").Trim(), out anonymousKb);
                else if (line.StartsWith("VmSwap:", StringComparison.Ordinal))
                    long.TryParse(line.AsSpan(7).Trim().TrimEnd("kB").Trim(), out swapKb);
            }
            return found;
        }
        catch (IOException)
        {
            return false;
        }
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
        {
            touch?.Draw();
            Automation.AutomationCursor.Draw(Automation.AutomationDriver.Active);
        }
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
