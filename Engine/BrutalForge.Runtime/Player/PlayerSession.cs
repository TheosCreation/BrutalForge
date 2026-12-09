namespace BrutalForge.Runtime.Player;

/// <summary>Timing and focus shared by persistent services during a player frame.</summary>
public readonly record struct PlayerFrame(float DeltaSeconds, double ElapsedSeconds, int FrameIndex, bool Focused, double Interpolation);

/// <summary>Optional startup and shutdown hooks for a service that survives scene changes.</summary>
public interface IPlayerSessionService
{
    void Start();
    void Stop();
}

/// <summary>Begins UI or other frame resources before ordinary frame updates.</summary>
public interface IPlayerFrameBeginService
{
    void BeginFrame(PlayerFrame frame);
}
/// <summary>Updates persistent session policy and input once per rendered frame.</summary>
public interface IPlayerFrameService
{
    void UpdateFrame(PlayerFrame frame);
}
/// <summary>Advances persistent simulation work once per fixed step.</summary>
public interface IPlayerFixedService
{
    void FixedUpdate(float dt);
}
/// <summary>Reacts to simulation results before presentation.</summary>
public interface IPlayerAfterSimulationService
{
    void AfterSimulation(PlayerFrame frame);
}
/// <summary>Renders a persistent service after simulation.</summary>
public interface IPlayerRenderService
{
    void RenderFrame(PlayerFrame frame);
}
/// <summary>Completes UI and frame resources before presentation.</summary>
public interface IPlayerFrameEndService
{
    void EndFrame(PlayerFrame frame);
}

/// <summary>Owns ordered services for a player session independently of loaded scene lifetimes.</summary>
/// <remarks>Register services once before starting. A service implements only the phases it needs. Dispose the session before its host.</remarks>
public sealed class PlayerSession : IDisposable
{
    private readonly List<(object Service, bool Owned)> services = [];
    private IPlayerFrameBeginService[] begin = [];
    private IPlayerFrameService[] update = [];
    private IPlayerFixedService[] simulation = [];
    private IPlayerAfterSimulationService[] after = [];
    private IPlayerRenderService[] render = [];
    private IPlayerFrameEndService[] end = [];
    private FixedStepClock? clock;
    private bool started, disposed, stopRequested, running;
    private int startedCount;

    /// <summary>Completed-frame performance measurements owned by this session.</summary>
    public FrameStatistics Statistics { get; } = new();
    /// <summary>Whether the next rendered frame may advance simulation.</summary>
    public bool SimulationEnabled { get; set; } = true;
    /// <summary>Requests one fixed step instead of adding the frame interval. Cleared after an allowed simulation frame.</summary>
    public bool SingleStepRequested
    {
        get; set;
    }
    /// <summary>Whether a service has asked the run loop to finish.</summary>
    public bool StopRequested => stopRequested;
    /// <summary>Remaining simulation fraction for interpolated rendering.</summary>
    public double Interpolation => clock?.Interpolation ?? 0;

    /// <summary>Registers a persistent service in phase order, optionally leaving its disposal to an external owner such as DI.</summary>
    public T Add<T>(T service, bool owned = true) where T : class
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        ArgumentNullException.ThrowIfNull(service);
        if (started || running)
            throw new InvalidOperationException("Register session services before starting the session.");
        if (services.Any(entry => ReferenceEquals(entry.Service, service)))
            throw new ArgumentException("The service is already registered.", nameof(service));
        services.Add((service, owned));
        return service;
    }

    /// <summary>Starts registered services in registration order. Repeated calls while started have no effect.</summary>
    public void Start()
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (started)
            return;
        begin = Phases<IPlayerFrameBeginService>();
        update = Phases<IPlayerFrameService>();
        simulation = Phases<IPlayerFixedService>();
        after = Phases<IPlayerAfterSimulationService>();
        render = Phases<IPlayerRenderService>();
        end = Phases<IPlayerFrameEndService>();
        started = true;
        try
        {
            foreach (var entry in services)
            {
                startedCount++;
                if (entry.Service is IPlayerSessionService service)
                    service.Start();
            }
        }
        catch { try { Stop(); } catch { /* Preserve the initialization error after attempting all cleanup. */ } throw; }
    }
    private T[] Phases<T>() => services.Select(entry => entry.Service).OfType<T>().ToArray();
    private void RequireStarted()
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (!started)
            throw new InvalidOperationException("Start the session before dispatching its phases.");
    }
    /// <summary>Dispatches frame resource setup in registration order.</summary>
    public void BeginFrame(PlayerFrame frame)
    {
        RequireStarted();
        foreach (var service in begin)
            service.BeginFrame(frame);
    }
    /// <summary>Dispatches persistent frame updates in registration order.</summary>
    public void UpdateFrame(PlayerFrame frame)
    {
        RequireStarted();
        foreach (var service in update)
            service.UpdateFrame(frame);
    }
    /// <summary>Dispatches a single fixed simulation step in registration order.</summary>
    public void Step(float dt)
    {
        RequireStarted();
        if (!float.IsFinite(dt) || dt < 0)
            throw new ArgumentOutOfRangeException(nameof(dt));
        foreach (var service in simulation)
            service.FixedUpdate(dt);
    }
    /// <summary>Dispatches reactions to completed simulation in registration order.</summary>
    public void AfterSimulation(PlayerFrame frame)
    {
        RequireStarted();
        foreach (var service in after)
            service.AfterSimulation(frame);
    }
    /// <summary>Dispatches presentation in registration order.</summary>
    public void RenderFrame(PlayerFrame frame)
    {
        RequireStarted();
        foreach (var service in render)
            service.RenderFrame(frame);
    }
    /// <summary>Dispatches frame resource completion in registration order.</summary>
    public void EndFrame(PlayerFrame frame)
    {
        RequireStarted();
        foreach (var service in end)
            service.EndFrame(frame);
    }

    /// <summary>Drops simulation backlog, for example after capture, pause or level changes.</summary>
    public void ResetSimulation() => clock?.Reset();
    /// <summary>Finishes the run loop after its current frame.</summary>
    public void RequestStop() => stopRequested = true;

    /// <summary>Runs the shared window, frame and bounded fixed-step loop until the host or a service requests shutdown.</summary>
    /// <param name="host">An already-open player host that outlives the session.</param>
    /// <param name="stepSeconds">The simulation interval in seconds.</param>
    /// <param name="frameLimit">Optional number of frames for diagnostics; zero has no limit.</param>
    /// <param name="ignoreWindowFocus">Allows automated rendering while unfocused. Platform overlays still suspend input focus.</param>
    public void Run(PlayerHost host, double stepSeconds, int frameLimit = 0, bool ignoreWindowFocus = false)
    {
        ArgumentNullException.ThrowIfNull(host);
        if (frameLimit < 0)
            throw new ArgumentOutOfRangeException(nameof(frameLimit));
        ObjectDisposedException.ThrowIf(disposed, this);
        if (running)
            throw new InvalidOperationException("The session is already running.");
        clock = new FixedStepClock(stepSeconds);
        running = true;
        try
        {
            Start();
            for (var index = 0; !stopRequested && !host.Window.ShouldClose && !host.Connection.StopRequested && (frameLimit == 0 || index < frameLimit); index++)
            {
                var dt = (float)Statistics.BeginFrame();
                // Recording: every frame lasts exactly the video's frame time, however long it took to draw.
                if (host.Automation?.FixedFrameSeconds is { } fixedFrame)
                    dt = (float)fixedFrame;
                host.PollEvents();
                var focused = (host.Focused || ignoreWindowFocus) && !Plugins.PlatformServices.OverlayActive;
                var frame = new PlayerFrame(dt, Statistics.ElapsedSeconds, index, focused, clock.Interpolation);
                BeginFrame(frame);
                UpdateFrame(frame);
                Statistics.EndPhase(0);
                if (!stopRequested && SimulationEnabled && host.Connection.Advance())
                {
                    clock.Accumulate(SingleStepRequested || host.Connection.Paused ? stepSeconds : dt);
                    SingleStepRequested = false;
                    while (clock.TryStep())
                    {
                        Step((float)stepSeconds);
                        Statistics.CountStep();
                    }
                    clock.CompleteFrame();
                }
                else
                    clock.Reset();
                frame = frame with
                {
                    Interpolation = clock.Interpolation
                };
                Statistics.EndPhase(1);
                AfterSimulation(frame);
                Statistics.EndPhase(2);
                frame = frame with
                {
                    Interpolation = clock.Interpolation
                };
                RenderFrame(frame);
                Statistics.EndPhase(3);
                EndFrame(frame);
                Statistics.EndPhase(4);
                Statistics.EndFrame();
                host.Present();
                var size = host.Window.FramebufferSize;
                if (size.X <= 0 || size.Y <= 0)
                    Thread.Sleep(16);
            }
        }
        finally { running = false; Stop(); }
    }

    /// <summary>Stops initialized services in reverse order, attempting every shutdown hook even if one fails.</summary>
    public void Stop()
    {
        if (!started)
            return;
        started = false;
        List<Exception>? errors = null;
        for (var index = startedCount - 1; index >= 0; index--)
        if (services[index].Service is IPlayerSessionService service)
            try
            {
                service.Stop();
            }
            catch (Exception error) { (errors ??= []).Add(error); }
        startedCount = 0;
        if (errors != null)
            throw new AggregateException("One or more player session services failed to stop.", errors);
    }

    /// <summary>Stops the session and disposes owned services in reverse order.</summary>
    public void Dispose()
    {
        if (disposed)
            return;
        List<Exception>? errors = null;
        try
        {
            Stop();
        }
        catch (Exception error) { (errors ??= []).Add(error); }
        disposed = true;
        for (var index = services.Count - 1; index >= 0; index--)
        if (services[index] is { Owned: true, Service: IDisposable service })
            try
            {
                service.Dispose();
            }
            catch (Exception error) { (errors ??= []).Add(error); }
        services.Clear();
        begin = [];
        update = [];
        simulation = [];
        after = [];
        render = [];
        end = [];
        if (errors != null)
            throw new AggregateException("One or more player session services failed to dispose.", errors);
    }
}
