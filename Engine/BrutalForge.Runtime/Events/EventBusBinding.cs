using BrutalForge.Runtime.Documents;

namespace BrutalForge.Runtime.Events;

/// <summary>An inspector-authored bus event on any component property.</summary>
/// <remarks>Full reference: <seealso href="file:///C:/Users/Theo/RiderProjects/HelloBrutal/.build/ScriptReference/BrutalForge.Runtime.Events.struct.html">Open in Script Reference</seealso>.</remarks>
public readonly record struct EventBusBinding(string Bus, string EventType, string Payload)
{
    public static EventBusBinding Read(AssetNode property, Func<string, string>? expand = null)
    {
        if (property.Name is not ("property" or "field") || (string?)property.Property("type") is not "event" && (string?)property.Property("kind") is not "event")
            throw new InvalidDataException("Expected an event property or field.");
        return new((string?)property.Property("bus") ?? IEventBus.ApplicationBus,
            (string?)property.Property("eventType") ?? "", EventStructPayload.Expand(property.Value.Length == 0 ? "{}" : property.Value, expand));
    }
    public bool Publish(EventDispatcher dispatcher, string source) => dispatcher.Publish(Bus, EventType, Payload, source);
}
