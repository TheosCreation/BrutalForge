using System.Collections.Concurrent;
using System.Globalization;
using Brutal.Numerics;
using System.Reflection;
using System.Runtime.CompilerServices;
using BrutalForge.Runtime.Assets;
using BrutalForge.Runtime.Documents;
using BrutalForge.Runtime.Spatial;

namespace BrutalForge.Runtime.Scenes;

/// <summary>Serializable component settings whose C# members hold their current values.</summary>
public abstract class ComponentDocument
{
    private AssetNode document = null!;
    public AssetNode Document
    {
        get
        {
            EnsureDocument();
            SyncToDocument();
            return document;
        }
        private set => document = value;
    }
    private GameAssetCatalog? catalog;
    private Func<string, Type, object?>? referenceResolver;
    internal string ReferenceId => (string?)document?.Property("id") ?? "";
    private static readonly ConcurrentDictionary<Type, ComponentMemberSchema[]> schemas = new();
    private static readonly ConditionalWeakTable<AssetNode, ReferenceContext> sceneReferences = new();
    internal static bool HasGeneratedSchema(Type type) => GeneratedComponentSchemas.TryGet(type, out _);
    private static ComponentMemberSchema[] Schema(Type type) => schemas.GetOrAdd(type, static t =>
    {
        if (NativeNumericsSerialization.IsSupported(t))
            return NativeNumericsSerialization.Members(t)
            .Select(member => ComponentMemberSchema.FromReflection(member,
                member is FieldInfo field ? field.FieldType : ((PropertyInfo)member).PropertyType,
                LowerFirst(member.Name), new JsonSerializationAttribute(), true, false)).ToArray();
        if (GeneratedComponentSchemas.TryGet(t, out var generated))
            return generated;
        throw new InvalidDataException($"Type {t.FullName} has no generated component schema.");
    });
    protected ComponentDocument()
    {
    }
    private void EnsureDocument() => document ??= Create(GetType().FullName ?? GetType().Name);
    private static string LowerFirst(string value) => value.Length == 0 ? value : char.ToLowerInvariant(value[0]) + value[1..];
    private static string LegacyName(string name) => name switch
    {
        "ambientColor" => "AmbientColor",
        "content" => "text",
        "sprite" => "m_Sprite",
        "color" => "m_Color",
        "preserveAspect" => "m_PreserveAspect",
        _ => name
    };
    private static AssetNode? Find(AssetNode document, string name) => document.Children().FirstOrDefault(n => (string?)n.Property("name") == name)
        ?? document.Children().FirstOrDefault(n => (string?)n.Property("name") == LegacyName(name));
    /// <summary>Creates a component after its normal field initializers run, then applies its document.</summary>
    public static T Load<T>(AssetNode document, GameAssetCatalog? catalog = null, Func<string, Type, object?>? resolver = null) where T : ComponentDocument, new()
        => (T)Load(typeof(T), document, catalog, resolver);
    public static ComponentDocument Load(Type type, AssetNode document, GameAssetCatalog? catalog = null,
        Func<string, Type, object?>? resolver = null, bool allowMissingAssetReferences = false)
    {
        if (!typeof(ComponentDocument).IsAssignableFrom(type) || type.IsAbstract || !GeneratedComponentSchemas.HasFactory(type))
            throw new InvalidDataException($"Cannot load component settings type {type.FullName}.");
        var target = ComponentStorage.ResolveTarget(type, document);
        var context = new ReferenceContext(target.Root, catalog, resolver, allowMissingAssetReferences);
        return context.Load(type, target);
    }
    internal static object? ResolveReference(AssetNode root, string id, Type type, GameAssetCatalog? catalog)
    {
        if (string.IsNullOrEmpty(id))
            return null;
        var context = sceneReferences.GetValue(root, scene => new ReferenceContext(scene, catalog, null));
        return context.Resolve(id, type);
    }
    /// <summary>Serializes the normal C# defaults of a component into a fresh template.</summary>
    public static AssetNode CreateTemplate<T>() where T : ComponentDocument, new()
    {
        return new T().Document;
    }
    /// <summary>Writes current settings into an existing document without replacing its identity.</summary>
    public void SyncToDocument(AssetNode target) => WriteMembers(this, target, new HashSet<object>(ReferenceEqualityComparer.Instance));
    /// <summary>Applies authored values, preserving initialized defaults for absent members.</summary>
    public void SyncFromDocument()
    {
        EnsureDocument();
        new ReferenceContext(document.Root, catalog, referenceResolver).ReadExisting(this, ComponentLegacySerialization.Normalize(GetType(), document));
    }
    /// <summary>Writes current member values into the component document.</summary>
    public void SyncToDocument()
    {
        EnsureDocument();
        if (Schema(GetType()).Length == 0)
            return;
        WriteMembers(this, document, new HashSet<object>(ReferenceEqualityComparer.Instance));
    }
    /// <summary>Runs after an explicit load, once all serialized members have been applied.</summary>
    protected virtual void OnAfterDeserialize()
    {
    }
    private static void ReadMembers(object owner, AssetNode document, GameAssetCatalog? catalog, ReferenceContext? references)
    {
        foreach (var member in Schema(owner.GetType()))
        {
            if (member.Attribute.Flatten)
            {
                var nested = member.GetValue(owner) ?? (GeneratedComponentSchemas.TryCreate(member.Type, out var created)
                    ? created! : throw new InvalidDataException($"Settings type {member.Type.FullName} has no generated factory."));
                ReadMembers(nested, document, catalog, references);
                member.SetValue(owner, nested);
                continue;
            }
            if (ComponentStorage.ReadAttribute(owner, document, member.Name) is { } attribute)
            {
                member.SetValue(owner, ReadValue(member.Type, document, member.GetValue(owner), catalog, references, member, attribute.Value));
                continue;
            }
            var node = ComponentStorage.ReadField(owner, document, member.Name, member.Type) ?? Find(document, member.Name);
            if (node == null)
                continue;
            member.SetValue(owner, ReadValue(member.Type, node, member.GetValue(owner), catalog, references, member));
        }
    }
    private static object? ReadValue(Type type, AssetNode node, object? initial, GameAssetCatalog? catalog, ReferenceContext? references, ComponentMemberSchema? member = null, string? scalar = null)
    {
        Func<string, Type, object?>? assetResolver = references != null ? references.ResolveAsset : catalog != null ? catalog.ResolveAsset : null;
        var componentElement = Events.EventStructPayload.SequenceElement(type) ?? type;
        var componentReference = member?.Attribute.ReferenceOverride == true && typeof(ComponentDocument).IsAssignableFrom(componentElement);
        var assetElement = Events.EventStructPayload.SequenceElement(type) ?? type;
        var inlineAsset = member?.Attribute.ReferenceOverride == false && typeof(AssetObject).IsAssignableFrom(assetElement);
        if (componentReference && Events.EventStructPayload.SequenceElement(type) == null)
            return references?.Resolve((string?)node.Property("ref") ?? node.Value, componentElement)
                ?? throw new InvalidDataException($"Component references require loading {member!.Name} from a scene document.");
        if (typeof(AssetObject).IsAssignableFrom(type))
        {
            if (inlineAsset)
                return node.Child("embedded-asset") is { } envelope
                ? AssetInlineSerialization.Read(type, envelope, assetResolver)
                : null;
            if (references?.AllowMissingAssetReferences == true)
                return assetResolver?.Invoke((string?)node.Property("ref") ?? node.Value, type);
            return AssetReferenceSerialization.Resolve((string?)node.Property("ref") ?? node.Value, type, assetResolver);
        }
        if (type == typeof(AssetNode) && member?.Attribute.ReferenceOverride == true)
        {
            var refId = (string?)node.Property("ref") ?? node.Value;
            if (string.IsNullOrEmpty(refId))
                return null;
            return references?.Root.Descendants().FirstOrDefault(e => (string?)e.Property("id") == refId) ?? null;
        }
        if ((string?)node.Property("null") == "true")
            return null;
        type = Nullable.GetUnderlyingType(type) ?? type;
        if (type == typeof(string))
            return (string?)node.Property("ref") ?? node.Value;
        if (Events.EventStructPayload.SequenceElement(type) is { } element)
        {
            var nodes = node.Children().ToArray();
            if (nodes.Length == 0 && node.Value.Length > 0)
            {
                var separator = element == typeof(string) ? '|' : ' ';
                nodes = node.Value.Split(separator, StringSplitOptions.RemoveEmptyEntries).Select(value => new AssetNode("item", value)).ToArray();
            }
            var list = (System.Collections.IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(element))!;
            foreach (var child in nodes)
                list.Add(componentReference
                ? references?.Resolve((string?)child.Property("ref") ?? child.Value, element)
                : inlineAsset
                    ? child.Child("embedded-asset") is { } envelope ? AssetInlineSerialization.Read(element, envelope, assetResolver) : null
                    : ReadValue(element, child, null, catalog, references));
            if (!type.IsArray)
                return list;
            var array = Array.CreateInstance(element, list.Count);
            list.CopyTo(array, 0);
            return array;
        }
        var text = scalar ?? node.Value;
        if (type == typeof(Color))
        {
            var channels = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (channels.Length is not (3 or 4) || channels.Any(channel => !float.TryParse(channel, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) || !float.IsFinite(number)))
                return initial;
            return Color.Parse(text);
        }
        if (type == typeof(floatQuat))
        {
            var values = Assets.GameAssetCatalog.Numbers(text, 4);
            return new floatQuat(values[0], values[1], values[2], values[3]);
        }
        if (type == typeof(Spatial.SpatialBounds))
        {
            var values = Assets.GameAssetCatalog.Numbers(text, 6);
            return new Spatial.SpatialBounds(new(values[0], values[1], values[2]), new(values[3], values[4], values[5]));
        }
        if (type == typeof(float2) || type == typeof(float3) || type == typeof(float4))
        {
            var count = type == typeof(float2) ? 2 : type == typeof(float3) ? 3 : 4;
            var parts = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length != count)
                return initial;
            var numbers = new float[count];
            for (var i = 0; i < count; i++)
            if (!float.TryParse(parts[i], NumberStyles.Float, CultureInfo.InvariantCulture, out numbers[i]) || !float.IsFinite(numbers[i]))
                return initial;
            return count == 2 ? (object)new float2(numbers[0], numbers[1]) : count == 3 ? new float3(numbers[0], numbers[1], numbers[2]) : new float4(numbers[0], numbers[1], numbers[2], numbers[3]);
        }
        if (type.IsEnum)
            return Enum.TryParse(type, text, true, out var value) ? value : initial;
        if (type.IsPrimitive || type == typeof(decimal))
        {
            if (type == typeof(float) && (!float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var single) || !float.IsFinite(single)))
                return initial;
            if (type == typeof(double) && (!double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var real) || !double.IsFinite(real)))
                return initial;
            try
            {
                return Convert.ChangeType(text, type, CultureInfo.InvariantCulture);
            }
            catch (FormatException) { return initial; }
            catch (OverflowException) { return initial; }
        }
        EnsureSettingsType(type);
        var nested = initial ?? (GeneratedComponentSchemas.TryCreate(type, out var created)
            ? created! : throw new InvalidDataException($"Settings type {type.FullName} has no generated factory."));
        if (nested is ComponentDocument component)
        {
            component.Document = node;
            component.catalog = catalog;
            component.referenceResolver = references?.External;
            if (references != null)
                references.ReadExisting(component, ComponentLegacySerialization.Normalize(type, node));
            else
                component.SyncFromDocument();
        }
        else
            ReadMembers(nested, node, catalog, references);
        return nested;
    }
    private static void WriteMembers(object owner, AssetNode document, HashSet<object> path)
    {
        if (!path.Add(owner))
            throw new InvalidDataException("Cyclic component settings cannot be serialized.");
        try
        {
            foreach (var member in Schema(owner.GetType()))
            {
                if (member.Attribute.Flatten)
                {
                    if (member.GetValue(owner) is { } nested)
                        WriteMembers(nested, document, path);
                    continue;
                }
                if (ComponentStorage.WriteField(owner, document, member.Name, member.Type, member.GetValue(owner), Format))
                    continue;
                var node = Find(document, member.Name);
                if (node == null)
                {
                    node = Property(member.Name, member.Attribute.Type ?? KindFor(member.Type), "");
                    document.Add(node);
                }
                node.SetProperty("name", member.Name);
                node.SetProperty("nullable", Nullable.GetUnderlyingType(member.Type) != null ? "true" : null);
                if (member.Attribute.Reference && member.Type == typeof(string))
                {
                    node.Value = "";
                    node.SetProperty("ref", member.GetValue(owner) as string ?? "");
                    node.SetProperty("type", "ObjectReference");
                }
                else
                    WriteValue(member.GetValue(owner), member.Type, node, path, member);
                if (member.Attribute.Type != null)
                    node.SetProperty("type", member.Attribute.Type);
                if (member.AssetType != null && member.Attribute.ReferenceOverride != false)
                {
                    node.SetProperty("assetType", member.AssetType);
                    node.SetProperty("embeddedAssetType", null);
                }
                else if (member.AssetType != null)
                {
                    node.SetProperty("assetType", null);
                    node.SetProperty("embeddedAssetType", (Events.EventStructPayload.SequenceElement(member.Type) ?? member.Type).FullName);
                }
                ComponentStorage.PreserveLayout(owner, node, member.Name, member.Type, member.GetValue(owner), member.Attribute.Reference, Format);
                var options = member.Attribute.Options ?? (member.Type.IsEnum ? string.Join("|", Enum.GetNames(member.Type)) : null);
                if (options != null)
                    node.SetProperty("options", options);
            }
        }
        finally { path.Remove(owner); }
    }
    private static void WriteValue(object? value, Type type, AssetNode node, HashSet<object> path, ComponentMemberSchema? member = null)
    {
        var nullable = Nullable.GetUnderlyingType(type) != null;
        type = Nullable.GetUnderlyingType(type) ?? type;
        if (nullable)
            node.SetProperty("nullable", "true");
        var componentElement = Events.EventStructPayload.SequenceElement(type) ?? type;
        var componentReference = member?.Attribute.ReferenceOverride == true && typeof(ComponentDocument).IsAssignableFrom(componentElement);
        var assetElement = Events.EventStructPayload.SequenceElement(type) ?? type;
        var inlineAsset = member?.Attribute.ReferenceOverride == false && typeof(AssetObject).IsAssignableFrom(assetElement);
        if (componentReference && Events.EventStructPayload.SequenceElement(type) == null)
        {
            node.SetProperty("type", "ObjectReference");
            node.SetProperty("componentType", componentElement.FullName ?? componentElement.Name);
            node.SetProperty("null", null);
            node.Value = "";
            node.SetProperty("ref", ComponentReferenceSerialization.Id(value));
            return;
        }
        if (type == typeof(AssetNode) && member?.Attribute.ReferenceOverride == true)
        {
            node.SetProperty("assetType", "Engine.GameObject");
            node.SetProperty("type", "ObjectReference");
            node.Property("null")?.Remove();
            node.Value = "";
            node.SetProperty("ref", value is AssetNode an && (string?)an.Property("id") is { Length: > 0 } id ? id : "");
            return;
        }
        if (typeof(AssetObject).IsAssignableFrom(type))
        {
            if (inlineAsset)
            {
                node.SetProperty("type", "object");
                node.SetProperty("assetType", null);
                node.SetProperty("embeddedAssetType", type.FullName ?? type.Name);
                node.SetProperty("ref", null);
                node.ClearChildren();
                if (value is AssetObject embedded)
                {
                    node.SetProperty("null", null);
                    node.Add(AssetInlineSerialization.Write(embedded));
                }
                else
                    node.SetProperty("null", "true");
                return;
            }
            if (value is AssetObject referenced && referenced.Id.Length == 0)
                throw new InvalidDataException("Save the referenced asset to the catalog before assigning it.");
            node.SetProperty("type", "ObjectReference");
            node.SetProperty("assetType", new AssetReferenceAttribute().TypeFor(type));
            node.Property("null")?.Remove();
            node.Value = "";
            node.SetProperty("ref", (value as AssetObject)?.Id ?? "");
            return;
        }
        node.SetProperty("null", value == null ? "true" : null);
        if (value == null)
        {
            node.Property("ref")?.Remove();
            node.Value = "";
            return;
        }
        node.SetProperty("type", KindFor(type));
        if (value is AssetObject asset)
        {
            node.Value = "";
            node.SetProperty("ref", asset.Id);
            return;
        }
        node.Property("ref")?.Remove();
        if (Events.EventStructPayload.SequenceElement(type) is { } element)
        {
            if (!path.Add(value))
                throw new InvalidDataException("Cyclic component settings cannot be serialized.");
            node.SetProperty("elementType", element.FullName ?? element.Name);
            try
            {
                node.Value = "";
                if (componentReference)
                    node.SetProperty("componentType", componentElement.FullName ?? componentElement.Name);
                if (inlineAsset)
                    node.SetProperty("embeddedAssetType", assetElement.FullName ?? assetElement.Name);
                foreach (var item in (System.Collections.IEnumerable)value)
                {
                    var child = new AssetNode("item");
                    if (componentReference)
                    {
                        child.SetProperty("type", "ObjectReference");
                        child.SetProperty("componentType", componentElement.FullName ?? componentElement.Name);
                        child.SetProperty("ref", ComponentReferenceSerialization.Id(item));
                    }
                    else if (inlineAsset)
                    {
                        child.SetProperty("type", "object");
                        child.SetProperty("embeddedAssetType", assetElement.FullName ?? assetElement.Name);
                        if (item is AssetObject embedded)
                            child.Add(AssetInlineSerialization.Write(embedded));
                        else
                            child.SetProperty("null", "true");
                    }
                    else
                        WriteValue(item, element, child, path);
                    node.Add(child);
                }
            }
            finally { path.Remove(value); }
            return;
        }
        if (type == typeof(string) || type.IsPrimitive || type.IsEnum || type == typeof(decimal) || value is float2 or float3 or float4 or floatQuat or Spatial.SpatialBounds or Color)
        {
            node.Value = Format(value);
            return;
        }
        EnsureSettingsType(type);
        WriteMembers(value, node, path);
    }
    private sealed class ReferenceContext(AssetNode root, GameAssetCatalog? catalog, Func<string, Type, object?>? external, bool allowMissingAssetReferences = false)
    {
        internal AssetNode Root => root;
        private readonly Dictionary<string, ComponentDocument> loaded = new(StringComparer.Ordinal);
        internal Func<string, Type, object?>? External => external;
        internal bool AllowMissingAssetReferences => allowMissingAssetReferences;
        internal object? ResolveAsset(string id, Type expected)
        {
            if (!allowMissingAssetReferences)
                return external != null ? external(id, expected) : catalog?.ResolveAsset(id, expected);
            try
            {
                return external != null ? external(id, expected) : catalog?.ResolveAsset(id, expected);
            }
            catch (InvalidDataException) { return null; }
        }

        internal void ReadExisting(ComponentDocument result, AssetNode source)
        {
            var id = (string?)source.Property("id") ?? "";
            if (id.Length > 0)
                loaded.TryAdd(id, result);
            ReadMembers(result, source, catalog, this);
            result.OnAfterDeserialize();
        }

        internal ComponentDocument Load(Type requested, AssetNode source)
        {
            var id = (string?)source.Property("id") ?? "";
            if (id.Length > 0 && loaded.TryGetValue(id, out var existing))
            {
                if (!requested.IsInstanceOfType(existing))
                    throw new InvalidDataException($"Component '{id}' is {existing.GetType().Name}; expected {requested.Name}.");
                return existing;
            }
            var actual = ResolveType((string?)source.Property("type"), requested);
            var result = GeneratedComponentSchemas.TryCreate(actual, out var created) ? created as ComponentDocument
                ?? throw new InvalidDataException($"Component type {actual.FullName} could not be constructed.")
                : throw new InvalidDataException($"Component type {actual.FullName} has no generated factory.");
            result.Document = ComponentStorage.ResolveTarget(actual, source);
            result.catalog = catalog;
            result.referenceResolver = external;
            if (id.Length > 0)
                loaded.Add(id, result);
            try
            {
                ReadExisting(result, ComponentLegacySerialization.Normalize(actual, result.document));
                return result;
            }
            catch
            {
                if (id.Length > 0)
                    loaded.Remove(id);
                throw;
            }
        }

        internal object? Resolve(string id, Type expected)
        {
            if (string.IsNullOrEmpty(id))
                return null;
            if (loaded.TryGetValue(id, out var known))
                return expected.IsInstanceOfType(known) ? known : throw new InvalidDataException($"Component '{id}' is {known.GetType().Name}; expected {expected.Name}.");
            if (external?.Invoke(id, expected) is { } supplied)
                return expected.IsInstanceOfType(supplied) ? supplied : throw new InvalidDataException($"Component '{id}' is {supplied.GetType().Name}; expected {expected.Name}.");
            var source = root.DescendantsAndSelf("component").FirstOrDefault(node => (string?)node.Property("id") == id)
                ?? throw new InvalidDataException($"Component '{id}' was not found in the scene.");
            return Load(expected, source);
        }

        private static Type ResolveType(string? serialized, Type expected)
        {
            var type = BuiltinComponents.Resolve(serialized)?.Class;
            if (type == null && !string.IsNullOrEmpty(serialized))
            {
                var matches = GeneratedComponentSchemas.Types.Where(candidate => candidate.FullName == serialized || candidate.Name == serialized).ToArray();
                type = matches.FirstOrDefault(candidate => candidate.FullName == serialized)
                    ?? (matches.Length == 1 ? matches[0] : null);
            }
            type ??= expected;
            if (type.IsAbstract || !typeof(ComponentDocument).IsAssignableFrom(type) || !expected.IsAssignableFrom(type))
                throw new InvalidDataException($"Component type '{serialized}' is not assignable to {expected.Name}.");
            return type;
        }
    }
    private static void EnsureSettingsType(Type type)
    {
        if (!NativeNumericsSerialization.IsSupported(type) && !GeneratedComponentSchemas.TryGet(type, out _))
            throw new NotSupportedException($"Settings type {type.FullName} must expose [JsonSerialization] members or [Serializable] public fields.");
    }
    private static string KindFor(Type type) => Nullable.GetUnderlyingType(type) is { } underlying ? KindFor(underlying) : typeof(AssetObject).IsAssignableFrom(type) ? "ObjectReference" : Events.EventStructPayload.SequenceElement(type) != null ? "array" : type.IsEnum ? "enum" : type == typeof(float2) ? "vector2" : type == typeof(float3) ? "vector3" : type == typeof(floatQuat) ? "quaternion" : type == typeof(Spatial.SpatialBounds) ? "bounds" : type == typeof(Curves.Curve) ? "curve" : type == typeof(float4) || type == typeof(Color) ? "color" : type.IsPrimitive || type == typeof(string) || type == typeof(decimal) ? type.Name.ToLowerInvariant().Replace("single", "float").Replace("int32", "int").Replace("boolean", "bool") : "object";
    protected static AssetNode Property(string name, string type, string value) => new("property", new AssetProperty("name", name), new AssetProperty("type", type), value);
    private static AssetNode Create(string type) => new("component", new AssetProperty("type", type));
    private static string Format(object value) => value switch
    {
        bool b => b ? "true" : "false",
        float2 v => FormattableString.Invariant($"{v.X:R} {v.Y:R}"),
        float3 v => FormattableString.Invariant($"{v.X:R} {v.Y:R} {v.Z:R}"),
        float4 v => FormattableString.Invariant($"{v.X:R} {v.Y:R} {v.Z:R} {v.W:R}"),
        floatQuat q => FormattableString.Invariant($"{q.X:R} {q.Y:R} {q.Z:R} {q.W:R}"),
        Spatial.SpatialBounds b => FormattableString.Invariant($"{b.Center.X:R} {b.Center.Y:R} {b.Center.Z:R} {b.Size.X:R} {b.Size.Y:R} {b.Size.Z:R}"),
        Color c => c.ToString(),
        _ => Convert.ToString(value, CultureInfo.InvariantCulture) ?? ""
    };
}
