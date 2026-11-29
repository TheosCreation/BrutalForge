using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace BrutalForge.Runtime.Events;

/// <summary>Event Bus Services.</summary>
/// <remarks>Full reference: <seealso href="file:///C:/Users/Theo/RiderProjects/HelloBrutal/.build/ScriptReference/BrutalForge.Runtime.Events.EventBusServices.html">Open in Script Reference</seealso>.</remarks>
public static class EventBusServices
{
    internal sealed class SceneBuses(EventBusRegistry application) : IDisposable
    {
        public EventBusRegistry Registry { get; } = application.CreateSceneRegistry();
        public void Dispose() => Registry.Dispose();
    }
    private sealed record Registration(string Name);
    public static string[] RegisteredNames(IServiceCollection services) => EventBusRegistry.DefaultNames
        .Concat(services.Where(d => d.ServiceType == typeof(Registration)).Select(d => ((Registration)d.ImplementationInstance!).Name))
        .Concat(services.Where(d => d.ServiceType == typeof(IEventBus) && d.IsKeyedService).Select(d => d.ServiceKey).OfType<string>())
        .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
    public static IServiceCollection AddEventBuses(this IServiceCollection services)
    {
        services.TryAddSingleton(sp =>
        {
            var registry = EventBusRegistry.CreateApplicationRegistry();
            foreach (var registration in sp.GetServices<Registration>())
            if (registration.Name != IEventBus.SceneBus && !registry.Names.Contains(registration.Name, StringComparer.Ordinal))
                registry.Create(registration.Name);
            return registry;
        });
        services.TryAddScoped(sp => new SceneBuses(sp.GetRequiredService<EventBusRegistry>()));
        foreach (var name in EventBusRegistry.DefaultNames)
            AddKey(services, name);
        return services;
    }
    public static IServiceCollection AddEventBus(this IServiceCollection services, string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        services.AddEventBuses();
        services.AddSingleton(new Registration(name));
        AddKey(services, name);
        return services;
    }
    private static void AddKey(IServiceCollection services, string name)
    {
        if (services.Any(d => d.ServiceType == typeof(IEventBus) && d.IsKeyedService && Equals(d.ServiceKey, name)))
            return;
        if (name == IEventBus.SceneBus)
            services.AddKeyedScoped<IEventBus>(name, (sp, _) => sp.GetRequiredService<SceneBuses>().Registry.Get(name));
        else
            services.AddKeyedSingleton<IEventBus>(name, (sp, _) => sp.GetRequiredService<EventBusRegistry>().Get(name));
    }
}
