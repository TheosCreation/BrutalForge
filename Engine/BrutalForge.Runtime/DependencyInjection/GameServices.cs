using Microsoft.Extensions.DependencyInjection;
using System.Runtime.CompilerServices;
using BrutalForge.Runtime.Scenes;

namespace BrutalForge.Runtime.DependencyInjection;

/// <summary>Game Services.</summary>
/// <remarks>Full reference: <seealso href="file:///C:/Users/Theo/RiderProjects/HelloBrutal/.build/ScriptReference/BrutalForge.Runtime.DependencyInjection.GameServices.html">Open in Script Reference</seealso>.</remarks>
public sealed class GameServices : IDisposable
{
    private readonly ServiceProvider provider;
    private static readonly object injectedMarker = new();
    private readonly ConditionalWeakTable<object, object> injected = new();
    private bool disposed;
    public GameServices(Action<IServiceCollection>? configure = null)
    {
        var services = new ServiceCollection();
        services.AddScoped<SceneServiceContext>();
        BrutalForge.Runtime.Events.EventBusServices.AddEventBuses(services);
        services.AddScoped(sp => new BrutalForge.Runtime.Events.EventDispatcher { Buses = sp.GetRequiredService<BrutalForge.Runtime.Events.EventBusServices.SceneBuses>().Registry });
        services.AddScoped(sp => sp.GetRequiredService<SceneServiceContext>().Scene ?? throw new InvalidOperationException("No scene is bound to this service scope."));
        configure?.Invoke(services);
        provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });
    }
    public T Resolve<T>() where T : notnull
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        var instance = provider.GetRequiredService<T>();
        InjectOnce(instance);
        return instance;
    }
    private void InjectOnce(object instance)
    {
        lock (injected)
        {
            if (injected.TryGetValue(instance, out _))
                return;
            injected.Add(instance, injectedMarker);
        }
        try
        {
            MemberInjection.Apply(instance, provider);
        }
        catch { lock (injected) injected.Remove(instance); throw; }
    }
    public GameServiceScope CreateScope()
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        return new(provider.CreateScope());
    }
    public GameServiceScope CreateSceneScope(SceneDocument scene)
    {
        var scope = CreateScope();
        scope.Services.GetRequiredService<SceneServiceContext>().Scene = scene;
        return scope;
    }
    public void Dispose()
    {
        if (disposed)
            return;
        disposed = true;
        provider.Dispose();
    }
    private sealed class SceneServiceContext
    {
        public SceneDocument? Scene; public SceneServiceContext()
        {
        }
    }
}

/// <summary>Game Service Scope.</summary>
/// <remarks>Full reference: <seealso href="file:///C:/Users/Theo/RiderProjects/HelloBrutal/.build/ScriptReference/BrutalForge.Runtime.DependencyInjection.GameServiceScope.html">Open in Script Reference</seealso>.</remarks>
public sealed class GameServiceScope : IDisposable
{
    private readonly IServiceScope scope;
    private readonly List<IDisposable> created = [];
    private readonly HashSet<IDisposable> owned = new(ReferenceEqualityComparer.Instance);
    private static readonly object injectedMarker = new();
    private readonly ConditionalWeakTable<object, object> injected = new();
    private bool disposed;
    public IServiceProvider Services
    {
        get
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            return scope.ServiceProvider;
        }
    }
    internal GameServiceScope(IServiceScope scope) => this.scope = scope;
    public T Resolve<T>() where T : notnull
    {
        var instance = Services.GetRequiredService<T>();
        Inject(instance);
        return instance;
    }
    public T ResolveKeyed<T>(object key) where T : notnull
    {
        var instance = Services.GetRequiredKeyedService<T>(key);
        Inject(instance);
        return instance;
    }
    public T Create<T>(params object[] arguments) where T : class
    {
        var instance = ActivatorUtilities.CreateInstance<T>(Services, arguments);
        try
        {
            Inject(instance, arguments);
        }
        catch { if (instance is IDisposable failed) failed.Dispose(); throw; }
        if (instance is IDisposable disposable)
            Own(disposable);
        return instance;
    }
    internal T CreateSceneBehaviour<T>(SceneBehaviourContext context) where T : class
    {
        var instance = ActivatorUtilities.CreateInstance<T>(Services);
        if (instance is SceneBehaviour script)
            script.Attach(context);
        try
        {
            Inject(instance, context);
        }
        catch { if (instance is IDisposable failed) failed.Dispose(); throw; }
        if (instance is IDisposable disposable)
            Own(disposable);
        return instance;
    }
    public void Inject(object instance, params object[] overrides)
    {
        if (injected.TryGetValue(instance, out _))
            return;
        lock (injected)
        {
            if (injected.TryGetValue(instance, out _))
                return;
            injected.Add(instance, injectedMarker);
        }
        try
        {
            MemberInjection.Apply(instance, Services, overrides);
        }
        catch { lock (injected) injected.Remove(instance); throw; }
    }
    internal void Own(IDisposable instance)
    {
        if (owned.Add(instance))
            created.Add(instance);
    }
    public void Dispose()
    {
        if (disposed)
            return;
        disposed = true;
        List<Exception>? errors = null;
        for (var i = created.Count - 1; i >= 0; i--)
            try
            {
                created[i].Dispose();
            }
            catch (Exception error)
            {
                (errors ??= []).Add(error);
            }
        try
        {
            scope.Dispose();
        }
        catch (Exception error) { (errors ??= []).Add(error); }
        if (errors != null)
            throw new AggregateException("Service scope disposal failed.", errors);
    }
}
