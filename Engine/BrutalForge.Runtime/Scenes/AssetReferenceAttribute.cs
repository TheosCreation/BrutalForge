namespace BrutalForge.Runtime.Scenes;

/// <summary>Authors a typed asset member with browser selection and drag/drop inferred from its C# type.</summary>
[AttributeUsage(AttributeTargets.Field | AttributeTargets.Property)]
/// <summary>Asset Reference Attribute.</summary>
/// <remarks>Full reference: <seealso href="file:///C:/Users/Theo/RiderProjects/HelloBrutal/.build/ScriptReference/BrutalForge.Runtime.Scenes.AssetReferenceAttribute.html">Open in Script Reference</seealso>.</remarks>
public sealed class AssetReferenceAttribute : Attribute
{
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<Type, string> inferredTypes = new();
    public string TypeFor(Type memberType)
    {
        var type = Assets.AssetReferenceSerialization.ElementType(memberType);
        if (!typeof(Assets.AssetObject).IsAssignableFrom(type))
            throw new InvalidDataException("Asset references require a C# asset type: " + type.Name);
        return inferredTypes.GetOrAdd(type, InferType);
    }
    private static string InferType(Type type)
    {
        if (type == typeof(Assets.MeshAsset))
            return "Engine.Mesh";
        if (type == typeof(Assets.GameObject) || type == typeof(Assets.AudioClip) || type == typeof(Assets.Sprite) || type == typeof(Assets.Material) || type == typeof(Assets.StateController))
            return "Engine." + type.Name;
        if (!typeof(Assets.CodeAsset).IsAssignableFrom(type))
            throw new InvalidDataException("Unsupported asset reference type: " + type.Name);
        // Use the family's existing catalog name (for example WeaponAsset owns "Weapon").
        // Abstract families can use any constructible implementation inheriting the same AssetType getter.
        // The family's own assembly is searched too: a game assembly loaded into a separate context (the editor's component
        // catalog) has its own copy of the family, which the registered (default-context) implementations do not inherit.
        bool Implements(Type t) => type.IsAssignableFrom(t) && !t.IsAbstract && !t.ContainsGenericParameters && t.GetConstructor(Type.EmptyTypes) != null
            && t.GetProperty(nameof(Assets.CodeAsset.AssetType))?.DeclaringType == type.GetProperty(nameof(Assets.CodeAsset.AssetType))?.DeclaringType;
        var implementation = type.IsAbstract
            ? Assets.CodeAsset.Implementations().FirstOrDefault(Implements) ?? FamilyAssemblyTypes(type).FirstOrDefault(Implements)
            : type;
        return implementation != null ? ((Assets.CodeAsset)Activator.CreateInstance(implementation)!).AssetType
            : throw new InvalidDataException("Choose a concrete asset type or a CodeAsset family with a public parameterless implementation: " + type.Name);
    }
    private static IEnumerable<Type> FamilyAssemblyTypes(Type type)
    {
        try { return type.Assembly.GetTypes(); }
        catch (System.Reflection.ReflectionTypeLoadException error) { return error.Types.OfType<Type>(); }
    }
    public static string? TypeFor(System.Reflection.MemberInfo? member)
        => member?.GetCustomAttributes(typeof(AssetReferenceAttribute), true).OfType<AssetReferenceAttribute>().FirstOrDefault() is { } reference
            ? reference.TypeFor(member is System.Reflection.FieldInfo field ? field.FieldType : ((System.Reflection.PropertyInfo)member).PropertyType) : null;
}
