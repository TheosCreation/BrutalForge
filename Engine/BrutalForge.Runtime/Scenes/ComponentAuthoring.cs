using Brutal.Numerics;
using System.Text.Json;
using System.Text.Json.Serialization;
using BrutalForge.Runtime.Documents;
using BrutalForge.Runtime.Events;
using BrutalForge.Runtime.Assets;

namespace BrutalForge.Runtime.Scenes;

/// <summary>Shared schema and loader for public editable members of registered scene behaviours.</summary>
/// <remarks>Full reference: <seealso href="https://deviousdevs.co.nz/brutalforge/reference/BrutalForge.Runtime.Scenes.ComponentAuthoring.html">Open in Script Reference</seealso>.</remarks>
public static class ComponentAuthoring
{
    // Weak keys let collectible game assemblies unload when an editor reloads scripts.
    // Schemas are shared across instances; authored values and reference resolvers remain per instance.
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Type, Dictionary<string, ComponentMemberSchema>> memberLookup = new();
    private static IEnumerable<ComponentMemberSchema> Members(Type type) => AuthoringMembers.Schema(type);
    internal static IEnumerable<ComponentMemberSchema> InlineMembers(Type type) => Members(type);
    /// <summary>Whether a class represents inline authored settings rather than a scene object reference.</summary>
    public static bool IsInlineSettingsType(Type type) => GeneratedComponentSchemas.IsInlineSettingsType(type)
        || typeof(ComponentDocument).IsAssignableFrom(type);
    private static JsonSerializerOptions CreateComponentOptions(Func<string, Type, object?>? resolve = null)
    {
        var options = AssetReferenceSerialization.ValueOptions(resolve);
        options.IgnoreReadOnlyProperties = true;
        options.Converters.Add(new ColorSettingsConverter());
        return options;
    }
    private static JsonSerializerOptions MemberOptions(ComponentMemberSchema member, Func<string, Type, object?>? resolve = null)
    {
        var type = member.Type;
        var options = CreateComponentOptions(resolve);
        var reference = SerializationRules.ReferenceOverride(member);
        if (SerializationRules.IsAsset(type))
            options.Converters.Insert(0, AssetReferenceSerialization.ConverterFor(type, resolve, reference));
        else if (SerializationRules.IsComponent(type) && reference == true)
            options.Converters.Insert(0, ComponentReferenceSerialization.ConverterFor(type, resolve));
        return options;
    }
    private sealed class ColorSettingsConverter : JsonConverter<Color>
    {
        public override Color Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options)
        {
            using var json = JsonDocument.ParseValue(ref reader);
            var root = json.RootElement;
            return new Color(root.GetProperty("R"u8).GetSingle(), root.GetProperty("G"u8).GetSingle(), root.GetProperty("B"u8).GetSingle(), root.GetProperty("A"u8).GetSingle());
        }
        public override void Write(Utf8JsonWriter writer, Color value, JsonSerializerOptions options)
        {
            writer.WriteStartObject();
            writer.WriteNumber("R"u8, value.R);
            writer.WriteNumber("G"u8, value.G);
            writer.WriteNumber("B"u8, value.B);
            writer.WriteNumber("A"u8, value.A);
            writer.WriteEndObject();
        }
    }
    /// <summary>Builds a component authoring template from a fresh prototype instance.</summary>
    public static AssetNode Template(string componentType, Type implementation)
    {
        var prototype = GeneratedComponentSchemas.TryCreate(implementation, out var instance) ? instance : null;
        return Document("component", componentType, prototype, implementation);
    }
    /// <summary>Builds an authored document root whose members are written from an optional live instance,
    /// using the one field encoding shared by scene components and persisted assets.</summary>
    public static AssetNode Document(string rootName, string typeName, object? instance, Type implementation, bool strictReferences = false)
    {
        var document = new AssetNode(rootName, new AssetProperty("type", typeName));
        foreach (var member in Members(implementation))
        {
            var type = member.Type;
            var initial = instance == null ? null : member.GetValue(instance);
            var element = SerializationRules.ElementType(type);
            var reference = SerializationRules.IsReference(member);
            if (typeof(ISceneBehaviour).IsAssignableFrom(type))
            {
                document.Add(new AssetNode("field", new AssetProperty("componentType", type.FullName ?? type.Name),
                    new AssetProperty("kind", "ObjectReference"), new AssetProperty("name", member.Name),
                    new AssetProperty("ref", initial is SceneBehaviour script ? script.ComponentReferenceId : "")));
                continue;
            }
            if (type == typeof(AssetNode) && reference)
            {
                document.Add(new AssetNode("field", new AssetProperty("assetType", "Engine.GameObject"), new AssetProperty("kind", "ObjectReference"),
                    new AssetProperty("name", member.Name), new AssetProperty("ref", (string?)((AssetNode?)initial)?.Property("id") ?? "")));
                continue;
            }
            if (SerializationRules.IsAsset(type) && EventStructPayload.SequenceElement(type) == null)
            {
                var assetType = new AssetReferenceAttribute().TypeFor(type);
                if (!reference)
                {
                    var inline = new AssetNode("field", new AssetProperty("embeddedAssetType", type.FullName ?? type.Name), new AssetProperty("kind", "Object"),
                        new AssetProperty("name", member.Name));
                    if (initial is AssetObject asset)
                        inline.Add(AssetInlineSerialization.Write(asset));
                    else
                        inline.SetProperty("null", "true");
                    document.Add(inline);
                    continue;
                }
                var id = AssetReferenceSerialization.Id(initial);
                if (strictReferences && initial is AssetObject && id.Length == 0)
                    throw new InvalidDataException("Save the referenced asset before assigning " + member.Name);
                document.Add(new AssetNode("field", new AssetProperty("assetType", assetType), new AssetProperty("kind", "ObjectReference"),
                    new AssetProperty("name", member.Name), new AssetProperty("ref", id)));
                continue;
            }
            if (SerializationRules.IsComponent(type) && reference && EventStructPayload.SequenceElement(type) == null)
            {
                document.Add(new AssetNode("field", new AssetProperty("componentType", type.FullName ?? type.Name), new AssetProperty("kind", "ObjectReference"),
                    new AssetProperty("name", member.Name), new AssetProperty("ref", ComponentReferenceSerialization.Id(initial))));
                continue;
            }
            var field = new AssetNode("property", new AssetProperty("authoring", "json"), new AssetProperty("name", member.Name));
            if (type == typeof(EventBusBinding))
            {
                field.SetProperty("type", "event");
                field.SetProperty("bus", IEventBus.ApplicationBus);
                field.Value = "{}";
            }
            else
            {
                field.SetProperty("memberType", TypeName(type));
                field.SetProperty("type", "json");
                if (SerializationRules.IsAsset(element))
                    field.SetProperty(reference ? "assetType" : "embeddedAssetType", new AssetReferenceAttribute().TypeFor(element));
                if (SerializationRules.IsComponent(element) && reference)
                    field.SetProperty("componentType", element.FullName ?? element.Name);
                if (SerializationRules.ReferenceOverride(member) is { } explicitReference)
                    field.SetProperty("referenceOverride", explicitReference ? "true" : "false");
                field.Value = type == typeof(Type) || !type.IsValueType && type != typeof(string) && EventStructPayload.SequenceElement(type) == null && EventStructPayload.DictionaryTypes(type) == null
                    ? "null" : EventStructPayload.DefaultJson(type);
                if (instance != null && type != typeof(Type) && (type.IsValueType || type == typeof(string) || type.IsClass && type.GetConstructor(Type.EmptyTypes) != null || IsInlineSettingsType(type) || EventStructPayload.SequenceElement(type) != null || EventStructPayload.DictionaryTypes(type) != null))
                {
                    field.Value = JsonSerializer.Serialize(initial, type, MemberOptions(member));
                }
            }
            document.Add(field);
        }
        return document;
    }
    public static void Apply(object behaviour, AssetNode component, Func<string, Type, object?> resolve)
    {
        var members = memberLookup.GetValue(behaviour.GetType(), static type =>
            Members(type).ToDictionary(member => member.Name, StringComparer.OrdinalIgnoreCase));
        for (var field = component.FirstChild; field != null; field = field.NextSibling)
        {
            var json = (string?)field.Property("authoring") == "json";
            if (!json && field.Name != "field")
                continue;
            var name = (string?)field.Property("name");
            if (name == null || !members.TryGetValue(name, out var member))
                continue;
            var type = member.Type;
            var reference = SerializationRules.IsReference(member);
            if (typeof(ISceneBehaviour).IsAssignableFrom(type))
            {
                var id = (string?)field.Property("ref") ?? "";
                member.SetValue(behaviour, id.Length == 0 ? null : resolve(id, type));
                continue;
            }
            if (type == typeof(AssetNode) && reference)
            {
                var id = (string?)field.Property("ref") ?? field.Value;
                member.SetValue(behaviour, id.Length == 0 ? null : resolve(id, type));
                continue;
            }
            if (SerializationRules.IsAsset(type) && EventStructPayload.SequenceElement(type) == null && reference)
            {
                var asset = AssetReferenceSerialization.Resolve((string?)field.Property("ref") ?? field.Value, type, resolve);
                member.SetValue(behaviour, asset);
                continue;
            }
            if (SerializationRules.IsAsset(type) && EventStructPayload.SequenceElement(type) == null && !reference)
            {
                var envelope = field.Child("embedded-asset");
                var asset = envelope == null ? null : AssetInlineSerialization.Read(type, envelope, resolve);
                member.SetValue(behaviour, asset);
                continue;
            }
            if (SerializationRules.IsComponent(type) && EventStructPayload.SequenceElement(type) == null && reference)
            {
                var referencedComponent = ComponentReferenceSerialization.Resolve((string?)field.Property("ref") ?? "", type, resolve);
                member.SetValue(behaviour, referencedComponent);
                continue;
            }
            if (!json)
            {
                if (field.Property("ref") == null && ComponentLegacySerialization.TryReadVector(type, field.Value, out var vector))
                {
                    member.SetValue(behaviour, vector);
                    continue;
                }
                if (field.Property("ref") != null && type != typeof(string) || type != typeof(int) && type != typeof(float) && type != typeof(double) && type != typeof(bool) && type != typeof(string))
                    continue;
                var imported = Convert.ChangeType((string?)field.Property("ref") ?? field.Value, type, System.Globalization.CultureInfo.InvariantCulture);
                member.SetValue(behaviour, imported);
                continue;
            }
            // Scalar inspector values also occur in legacy scenes as .5, -.5, or +.5.
            // Parse finite numeric scalars directly; structured values still require valid JSON.
            var scalarType = Nullable.GetUnderlyingType(type) ?? type;
            object? value;
            if (scalarType == typeof(float) && float.TryParse(field.Value, System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture, out var single) && float.IsFinite(single))
                value = single;
            else if (scalarType == typeof(double) && double.TryParse(field.Value, System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture, out var real) && double.IsFinite(real))
                value = real;
            else if (scalarType == typeof(decimal) && decimal.TryParse(field.Value, System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture, out var exact))
                value = exact;
            else
            {
                try
                {
                    value = type == typeof(EventBusBinding) ? EventBusBinding.Read(field)
                        : JsonSerializer.Deserialize(field.Value, type, MemberOptions(member, resolve));
                }
                catch (JsonException error)
                {
                    throw new JsonException($"Invalid value for component '{(string?)component.Property("type") ?? behaviour.GetType().Name}', field '{name}': {error.Message}", error);
                }
            }
            member.SetValue(behaviour, value);
        }
        if (behaviour is BrutalForge.Runtime.StateMachines.ICodeStateController controller)
            BrutalForge.Runtime.StateMachines.CodeStateAuthoring.ApplyResolved(controller, component, resolve);
    }
    private static string TypeName(Type type)
    {
        if (type == typeof(string))
            return "string";
        if (type == typeof(bool))
            return "bool";
        if (type == typeof(int))
            return "int";
        if (type == typeof(long))
            return "long";
        if (type == typeof(float))
            return "float";
        if (type == typeof(double))
            return "double";
        if (type == typeof(decimal))
            return "decimal";
        if (type == typeof(Guid))
            return "Guid";
        if (type == typeof(Type))
            return "Type";
        if (type == typeof(object))
            return "object";
        if (type.IsArray && type.GetArrayRank() == 1)
            return TypeName(type.GetElementType()!) + "[]";
        if (EventStructPayload.SequenceElement(type) is { } element)
            return "List<" + TypeName(element) + ">";
        if (EventStructPayload.DictionaryTypes(type) is { } pair)
            return "Dictionary<" + TypeName(pair[0]) + "," + TypeName(pair[1]) + ">";
        return EventStructPayload.TypeId(type);
    }
}
