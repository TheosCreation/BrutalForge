using System.Collections.Concurrent;
using System.Reflection;
using BrutalForge.Runtime.Assets;

namespace BrutalForge.Runtime.Scenes;

public sealed class ComponentMemberSchema(
    Type type,
    string name,
    string memberName,
    JsonSerializationAttribute attribute,
    Func<object, object?> get,
    Action<object, object?> set,
    bool isField,
    bool isSerialized,
    bool isAssetReference)
{
    private readonly Lazy<string?> assetType = new(() =>
    {
        var element = AssetReferenceSerialization.ElementType(type);
        return typeof(AssetObject).IsAssignableFrom(element) ? new AssetReferenceAttribute().TypeFor(type) : null;
    });

    public Type Type { get; } = type;
    public string Name { get; } = name;
    public string MemberName { get; } = memberName;
    public JsonSerializationAttribute Attribute { get; } = attribute;
    public bool IsField { get; } = isField;
    public bool IsSerialized { get; } = isSerialized;
    public bool IsAssetReference { get; } = isAssetReference;
    public string? AssetType => assetType.Value;
    public object? GetValue(object owner) => get(owner);
    public void SetValue(object owner, object? value) => set(owner, value);

    internal static ComponentMemberSchema FromReflection(MemberInfo info, Type memberType, string name, JsonSerializationAttribute attribute, bool isSerialized, bool isAssetReference)
        => new(memberType, name, info.Name, attribute,
            owner => info is FieldInfo field ? field.GetValue(owner) : ((PropertyInfo)info).GetValue(owner),
            (owner, value) => { if (info is FieldInfo field) field.SetValue(owner, value); else ((PropertyInfo)info).SetValue(owner, value); },
            info is FieldInfo, isSerialized, isAssetReference);
}

public static class GeneratedComponentSchemas
{
    private static readonly ConcurrentDictionary<Type, ComponentMemberSchema[]> schemas = new();
    private static readonly ConcurrentDictionary<Type, Func<object>> factories = new();
    private static readonly ConcurrentDictionary<Type, byte> codeAssets = new();
    private static readonly ConcurrentDictionary<Type, byte> inlineSettings = new();

    public static void Register(Type type, ComponentMemberSchema[] schema, Func<object>? factory = null, bool isCodeAsset = false, bool isInlineSettings = false)
    {
        if (!schemas.TryAdd(type, schema))
            throw new InvalidOperationException($"A generated component schema was registered more than once for {type.FullName}.");
        if (factory != null && !factories.TryAdd(type, factory))
            throw new InvalidOperationException($"A generated factory was registered more than once for {type.FullName}.");
        if (isCodeAsset)
            codeAssets.TryAdd(type, 0);
        if (isInlineSettings)
            inlineSettings.TryAdd(type, 0);
    }

    public static bool TryGet(Type type, out ComponentMemberSchema[] schema) => schemas.TryGetValue(type, out schema!);
    public static IEnumerable<Type> Types => schemas.Keys;
    public static bool TryCreate(Type type, out object? instance)
    {
        if (factories.TryGetValue(type, out var factory))
        {
            instance = factory();
            return true;
        }
        instance = null;
        return false;
    }
    public static bool HasFactory(Type type) => factories.ContainsKey(type);
    public static IEnumerable<Type> CodeAssetTypes => codeAssets.Keys;
    public static bool IsInlineSettingsType(Type type) => inlineSettings.ContainsKey(type);
}
