using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using BrutalForge.Runtime.Documents;
using BrutalForge.Runtime.Scenes;

namespace BrutalForge.Runtime.Assets;

/// <summary>A data asset whose editable fields and defaults are declared in C#.</summary>
/// <remarks>Full reference: <seealso href="file:///C:/Users/Theo/RiderProjects/HelloBrutal/.build/ScriptReference/BrutalForge.Runtime.Assets.CodeAsset.html">Open in Script Reference</seealso>.</remarks>
public abstract class CodeAsset : AssetObject
{
    /// <summary>Registered code asset types, one per full name. The editor's component catalog loads a second copy of the
    /// game assembly into a collectible context, which registers duplicate types whose base classes are not the live
    /// ones; the copy in a non-collectible context (the running game) wins.</summary>
    internal static IEnumerable<Type> Implementations() => GeneratedComponentSchemas.CodeAssetTypes
        .GroupBy(type => type.FullName ?? type.Name, StringComparer.Ordinal)
        .Select(group => group.OrderBy(type => System.Runtime.Loader.AssemblyLoadContext.GetLoadContext(type.Assembly)?.IsCollectible == true ? 1 : 0).First());
    public static JsonSerializerOptions JsonOptions { get; } = AssetReferenceSerialization.Options();
    public abstract string AssetType
    {
        get;
    }
    /// <summary>The persisted asset document, using the field encoding shared with scene components.
    /// The root type is the implementation's namespace-qualified name.</summary>
    public AssetNode ToDocument() => ComponentAuthoring.Document("data", GetType().FullName!, this, GetType(), strictReferences: true);
    /// <summary>Resolves a document type name to its unique C# implementation: namespace-qualified names first, legacy simple names second.</summary>
    public static Type? Implementation(string? name)
    {
        if (string.IsNullOrEmpty(name))
            return null;
        var implementations = Implementations().ToArray();
        var qualified = implementations.FirstOrDefault(t => t.FullName == name);
        if (qualified != null)
            return qualified;
        var simple = implementations.Where(t => t.Name == name).ToArray();
        return simple.Length == 1 ? simple[0] : null;
    }
    public static T Read<T>(AssetNode document) where T : CodeAsset, new()
        => (T)ReadObject(typeof(T), document, null);
    public static T ReadResolved<T>(AssetNode document, GameAssetCatalog assets) where T : CodeAsset, new()
        => (T)ReadObject(typeof(T), document, assets.ResolveAsset);
    internal static CodeAsset ReadObject(Type type, AssetNode document, Func<string, Type, object?>? resolve)
    {
        var result = GeneratedComponentSchemas.TryCreate(type, out var created) && created is CodeAsset asset ? asset
            : throw new InvalidDataException($"Code asset type {type.FullName} has no generated factory.");
        if (ComponentEncoded(document))
        {
            ComponentAuthoring.Apply(result, document, resolve ?? ((id, type) => throw new InvalidDataException($"Asset '{id}' requires a resolver for {type.Name}.")));
            return result;
        }
        foreach (var property in Settings(type))
        {
            var memberType = property.Type;
            var field = document.Children("field").FirstOrDefault(f => (string?)f.Property("name") == property.MemberName);
            if (field == null)
                continue;
            var text = (string?)field.Property("ref") ?? field.Value;
            object? value;
            if (SerializationRules.IsReference(property) && typeof(AssetObject).IsAssignableFrom(memberType))
                value = AssetReferenceSerialization.Resolve(text, memberType, resolve);
            else if ((string?)field.Property("kind") == "Json")
                value = JsonSerializer.Deserialize(text, memberType, AssetReferenceSerialization.ValueOptions(resolve, SerializationRules.ReferenceOverride(property)));
            else
                value = Convert.ChangeType(text, memberType, CultureInfo.InvariantCulture);
            property.SetValue(result, value);
        }
        return result;
    }
    /// <summary>Whether a document uses the component encoding (authored JSON properties, embedded assets or component references).</summary>
    private static bool ComponentEncoded(AssetNode document)
        => document.Children().Any(e => e.Name == "property" && e.Property("authoring") != null)
            || document.Children().Any(e => e.Name == "field" && ((string?)e.Property("kind") == "Object" || e.Property("componentType") != null));
    /// <summary>Authored settings members in asset order (properties before fields, derived declarations first), sharing <see cref="Scenes.AuthoringMembers"/> rules.</summary>
    public static IReadOnlyList<ComponentMemberSchema> Settings(Type type)
        => GeneratedComponentSchemas.TryGet(type, out var members) ? members
            : throw new InvalidDataException($"Code asset type {type.FullName} has no generated settings schema.");
}
