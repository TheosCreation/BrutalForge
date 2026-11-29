using System.Collections.Concurrent;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;
using Brutal.Numerics;

namespace BrutalForge.Runtime;

/// <summary>Persists native numeric coordinates without serializing computed swizzles or matrix helpers.</summary>
public static class NativeNumericsSerialization
{
    private static readonly ConcurrentDictionary<Type, MemberInfo[]> members = new();
    public static bool IsSupported(Type type) => type == typeof(float2) || type == typeof(float3) || type == typeof(float4)
        || type == typeof(floatQuat) || type == typeof(float3x2) || type == typeof(float4x4) || type == typeof(floatPlane);
    public static int VectorDimension(string kind) => kind.ToLowerInvariant() switch
    {
        "vector" => 4,
        "vector2" or "float2" => 2,
        "vector3" or "float3" => 3,
        "vector4" or "float4" or "quaternion" or "floatquat" => 4,
        _ => 0
    };
    public static int IntegerVectorDimension(string kind) => kind.ToLowerInvariant() switch
    {
        "vector2int" or "int2" => 2,
        "vector3int" or "int3" => 3,
        "vector4int" or "int4" => 4,
        _ => 0
    };
    public static string CanonicalKind(string kind) => kind.ToLowerInvariant() switch
    {
        "vector" => "float4",
        "vector2" => "float2",
        "vector3" => "float3",
        "vector4" => "float4",
        "quaternion" => "floatquat",
        "vector2int" => "int2",
        "vector3int" => "int3",
        "vector4int" => "int4",
        "float2" => "float2",
        "float3" => "float3",
        "float4" => "float4",
        "floatquat" => "floatquat",
        _ => kind.ToLowerInvariant()
    };
    public static Type? ResolveLegacyName(string name) => name[(name.LastIndexOf(':') + 1)..] switch
    {
        "float2" => typeof(float2),
        "float3" => typeof(float3),
        "float4" => typeof(float4),
        "floatQuat" or "floatquat" => typeof(floatQuat),
        "float3x2" => typeof(float3x2),
        "float4x4" => typeof(float4x4),
        "floatPlane" or "floatplane" => typeof(floatPlane),
        "int2" => typeof(int2),
        "int3" => typeof(int3),
        "int4" => typeof(int4),
        "System.Numerics.Vector2" => typeof(float2),
        "System.Numerics.Vector3" => typeof(float3),
        "System.Numerics.Vector4" => typeof(float4),
        "System.Numerics.Quaternion" => typeof(floatQuat),
        "System.Numerics.Matrix3x2" => typeof(float3x2),
        "System.Numerics.Matrix4x4" => typeof(float4x4),
        "System.Numerics.Plane" => typeof(floatPlane),
        _ => null
    };
    public static IReadOnlyList<MemberInfo> Members(Type type) => members.GetOrAdd(type, static value =>
    {
        string[] names = value == typeof(float2) ? ["X", "Y"] : value == typeof(float3) ? ["X", "Y", "Z"]
            : value == typeof(float4) || value == typeof(floatQuat) ? ["X", "Y", "Z", "W"]
            : value == typeof(floatPlane) ? ["Normal", "D"]
            : value == typeof(float3x2) ? ["M11", "M12", "M21", "M22", "M31", "M32"]
            : ["M11", "M12", "M13", "M14", "M21", "M22", "M23", "M24", "M31", "M32", "M33", "M34", "M41", "M42", "M43", "M44"];
        return names.Select(name => (MemberInfo?)value.GetField(name) ?? value.GetProperty(name)
            ?? throw new InvalidOperationException("Missing native numeric coordinate: " + value.Name + "." + name)).ToArray();
    });
    public static void Configure(JsonSerializerOptions options) => options.Converters.Add(new Factory());
    private sealed class Factory : JsonConverterFactory
    {
        public override bool CanConvert(Type type) => IsSupported(type);
        public override JsonConverter CreateConverter(Type type, JsonSerializerOptions options)
            => (JsonConverter)Activator.CreateInstance(typeof(Converter<>).MakeGenericType(type))!;
    }
    private sealed class Converter<T> : JsonConverter<T> where T : struct
    {
        public override T Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options)
        {
            using var document = JsonDocument.ParseValue(ref reader);
            if (document.RootElement.ValueKind != JsonValueKind.Object)
                throw new JsonException("Native numeric data requires a coordinate object.");
            object value = default(T);
            foreach (var member in Members(type))
            {
                var name = options.PropertyNamingPolicy?.ConvertName(member.Name) ?? member.Name;
                var found = document.RootElement.TryGetProperty(name, out var coordinate);
                if (!found)
                foreach (var property in document.RootElement.EnumerateObject())
                if (property.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
                {
                    coordinate = property.Value;
                    found = true;
                    break;
                }
                if (!found)
                    continue;
                var memberType = member is FieldInfo field ? field.FieldType : ((PropertyInfo)member).PropertyType;
                var number = coordinate.Deserialize(memberType, options);
                if (member is FieldInfo target)
                    target.SetValue(value, number);
                else
                    ((PropertyInfo)member).SetValue(value, number);
            }
            return (T)value;
        }
        public override void Write(Utf8JsonWriter writer, T value, JsonSerializerOptions options)
        {
            writer.WriteStartObject();
            foreach (var member in Members(typeof(T)))
            {
                writer.WritePropertyName(options.PropertyNamingPolicy?.ConvertName(member.Name) ?? member.Name);
                var coordinate = member is FieldInfo field ? field.GetValue(value) : ((PropertyInfo)member).GetValue(value);
                JsonSerializer.Serialize(writer, coordinate, coordinate?.GetType() ?? typeof(float), options);
            }
            writer.WriteEndObject();
        }
    }
}
