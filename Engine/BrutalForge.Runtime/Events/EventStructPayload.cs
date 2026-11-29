using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace BrutalForge.Runtime.Events;

/// <summary>Editor-authored payloads use JSON; programmatic Publish&lt;T&gt; needs no serialization.</summary>
/// <remarks>Full reference: <seealso href="file:///C:/Users/Theo/RiderProjects/HelloBrutal/.build/ScriptReference/BrutalForge.Runtime.Events.EventStructPayload.html">Open in Script Reference</seealso>.</remarks>
public static class EventStructPayload
{
    private static readonly JsonSerializerOptions Options = new() { IncludeFields = true, PropertyNameCaseInsensitive = true, WriteIndented = true, UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow, Converters = { new JsonStringEnumConverter() } };
    static EventStructPayload() => NativeNumericsSerialization.Configure(Options);
    public static bool IsEventType(Type type) => typeof(IEvent).IsAssignableFrom(type) && type.IsValueType && !type.IsPrimitive && !type.IsEnum && !type.IsByRefLike && !type.ContainsGenericParameters
        && Nullable.GetUnderlyingType(type) == null && !type.IsDefined(typeof(System.Runtime.CompilerServices.CompilerGeneratedAttribute));
    public static string TypeId(Type type) => type.Assembly.GetName().Name + ":" + type.FullName;
    public static Type Resolve(string id)
    {
        var split = id.IndexOf(':');
        if (split <= 0)
            throw new InvalidDataException("Choose an event struct type.");
        var assembly = AppDomain.CurrentDomain.GetAssemblies().Where(a => a.GetName().Name == id[..split]).OrderBy(a => a.IsCollectible).FirstOrDefault();
        assembly ??= System.Runtime.Loader.AssemblyLoadContext.Default.LoadFromAssemblyName(new AssemblyName(id[..split]));
        var type = assembly?.GetType(id[(split + 1)..], false);
        if (type == null || !IsEventType(type))
            throw new InvalidDataException($"Event struct '{id}' is missing, unbuilt, or is not a compatible struct implementing IEvent.");
        return type;
    }
    public static string DefaultJson(Type type)
    {
        // Describe data without constructing game objects or executing their property getters.
        JsonNode? Default(Type valueType, int depth)
        {
            if (NativeNumericsSerialization.IsSupported(valueType))
                return JsonSerializer.SerializeToNode(Activator.CreateInstance(valueType), valueType, Options);
            if (valueType == typeof(string))
                return JsonValue.Create("");
            if (valueType == typeof(char))
                return JsonValue.Create("\0");
            if (valueType == typeof(bool))
                return JsonValue.Create(false);
            if (valueType == typeof(Guid))
                return JsonValue.Create(Guid.Empty.ToString());
            if (valueType == typeof(DateTime))
                return JsonValue.Create(DateTime.MinValue.ToString("O"));
            if (valueType == typeof(Type))
                return null;
            if (valueType.IsEnum)
                return JsonValue.Create(Enum.GetNames(valueType).FirstOrDefault() ?? "0");
            if (valueType.IsPrimitive || valueType == typeof(decimal))
                return JsonValue.Create(0);
            if (valueType.IsArray)
                return new JsonArray();
            if (SequenceElement(valueType) != null)
                return new JsonArray();
            if (DictionaryTypes(valueType) != null)
                return new JsonObject();
            if (!valueType.IsValueType || depth > 4)
                return null;
            var data = new JsonObject();
            foreach (var field in valueType.GetFields(BindingFlags.Instance | BindingFlags.Public).Where(f => !f.IsDefined(typeof(JsonIgnoreAttribute))))
                data[field.GetCustomAttribute<JsonPropertyNameAttribute>()?.Name ?? field.Name] = Default(field.FieldType, depth + 1);
            foreach (var property in valueType.GetProperties(BindingFlags.Instance | BindingFlags.Public).Where(p => p.GetIndexParameters().Length == 0 && !p.IsDefined(typeof(JsonIgnoreAttribute))))
                data[property.GetCustomAttribute<JsonPropertyNameAttribute>()?.Name ?? property.Name] = Default(property.PropertyType, depth + 1);
            return data;
        }
        return (Default(type, 0) ?? new JsonObject()).ToJsonString(Options);
    }
    public static string Expand(string json, Func<string, string>? expand)
    {
        if (expand == null)
            return json;
        var node = JsonNode.Parse(json) ?? throw new InvalidDataException("Event payload must be a JSON object.");
        JsonNode? Visit(JsonNode? value)
        {
            if (value is JsonObject map)
            foreach (var key in map.Select(p => p.Key).ToArray())
                map[key] = Visit(map[key]);
            else if (value is JsonArray array)
            for (var i = 0; i < array.Count; i++)
                array[i] = Visit(array[i]);
            else if (value is JsonValue scalar && scalar.TryGetValue<string>(out var text))
                return JsonValue.Create(expand(text));
            return value;
        }
        return Visit(node)!.ToJsonString();
    }
    public static object Create(Type type, string json)
        => CreateResolved(type, json, (id, expected) => throw new InvalidDataException($"Object reference '{id}' requires a runtime object resolver for {expected.Name}."));
    public static object CreateResolved(Type type, string json, Func<string, Type, object?> resolve)
    {
        if (!IsEventType(type))
            throw new InvalidDataException("Button events require a closed, serializable struct implementing IEvent.");
        return CreateData(type, json, resolve);
    }
    public static object? CreateValueResolved(Type type, string json, Func<string, Type, object?> resolve, bool allowInlineObjects = false)
    {
        using var document = JsonDocument.Parse(json);
        return Decode(document.RootElement, type, resolve, allowInlineObjects);
    }
    public static Type? SequenceElement(Type type) => type.IsArray ? type.GetElementType() : type.IsGenericType && new[] { typeof(List<>), typeof(IList<>), typeof(IReadOnlyList<>), typeof(ICollection<>), typeof(IReadOnlyCollection<>), typeof(IEnumerable<>) }.Contains(type.GetGenericTypeDefinition()) ? type.GetGenericArguments()[0] : null;
    public static Type[]? DictionaryTypes(Type type) => type.IsGenericType && new[] { typeof(Dictionary<,>), typeof(IDictionary<,>), typeof(IReadOnlyDictionary<,>) }.Contains(type.GetGenericTypeDefinition()) ? type.GetGenericArguments() : null;
    public static Type ResolveTypeReference(string id)
    {
        if (NativeNumericsSerialization.ResolveLegacyName(id) is { } native)
            return native;
        var split = id.IndexOf(':');
        if (split <= 0)
            throw new InvalidDataException($"Invalid event type reference '{id}'.");
        var assemblyName = id[..split];
        var name = id[(split + 1)..];
        var assembly = AppDomain.CurrentDomain.GetAssemblies().Where(a => a.GetName().Name == assemblyName).OrderBy(a => a.IsCollectible).FirstOrDefault();
        assembly ??= System.Runtime.Loader.AssemblyLoadContext.Default.LoadFromAssemblyName(new AssemblyName(assemblyName));
        var type = assembly.GetType(name, false);
        if (type == null || type.ContainsGenericParameters || type.IsByRef || type.IsPointer)
            throw new InvalidDataException($"Event type reference '{id}' is missing or unsupported.");
        return type;
    }
    private static object? Decode(JsonElement value, Type type, Func<string, Type, object?> resolve, bool allowInlineObjects = false)
    {
        if (typeof(Assets.AssetObject).IsAssignableFrom(type) && value.ValueKind == JsonValueKind.String)
            return Assets.AssetReferenceSerialization.Resolve(value.GetString()!, type, resolve);
        if (value.ValueKind == JsonValueKind.Null)
        {
            if (type.IsValueType && Nullable.GetUnderlyingType(type) == null)
                throw new InvalidDataException($"{type.Name} cannot be null.");
            return null;
        }
        if (type == typeof(Type))
        {
            if (value.ValueKind != JsonValueKind.String)
                throw new InvalidDataException("Event type reference must be a type ID string.");
            return ResolveTypeReference(value.GetString()!);
        }
        if (!type.IsValueType && type != typeof(string) && DictionaryTypes(type) == null && SequenceElement(type) == null && value.ValueKind == JsonValueKind.Object && value.TryGetProperty("$ref"u8, out var reference))
        {
            if (type.IsValueType || type == typeof(string) || value.EnumerateObject().Count() != 1 || reference.ValueKind != JsonValueKind.String)
                throw new InvalidDataException("Invalid event object reference.");
            return resolve(reference.GetString()!, type);
        }
        if (DictionaryTypes(type) is { } pair)
        {
            if (value.ValueKind != JsonValueKind.Object)
                throw new InvalidDataException("Dictionary payload must be an object.");
            var map = (System.Collections.IDictionary)Activator.CreateInstance(typeof(Dictionary<,>).MakeGenericType(pair))!;
            foreach (var item in value.EnumerateObject())
            {
                object key = pair[0] == typeof(string) ? item.Name : pair[0].IsEnum ? Enum.Parse(pair[0], item.Name) : pair[0] == typeof(Guid) ? Guid.Parse(item.Name) : Convert.ChangeType(item.Name, pair[0], System.Globalization.CultureInfo.InvariantCulture);
                if (map.Contains(key))
                    throw new InvalidDataException("Duplicate dictionary key: " + item.Name);
                map.Add(key, Decode(item.Value, pair[1], resolve, allowInlineObjects));
            }
            return map;
        }
        if (SequenceElement(type) is { } element)
        {
            if (value.ValueKind != JsonValueKind.Array)
                throw new InvalidDataException("List payload must be an array.");
            var list = (System.Collections.IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(element))!;
            foreach (var item in value.EnumerateArray())
                list.Add(Decode(item, element, resolve, allowInlineObjects));
            if (!type.IsArray)
                return list;
            var array = Array.CreateInstance(element, list.Count);
            list.CopyTo(array, 0);
            return array;
        }
        if (NativeNumericsSerialization.IsSupported(type))
            return value.Deserialize(type, Options);
        if (type.IsValueType && !type.IsPrimitive && !type.IsEnum && value.ValueKind == JsonValueKind.Object)
            return CreateData(type, value.GetRawText(), resolve, allowInlineObjects);
        if (allowInlineObjects && Scenes.ComponentAuthoring.IsInlineSettingsType(type) && value.ValueKind == JsonValueKind.Object)
            return CreateData(type, value.GetRawText(), resolve, true);
        if (!type.IsValueType && type != typeof(string))
            throw new InvalidDataException($"{type.Name} must use an object reference, not inline object data.");
        return value.Deserialize(type, Options);
    }
    private static object CreateData(Type type, string json, Func<string, Type, object?> resolve, bool allowInlineObjects = false)
    {
        using var document = JsonDocument.Parse(json);
        if (document.RootElement.ValueKind != JsonValueKind.Object)
            throw new InvalidDataException("Event payload must be a JSON object.");
        var values = new Dictionary<string, JsonElement>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in document.RootElement.EnumerateObject())
        if (!values.TryAdd(p.Name, p.Value))
            throw new InvalidDataException("Duplicate event member: " + p.Name);
        var fields = type.GetFields(BindingFlags.Public | BindingFlags.Instance | (allowInlineObjects ? BindingFlags.NonPublic : 0)).Where(f => !f.IsDefined(typeof(JsonIgnoreAttribute)) && (f.IsPublic || f.IsDefined(typeof(Scenes.JsonSerializationAttribute))) && !f.IsStatic).ToArray();
        var properties = type.GetProperties(BindingFlags.Public | BindingFlags.Instance | (allowInlineObjects ? BindingFlags.NonPublic : 0)).Where(p => p.GetIndexParameters().Length == 0 && !p.IsDefined(typeof(JsonIgnoreAttribute)) && (p.GetMethod?.IsPublic == true || allowInlineObjects && p.IsDefined(typeof(Scenes.JsonSerializationAttribute)))).ToArray();
        if (allowInlineObjects)
        {
            var generated = Scenes.ComponentAuthoring.InlineMembers(type).ToArray();
            var flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
            fields = fields.Concat(generated.Where(member => member.IsField).Select(member => type.GetField(member.MemberName, flags)).OfType<FieldInfo>())
                .GroupBy(f => f.Name, StringComparer.Ordinal).Select(g => g.First()).ToArray();
            properties = properties.Concat(generated.Where(member => !member.IsField).Select(member => type.GetProperty(member.MemberName, flags)).OfType<PropertyInfo>())
                .GroupBy(p => p.Name, StringComparer.Ordinal).Select(g => g.First()).ToArray();
        }
        string FieldName(MemberInfo m) => m.GetCustomAttribute<JsonPropertyNameAttribute>()?.Name ?? (allowInlineObjects ? m.GetCustomAttribute<Scenes.JsonSerializationAttribute>()?.Name : null) ?? m.Name;
        var members = fields.Cast<MemberInfo>().Concat(properties).ToDictionary(FieldName, StringComparer.OrdinalIgnoreCase);
        foreach (var key in values.Keys)
        if (!members.ContainsKey(key))
            throw new InvalidDataException($"Unknown event member '{key}' on {type.Name}.");
        var constructors = type.GetConstructors().Where(c => c.GetParameters().Length > 0).ToArray();
        var candidates = constructors.Where(c => c.GetParameters().All(p => members.Values.Any(m => m.Name.Equals(p.Name, StringComparison.OrdinalIgnoreCase)) && (values.ContainsKey(FieldName(members.Values.First(m => m.Name.Equals(p.Name, StringComparison.OrdinalIgnoreCase)))) || p.HasDefaultValue))).ToArray();
        var marked = constructors.Where(c => c.IsDefined(typeof(JsonConstructorAttribute))).ToArray();
        if (marked.Length > 0)
            candidates = candidates.Where(c => marked.Contains(c)).ToArray();
        var best = candidates.OrderByDescending(c => c.GetParameters().Length).ToArray();
        if (best.Length > 1 && best[0].GetParameters().Length == best[1].GetParameters().Length)
            throw new InvalidDataException("Event constructors are ambiguous; mark one with [JsonConstructor].");
        var supplied = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        object result;
        if (best.Length > 0)
        {
            var args = best[0].GetParameters().Select(p =>
            {
                var name = FieldName(members.Values.First(m => m.Name.Equals(p.Name, StringComparison.OrdinalIgnoreCase)));
                supplied.Add(name);
                return values.TryGetValue(name, out var value) ? Decode(value, p.ParameterType, resolve, allowInlineObjects) : p.DefaultValue;
            }).ToArray();
            result = best[0].Invoke(args);
        }
        else
        {
            if (marked.Length > 0)
                throw new InvalidDataException("Required constructor values are missing from the event payload.");
            result = Activator.CreateInstance(type)!;
        }
        foreach (var (name, value) in values)
        {
            var member = members[name];
            if (member is FieldInfo field && !supplied.Contains(name))
                field.SetValue(result, Decode(value, field.FieldType, resolve, allowInlineObjects));
            else if (member is PropertyInfo property && (property.SetMethod?.IsPublic == true || allowInlineObjects && property.SetMethod != null && property.IsDefined(typeof(Scenes.JsonSerializationAttribute))))
                property.SetValue(result, Decode(value, property.PropertyType, resolve, allowInlineObjects));
            else if (!supplied.Contains(name))
                throw new InvalidDataException($"Read-only event member '{name}' requires a matching public constructor.");
        }
        return result;
    }
    public static void Publish(IEventBus bus, Type type, object payload) => typeof(IEventBus).GetMethod(nameof(IEventBus.Publish))!.MakeGenericMethod(type).Invoke(bus, [payload]);
}
