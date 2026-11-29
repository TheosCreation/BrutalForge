namespace BrutalForge.Runtime.Events;

/// <summary>
/// A named bus for typed, in-process events. Scene scripts read it through
/// <c>World.Events.Buses.Get(IEventBus.SceneBus)</c> to publish gameplay event structs.
/// </summary>
/// <remarks>Full reference: <seealso href="file:///C:/Users/Theo/RiderProjects/HelloBrutal/.build/ScriptReference/BrutalForge.Runtime.Events.IEventBus.html">Open in Script Reference</seealso>.</remarks>
public interface IEventBus
{
    /// <summary>Application-wide bus name for editor and cross-scene events.</summary>
    public const string ApplicationBus = "ApplicationBus";
    /// <summary>Per-scene bus name for gameplay events.</summary>
    public const string SceneBus = "SceneBus";
    void Subscribe<T>(Action<T> handler);
    void Unsubscribe<T>(Action<T> handler);
    void Publish<T>(T evt);
    void UnsubscribeAll(object owner);
    void Clear();
}

/// <summary>Instance-local, synchronous, exact-type delivery on the publishing thread.</summary>
/// <remarks>Full reference: <seealso href="file:///C:/Users/Theo/RiderProjects/HelloBrutal/.build/ScriptReference/BrutalForge.Runtime.Events.EventBus.html">Open in Script Reference</seealso>.</remarks>
public sealed class EventBus : IEventBus, IDisposable
{
    private sealed record Listener(Delegate Handler, object? Owner);
    private readonly object gate = new();
    private readonly Dictionary<Type, List<Listener>> handlers = [];
    private bool disposed;
    public Action<EventDiagnostic>? Diagnostic { get; set; } = d => Console.Error.WriteLine($"Event bus [{d.Source}]: {d.Message}");
    public string Name
    {
        get;
    }
    public EventBus(string name = "EventBus") => Name = name;
    public void Subscribe<T>(Action<T> handler)
    {
        ArgumentNullException.ThrowIfNull(handler);
        Add(handler, handler.Target);
    }
    private bool Add<T>(Action<T> handler, object? owner)
    {
        ArgumentNullException.ThrowIfNull(handler);
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            if (!handlers.TryGetValue(typeof(T), out var list))
                handlers[typeof(T)] = list = [];
            if (list.Any(l => l.Handler.Equals(handler)))
                return false;
            list.Add(new(handler, owner));
            return true;
        }
    }
    /// <summary>An explicit owner makes cleanup reliable for lambdas which capture a closure.</summary>
    public IDisposable Listen<T>(Action<T> handler, object? owner = null)
    {
        ArgumentNullException.ThrowIfNull(handler);
        lock (gate)
        {
            if (!Add(handler, owner ?? handler.Target))
                return new Subscription(() => { });
            var entry = handlers[typeof(T)].Single(l => l.Handler.Equals(handler));
            return new Subscription(() => { lock (gate) if (handlers.TryGetValue(typeof(T), out var list)) { list.RemoveAll(l => ReferenceEquals(l, entry)); if (list.Count == 0) handlers.Remove(typeof(T)); } });
        }
    }
    private sealed class Subscription(Action remove) : IDisposable
    {
        private Action? cleanup = remove; public void Dispose() => Interlocked.Exchange(ref cleanup, null)?.Invoke();
    }
    public void Unsubscribe<T>(Action<T> handler)
    {
        ArgumentNullException.ThrowIfNull(handler);
        lock (gate)
        if (handlers.TryGetValue(typeof(T), out var list))
        {
            list.RemoveAll(l => l.Handler.Equals(handler));
            if (list.Count == 0)
                handlers.Remove(typeof(T));
        }
    }
    public void UnsubscribeAll(object owner)
    {
        if (owner == null)
            return;
        lock (gate)
        foreach (var (type, list) in handlers.ToArray())
        {
            list.RemoveAll(l => ReferenceEquals(l.Owner, owner) || ReferenceEquals(l.Handler.Target, owner));
            if (list.Count == 0)
                handlers.Remove(type);
        }
    }
    public void Publish<T>(T evt)
    {
        Listener[] snapshot;
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            snapshot = handlers.TryGetValue(typeof(T), out var list) ? list.ToArray() : [];
        }
        foreach (var listener in snapshot)
            try
            {
                ((Action<T>)listener.Handler)(evt);
            }
            catch (Exception e)
            {
                // A logging callback must not starve subsequent subscribers either.
                try
                {
                    Diagnostic?.Invoke(new(Name, $"Subscriber for {typeof(T).FullName} failed: {e.Message}"));
                }
                catch { }
            }
    }
    public void Clear()
    {
        lock (gate)
            handlers.Clear();
    }
    public void Dispose()
    {
        lock (gate)
        {
            if (disposed)
                return;
            disposed = true;
            handlers.Clear();
        }
    }
}

/// <summary>Owns independent named buses. Custom implementations can also be registered.</summary>
/// <summary>Named registry of <see cref="IEventBus"/> instances; the application registry seeds per-scene registries.</summary>
/// <remarks>Full reference: <seealso href="file:///C:/Users/Theo/RiderProjects/HelloBrutal/.build/ScriptReference/BrutalForge.Runtime.Events.EventBusRegistry.html">Open in Script Reference</seealso>.</remarks>
public sealed class EventBusRegistry : IDisposable
{
    private readonly Dictionary<string, IEventBus> buses = new(StringComparer.Ordinal);
    private readonly object gate = new();
    private bool disposed;
    private readonly EventBusRegistry? application;
    public static readonly string[] DefaultNames = [IEventBus.ApplicationBus, IEventBus.SceneBus];
    public EventBusRegistry()
    {
        foreach (var name in DefaultNames)
            Create(name);
    }
    private EventBusRegistry(bool applicationOnly)
    {
        Create(IEventBus.ApplicationBus);
    }
    private EventBusRegistry(EventBusRegistry application)
    {
        this.application = application;
        Create(IEventBus.SceneBus);
    }
    internal static EventBusRegistry CreateApplicationRegistry() => new(applicationOnly: true);
    public EventBusRegistry CreateSceneRegistry()
    {
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            return new(application ?? this);
        }
    }
    public string[] Names
    {
        get
        {
            lock (gate)
                return buses.Keys.Concat(application?.Names ?? []).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
        }
    }
    public IEventBus Create(string name)
    {
        var bus = new EventBus(name);
        Register(name, bus);
        return bus;
    }
    public void Register(string name, IEventBus bus)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(bus);
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            buses.Add(name, bus);
        }
    }
    public IEventBus Get(string name)
    {
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            return buses.TryGetValue(name, out var bus) ? bus : application != null ? application.Get(name) : throw new KeyNotFoundException($"Event bus '{name}' is not registered in this scope.");
        }
    }
    public void Dispose()
    {
        IEventBus[] owned;
        lock (gate)
        {
            if (disposed)
                return;
            disposed = true;
            owned = buses.Values.Distinct(ReferenceEqualityComparer.Instance).Cast<IEventBus>().ToArray();
            buses.Clear();
        }
        foreach (var bus in owned)
        if (bus is IDisposable disposable)
            disposable.Dispose();
    }
}
