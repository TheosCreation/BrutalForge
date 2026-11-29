using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using BrutalForge.Runtime.Scenes;

namespace BrutalForge.Runtime.Assets;

/// <summary>Assets use stable catalog IDs by default; explicit inline members embed independent snapshots, including arrays and settings objects.</summary>
/// <remarks>Full reference: <seealso href="file:///C:/Users/Theo/RiderProjects/HelloBrutal/.build/ScriptReference/BrutalForge.Runtime.Assets.AssetReferenceSerialization.html">Open in Script Reference</seealso>.</remarks>
public static class AssetReferenceSerialization
{
    public static JsonSerializerOptions Options(Func<string, Type, object?>? resolve = null)
    {
        var resolver = new DefaultJsonTypeInfoResolver();
        resolver.Modifiers.Add(info =>
        {
            if (info.Kind == JsonTypeInfoKind.Object && GeneratedComponentSchemas.TryGet(info.Type, out var schema) && schema.Length > 0)
            {
                foreach (var property in info.Properties.ToArray())
                    info.Properties.Remove(property);
                foreach (var member in schema)
                {
                    var property = info.CreateJsonPropertyInfo(member.Type, member.Attribute.Name ?? member.MemberName);
                    property.Get = member.GetValue;
                    property.Set = member.SetValue;
                    ConfigureMember(property, member, resolve);
                    info.Properties.Add(property);
                }
                return;
            }
            foreach (var property in info.Properties)
                if (property.AttributeProvider is MemberInfo member)
                    ConfigureMember(property, member, resolve);
        });
        var options = new JsonSerializerOptions { IncludeFields = true, TypeInfoResolver = resolver, Converters = { new JsonStringEnumConverter() } };
        NativeNumericsSerialization.Configure(options);
        return options;
    }
    /// <summary>Applies reference or inline storage to a reflected serialized member.</summary>
    public static void ConfigureMember(JsonPropertyInfo property, MemberInfo member, Func<string, Type, object?>? resolve = null)
    {
        var element = ElementType(property.PropertyType);
        if (SerializationRules.IsAsset(element))
        {
            var converter = SerializationRules.ReferenceOverride(member) == false ? typeof(InlineConverter<>) : typeof(ReferenceConverter<>);
            property.CustomConverter = (JsonConverter)Activator.CreateInstance(converter.MakeGenericType(property.PropertyType), [resolve])!;
        }
        else if (SerializationRules.IsComponent(element) && SerializationRules.IsReference(member))
            property.CustomConverter = ComponentReferenceSerialization.ConverterFor(property.PropertyType, resolve);
    }
    /// <summary>Applies reference or inline storage from generated authored-member metadata.</summary>
    public static void ConfigureMember(JsonPropertyInfo property, ComponentMemberSchema member, Func<string, Type, object?>? resolve = null)
    {
        var element = ElementType(property.PropertyType);
        if (SerializationRules.IsAsset(element))
        {
            var converter = SerializationRules.ReferenceOverride(member) == false ? typeof(InlineConverter<>) : typeof(ReferenceConverter<>);
            property.CustomConverter = (JsonConverter)Activator.CreateInstance(converter.MakeGenericType(property.PropertyType), [resolve])!;
        }
        else if (SerializationRules.IsComponent(element) && SerializationRules.IsReference(member))
            property.CustomConverter = ComponentReferenceSerialization.ConverterFor(property.PropertyType, resolve);
    }
    public static Type ElementType(Type type) => BrutalForge.Runtime.Events.EventStructPayload.SequenceElement(type) ?? type;
    /// <summary>Options for an individual setting, whose root may itself be an asset or asset array.</summary>
    public static JsonSerializerOptions ValueOptions(Func<string, Type, object?>? resolve = null, bool? referenceOverride = null)
    {
        var options = Options(resolve);
        options.Converters.Add(new ReferenceConverterFactory(resolve, referenceOverride));
        return options;
    }
    /// <summary>Creates the root converter for an asset or asset collection using the requested storage mode.</summary>
    public static JsonConverter ConverterFor(Type type, Func<string, Type, object?>? resolve = null, bool? referenceOverride = null)
        => (JsonConverter)Activator.CreateInstance((referenceOverride == false ? typeof(InlineConverter<>) : typeof(ReferenceConverter<>)).MakeGenericType(type), [resolve])!;
    private sealed class ReferenceConverterFactory(Func<string, Type, object?>? resolve, bool? referenceOverride) : JsonConverterFactory
    {
        public override bool CanConvert(Type type) => typeof(AssetObject).IsAssignableFrom(ElementType(type));
        public override JsonConverter CreateConverter(Type type, JsonSerializerOptions options)
            => (JsonConverter)Activator.CreateInstance((referenceOverride == false ? typeof(InlineConverter<>) : typeof(ReferenceConverter<>)).MakeGenericType(type), [resolve])!;
    }
    public static string Id(object? value) => value is AssetObject asset ? asset.Id : value as string ?? "";
    public static object? Resolve(string id, Type type, Func<string, Type, object?>? resolve)
    {
        if (string.IsNullOrEmpty(id))
            return null;
        var value = resolve?.Invoke(id, type) ?? throw new InvalidDataException($"Asset '{id}' requires a resolver for {type.Name}.");
        return type.IsInstanceOfType(value) ? value : throw new InvalidDataException($"Asset '{id}' is {value.GetType().Name}; expected {type.Name}.");
    }
    private sealed class InlineConverter<T>(Func<string, Type, object?>? resolve) : JsonConverter<T>
    {
        public override T? Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options)
        {
            if (reader.TokenType == JsonTokenType.Null)
                return default;
            using var json = JsonDocument.ParseValue(ref reader);
            object? ReadAsset(JsonElement item) => item.ValueKind == JsonValueKind.Null ? null
                : AssetInlineSerialization.Read(ElementType(type), Documents.AssetDocument.ParseJson(System.Text.Encoding.UTF8.GetBytes(item.GetRawText())), resolve);
            if (type == ElementType(type))
                return (T?)ReadAsset(json.RootElement);
            var list = (System.Collections.IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(ElementType(type)))!;
            foreach (var item in json.RootElement.EnumerateArray())
                list.Add(ReadAsset(item));
            if (!type.IsArray)
                return (T)list;
            var array = Array.CreateInstance(ElementType(type), list.Count);
            list.CopyTo(array, 0);
            return (T)(object)array;
        }
        public override void Write(Utf8JsonWriter writer, T value, JsonSerializerOptions options)
        {
            void WriteAsset(object? item)
            {
                if (item == null)
                {
                    writer.WriteNullValue();
                    return;
                }
                writer.WriteRawValue(Documents.AssetDocument.Serialize(AssetInlineSerialization.Write((AssetObject)item)));
            }
            if (value is System.Collections.IEnumerable sequence)
            {
                writer.WriteStartArray();
                foreach (var item in sequence)
                    WriteAsset(item);
                writer.WriteEndArray();
            }
            else
                WriteAsset(value);
        }
    }
    private sealed class ReferenceConverter<T>(Func<string, Type, object?>? resolve) : JsonConverter<T>
    {
        public override T? Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options)
        {
            if (reader.TokenType == JsonTokenType.Null)
                return default;
            if (type == ElementType(type))
                return (T?)Resolve(reader.GetString()!, type, resolve);
            using var document = JsonDocument.ParseValue(ref reader);
            var element = ElementType(type);
            var list = (System.Collections.IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(element))!;
            foreach (var item in document.RootElement.EnumerateArray())
                list.Add(item.ValueKind == JsonValueKind.Null ? null : Resolve(item.GetString()!, element, resolve));
            if (!type.IsArray)
                return (T)list;
            var array = Array.CreateInstance(element, list.Count);
            list.CopyTo(array, 0);
            return (T)(object)array;
        }
        public override void Write(Utf8JsonWriter writer, T value, JsonSerializerOptions options)
        {
            void WriteReference(object? item)
            {
                if (item == null)
                {
                    writer.WriteStringValue(""u8);
                    return;
                }
                var id = Id(item);
                if (id.Length == 0)
                    throw new InvalidDataException("Save the referenced asset to the catalog before assigning it.");
                writer.WriteStringValue(id);
            }
            if (value is System.Collections.IEnumerable sequence)
            {
                writer.WriteStartArray();
                foreach (var item in sequence)
                    WriteReference(item);
                writer.WriteEndArray();
            }
            else
                WriteReference(value);
        }
    }
}
