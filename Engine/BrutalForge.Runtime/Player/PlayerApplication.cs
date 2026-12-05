using Brutal.GlfwApi;
using BrutalForge.Runtime.DependencyInjection;
using BrutalForge.Runtime.Projects;
using BrutalForge.Runtime.Scenes;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace BrutalForge.Runtime.Player;

/// <summary>How <see cref="PlayerApplication"/> starts a game.</summary>
public sealed record PlayerApplicationOptions(string[] Args, string ProjectFile, IGameModule Game)
{
    public bool NoAudio
    {
        get; init;
    }
    /// <summary>Shows the engine's startup splash (off for windowed diagnostics).</summary>
    public bool ShowStartup { get; init; } = true;
    /// <summary>Runs on the new window before the splash, e.g. to apply saved display settings.</summary>
    public Action<GlfwWindow>? WindowOpened
    {
        get; init;
    }
    /// <summary>Loading work that runs while the splash shows.</summary>
    public Func<Task>? StartupWork
    {
        get; init;
    }
    /// <summary>Receives startup phase timings.</summary>
    public Action<string>? StartupTrace
    {
        get; init;
    }
    /// <summary>Frames to run before finishing (smoke tests); zero runs until the window closes.</summary>
    public int FrameLimit
    {
        get; init;
    }
    /// <summary>Keeps running while unfocused (automated runs).</summary>
    public bool IgnoreFocus
    {
        get; init;
    }
    /// <summary>Checks that the last frame of a limited run drew something (smoke tests).</summary>
    public bool VerifyLastFrame
    {
        get; init;
    }
    /// <summary>Overrides the project's fixed timestep (Physics settings).</summary>
    public double? StepSeconds
    {
        get; init;
    }
    /// <summary>Called once the session's services exist, before the first frame; false ends the run (a diagnostic finished).</summary>
    public Func<GameServiceScope, bool>? Prepared
    {
        get; init;
    }
    /// <summary>Called when the frame loop has finished, before services are released.</summary>
    public Action<GameServiceScope>? Finished
    {
        get; init;
    }
}

/// <summary>A game's per-session services, in the order the player runs their frame phases.</summary>
public sealed record PlayerServiceEntry(Type Type);

public static class PlayerServiceRegistration
{
    /// <summary>
    /// Registers a session service the player drives each frame (it implements any of the <c>IPlayer…Service</c> phases).
    /// Services run in registration order, between the engine's input (first) and its audio and frame end (last).
    /// </summary>
    public static IServiceCollection AddPlayerService<T>(this IServiceCollection services) where T : class
    {
        services.TryAddScoped<T>();
        services.AddSingleton(new PlayerServiceEntry(typeof(T)));
        return services;
    }

    public static IServiceCollection AddPlayerService<T>(this IServiceCollection services, Func<IServiceProvider, T> factory) where T : class
    {
        services.AddScoped(factory);
        services.AddSingleton(new PlayerServiceEntry(typeof(T)));
        return services;
    }
}

/// <summary>
/// Runs a game: opens the window (with the startup splash), builds the engine's services and the game's
/// (<see cref="IGameModule.ConfigureServices"/> and <see cref="IGameModule.ConfigureSession"/>), and drives the frame
/// loop: device input, the game's player services, the scene's fixed steps, drawing, audio and the closing overlays. A game
/// supplies a scene, a view and services, not a main loop.
/// </summary>
public static class PlayerApplication
{
    public static void Run(PlayerApplicationOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var project = new GameProject(options.ProjectFile);
        var settings = PlayerSettings.Load(project);
        Rendering.SceneRenderer.ProjectRenderPipeline = settings.RenderPipeline;
        using var host = PlayerHost.Open(options.ProjectFile, options.Args, options.ShowStartup, options.WindowOpened, options.StartupWork, options.StartupTrace);
        if (host == null)
            return;
        options.StartupTrace?.Invoke("player host");
        using var session = new PlayerSession();
        var engine = new EngineServiceOptions(project, settings) { NoAudio = options.NoAudio };
        using var services = new GameServices(collection =>
        {
            collection.AddSingleton(options);
            collection.AddSingleton(host);
            collection.AddSingleton(host.Window);
            collection.AddSingleton(session);
            options.Game.ConfigureServices(collection);
            options.Game.ConfigureSession(collection);
            collection.AddEngineServices(engine);
            collection.AddPlayerFrameServices();
        });
        options.StartupTrace?.Invoke("services configured");
        using var scope = services.CreateScope();
        options.StartupTrace?.Invoke("session scope created");
        if (options.Prepared?.Invoke(scope) == false)
            return;
        session.Add(scope.Resolve<PlayerInputService>(), owned: false);
        foreach (var entry in scope.Resolve<IEnumerable<PlayerServiceEntry>>())
            session.Add(scope.Services.GetRequiredService(entry.Type), owned: false);
        var runsScene = scope.Services.GetService<Physics.SceneSimulation>() != null;
        if (runsScene)
            session.Add(scope.Resolve<PlayerWorldService>(), owned: false);
        if (runsScene && scope.Services.GetService<Rendering.SceneRenderer>() != null)
            session.Add(scope.Resolve<PlayerRenderService>(), owned: false);
        session.Add(scope.Resolve<PlayerInspectionService>(), owned: false);
        session.Add(scope.Resolve<PlayerAudioService>(), owned: false);
        // Last: its overlays and the UI draw over the game's frame.
        session.Add(scope.Resolve<PlayerFrameEndService>(), owned: false);
        options.StartupTrace?.Invoke("frame services ready");
        session.Run(host, options.StepSeconds ?? Physics.PhysicsSettings.Current.RuntimeTimestep, options.FrameLimit, options.IgnoreFocus);
        options.Finished?.Invoke(scope);
    }
}
