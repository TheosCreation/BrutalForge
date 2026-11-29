using System.Collections;
using System.Text.Json;
using System.Text.Json.Serialization;
using BrutalForge.Runtime.Assets;
using BrutalForge.Runtime.Documents;

namespace BrutalForge.Runtime.Scenes;

/// <summary>Serializes explicitly assignable component settings by their stable scene component ID.</summary>
public static class ComponentReferenceSerialization
{
    /// <summary>Creates a JSON converter for a component reference or component-reference collection.</summary>
    public static JsonConverter ConverterFor(Type type, Func<string, Type, object?>? resolve = null)
        => (JsonConverter)Activator.CreateInstance(typeof(Converter<>).MakeGenericType(type), [resolve])!;

    /// <summary>Resolves one stable component ID and verifies its declared C# type.</summary>
    public static object? Resolve(string id, Type type, Func<string, Type, object?>? resolve)
    {
        if (string.IsNullOrEmpty(id))
            return null;
        var value = resolve?.Invoke(id, type) ?? throw new InvalidDataException($"Component '{id}' requires a scene resolver for {type.Name}.");
        return type.IsInstanceOfType(value) ? value
            : throw new InvalidDataException($"Component '{id}' is {value.GetType().Name}; expected {type.Name}.");
    }

    /// <summary>Resolves a component ID from a scene document while preserving reference identity within that scene.</summary>
    public static object? Resolve(AssetNode scene, string id, Type type, GameAssetCatalog? assets = null)
        => ComponentDocument.ResolveReference(scene.Root, id, type, assets);

    internal static string Id(object? value)
    {
        if (value == null)
            return "";
        if (value is not ComponentDocument component)
            throw new InvalidDataException($"{value.GetType().Name} is not a component setting.");
        var id = component.ReferenceId;
        return id.Length > 0 ? id : throw new InvalidDataException("Attach or save the referenced component before assigning it.");
    }

    private sealed class Converter<T>(Func<string, Type, object?>? resolve) : JsonConverter<T>
    {
        public override T? Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options)
        {
            if (reader.TokenType == JsonTokenType.Null)
                return default;
            if (Events.EventStructPayload.SequenceElement(type) is not { } element)
                return (T?)ReadReference(ref reader, type);
            using var document = JsonDocument.ParseValue(ref reader);
            if (document.RootElement.ValueKind != JsonValueKind.Array)
                throw new JsonException("Expected a component-reference array.");
            var list = (IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(element))!;
            foreach (var item in document.RootElement.EnumerateArray())
                list.Add(ReadReference(item, element));
            if (!type.IsArray)
                return (T)list;
            var array = Array.CreateInstance(element, list.Count);
            list.CopyTo(array, 0);
            return (T)(object)array;
        }

        private object? ReadReference(ref Utf8JsonReader reader, Type expected)
        {
            if (reader.TokenType == JsonTokenType.Null)
                return null;
            using var document = JsonDocument.ParseValue(ref reader);
            return ReadReference(document.RootElement, expected);
        }

        private object? ReadReference(JsonElement value, Type expected)
        {
            var id = value.ValueKind switch
            {
                JsonValueKind.Null => "",
                JsonValueKind.String => value.GetString() ?? "",
                JsonValueKind.Object when value.TryGetProperty("$ref"u8, out var reference) => reference.GetString() ?? "",
                _ => throw new JsonException("Expected a component reference.")
            };
            if (id.Length == 0)
                return null;
            return Resolve(id, expected, resolve);
        }

        public override void Write(Utf8JsonWriter writer, T value, JsonSerializerOptions options)
        {
            void WriteReference(object? item)
            {
                if (item == null)
                {
                    writer.WriteNullValue();
                    return;
                }
                writer.WriteStartObject();
                writer.WriteString("$ref"u8, Id(item));
                writer.WriteEndObject();
            }
            if (value is IEnumerable sequence && value is not ComponentDocument)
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
