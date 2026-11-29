using System.Globalization;
using System.Text.Json;
using BrutalForge.Runtime.Documents;
using BrutalForge.Runtime.Events;

namespace BrutalForge.Runtime.Assets;

/// <summary>Independent asset snapshots embedded in an owner's saved data instead of catalog references.</summary>
public static class AssetInlineSerialization
{
    [ThreadStatic] private static HashSet<AssetObject>? writing;
    public static Type ConcreteType(Type declared, AssetNode document)
    {
        if (document.Name != "embedded-asset" || (int?)document.Property("version") != 1)
            throw new InvalidDataException("Invalid embedded asset data.");
        var implementation = EventStructPayload.ResolveTypeReference((string?)document.Property("implementation") ?? "");
        if (!typeof(AssetObject).IsAssignableFrom(implementation) || implementation.IsAbstract || !declared.IsAssignableFrom(implementation))
            throw new InvalidDataException($"Embedded asset type {implementation.Name} is incompatible with {declared.Name}.");
        return implementation;
    }
    public static AssetObject? CreateDefault(Type declared)
        => typeof(CodeAsset).IsAssignableFrom(declared) && !declared.IsAbstract && declared.GetConstructor(Type.EmptyTypes) != null
            ? (AssetObject?)Activator.CreateInstance(declared) : null;
    public static AssetNode Write(AssetObject asset)
    {
        writing ??= new(ReferenceEqualityComparer.Instance);
        if (!writing.Add(asset))
            throw new InvalidDataException("Cyclic embedded asset settings cannot be serialized.");
        try
        {
            var document = new AssetNode("embedded-asset", new AssetProperty("version", 1),
                new AssetProperty("implementation", EventStructPayload.TypeId(asset.GetType())), new AssetProperty("name", asset.Name));
            switch (asset)
            {
                case CodeAsset code:
                    document.Add(code.ToDocument());
                    break;
                case GameObject prefab:
                    document.Add(prefab.ToDocument());
                    break;
                case Material material:
                    document.Add(new AssetNode("settings", JsonSerializer.Serialize(material.Settings, AssetReferenceSerialization.ValueOptions())));
                    if (material.SourceDocument is { } source)
                    {
                        var dependencies = new AssetNode(source);
                        dependencies.Property("id")?.Remove();
                        document.Add(new AssetNode("dependencies", dependencies));
                    }
                    break;
                case StateController controller:
                    document.Add(controller.ToDocument());
                    break;
                case MeshAsset mesh:
                    AddResource(document, mesh.ResourceBytes(), mesh.ResourceExtension);
                    break;
                case AudioClip clip:
                    AddResource(document, clip.ResourceBytes(), clip.ResourceExtension);
                    document.SetProperty("duration", clip.Duration.ToString("R", CultureInfo.InvariantCulture));
                    break;
                default:
                    throw new NotSupportedException("Inline storage is not supported for asset type " + asset.GetType().FullName + ".");
            }
            return document;
        }
        finally { writing.Remove(asset); }
    }
    private static void AddResource(AssetNode document, byte[] bytes, string extension)
        => document.Add(new AssetNode("resource", new AssetProperty("extension", extension), Convert.ToBase64String(bytes)));
    public static AssetObject Read(Type declared, AssetNode document, Func<string, Type, object?>? resolve = null)
    {
        var implementation = ConcreteType(declared, document);
        AssetNode Data() => document.FirstChild ?? throw new InvalidDataException("Embedded asset data is missing.");
        AssetObject value;
        if (typeof(CodeAsset).IsAssignableFrom(implementation))
            value = CodeAsset.ReadObject(implementation, Data(), resolve);
        else if (implementation == typeof(GameObject))
            value = new GameObject(Data());
        else if (implementation == typeof(Material))
        {
            var settings = JsonSerializer.Deserialize<GameMaterial>(document.Child("settings")?.Value ?? "null", AssetReferenceSerialization.ValueOptions(resolve))
                ?? throw new InvalidDataException("Embedded material settings are missing.");
            value = new Material(settings) { SourceDocument = document.Child("dependencies")?.FirstChild is { } dependency ? new(dependency) : null };
        }
        else if (implementation == typeof(StateController))
            value = new StateController(Data(), resolve);
        else if (implementation == typeof(MeshAsset) || implementation == typeof(AudioClip))
        {
            var resource = document.Child("resource") ?? throw new InvalidDataException("Embedded asset resource is missing.");
            byte[] bytes;
            try
            {
                bytes = Convert.FromBase64String(resource.Value);
            }
            catch (FormatException error) { throw new InvalidDataException("Invalid embedded resource bytes.", error); }
            var embedded = new EmbeddedAssetResource(bytes, (string?)resource.Property("extension") ?? "");
            value = implementation == typeof(MeshAsset) ? new MeshAsset(embedded)
                : new AudioClip(new GameAsset("", (string?)document.Property("name") ?? "", "Engine.AudioClip", "", "")
                {
                    Duration = float.TryParse((string?)document.Property("duration"), NumberStyles.Float, CultureInfo.InvariantCulture, out var duration) && float.IsFinite(duration) && duration >= 0 ? duration : 0
                }, embedded);
        }
        else
            throw new NotSupportedException("Inline storage is not supported for asset type " + implementation.FullName + ".");
        value.Id = "";
        value.Name = (string?)document.Property("name") ?? "";
        return value;
    }
}
