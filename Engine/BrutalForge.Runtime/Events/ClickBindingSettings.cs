using System.Globalization;
using BrutalForge.Runtime.Scenes;

namespace BrutalForge.Runtime.Events;

/// <summary>Reusable authored click settings. Numeric argument text can contain model expressions expanded when clicked.</summary>
public sealed class ClickBindingSettings
{
    [JsonSerialization(Name = "clickMode")]
    public string Mode = "Event";
    [JsonSerialization(Name = "action")]
    public string Action = "";
    [JsonSerialization(Name = "clickEvent", Reference = true)]
    public string Event = "";
    [JsonSerialization(Name = "clickTarget", Reference = true)]
    public string Target = "";
    [JsonSerialization(Name = "clickFunction")]
    public string Function = "";
    [JsonSerialization(Name = "clickString")]
    public string String = "";
    [JsonSerialization(Name = "clickFloat", Type = "float")]
    public string Float = "0";
    [JsonSerialization(Name = "clickInt", Type = "int")]
    public string Int = "0";
    [JsonSerialization(Name = "clickBool", Type = "bool")]
    public string Bool = "false";
    [JsonSerialization(Name = "clickReference", Reference = true)]
    public string Reference = "";
    [JsonSerialization(Name = "clickBus")]
    public string Bus = IEventBus.ApplicationBus;
    [JsonSerialization(Name = "clickEventType")]
    public string EventType = "";
    [JsonSerialization(Name = "clickEventPayload")]
    public string Payload = "{}";

    /// <summary>Builds a dispatchable binding using current C# values without reading a document.</summary>
    public ClickBinding ToBinding(string source, Func<string, string>? expand = null)
    {
        string Value(string text) => expand?.Invoke(text) ?? text;
        var modeText = Value(Mode);
        var valid = Enum.TryParse<ClickBindingMode>(modeText, true, out var mode) && Enum.IsDefined(mode);
        var floatValid = float.TryParse(Value(Float), NumberStyles.Float, CultureInfo.InvariantCulture, out var number) && float.IsFinite(number);
        var intValid = int.TryParse(Value(Int), NumberStyles.Integer, CultureInfo.InvariantCulture, out var integer);
        var boolValid = bool.TryParse(Value(Bool), out var boolean);
        var payload = Payload;
        string? payloadError = null;
        if (mode == ClickBindingMode.Bus)
            try
            {
                payload = EventStructPayload.Expand(payload, expand);
            }
            catch (Exception error) { payloadError = error.Message; }
        return new(mode, Value(Action), Value(Event), Value(Target), Value(Function), new(source, Value(String), number, integer, boolean, Value(Reference)),
            !valid ? $"Unknown click mode '{modeText}'." : payloadError != null ? "Invalid event payload: " + payloadError
                : mode != ClickBindingMode.Bus && (!floatValid || !intValid || !boolValid) ? "Invalid click argument: expected a finite float, integer, and boolean." : null)
        {
            Bus = Value(Bus),
            EventType = Value(EventType),
            Payload = payload
        };
    }

    /// <summary>Copies a resolved binding into independent authored settings.</summary>
    public static ClickBindingSettings FromBinding(ClickBinding binding) => new()
    {
        Mode = binding.Mode.ToString(),
        Action = binding.Action,
        Event = binding.Event,
        Target = binding.Target,
        Function = binding.Function,
        String = binding.Arguments.String,
        Float = binding.Arguments.Float.ToString("R", CultureInfo.InvariantCulture),
        Int = binding.Arguments.Int.ToString(CultureInfo.InvariantCulture),
        Bool = binding.Arguments.Bool ? "true" : "false",
        Reference = binding.Arguments.Reference,
        Bus = binding.Bus,
        EventType = binding.EventType,
        Payload = binding.Payload
    };
}
