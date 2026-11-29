using System.Reflection;
using BrutalForge.Runtime.Assets;

namespace BrutalForge.Runtime.Scenes;

/// <summary>One storage policy shared by document, asset, scene and inspector serialization.</summary>
public static class SerializationRules
{
    public static Type ElementType(Type type)
    {
        while (Events.EventStructPayload.SequenceElement(type) is { } element)
            type = element;
        return type;
    }
    public static bool IsAsset(Type type) => typeof(AssetObject).IsAssignableFrom(ElementType(type));
    public static bool IsComponent(Type type) => typeof(ComponentDocument).IsAssignableFrom(ElementType(type));
    public static bool IsReference(Type type, JsonSerializationAttribute? setting = null) => setting?.ReferenceOverride ?? IsAsset(type);
    public static bool IsReference(ComponentMemberSchema member) => IsReference(member.Type, member.Attribute);
    public static bool? ReferenceOverride(ComponentMemberSchema member) => member.IsSerialized ? member.Attribute.ReferenceOverride : null;
    public static bool IsReference(MemberInfo member) => IsReference(MemberType(member), member.GetCustomAttribute<JsonSerializationAttribute>());
    public static bool? ReferenceOverride(MemberInfo member) => member.GetCustomAttribute<JsonSerializationAttribute>()?.ReferenceOverride;
    public static Type MemberType(MemberInfo member) => member is FieldInfo field ? field.FieldType : ((PropertyInfo)member).PropertyType;
}
