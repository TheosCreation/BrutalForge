using BrutalForge.Runtime.Logging;

namespace BrutalForge.Runtime.Rendering;

/// <summary>One step of <see cref="GraphicsAutoTune.Presets"/>: a render resolution (<see cref="SceneRenderer.Quality"/>) and graphics levels.</summary>
/// <param name="Quality">The world's render resolution: 0 half, 1 three quarters, 2 full (see <see cref="SceneRenderer.Quality"/>).</param>
/// <param name="Shadows">Sun shadows.</param>
/// <param name="Reflections">Reflection probes and views into textures.</param>
public readonly record struct GraphicsPreset(int Quality, GraphicsLevel Shadows, GraphicsLevel Reflections);

/// <summary>What <see cref="GraphicsAutoTune"/> chose.</summary>
/// <param name="Preset">The settings now applied to the renderer.</param>
/// <param name="TargetHertz">The frame rate it aimed for (the display's refresh rate when it started).</param>
/// <param name="GpuMilliseconds">The GPU time per frame measured with <paramref name="Preset"/>.</param>
public readonly record struct GraphicsAutoTuneResult(GraphicsPreset Preset, float TargetHertz, float GpuMilliseconds);

/// <summary>
/// Finds the best-looking graphics settings that still render at the display's refresh rate, by measuring the GPU while the
/// game plays. A game starts it on a fresh install (<see cref="Start"/>) and pauses it whenever the screen is not
/// representative gameplay (menus, loading, cutscenes); the engine feeds it each frame's timing.
/// </summary>
/// <remarks>
/// It walks <see cref="Presets"/> from the device tier's default: up while a preset fits the frame budget with headroom, down
/// while it does not. Each step settles for a moment (new shaders compile, render targets resize), then takes the median GPU
/// time over a few seconds. When nothing fits the refresh rate it settles for the best preset that holds 60 frames a second.
/// </remarks>
public sealed class GraphicsAutoTune(SceneRenderer? renderer = null)
{
    /// <summary>Settings from best looking to cheapest. Each step costs the GPU noticeably less than the one before.</summary>
    public static IReadOnlyList<GraphicsPreset> Presets { get; } =
    [
        new(2, GraphicsLevel.High, GraphicsLevel.High),
        new(2, GraphicsLevel.Medium, GraphicsLevel.Medium),
        new(1, GraphicsLevel.Medium, GraphicsLevel.Low),
        new(1, GraphicsLevel.Low, GraphicsLevel.Low),
        new(0, GraphicsLevel.Low, GraphicsLevel.Off),
        new(0, GraphicsLevel.Off, GraphicsLevel.Off)
    ];

    /// <summary>Share of the frame budget the GPU may use: phones slow down as they warm up, and the CPU's work overlaps.</summary>
    public const float Headroom = .8f;
    private const double SettleSeconds = 1, MeasureSeconds = 2.5;
    private const int MinimumSamples = 30;

    private readonly float?[] measured = new float?[Presets.Count];
    private readonly List<float> samples = [];
    private int index;
    private double settled, measuring;
    private float targetHertz;

    /// <summary>A tune is in progress.</summary>
    public bool Running
    {
        get; private set;
    }

    /// <summary>Set while the frame is not representative gameplay; paused frames are not measured.</summary>
    public bool Paused
    {
        get; set;
    }

    /// <summary>Raised once a tune finishes, after its settings are applied to the renderer.</summary>
    public event Action<GraphicsAutoTuneResult>? Completed;

    /// <summary>The preset matching the device tier's defaults, where a tune starts.</summary>
    public static int DefaultPresetIndex => DefaultPresetIndexFor(DeviceClass.Tier);

    /// <summary>The preset matching a <paramref name="tier"/> device's defaults.</summary>
    public static int DefaultPresetIndexFor(DeviceTier tier) => tier switch
    {
        DeviceTier.Low => Presets.Count - 1,
        DeviceTier.Medium => 2,
        _ => 0
    };

    /// <summary>Starts tuning for <paramref name="targetHertz"/> (by default the display's <see cref="DisplayRefreshRate.Hertz"/>).</summary>
    public void Start(float targetHertz = 0)
    {
        if (renderer == null)
            return;
        this.targetHertz = Math.Clamp(targetHertz > 0 ? targetHertz : DisplayRefreshRate.Hertz, 30, 240);
        Array.Clear(measured);
        Running = true;
        DebugConsole.Renderer.Info($"Graphics auto-tune: aiming for {this.targetHertz:0} fps");
        Apply(DefaultPresetIndex);
    }

    /// <summary>Stops a tune and keeps the renderer's current settings (the player chose their own).</summary>
    public void Cancel() => Running = false;

    /// <summary>Feeds one frame: its GPU time (NaN when the driver cannot measure it) and its whole duration, in milliseconds.</summary>
    public void Sample(float gpuMilliseconds, float frameMilliseconds, double frameSeconds)
    {
        if (!Running || Paused || renderer == null)
            return;
        // Long frames (a hitch, the app returning from the background) are neither measured nor counted towards settling.
        if (frameSeconds is <= 0 or > .25)
            return;
        if (settled < SettleSeconds)
        {
            settled += frameSeconds;
            return;
        }
        // Without GPU timer queries the frame time is the best measure left; vsync caps it at the budget, so it can only
        // show that a preset is too slow, never how much faster than the display it is.
        samples.Add(float.IsFinite(gpuMilliseconds) && gpuMilliseconds > 0 ? gpuMilliseconds : frameMilliseconds);
        measuring += frameSeconds;
        if (measuring < MeasureSeconds || samples.Count < MinimumSamples)
            return;
        samples.Sort();
        var milliseconds = samples[samples.Count / 2];
        measured[index] = milliseconds;
        DebugConsole.Renderer.Info($"Graphics auto-tune: preset {index} ({Presets[index]}) {milliseconds:0.0} ms GPU, budget {Budget(targetHertz):0.0} ms");
        var next = Fits(milliseconds, targetHertz) ? index - 1 : index + 1;
        if (next >= 0 && next < Presets.Count && measured[next] == null)
            Apply(next);
        else
            Finish();
    }

    private static float Budget(float hertz) => 1000 / hertz * Headroom;
    private static bool Fits(float milliseconds, float hertz) => milliseconds <= Budget(hertz);

    private void Apply(int preset)
    {
        index = preset;
        settled = measuring = 0;
        samples.Clear();
        var settings = Presets[preset];
        renderer!.Quality = settings.Quality;
        renderer.Graphics = new() { Shadows = settings.Shadows, Reflections = settings.Reflections };
    }

    private void Finish()
    {
        // The best looking preset that holds the refresh rate; failing that, the best that holds 60 fps; failing that, the cheapest.
        var choice = Choose(targetHertz) ?? Choose(Math.Min(60, targetHertz)) ?? Presets.Count - 1;
        Apply(choice);
        Running = false;
        var gpu = measured[choice] ?? float.NaN;
        DebugConsole.Renderer.Info($"Graphics auto-tune: chose preset {choice} ({Presets[choice]}), {gpu:0.0} ms GPU for {targetHertz:0} fps");
        Completed?.Invoke(new(Presets[choice], targetHertz, gpu));
    }

    private int? Choose(float hertz)
    {
        for (var preset = 0; preset < Presets.Count; preset++)
            if (measured[preset] is { } milliseconds && Fits(milliseconds, hertz))
                return preset;
        return null;
    }
}
