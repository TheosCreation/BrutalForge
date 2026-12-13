using Microsoft.Extensions.DependencyInjection;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using BrutalForge.Runtime.Scenes;

namespace BrutalForge.Runtime.DependencyInjection;

/// <summary>Game Services.</summary>
/// <remarks>Full reference: <seealso href="https://deviousdevs.co.nz/brutalforge/reference/BrutalForge.Runtime.DependencyInjection.GameServices.html">Open in Script Reference</seealso>.</remarks>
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
/// <remarks>Full reference: <seealso href="https://deviousdevs.co.nz/brutalforge/reference/BrutalForge.Runtime.DependencyInjection.GameServiceScope.html">Open in Script Reference</seealso>.</remarks>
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
        var services = Services;
        var instance = arguments is { Length: 0 }
            ? ConstructorFactory<T>.Create(services)
            : ActivatorUtilities.CreateInstance<T>(services, arguments!);
        try
        {
            InjectCore(instance, arguments, arguments, trackEmpty: false);
        }
        catch { if (instance is IDisposable failed) failed.Dispose(); throw; }
        if (instance is IDisposable disposable)
            Own(disposable);
        return instance;
    }
    internal T CreateSceneBehaviour<T>(SceneBehaviourContext context, bool contextual) where T : class
    {
        var services = Services;
        var instance = contextual
            ? CreateWithContext<T>(services, context)
            : ConstructorFactory<T>.Create(services);
        if (!contextual && instance is SceneBehaviour script)
            script.Attach(context);
        try
        {
            InjectSceneBehaviour(instance, context);
        }
        catch { if (instance is IDisposable failed) failed.Dispose(); throw; }
        if (instance is IDisposable disposable)
            Own(disposable);
        return instance;
    }

    // ActivatorUtilities factories accept arrays. Keep one slot per thread, lending
    // it until the constructor returns so reentrant construction gets its own slot.
    [ThreadStatic]
    private static object[]? contextArguments;

    private static T CreateWithContext<T>(IServiceProvider services, SceneBehaviourContext context) where T : class
    {
        if (ConstructorFactory<T>.Contextual.Invoker is { } invoker)
            return (T)invoker.Invoke(context);

        var arguments = contextArguments ?? new object[1];
        contextArguments = null;
        arguments[0] = context;
        try
        {
            return ConstructorFactory<T>.Contextual.Factory is { } factory
                ? (T)factory(services, arguments)
                : ActivatorUtilities.CreateInstance<T>(services, arguments);
        }
        finally
        {
            arguments[0] = null!;
            contextArguments = arguments;
        }
    }

    private static class ConstructorFactory<T> where T : class
    {
        private static readonly ConstructorInfo? constructor = FindSingleConstructor();
        private static readonly ParameterInfo[] parameters = constructor?.GetParameters() ?? [];

        internal static T Create(IServiceProvider services)
        {
            if (Parameterless.Invoker is { } invoker)
                return (T)invoker.Invoke();
            if (Parameterless.Factory is { } factory)
                return (T)factory(services, null);
            return ActivatorUtilities.CreateInstance<T>(services);
        }

        private static class Parameterless
        {
            internal static readonly ConstructorInvoker? Invoker = constructor != null && parameters.Length == 0
                ? ConstructorInvoker.Create(constructor) : null;
            internal static readonly ObjectFactory? Factory = constructor != null && Invoker == null
                ? ActivatorUtilities.CreateFactory(typeof(T), Type.EmptyTypes) : null;
        }

        internal static class Contextual
        {
            internal static readonly ConstructorInvoker? Invoker = constructor != null && parameters.Length == 1
                && parameters[0].ParameterType == typeof(SceneBehaviourContext) ? ConstructorInvoker.Create(constructor) : null;
            internal static readonly ObjectFactory? Factory = constructor != null && Invoker == null
                && parameters.Any(static parameter => parameter.ParameterType == typeof(SceneBehaviourContext))
                ? ActivatorUtilities.CreateFactory(typeof(T), [typeof(SceneBehaviourContext)]) : null;
        }

        // With competing constructors, DI must select based on the current provider's registrations.
        private static ConstructorInfo? FindSingleConstructor()
        {
            if (typeof(T).IsAbstract)
                return null;
            var constructors = typeof(T).GetConstructors();
            return constructors.Length == 1 ? constructors[0] : null;
        }
    }

    internal void InjectSceneBehaviour(object instance, SceneBehaviourContext context)
    {
        object value = context;
        InjectCore(instance, MemoryMarshal.CreateReadOnlySpan(ref value, 1), null, trackEmpty: false);
    }

    public void Inject(object instance, params object[] overrides)
        => InjectCore(instance, overrides, overrides, trackEmpty: true);

    private void InjectCore(object instance, ReadOnlySpan<object> overrides, object[]? originalOverrides, bool trackEmpty)
    {
        if (injected.TryGetValue(instance, out _))
            return;
        if (!trackEmpty && instance is not IInjectionAware && !MemberInjection.HasMembers(instance.GetType()))
            return;
        lock (injected)
        {
            if (injected.TryGetValue(instance, out _))
                return;
            injected.Add(instance, injectedMarker);
        }
        try
        {
            MemberInjection.Apply(instance, Services, overrides, originalOverrides);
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
