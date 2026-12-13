using System.Globalization;
using Brutal.Numerics;
using System.Text.Json;
using BrutalForge.Runtime.Documents;

namespace BrutalForge.Runtime.Assets;

// Scene components use the component registry; CodeAssets resolve only to loaded CodeAsset implementations.
/// <summary>Game Asset Catalog.</summary>
/// <remarks>Full reference: <seealso href="https://deviousdevs.co.nz/brutalforge/reference/BrutalForge.Runtime.Assets.GameAssetCatalog.html">Open in Script Reference</seealso>.</remarks>
public sealed partial class GameAssetCatalog
{
    public string Root
    {
        get;
    }
    private readonly Dictionary<string, GameAsset> baseAssets;
    private readonly GameAssetCatalog? parentCatalog;
    private readonly Dictionary<string, string> externalFiles = new(StringComparer.Ordinal);
    public IReadOnlyDictionary<string, string> ExternalFiles => externalFiles;
    public GameAssetCatalog Fork() => new(Root, parentCatalog);
    public static GameAssetCatalog ForProject(BrutalForge.Runtime.Projects.GameProject project)
        => new(project.AssetRoot, project.BaseAssetRoot == null ? null : new GameAssetCatalog(project.BaseAssetRoot));
    private readonly Dictionary<string, string> materialRemaps = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (string Model, string Key)> materialIdentities = new(StringComparer.Ordinal);
    public (string Model, string Key)? MaterialIdentity(string id) => materialIdentities.TryGetValue(id, out var identity) ? identity : null;
    public IReadOnlyDictionary<string, GameAsset> Assets
    {
        get; private set;
    }
    private readonly Dictionary<string, AssetObject> loadedAssets = new(StringComparer.Ordinal);
    private readonly HashSet<string> loadingAssets = new(StringComparer.Ordinal);
    public T? Load<T>(string id) where T : AssetObject => (T?)ResolveAsset(id, typeof(T));
    public object? ResolveAsset(string id, Type expected)
    {
        if (string.IsNullOrEmpty(id))
            return null;
        if (!typeof(AssetObject).IsAssignableFrom(expected))
            throw new InvalidDataException("Not an asset type: " + expected.Name);
        if (loadedAssets.TryGetValue(id, out var cached))
            return expected.IsInstanceOfType(cached) ? cached
            : throw new InvalidDataException($"Asset '{id}' is {cached.GetType().Name}; expected {expected.Name}.");
        var catalogId = expected == typeof(GameObject) ? PrefabForReference(id) ?? id : id;
        if (!Assets.TryGetValue(catalogId, out var asset))
            throw new InvalidDataException("Missing asset reference: " + id);
        if (!loadingAssets.Add(id))
            throw new InvalidDataException("Cyclic asset reference: " + id);
        try
        {
            AssetObject value;
            if (expected == typeof(GameObject))
            {
                if (asset.Type != "Engine.GameObject")
                    throw new InvalidDataException("Expected prefab asset: " + id);
                value = new GameObject(ReadDocument(PathFor(asset.Id)));
            }
            else if (expected == typeof(MeshAsset))
            {
                if (asset.Type != "Engine.Mesh")
                    throw new InvalidDataException("Expected mesh asset: " + id);
                value = new MeshAsset(PathFor(id));
            }
            else if (expected == typeof(AudioClip))
            {
                if (asset.Type != "Engine.AudioClip")
                    throw new InvalidDataException("Expected audio clip asset: " + id);
                value = new AudioClip(asset, PathFor(id));
            }
            else if (expected == typeof(Sprite))
            {
                if (asset.Type != "Engine.Sprite")
                    throw new InvalidDataException("Expected sprite asset: " + id);
                value = CodeAsset.ReadResolved<Sprite>(ReadDocument(PathFor(id)), this);
            }
            else if (expected == typeof(Material))
            {
                if (asset.Type != "Engine.Material")
                    throw new InvalidDataException("Expected material asset: " + id);
                value = new Material(GameMaterial.Load(this, id)) { SourceDocument = ReadDocument(PathFor(id)) };
            }
            else if (expected == typeof(StateController))
            {
                if (asset.Type != StateMachines.CodeStateControllerAsset.AssetType)
                    throw new InvalidDataException("Expected state controller asset: " + id);
                value = new StateController(this);
            }
            else
            {
                var document = ReadDocument(PathFor(asset.Id));
                var name = (string?)document.Property("type");
                var implementation = CodeAsset.Implementation(name);
                if (implementation == null || !expected.IsAssignableFrom(implementation))
                    throw new InvalidDataException($"Asset '{id}' has incompatible or unknown implementation '{name}'; expected {expected.Name}.");
                value = CodeAsset.ReadObject(implementation, document, ResolveAsset);
                if (((CodeAsset)value).AssetType != asset.Type)
                    throw new InvalidDataException("Asset catalog type does not match implementation: " + id);
            }
            value.Id = id;
            value.Name = asset.Name;
            loadedAssets.Add(id, value);
            return value;
        }
        finally { loadingAssets.Remove(id); }
    }
    public GameAssetCatalog(string root, GameAssetCatalog? parent = null)
    {
        Root = Path.GetFullPath(root);
        parentCatalog = parent;
        // ReloadImports reads the catalog; parsing it here as well doubled the cost of every catalog the editor creates.
        baseAssets = new(StringComparer.Ordinal);
        Assets = baseAssets;
        ReloadImports();
    }
    public void ReloadImports()
    {
        loadedAssets.Clear();
        prefabReferences.Clear();
        materialRemaps.Clear(); materialIdentities.Clear();
        var baseDocument = ReadDocument(CatalogFilePath(Root));
        if (baseDocument.Name != "assets" || (int?)baseDocument.Property("version") != 1)
            throw new InvalidDataException("Unsupported game asset catalog.");
        baseAssets.Clear();
        foreach (var entry in baseDocument.Children("asset"))
        {
            var asset = new GameAsset((string)entry.Property("id")!, (string)entry.Property("name")!, (string)entry.Property("type")!,
                (string)entry.Property("path")!, (string?)entry.Property("source") ?? "")
            { Tags = ParseTags((string?)entry.Property("tags")), Duration = (float?)entry.Property("duration") ?? 0, Volume = AudioVolume(entry) };
            SourcePath(asset.Path);
            baseAssets.Add(asset.Id, asset);
        }
        var remaps = baseDocument.Children("material-remap").ToArray();
        foreach (var remap in remaps) materialRemaps[(string)remap.Property("source")!] = (string)remap.Property("target")!;
        var assets = new Dictionary<string, GameAsset>(baseAssets, StringComparer.Ordinal);
        foreach (var directory in ImportedPackageDirectories(Root))
        {
            var file = CatalogFilePath(directory);
            if (!File.Exists(file))
                continue;
            var xml = ReadDocument(file);
            if (xml.Name != "assets" || (int?)xml.Property("version") != 1)
                throw new InvalidDataException("Invalid imported asset catalog: " + file);
            foreach (var e in xml.Children("asset"))
            {
                var asset = new GameAsset((string)e.Property("id")!, (string)e.Property("name")!, (string)e.Property("type")!, (string)e.Property("path")!, (string?)e.Property("source") ?? "")
                {
                    Tags = ParseTags((string?)e.Property("tags")),
                    Volume = AudioVolume(e)
                };
                var resolved = Resolve(asset.Path);
                if (!resolved.StartsWith(directory + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("Imported asset leaves its package.");
                if (assets.TryGetValue(asset.Id, out var existing) && ((existing with { Tags = asset.Tags }) != asset
                    || !existing.Tags.SequenceEqual(asset.Tags, StringComparer.OrdinalIgnoreCase)))
                    throw new InvalidDataException("Imported asset ID collision: " + asset.Id);
                assets[asset.Id] = asset;
                if (asset.Type == "Engine.Material" && e.Property("sourceModel") is { } model && e.Property("materialKey") is { } key)
                {
                    materialIdentities[asset.Id] = (model.Value, key.Value);
                    var remap = remaps.LastOrDefault(node => string.Equals((string?)node.Property("sourceModel"), model.Value, StringComparison.OrdinalIgnoreCase)
                        && (string?)node.Property("materialKey") == key.Value);
                    if (remap != null) materialRemaps[asset.Id] = (string)remap.Property("target")!;
                }
            }
        }
        var modsRoot = Resolve("Mods");
        if (Directory.Exists(modsRoot))
        {
            var mods = Directory.EnumerateDirectories(modsRoot).Where(p => !Path.GetFileName(p).StartsWith('.'))
                .Select(directory => (Directory: directory, ManifestPath: Path.Combine(directory, "mod.json")))
                .Where(mod => File.Exists(mod.ManifestPath))
                .Select(mod => (mod.Directory, Manifest: ReadModManifest(mod.ManifestPath)))
                .OrderBy(mod => mod.Manifest.Priority).ThenBy(mod => mod.Manifest.Id, StringComparer.Ordinal).ToArray();
            if (mods.Select(mod => mod.Manifest.Id).Distinct(StringComparer.OrdinalIgnoreCase).Count() != mods.Length)
                throw new InvalidDataException("Mod IDs must be unique.");
            foreach (var mod in mods)
            {
                if (!Path.GetFileName(mod.Directory).Equals(mod.Manifest.Id, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("A mod folder must match its manifest ID: " + mod.Manifest.Id);
                var catalogPath = CatalogFilePath(mod.Directory);
                if (!File.Exists(catalogPath))
                    throw new InvalidDataException("Mod is missing its assets.json catalog: " + mod.Manifest.Id);
                var xml = ReadDocument(catalogPath);
                if (xml.Name != "assets" || (int?)xml.Property("version") != 1)
                    throw new InvalidDataException("Invalid mod asset catalog: " + catalogPath);
                var overrides = new HashSet<string>(mod.Manifest.Overrides, StringComparer.Ordinal);
                foreach (var e in xml.Children("asset"))
                {
                    var id = (string)e.Property("id")!;
                    var relative = (string)e.Property("path")!;
                    if (Path.IsPathRooted(relative) || relative.Split('/', '\\').Any(part => part is "." or ".." || part.Length == 0))
                        throw new InvalidDataException("Mod asset path must be relative to its content directory: " + relative);
                    var fullPath = Path.GetFullPath(Path.Combine(mod.Directory, relative.Replace('/', Path.DirectorySeparatorChar).Replace('\\', Path.DirectorySeparatorChar)));
                    var prefix = Path.GetFullPath(mod.Directory).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
                    if (!fullPath.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) || !File.Exists(Documents.AssetDocument.ResolvePath(fullPath)))
                        throw new InvalidDataException("Mod asset is missing or leaves its content directory: " + relative);
                    var mountedPath = Path.GetRelativePath(Root, fullPath).Replace('\\', '/');
                    var asset = new GameAsset(id, (string)e.Property("name")!, (string)e.Property("type")!, mountedPath, (string?)e.Property("source") ?? "")
                    {
                        Tags = ParseTags((string?)e.Property("tags")),
                        Duration = (float?)e.Property("duration") ?? 0,
                        Volume = AudioVolume(e)
                    };
                    if (assets.ContainsKey(id))
                    {
                        if (!overrides.Remove(id))
                            throw new InvalidDataException("Mod asset ID collision; declare the replacement in mod.json overrides: " + id);
                        assets[id] = asset;
                    }
                    else
                    {
                        if (overrides.Contains(id))
                            throw new InvalidDataException("Mod declares an override for a missing asset: " + id);
                        assets.Add(id, asset);
                    }
                }
                if (overrides.Count > 0)
                    throw new InvalidDataException("Mod declares an override without providing its asset: " + overrides.Order(StringComparer.Ordinal).First());
            }
        }
        externalFiles.Clear();
        if (parentCatalog != null)
        {
            if (assets.Values.Any(asset => asset.Path.StartsWith("BuiltIn/", StringComparison.OrdinalIgnoreCase)))
                throw new InvalidDataException("BuiltIn is reserved for the game's read-only asset mount.");
            foreach (var inherited in parentCatalog.Assets.Values)
            {
                if (assets.ContainsKey(inherited.Id)) throw new InvalidDataException("Custom asset reuses a built-in ID: " + inherited.Id);
                var path = "BuiltIn/" + inherited.Path;
                string full;
                try { full = parentCatalog.PathFor(inherited.Id); }
                catch (InvalidDataException error) when (inherited.Type == "Engine.Material")
                {
                    // A material remapped to a missing material: mount its own file so one broken remap does not make
                    // the whole game catalog unusable; resolving that material still reports the remap.
                    Logging.DebugConsole.Assets.Warning($"Built-in material {inherited.Name} ({inherited.Id}): {error.Message}");
                    full = parentCatalog.Resolve(inherited.Path);
                }
                sourcePaths[path] = full; externalFiles[path] = full;
                assets.Add(inherited.Id, inherited with { Path = path });
            }
            foreach (var remap in parentCatalog.materialRemaps) materialRemaps.TryAdd(remap.Key, remap.Value);
            foreach (var identity in parentCatalog.materialIdentities) materialIdentities.TryAdd(identity.Key, identity.Value);
        }
        Assets = assets;
        prefabReferences.Clear();
    }
    /// <summary>
    /// The prefab a model name resolves to when no source model catalog names one: the first imported (assimp-)
    /// prefab of that name in catalog order, else the first prefab of that name. Builds keep this one and drop older
    /// reimports of the same model (<see cref="Documents.ReferencedContent"/>), so both must use this method.
    /// </summary>
    public GameAsset? ModelPrefabByName(string name) => Assets.Values
        .Where(a => a.Type == "Engine.GameObject" && a.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
        .OrderByDescending(a => a.Id.StartsWith("assimp-", StringComparison.Ordinal)).FirstOrDefault();

    public static IEnumerable<string> ImportedPackageDirectories(string root)
    {
        foreach (var companion in Directory.EnumerateDirectories(root, "*.assets", SearchOption.AllDirectories).Order(StringComparer.Ordinal))
        {
            if (Path.GetRelativePath(root, companion).Split(Path.DirectorySeparatorChar).Any(part => part.StartsWith('.'))) continue;
            foreach (var version in Directory.EnumerateDirectories(companion).Order(StringComparer.Ordinal))
                if (!Path.GetFileName(version).StartsWith('.') && File.Exists(Documents.AssetDocument.ResolvePath(Path.Combine(version, "import.json"))) && File.Exists(CatalogFilePath(version)))
                    yield return version;
        }
        var imported = Path.Combine(root, "Imported");
        if (Directory.Exists(imported))
            foreach (var directory in Directory.EnumerateDirectories(imported).Where(p => !Path.GetFileName(p).StartsWith('.')).Order(StringComparer.Ordinal))
                yield return directory;
        foreach (var area in new[] { "Enemies", "Weapons" })
        {
            var areaRoot = Path.Combine(root, area);
            if (!Directory.Exists(areaRoot))
                continue;
            foreach (var directory in Directory.EnumerateDirectories(areaRoot, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal))
            {
                if (Path.GetRelativePath(areaRoot, directory).Split(Path.DirectorySeparatorChar).Any(part => part.StartsWith('.')))
                    continue;
                if (File.Exists(Documents.AssetDocument.ResolvePath(Path.Combine(directory, "import.json"))) && File.Exists(CatalogFilePath(directory)))
                    yield return directory;
            }
        }
    }
    private static float AudioVolume(AssetNode asset)
    {
        var volume = (float?)asset.Property("volume") ?? 1;
        return asset.Property("type")?.Value == "Engine.AudioClip" && float.IsFinite(volume) ? Math.Clamp(volume, 0, 2) : 1;
    }
    public static string CatalogFilePath(string directory)
    {
        var legacy = Documents.AssetDocument.ResolvePath(Path.Combine(directory, "assets.json"));
        return File.Exists(legacy) ? legacy : Path.Combine(directory, "assets.json");
    }
    internal sealed record ModManifest(string Id, int Priority, string[] Overrides);
    internal static ModManifest ReadModManifest(string path)
    {
        var bytes = File.ReadAllBytes(path);
        if (bytes.Length > 1024 * 1024)
            throw new InvalidDataException("Mod manifest exceeds the size limit: " + path);
        using var document = JsonDocument.Parse(bytes, new JsonDocumentOptions { MaxDepth = 16 });
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object)
            throw new InvalidDataException("Mod manifest must be a JSON object: " + path);
        var allowed = new HashSet<string>(["format", "version", "id", "name", "priority", "overrides"], StringComparer.Ordinal);
        var properties = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        foreach (var property in root.EnumerateObject())
        {
            if (!allowed.Contains(property.Name))
                throw new InvalidDataException("Unknown mod manifest field: " + property.Name);
            if (!properties.TryAdd(property.Name, property.Value))
                throw new InvalidDataException("Duplicate mod manifest field: " + property.Name);
        }
        string Text(string key, bool required = true)
        {
            if (!properties.TryGetValue(key, out var value))
            {
                if (required)
                    throw new InvalidDataException("Mod manifest is missing " + key + ": " + path);
                return "";
            }
            if (value.ValueKind != JsonValueKind.String)
                throw new InvalidDataException("Mod manifest field must be a string: " + key);
            return value.GetString()!;
        }
        if (Text("format") != "brutalforge.mod" || !properties.TryGetValue("version", out var version) || version.ValueKind != JsonValueKind.Number || version.GetInt32() != 1)
            throw new InvalidDataException("Unsupported mod manifest format/version: " + path);
        var id = Text("id");
        var name = Text("name");
        if (id.Length is < 1 or > 128 || id.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not '.' and not '_' and not '-'))
            throw new InvalidDataException("Mod ID must contain only ASCII letters, digits, dots, dashes or underscores.");
        if (name.Length is < 1 or > 128)
            throw new InvalidDataException("Mod name length must be 1..128 characters.");
        var priority = 0;
        if (properties.TryGetValue("priority", out var priorityValue) && (!priorityValue.TryGetInt32(out priority) || priority is < -10000 or > 10000))
            throw new InvalidDataException("Mod priority must be an integer from -10000 to 10000.");
        var overrides = Array.Empty<string>();
        if (properties.TryGetValue("overrides", out var overrideValue))
        {
            if (overrideValue.ValueKind != JsonValueKind.Array)
                throw new InvalidDataException("Mod overrides must be an array of asset IDs.");
            overrides = overrideValue.EnumerateArray().Select(value => value.ValueKind == JsonValueKind.String ? value.GetString()! : throw new InvalidDataException("Mod override IDs must be strings.")).ToArray();
            if (overrides.Any(value => string.IsNullOrWhiteSpace(value)) || overrides.Distinct(StringComparer.Ordinal).Count() != overrides.Length)
                throw new InvalidDataException("Mod override IDs must be nonempty and unique.");
        }
        return new(id, priority, overrides);
    }
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, string> sourcePaths = new(StringComparer.Ordinal);
    private string SourcePath(string relative) => sourcePaths.GetOrAdd(relative, static (relative, root) =>
    {
        var combined = Path.IsPathRooted(relative) ? relative : Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar));
        var path = Path.GetFullPath(combined);
        if (!path.StartsWith(root.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Asset path leaves the game folder: " + relative);
        return path;
    }, Root);
    public string Resolve(string relative) => Documents.AssetDocument.ResolvePath(SourcePath(relative));
    /// <summary>
    /// Resolves an asset-relative file path, falling back to the parent catalog (the base game under a mod or
    /// workshop level) when the file only exists there. Returns this catalog's path when no catalog has the file.
    /// </summary>
    public string ResolveExisting(string relative)
    {
        var path = Resolve(relative);
        if (File.Exists(path) || parentCatalog == null)
            return path;
        var inherited = parentCatalog.ResolveExisting(relative);
        return File.Exists(inherited) ? inherited : path;
    }
    public string ResolvePrefabPath(string relative)
    {
        var path = Resolve(relative);
        return File.Exists(path) || parentCatalog == null ? path : parentCatalog.ResolvePrefabPath(relative);
    }
    public string MaterialReference(string id)
    {
        var visited = new HashSet<string>(StringComparer.Ordinal);
        while (materialRemaps.TryGetValue(id, out var target))
        {
            if (!visited.Add(id)) throw new InvalidDataException("Cyclic material remap: " + id);
            if (!Assets.TryGetValue(target, out var asset) || asset.Type != "Engine.Material")
                throw new InvalidDataException("Invalid material remap target: " + target);
            id = target;
        }
        return id;
    }
    public string PathFor(string id)
    {
        if (Assets.TryGetValue(id, out var original) && original.Type == "Engine.Material") id = MaterialReference(id);
        return Assets.TryGetValue(id, out var asset) ? Resolve(asset.Path) : throw new InvalidDataException("Missing asset reference: " + id);
    }
    private readonly Dictionary<string, string?> prefabReferences = [];
    public string? PrefabForReference(string id)
    {
        if (prefabReferences.TryGetValue(id, out var cached))
            return cached;
        if (Assets.TryGetValue(id, out var direct) && direct.Type == "Engine.GameObject")
            return id;
        var pieces = id.Split('-');
        var guid = pieces.Length > 2 ? pieces[2] : "";
        if (guid.Length != 32)
            return prefabReferences[id] = null;
        foreach (var asset in Assets.Values.Where(a => a.Type == "Engine.GameObject" && a.Id.Contains("-" + guid + "-", StringComparison.Ordinal)))
        {
            var xml = ReadDocument(Resolve(asset.Path));
            if (xml.Descendants().Any(e => (string?)e.Property("id") == id))
                return prefabReferences[id] = asset.Id;
        }
        return prefabReferences[id] = null;
    }
    public static AssetNode ReadDocument(string path)
    {
        var document = Documents.AssetDocument.Read(path);
        Scenes.PrefabRendering.Synchronize(document);
        return document;
    }
    public static float[] Numbers(string? value, int count)
    {
        var numbers = new float[count];
        ReadNumbers(value, numbers);
        return numbers;
    }
    internal static void ReadNumbers(string? value, Span<float> numbers)
    {
        var text = value.AsSpan();
        var count = 0;
        while (!text.IsEmpty)
        {
            text = text.TrimStart(' ');
            if (text.IsEmpty)
                break;
            var end = text.IndexOf(' ');
            if (end < 0)
                end = text.Length;
            if (count >= numbers.Length)
                throw new InvalidDataException($"Expected {numbers.Length} finite numbers.");
            var number = float.Parse(text[..end], CultureInfo.InvariantCulture);
            if (!float.IsFinite(number))
                throw new InvalidDataException($"Expected {numbers.Length} finite numbers.");
            numbers[count++] = number;
            text = text[end..];
        }
        if (count != numbers.Length)
            throw new InvalidDataException($"Expected {numbers.Length} finite numbers.");
    }
    public static float3 Vector(string? value)
    {
        Span<float> n = stackalloc float[3];
        ReadNumbers(value, n);
        return new(n[0], n[1], n[2]);
    }
    public static float4x4 Matrix(string? value)
    {
        Span<float> n = stackalloc float[16];
        ReadNumbers(value, n);
        // Unity writes column-major; System.Numerics applies row vectors.
        return new(n[0], n[1], n[2], n[3], n[4], n[5], n[6], n[7], n[8], n[9], n[10], n[11], n[12], n[13], n[14], n[15]);
    }
}
/// <summary>Game Asset.</summary>
/// <remarks>Full reference: <seealso href="https://deviousdevs.co.nz/brutalforge/reference/BrutalForge.Runtime.Assets.GameAsset.html">Open in Script Reference</seealso>.</remarks>
public sealed record GameAsset(string Id, string Name, string Type, string Path, string Source)
{
    public IReadOnlyList<string> Tags { get; init; } = [];

    public float Duration
    {
        get; init;
    }
    public float Volume { get; init; } = 1;
}

/// <summary>Game Material.</summary>
/// <remarks>Full reference: <seealso href="https://deviousdevs.co.nz/brutalforge/reference/BrutalForge.Runtime.Assets.GameMaterial.html">Open in Script Reference</seealso>.</remarks>
public sealed record GameMaterial
{
    public string? Diffuse
    {
        get; init;
    }
    public string Shader { get; init; } = "Native/Lit";
    public string? Cube
    {
        get; init;
    }
    public bool ObjectCubemap
    {
        get; init;
    }
    public float2 RoomTiling { get; init; } = float2.One;
    public bool Unlit
    {
        get; init;
    }
    public int CullMode
    {
        get; init;
    }
    public float SkyRotation
    {
        get; init;
    }
    public float3 SkyTint { get; init; } = float3.One;
    public float4 Color { get; init; } = float4.One;
    public float3 Emission
    {
        get; init;
    }
    public string? EmissionMap
    {
        get; init;
    }
    public float4 EmissionTextureST { get; init; } = new(1, 1, 0, 0);
    public float AlphaCutoff { get; init; } = -1;
    /// <summary>0 = matte, 1 = mirror: how strongly and sharply the surface reflects the baked reflection probes.</summary>
    public float Smoothness { get; init; }
    public bool Transparent
    {
        get; init;
    }
    public bool Additive
    {
        get; init;
    }
    public bool Retro
    {
        get; init;
    }
    public float VertexResolution
    {
        get; init;
    }
    public float AffineSharpness { get; init; } = -1;
    public float TextureResolution
    {
        get; init;
    }
    public float LightingSteps { get; init; } = 32;
    public float TriplanarTiling
    {
        get; init;
    }
    /// <summary>
    /// How far the scene's <see cref="Scenes.Wind"/> bends this surface (Native/Foliage; 0 = still). Each vertex moves by its
    /// texture V squared, so V = 0 at the roots stays planted and V = 1 at the tips sways fully.
    /// </summary>
    public float WindSway
    {
        get; init;
    }
    public string PrimitiveSurface { get; init; } = "Plain";
    public VertexOcclusionSettings Occlusion { get; init; } = new();
    /// <summary>Drawn with its alpha cutoff and never blended, even when its properties mark it transparent.</summary>
    public bool CutoutOnly { get; init; }
    /// <summary>What games' and plugins' material readers added (<see cref="MaterialShaderNames.RegisterReader"/>).</summary>
    public MaterialExtensions Extensions { get; init; } = MaterialExtensions.Empty;
    public float4 TextureST { get; init; } = new(1, 1, 0, 0);
    public static GameMaterial Load(GameAssetCatalog catalog, string id) => Load(catalog,id,null);
    public static GameMaterial Load(GameAssetCatalog catalog, string id, AssetNode? document)
    {
        if (string.IsNullOrEmpty(id))
            return new();
        var xml = document ?? GameAssetCatalog.ReadDocument(catalog.Assets.ContainsKey(id) ? catalog.PathFor(id) : catalog.Resolve(id));
        var properties = xml.Children("property").ToDictionary(p => (string)p.Property("name")!);
        float Float(string name, float fallback) => properties.TryGetValue(name, out var p) && float.TryParse(p.Value, CultureInfo.InvariantCulture, out var v) && float.IsFinite(v) ? v : fallback;
        bool Enabled(string name, bool fallback) => properties.TryGetValue(name, out var property) && bool.TryParse(property.Value, out var enabled) ? enabled : Float(name, fallback ? 1 : 0) > .5f;
        float4 Color(string name, float4 fallback) => properties.TryGetValue(name, out var p) ? ToColor(GameAssetCatalog.Numbers(p.Value, 4)) : fallback;
        static float4 ToColor(float[] n) => new(n[0], n[1], n[2], n[3]);
        var shader = MaterialShaderNames.Normalize((string?)xml.Property("shader") ?? "");
        var renderQueue = int.TryParse((string?)xml.Property("queue"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var queue) ? queue : 2000;
        var sprite = shader.StartsWith("Sprites/", StringComparison.Ordinal) || shader.StartsWith("Native/Sprites/", StringComparison.Ordinal) || shader.Contains("/Sprite-", StringComparison.Ordinal);
        var particle = shader.StartsWith("Particles/", StringComparison.OrdinalIgnoreCase) || shader.StartsWith("Native/Particles/", StringComparison.Ordinal) || shader.StartsWith("Legacy Shaders/Particles/", StringComparison.OrdinalIgnoreCase);
        var additive = particle && (shader.Contains("Additive", StringComparison.OrdinalIgnoreCase) || Float("_DstBlend", 0) == 1);
        // An unassigned slot (such as the editor's empty _MainTex input) must not hide an older texture property.
        AssetNode? Assigned(string name) => properties.GetValueOrDefault(name) is { } slot && !string.IsNullOrEmpty((string?)slot.Property("ref")) ? slot : null;
        var assigned = Assigned("_MainTex") ?? Assigned("_BaseMap") ?? Assigned("_NoiseTexture") ?? Assigned("_NoiseTex");
        var texture = assigned ?? properties.GetValueOrDefault("_MainTex");
        var texId = (string?)texture?.Property("ref");
        var scale = texture == null ? [1f, 1f] : GameAssetCatalog.Numbers((string?)texture.Property("scale") ?? "1 1", 2);
        var offset = texture == null ? [0f, 0f] : GameAssetCatalog.Numbers((string?)texture.Property("offset") ?? "0 0", 2);
        float4 emission = Color("_RetroEmissionColor", Color("_EmissionColor", float4.Zero));
        var retro = shader == "Native/Retro";
        // Retro cut-out: alpha-tested at _AlphaCutoff and drawn as opaque geometry (static batching, depth writes, no
        // sorting). Overrides _EnableTransparency and a transparent render queue.
        var cutout = retro && Enabled("_EnableCutout", false);
        var emissionTexture = properties.GetValueOrDefault(retro ? "_RetroEmissionMap" : "_EmissionMap");
        var emissionId = (string?)emissionTexture?.Property("ref");
        var emissionScale = GameAssetCatalog.Numbers((string?)emissionTexture?.Property("scale") ?? "1 1", 2);
        var emissionOffset = GameAssetCatalog.Numbers((string?)emissionTexture?.Property("offset") ?? "0 0", 2);
        var cubeId = (string?)(properties.GetValueOrDefault("_RoomInterior") ?? properties.GetValueOrDefault("_Tex"))?.Property("ref");
        float4 skyTint = Color("_Tint", new(.5f)) * (Float("_Exposure", 1) * 2);
        var material = new GameMaterial
        {
            PrimitiveSurface = properties.GetValueOrDefault("_PrimitiveSurface")?.Value ?? "Plain",
            Occlusion = VertexOcclusionSettings.Read(xml),
            Diffuse = !string.IsNullOrEmpty(texId) && catalog.Assets.TryGetValue(texId, out var asset) ? asset.Path : null,
            ObjectCubemap = (string?)xml.Property("cubemapMapping") == "object",
            Shader = shader,
            // Sprite shaders say Lit or Unlit in their name; legacy sprite shaders normalize to Native/Sprites/Unlit.
            Unlit = particle || shader.Contains("Unlit", StringComparison.Ordinal) || shader.Contains("Parallax", StringComparison.Ordinal) || MaterialShaderNames.Find(shader)?.Unlit == true,
            CullMode = sprite || particle ? 0 : (int)Float("_CullMode", Float("_Cull", 2)),
            Cube = !string.IsNullOrEmpty(cubeId) && catalog.Assets.TryGetValue(cubeId, out var cube) && cube.Path.EndsWith(".png", StringComparison.OrdinalIgnoreCase) ? cube.Path : null,
            SkyRotation = Float("_Rotation", 0),
            SkyTint = new(skyTint.X, skyTint.Y, skyTint.Z),
            RoomTiling = new(Color("_Tiling", float4.One).X, Color("_Tiling", float4.One).Y),
            Color = MaterialShaderNames.Find(shader)?.ColorProperty is { } colourProperty ? Color(colourProperty, Color("_Color", Color("_BaseColor", Color("_TintColor", float4.One)))) : Color("_Color", Color("_BaseColor", Color("_TintColor", float4.One))),
            Emission = new(emission.X, emission.Y, emission.Z),
            EmissionMap = (!retro || Enabled("_EnableEmissionMap", false)) && emissionId != null && catalog.Assets.TryGetValue(emissionId, out var emissionAsset) ? emissionAsset.Path : null,
            EmissionTextureST = new(emissionScale[0], emissionScale[1], emissionOffset[0], emissionOffset[1]),
            Smoothness = Math.Clamp(Float("_Smoothness", 0), 0, 1),
            AlphaCutoff = sprite ? .001f : cutout || Enabled("_EnableTransparency", false) ? Float("_AlphaCutoff", .5f) : Enabled("_AlphaClip", false) ? Float("_Cutoff", .5f) : -1,
            Transparent = !cutout && (sprite || particle || Enabled("_EnableTransparency", false) || Float("_Surface", 0) > .5f || renderQueue >= 3000),
            Additive = additive,
            Retro = retro && Enabled("_EnablePS1Lighting", true),
            VertexResolution = retro && Enabled("_EnableVertexSnapping", true) ? Float("_VertexResolution", 200) : 0,
            AffineSharpness = retro && Enabled("_EnableAffine", true) ? Float("_AffineBlendSharpness", 5) : -1,
            TextureResolution = Enabled("_EnableTextureResolution", false) ? Float("_TextureResolution", 256) : 0,
            LightingSteps = Float("_LightingPixelation", 32),
            TriplanarTiling = Enabled("_EnableTriplanar", false) ? Float("_TriplanarTiling", 1) : 0,
            WindSway = shader == "Native/Foliage" ? Math.Max(0, Float("_WindSway", 1)) : 0,
            TextureST = new(scale[0], scale[1], offset[0], offset[1])
        };
        if (MaterialShaderNames.Readers.Count == 0)
            return material;
        var read = new MaterialProperties(catalog, shader, properties, assigned != null);
        foreach (var reader in MaterialShaderNames.Readers)
            material = reader(material, read);
        return material;
    }
}

/// <summary>A material document's properties, for <see cref="MaterialReader"/>s.</summary>
public sealed class MaterialProperties
{
    private readonly GameAssetCatalog catalog;
    private readonly IReadOnlyDictionary<string, AssetNode> properties;
    internal MaterialProperties(GameAssetCatalog catalog, string shader, IReadOnlyDictionary<string, AssetNode> properties, bool baseTextureAssigned)
        => (this.catalog, Shader, this.properties, BaseTextureAssigned) = (catalog, shader, properties, baseTextureAssigned);
    /// <summary>The normalized shader name.</summary>
    public string Shader { get; }
    /// <summary>Whether one of the ordinary texture slots (_MainTex, _BaseMap, _NoiseTexture, _NoiseTex) is assigned.</summary>
    public bool BaseTextureAssigned { get; }
    public bool Has(string name) => properties.ContainsKey(name);
    public float Float(string name, float fallback) => properties.TryGetValue(name, out var p) && float.TryParse(p.Value, CultureInfo.InvariantCulture, out var v) && float.IsFinite(v) ? v : fallback;
    public bool Enabled(string name, bool fallback) => properties.TryGetValue(name, out var property) && bool.TryParse(property.Value, out var enabled) ? enabled : Float(name, fallback ? 1 : 0) > .5f;
    public float4 Color(string name, float4 fallback)
    {
        if (!properties.TryGetValue(name, out var p))
            return fallback;
        var n = GameAssetCatalog.Numbers(p.Value, 4);
        return new(n[0], n[1], n[2], n[3]);
    }
    /// <summary>Whether a texture slot names a texture.</summary>
    public bool Assigned(string name) => properties.GetValueOrDefault(name) is { } slot && !string.IsNullOrEmpty((string?)slot.Property("ref"));
    /// <summary>The file of the texture a slot names, if it is in the catalog.</summary>
    public string? TexturePath(string name) => (string?)properties.GetValueOrDefault(name)?.Property("ref") is { Length: > 0 } id
        && catalog.Assets.TryGetValue(id, out var asset) ? asset.Path : null;
    /// <summary>A texture slot's scale and offset.</summary>
    public float4 TextureST(string name)
    {
        var slot = properties.GetValueOrDefault(name);
        var scale = GameAssetCatalog.Numbers((string?)slot?.Property("scale") ?? "1 1", 2);
        var offset = GameAssetCatalog.Numbers((string?)slot?.Property("offset") ?? "0 0", 2);
        return new(scale[0], scale[1], offset[0], offset[1]);
    }
}

/// <summary>Values material readers add to a <see cref="GameMaterial"/>, one per type; compared by value.</summary>
public sealed class MaterialExtensions : IEquatable<MaterialExtensions>
{
    private readonly object[] items;
    private MaterialExtensions(object[] items) => this.items = items;
    public static MaterialExtensions Empty { get; } = new([]);
    /// <summary>The value of type <typeparamref name="T"/>, if a reader added one.</summary>
    public T? Get<T>() where T : class
    {
        foreach (var item in items)
            if (item is T value)
                return value;
        return null;
    }
    /// <summary>A copy holding <paramref name="item"/> in place of any value of its type.</summary>
    public MaterialExtensions With(object item) => new([.. items.Where(existing => existing.GetType() != item.GetType()), item]);
    public bool Equals(MaterialExtensions? other) => other != null && items.SequenceEqual(other.items);
    public override bool Equals(object? obj) => Equals(obj as MaterialExtensions);
    public override int GetHashCode()
    {
        var hash = new HashCode();
        foreach (var item in items)
            hash.Add(item);
        return hash.ToHashCode();
    }
}
