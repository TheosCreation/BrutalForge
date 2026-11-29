using System.Globalization;
using System.Reflection;
using BrutalForge.Runtime.Documents;
using BrutalForge.Runtime.Animation;
using BrutalForge.Runtime.Assets;

namespace BrutalForge.Runtime.Events;

// IDs are serialized, but authors choose functions from a catalog rather than typing method names.
[AttributeUsage(AttributeTargets.Method, Inherited = true)]
/// <summary>Event Function Attribute.</summary>
/// <remarks>Full reference: <seealso href="file:///C:/Users/Theo/RiderProjects/HelloBrutal/.build/ScriptReference/BrutalForge.Runtime.Events.EventFunctionAttribute.html">Open in Script Reference</seealso>.</remarks>
public sealed class EventFunctionAttribute(string id) : Attribute
{
    public string Id { get; } = id;
}
[AttributeUsage(AttributeTargets.Class)]
/// <summary>Event Target Attribute.</summary>
/// <remarks>Full reference: <seealso href="file:///C:/Users/Theo/RiderProjects/HelloBrutal/.build/ScriptReference/BrutalForge.Runtime.Events.EventTargetAttribute.html">Open in Script Reference</seealso>.</remarks>
public sealed class EventTargetAttribute(string id) : Attribute
{
    public string Id { get; } = id;
}

/// <summary>Event Context.</summary>
/// <remarks>Full reference: <seealso href="file:///C:/Users/Theo/RiderProjects/HelloBrutal/.build/ScriptReference/BrutalForge.Runtime.Events.EventContext.html">Open in Script Reference</seealso>.</remarks>
public sealed record EventContext(string Source, string String = "", float Float = 0, int Int = 0, bool Bool = false, string Reference = "");
/// <summary>Event Diagnostic.</summary>
/// <remarks>Full reference: <seealso href="file:///C:/Users/Theo/RiderProjects/HelloBrutal/.build/ScriptReference/BrutalForge.Runtime.Events.EventDiagnostic.html">Open in Script Reference</seealso>.</remarks>
public sealed record EventDiagnostic(string Source, string Message);

/// <summary>A reusable signal asset. Listeners belong to a runtime dispatcher, never to the asset.</summary>
/// <remarks>Full reference: <seealso href="file:///C:/Users/Theo/RiderProjects/HelloBrutal/.build/ScriptReference/BrutalForge.Runtime.Events.EventAsset.html">Open in Script Reference</seealso>.</remarks>
public sealed record EventAsset(string Id, string Name)
{
    public static EventAsset Load(GameAssetCatalog catalog, string reference)
    {
        if (!catalog.Assets.TryGetValue(reference, out var entry) || entry.Type != "Engine.Event")
            throw new InvalidDataException($"Missing event asset '{reference}'.");
        var xml = GameAssetCatalog.ReadDocument(catalog.PathFor(reference));
        if (xml.Name != "eventAsset" || (int?)xml.Property("version") != 1 || (string?)xml.Property("id") != reference)
            throw new InvalidDataException($"Invalid event asset '{reference}'.");
        return new(reference, (string?)xml.Property("name") ?? entry.Name);
    }
}

/// <summary>
/// A scene's event dispatcher: resolves event targets by component id, raises authored event assets,
/// publishes struct payloads to <see cref="IEventBus"/> buses and reports diagnostics.
/// Scripts access it through <c>World.Events</c>.
/// </summary>
/// <remarks>Full reference: <seealso href="file:///C:/Users/Theo/RiderProjects/HelloBrutal/.build/ScriptReference/BrutalForge.Runtime.Events.EventDispatcher.html">Open in Script Reference</seealso>.</remarks>
public sealed class EventDispatcher : IDisposable
{
    private sealed record Target(object Instance, Func<bool>? Active);
    private readonly Dictionary<string, Target> targets = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<Action<EventContext>>> listeners = new(StringComparer.Ordinal);
    private readonly HashSet<string> reported = [];
    public Action<EventDiagnostic>? Diagnostic { get; set; } = d => Console.Error.WriteLine($"Event [{d.Source}]: {d.Message}");
    public Func<string, EventAsset>? ResolveAsset
    {
        get; set;
    }
    /// <summary>The registry of <see cref="IEventBus"/> buses behind <c>World.Events.Buses</c>, or null when no buses were configured.</summary>
    public EventBusRegistry? Buses
    {
        get; set;
    }
    public Func<string, object?>? ResolveObject
    {
        get; set;
    }
    public object? ResolveReference(string id, Type expected)
    {
        var value = targets.TryGetValue(id, out var entry) && entry.Active?.Invoke() != false ? entry.Instance : ResolveObject?.Invoke(id);
        if (value == null)
            throw new InvalidDataException($"Event object reference '{id}' is missing or inactive.");
        if (!expected.IsInstanceOfType(value))
            throw new InvalidDataException($"Event object reference '{id}' is {value.GetType().Name}; expected {expected.Name}.");
        return value;
    }
    public bool Publish(string bus, string eventType, string payload, string source)
    {
        try
        {
            if (Buses == null)
                throw new InvalidOperationException("No event bus registry is configured for this UI.");
            var type = EventStructPayload.Resolve(eventType);
            EventStructPayload.Publish(Buses.Get(bus), type, EventStructPayload.CreateResolved(type, payload, ResolveReference));
            return true;
        }
        catch (Exception e)
        {
            Report(source, $"Bus publish failed: {(e is TargetInvocationException ? e.InnerException?.Message : e.Message)}");
            return false;
        }
    }
    public void Report(string source, string message)
    {
        if (reported.Add(source + "\n" + message))
            Diagnostic?.Invoke(new(source, message));
    }
    public void RegisterTarget(string id, object target, Func<bool>? active = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        targets.Add(id, new(target, active));
    }
    public bool RemoveTarget(string id) => targets.Remove(id);
    public IDisposable Subscribe(string assetId, Action<EventContext> listener)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(assetId);
        ArgumentNullException.ThrowIfNull(listener);
        if (!listeners.TryGetValue(assetId, out var list))
            listeners[assetId] = list = [];
        list.Add(listener);
        return new Subscription(() => { list.Remove(listener); if (list.Count == 0) listeners.Remove(assetId); });
    }
    private sealed class Subscription(Action remove) : IDisposable
    {
        private Action? cleanup = remove; public void Dispose() => Interlocked.Exchange(ref cleanup, null)?.Invoke();
    }
    public bool Raise(string assetId, EventContext context)
    {
        try
        {
            if (ResolveAsset == null)
                throw new InvalidOperationException("No event asset resolver is configured.");
            _ = ResolveAsset(assetId);
        }
        catch (Exception e)
        {
            Report(context.Source, e.Message);
            return false;
        }
        if (!listeners.TryGetValue(assetId, out var list) || list.Count == 0)
        {
            Report(context.Source, $"Event '{assetId}' has no listeners.");
            return false;
        }
        var success = true;
        foreach (var listener in list.ToArray())
            try
            {
                listener(context);
            }
            catch (Exception e)
            {
                success = false;
                Report(context.Source, $"Listener for '{assetId}' failed: {e.Message}");
            }
        return success;
    }
    public static string? FunctionId(MethodInfo method) => method.GetCustomAttribute<EventFunctionAttribute>()?.Id
        ?? (method.GetCustomAttribute<AnimationEventAttribute>() is { } animation ? animation.Function ?? method.Name : Signature(method));
    public static string Signature(MethodInfo method) => method.Name + "(" + string.Join(",", method.GetParameters().Select(p => p.ParameterType.FullName)) + ")";
    public static bool Supported(MethodInfo method) => method.IsPublic && !method.IsStatic && !method.IsSpecialName && method.DeclaringType != typeof(object) && !method.IsGenericMethod && method.ReturnType == typeof(void)
        && (method.GetParameters().Length == 0 || method.GetParameters() is [var p] && new[] { typeof(EventContext), typeof(string), typeof(float), typeof(int), typeof(bool) }.Contains(p.ParameterType));
    public bool Invoke(string targetId, string function, EventContext context)
    {
        if (!targets.TryGetValue(targetId, out var entry) || entry.Active?.Invoke() == false)
        {
            Report(context.Source, $"Function target '{targetId}' is missing or inactive.");
            return false;
        }
        var target = entry.Instance;
        var matches = target.GetType().GetMethods(BindingFlags.Instance | BindingFlags.Public).Where(m => FunctionId(m) == function && Supported(m)).ToArray();
        if (matches.Length != 1)
        {
            Report(context.Source, $"Target '{targetId}' has {matches.Length} compatible functions with ID '{function}'. Expected exactly one public void function.");
            return false;
        }
        var method = matches[0];
        var parameter = method.GetParameters().FirstOrDefault()?.ParameterType;
        object? argument = parameter == typeof(string) ? context.String : parameter == typeof(float) ? context.Float : parameter == typeof(int) ? context.Int : parameter == typeof(bool) ? context.Bool : context;
        try
        {
            method.Invoke(target, parameter == null ? null : [argument]);
            return true;
        }
        catch (Exception e)
        {
            Report(context.Source, $"Function '{targetId}/{function}' failed: {(e is TargetInvocationException ? e.InnerException?.Message : e.Message)}");
            return false;
        }
    }
    public void Dispose()
    {
        targets.Clear();
        listeners.Clear();
        reported.Clear();
    }
}

/// <summary>Click Binding Mode.</summary>
/// <remarks>Full reference: <seealso href="file:///C:/Users/Theo/RiderProjects/HelloBrutal/.build/ScriptReference/BrutalForge.Runtime.Events.ClickBindingMode.html">Open in Script Reference</seealso>.</remarks>
public enum ClickBindingMode
{
    String, Event, Function, Bus
}
/// <summary>Click Binding.</summary>
/// <remarks>Full reference: <seealso href="file:///C:/Users/Theo/RiderProjects/HelloBrutal/.build/ScriptReference/BrutalForge.Runtime.Events.ClickBinding.html">Open in Script Reference</seealso>.</remarks>
public sealed record ClickBinding(ClickBindingMode Mode, string Action, string Event, string Target, string Function, EventContext Arguments, string? Error = null)
{
    public string Bus { get; init; } = "";
    public string EventType { get; init; } = "";
    public string Payload { get; init; } = "{}";
    public static readonly string[] Fields = ["clickMode", "action", "clickEvent", "clickTarget", "clickFunction", "clickString", "clickFloat", "clickInt", "clickBool", "clickReference", "clickBus", "clickEventType", "clickEventPayload"];
    public static ClickBinding Read(AssetNode component, string source, Func<string, string>? expand = null)
    {
        string Value(string key, string fallback = "")
        {
            var p = component.Children("property").FirstOrDefault(e => (string?)e.Property("name") == key);
            var value = p == null ? fallback : (string?)p.Property("ref") ?? p.Value;
            return expand?.Invoke(value) ?? value;
        }
        var modeText = Value("clickMode", "String");
        var valid = Enum.TryParse<ClickBindingMode>(modeText, true, out var mode) && Enum.IsDefined(mode);
        var floatText = Value("clickFloat", "0");
        var intText = Value("clickInt", "0");
        var boolText = Value("clickBool", "false");
        var floatValid = float.TryParse(floatText, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) && float.IsFinite(number);
        var intValid = int.TryParse(intText, NumberStyles.Integer, CultureInfo.InvariantCulture, out var integer);
        var boolValid = bool.TryParse(boolText, out var boolean);
        var rawPayload = component.Children("property").FirstOrDefault(p => (string?)p.Property("name") == "clickEventPayload")?.Value ?? "{}";
        string payload = rawPayload;
        string? payloadError = null;
        if (mode == ClickBindingMode.Bus)
            try
            {
                payload = EventStructPayload.Expand(rawPayload, expand);
            }
            catch (Exception e)
            {
                payloadError = e.Message;
            }
        return new(mode, Value("action"), Value("clickEvent"), Value("clickTarget"), Value("clickFunction"), new(source, Value("clickString"), number, integer, boolean, Value("clickReference")),
            !valid ? $"Unknown click mode '{modeText}'." : payloadError != null ? "Invalid event payload: " + payloadError : mode != ClickBindingMode.Bus && (!floatValid || !intValid || !boolValid) ? "Invalid click argument: expected a finite float, integer, and boolean." : null)
        {
            Bus = Value("clickBus", IEventBus.ApplicationBus),
            EventType = Value("clickEventType"),
            Payload = payload
        };
    }
    public bool Dispatch(EventDispatcher dispatcher, Action<string> stringAction)
    {
        if (Error != null)
        {
            dispatcher.Report(Arguments.Source, Error);
            return false;
        }
        switch (Mode)
        {
            case ClickBindingMode.Event:
                return dispatcher.Raise(Event, Arguments);
            case ClickBindingMode.Function:
                return dispatcher.Invoke(Target, Function, Arguments);
            case ClickBindingMode.Bus:
                return dispatcher.Publish(Bus, EventType, Payload, Arguments.Source);
            default:
                if (string.IsNullOrWhiteSpace(Action))
                {
                    dispatcher.Report(Arguments.Source, "String action is empty.");
                    return false;
                }
                stringAction(Action);
                return true;
        }
    }
}
