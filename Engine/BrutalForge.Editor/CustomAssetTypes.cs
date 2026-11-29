using System.Text.Json;
using System.Text.Json.Nodes;

namespace BrutalForge.Editor;

internal sealed record CustomAssetImportOptions(string[] Extensions, bool MultipleFiles);
internal sealed record CustomAssetType(string Id, string DisplayName, string? IconPath, bool CanCreate, CustomAssetImportOptions? Import, JsonElement DefaultData);

internal sealed class CustomAssetTypes
{
    private const int MaxDefinitionBytes = 256 * 1024;
    private static readonly HashSet<string> ImageExtensions = new(StringComparer.OrdinalIgnoreCase) { ".png", ".jpg", ".jpeg", ".bmp", ".tga" };
    private readonly Dictionary<string, CustomAssetType> types;
    private readonly string projectRoot;
    internal IReadOnlyCollection<CustomAssetType> All => types.Values;
    internal static string DefinitionsPath(string root) => Path.Combine(root, "ProjectSettings", "AssetTypes");

    private CustomAssetTypes(string root, Dictionary<string, CustomAssetType> types)
    {
        projectRoot = Path.GetFullPath(root);
        this.types = types;
    }

    internal static CustomAssetTypes Load(string projectRoot)
    {
        var types = new Dictionary<string, CustomAssetType>(StringComparer.Ordinal);
        var directory = DefinitionsPath(projectRoot);
        if (!Directory.Exists(directory))
            return new(projectRoot, types);
        foreach (var path in Directory.EnumerateFiles(directory, "*.json").Order(StringComparer.OrdinalIgnoreCase))
        {
            if (new FileInfo(path).Length > MaxDefinitionBytes)
                throw new InvalidDataException("Custom asset type definition exceeds 256 KB: " + path);
            var type = ParseDefinition(File.ReadAllBytes(path), projectRoot, path);
            if (!types.TryAdd(type.Id, type))
                throw new InvalidDataException("Duplicate custom asset type ID: " + type.Id);
        }
        return new(projectRoot, types);
    }

    internal static CustomAssetType ParseDefinition(byte[] bytes, string projectRoot, string sourcePath = "<memory>")
    {
        try
        {
            using var document = JsonDocument.Parse(bytes, new JsonDocumentOptions { MaxDepth = 32, CommentHandling = JsonCommentHandling.Disallow, AllowTrailingCommas = false });
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                throw new InvalidDataException("Custom asset type definition must be a JSON object: " + sourcePath);
            CheckDuplicateProperties(root);
            var allowed = new HashSet<string>(["format", "version", "id", "displayName", "icon", "create", "import", "defaultData"], StringComparer.Ordinal);
            var fields = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
            foreach (var property in root.EnumerateObject())
            {
                if (!allowed.Contains(property.Name))
                    throw new InvalidDataException("Unknown custom asset type field '" + property.Name + "' in " + sourcePath);
                if (!fields.TryAdd(property.Name, property.Value))
                    throw new InvalidDataException("Duplicate custom asset type field '" + property.Name + "' in " + sourcePath);
            }
            string RequiredString(string name, int maxLength)
            {
                if (!fields.TryGetValue(name, out var value) || value.ValueKind != JsonValueKind.String)
                    throw new InvalidDataException("Custom asset type field '" + name + "' must be a string: " + sourcePath);
                var text = value.GetString()!;
                if (text.Length is < 1 || text.Length > maxLength || string.IsNullOrWhiteSpace(text))
                    throw new InvalidDataException("Custom asset type field '" + name + "' must contain 1.." + maxLength + " non-whitespace characters.");
                return text;
            }
            if (!fields.TryGetValue("format", out var format) || format.ValueKind != JsonValueKind.String || format.GetString() != "brutalforge.asset-type"
                || !fields.TryGetValue("version", out var version) || version.ValueKind != JsonValueKind.Number || !version.TryGetInt32(out var versionNumber) || versionNumber != 1)
                throw new InvalidDataException("Unsupported custom asset type format/version: " + sourcePath);
            var id = RequiredString("id", 128);
            if (id.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not '.' and not '_' and not '-'))
                throw new InvalidDataException("Custom asset type IDs may contain only ASCII letters, digits, dots, dashes, and underscores.");
            var name = RequiredString("displayName", 128);
            string? icon = null;
            if (fields.TryGetValue("icon", out var iconValue))
            {
                if (iconValue.ValueKind != JsonValueKind.String)
                    throw new InvalidDataException("Custom asset type icon must be a project-relative path.");
                icon = iconValue.GetString();
                if (string.IsNullOrWhiteSpace(icon))
                    icon = null;
                else
                {
                    var relative = icon.Replace('\\', '/');
                    if (Path.IsPathRooted(relative) || relative.Split('/').Any(part => part is "" or "." or ".."))
                        throw new InvalidDataException("Custom asset type icon must stay inside the project: " + icon);
                    if (!ImageExtensions.Contains(Path.GetExtension(relative)))
                        throw new InvalidDataException("Custom asset type icon must be PNG, JPG, BMP, or TGA.");
                    var full = Path.GetFullPath(Path.Combine(projectRoot, relative.Replace('/', Path.DirectorySeparatorChar)));
                    var prefix = Path.GetFullPath(projectRoot).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
                    if (!full.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) || !File.Exists(full))
                        throw new InvalidDataException("Custom asset type icon does not exist inside the project: " + icon);
                }
            }
            var canCreate = false;
            if (fields.TryGetValue("create", out var create))
            {
                if (create.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                    throw new InvalidDataException("Custom asset type 'create' must be a boolean.");
                canCreate = create.GetBoolean();
            }
            CustomAssetImportOptions? import = null;
            if (fields.TryGetValue("import", out var importValue) && importValue.ValueKind != JsonValueKind.Null)
            {
                if (importValue.ValueKind != JsonValueKind.Object)
                    throw new InvalidDataException("Custom asset type 'import' must be an object.");
                var importFields = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
                foreach (var property in importValue.EnumerateObject())
                {
                    if (property.Name is not ("extensions" or "multipleFiles"))
                        throw new InvalidDataException("Unknown custom import field: " + property.Name);
                    if (!importFields.TryAdd(property.Name, property.Value))
                        throw new InvalidDataException("Duplicate custom import field: " + property.Name);
                }
                if (!importFields.TryGetValue("extensions", out var extensionValues) || extensionValues.ValueKind != JsonValueKind.Array)
                    throw new InvalidDataException("Custom import must declare an extensions array.");
                var extensions = extensionValues.EnumerateArray().Select(value => value.ValueKind == JsonValueKind.String ? value.GetString()! : throw new InvalidDataException("Custom import extensions must be strings.")).ToArray();
                if (extensions.Length == 0 || extensions.Any(extension => extension.Length is < 2 or > 16 || extension[0] != '.' || extension[1..].Any(c => !char.IsAsciiLetterOrDigit(c)))
                    || extensions.Distinct(StringComparer.OrdinalIgnoreCase).Count() != extensions.Length)
                    throw new InvalidDataException("Custom import extensions must be unique extensions such as '.csv'.");
                var multipleFiles = false;
                if (importFields.TryGetValue("multipleFiles", out var multiple))
                {
                    if (multiple.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                        throw new InvalidDataException("Custom import 'multipleFiles' must be a boolean.");
                    multipleFiles = multiple.GetBoolean();
                }
                import = new(extensions, multipleFiles);
            }
            if (!canCreate && import == null)
                throw new InvalidDataException("A custom asset type must enable creation, import, or both.");
            var defaultData = fields.TryGetValue("defaultData", out var data) ? data.Clone() : JsonDocument.Parse("{}").RootElement.Clone();
            return new(id, name, icon, canCreate, import, defaultData);
        }
        catch (JsonException error) { throw new InvalidDataException("Malformed custom asset type definition " + sourcePath + ": " + error.Message, error); }
    }

    internal bool TryGet(string id, out CustomAssetType type) => types.TryGetValue(id, out type!);
    internal string? IconFullPath(string typeId)
    {
        if (!types.TryGetValue(typeId, out var type) || type.IconPath == null)
            return null;
        return Path.GetFullPath(Path.Combine(projectRoot, type.IconPath.Replace('/', Path.DirectorySeparatorChar)));
    }
    internal static string SourceDirectory(string assetRoot, string id)
    {
        if (string.IsNullOrWhiteSpace(id) || id.Any(character => !char.IsAsciiLetterOrDigit(character) && character is not '-' and not '_'))
            throw new InvalidDataException("Custom asset source IDs are invalid.");
        return Path.Combine(Path.GetFullPath(assetRoot), ".custom-asset-sources", id);
    }
    internal static bool IsCustomAssetFile(ReadOnlySpan<byte> bytes)
    {
        try
        {
            using var document = JsonDocument.Parse(bytes.ToArray(), new JsonDocumentOptions { MaxDepth = 256 });
            var root = document.RootElement;
            return root.ValueKind == JsonValueKind.Object && root.TryGetProperty("format"u8, out var format)
                && format.ValueKind == JsonValueKind.String && format.GetString() == "brutalforge.custom-asset";
        }
        catch (JsonException) { return false; }
    }
    internal static byte[] RenameInstance(byte[] bytes, string typeId, string name)
    {
        ValidateInstance(bytes, typeId);
        var instance = JsonNode.Parse(bytes) as JsonObject ?? throw new InvalidDataException("Custom asset JSON must be an object.");
        instance["name"] = name;
        return System.Text.Encoding.UTF8.GetBytes(instance.ToJsonString(new JsonSerializerOptions { WriteIndented = true }) + "\n");
    }
    internal static byte[] CreateInstance(CustomAssetType type, string name)
    {
        using var data = JsonDocument.Parse(type.DefaultData.GetRawText());
        var instance = new JsonObject
        {
            ["format"] = "brutalforge.custom-asset",
            ["version"] = 1,
            ["type"] = type.Id,
            ["name"] = name,
            ["sourceFiles"] = new JsonArray(),
            ["data"] = JsonNode.Parse(data.RootElement.GetRawText())
        };
        return System.Text.Encoding.UTF8.GetBytes(instance.ToJsonString(new JsonSerializerOptions { WriteIndented = true }) + "\n");
    }
    internal static byte[] ImportedInstance(CustomAssetType type, string name, IReadOnlyList<string> relativeSourcePaths)
    {
        using var data = JsonDocument.Parse(type.DefaultData.GetRawText());
        var sources = new JsonArray(relativeSourcePaths.Select(path => (JsonNode?)JsonValue.Create(path.Replace('\\', '/'))).ToArray());
        var instance = new JsonObject
        {
            ["format"] = "brutalforge.custom-asset",
            ["version"] = 1,
            ["type"] = type.Id,
            ["name"] = name,
            ["sourceFiles"] = sources,
            ["data"] = JsonNode.Parse(data.RootElement.GetRawText())
        };
        return System.Text.Encoding.UTF8.GetBytes(instance.ToJsonString(new JsonSerializerOptions { WriteIndented = true }) + "\n");
    }
    internal static void ValidateInstance(ReadOnlySpan<byte> bytes, string expectedType)
    {
        using var document = JsonDocument.Parse(bytes.ToArray(), new JsonDocumentOptions { MaxDepth = 256 });
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object)
            throw new InvalidDataException("Custom asset JSON must be an object.");
        CheckDuplicateProperties(root);
        if (!root.TryGetProperty("format"u8, out var format) || format.ValueKind != JsonValueKind.String || format.GetString() != "brutalforge.custom-asset"
            || !root.TryGetProperty("version"u8, out var version) || version.ValueKind != JsonValueKind.Number || !version.TryGetInt32(out var versionNumber) || versionNumber != 1)
            throw new InvalidDataException("Unsupported custom asset format/version.");
        if (!root.TryGetProperty("type"u8, out var type) || type.ValueKind != JsonValueKind.String || type.GetString() != expectedType)
            throw new InvalidDataException("Custom asset type cannot be changed in the Inspector.");
        if (!root.TryGetProperty("name"u8, out var name) || name.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(name.GetString()))
            throw new InvalidDataException("Custom asset name must be a nonempty string.");
        if (!root.TryGetProperty("sourceFiles"u8, out var sources) || sources.ValueKind != JsonValueKind.Array)
            throw new InvalidDataException("Custom asset sourceFiles must be an array.");
        foreach (var source in sources.EnumerateArray())
        {
            if (source.ValueKind != JsonValueKind.String)
                throw new InvalidDataException("Custom asset source references must be strings.");
            var path = source.GetString()!.Replace('\\', '/');
            if (Path.IsPathRooted(path) || path.Contains(':') || path.Split('/').Any(part => part is "" or "." or ".."))
                throw new InvalidDataException("Custom asset source references must be project-relative paths.");
        }
        if (!root.TryGetProperty("data"u8, out _))
            throw new InvalidDataException("Custom asset JSON must contain a data value.");
    }
    private static void CheckDuplicateProperties(JsonElement node)
    {
        if (node.ValueKind == JsonValueKind.Object)
        {
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (var property in node.EnumerateObject())
            {
                if (!names.Add(property.Name))
                    throw new InvalidDataException("Duplicate JSON property in custom asset: " + property.Name);
                CheckDuplicateProperties(property.Value);
            }
        }
        else if (node.ValueKind == JsonValueKind.Array)
        foreach (var child in node.EnumerateArray())
            CheckDuplicateProperties(child);
    }
}
