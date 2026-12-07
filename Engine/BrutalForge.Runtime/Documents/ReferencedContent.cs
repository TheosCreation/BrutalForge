using System.IO.Enumeration;
using System.Text.Json;
using BrutalForge.Runtime.Documents;
using BrutalForge.Runtime.Assets;
using BrutalForge.Runtime.Projects;

namespace BrutalForge.Runtime.Documents;

// Opt-in build roots cover runtime name/path lookups; document references retain their dependencies.
internal sealed class ReferencedContent
{
    private readonly GameProject project;
    private readonly GameAssetCatalog assets;
    private readonly AssetNode rules;
    private readonly string[] sourceFiles;
    private readonly HashSet<string> selected = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> excluded = new(StringComparer.OrdinalIgnoreCase);
    private readonly Queue<string> pending = new();
    private readonly Dictionary<string, GameAsset[]> guidAssets;
    private readonly HashSet<string> catalogFiles = new(StringComparer.OrdinalIgnoreCase);
    // Older imports of a model a newer import replaced (directories, with a trailing separator).
    private readonly string[] supersededImports;
    public IReadOnlySet<string> Files => selected;
    public IReadOnlySet<string> Catalogs => catalogFiles;
    // Images reached only through a material's albedo slot may be cooked to compressed DDS: every albedo
    // loader goes through TextureImage.Decode. Any other reference (UI, sprites, cubemaps, include/tag
    // roots, runtime name lookups) can read raw pixels, so those images ship unchanged.
    private static readonly HashSet<string> AlbedoProperties = new(StringComparer.Ordinal) { "_MainTex", "_BaseMap" };
    private static readonly HashSet<string> ImageExtensions = new(StringComparer.OrdinalIgnoreCase) { ".png", ".tga", ".jpg", ".jpeg", ".bmp" };
    private readonly HashSet<string> albedoReferences = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> otherReferences = new(StringComparer.OrdinalIgnoreCase);
    public bool CookTextures => (string?)rules.Property("textureCompression") != "none";
    /// <summary>WAV clips ship as Ogg Vorbis under their source path (see <see cref="Audio.AudioCooker"/>); opt out with audioCompression="none".</summary>
    public bool CookAudio => (string?)rules.Property("audioCompression") != "none";
    public bool AlbedoOnly(string file) => albedoReferences.Contains(file) && !otherReferences.Contains(file)
        && ImageExtensions.Contains(Path.GetExtension(file));

    private ReferencedContent(GameProject project, AssetNode rules)
    {
        this.project = project;
        this.rules = rules;
        assets = new(project.AssetRoot);
        sourceFiles = Directory.EnumerateFiles(project.AssetRoot, "*", SearchOption.AllDirectories)
            .Where(path => !Path.GetRelativePath(project.AssetRoot, path).Split(Path.DirectorySeparatorChar).Any(part => part.StartsWith('.') || part is "bin" or "obj"))
            .Select(Path.GetFullPath).ToArray();
        guidAssets = assets.Assets.Values.GroupBy(asset => GuidOf(asset.Id)).Where(group => group.Key.Length > 0)
            .ToDictionary(group => group.Key, group => group.ToArray(), StringComparer.Ordinal);
        foreach (var rule in rules.Children("exclude"))
        {
            foreach (var asset in assets.Assets.Values.Where(asset => MatchesAsset(rule, asset)))
                excluded.Add(assets.Resolve(asset.Path));
            // Folder rules must also cover uncatalogued fixtures, reports and sidecars.
            if (rule.Property("path") is { } pattern && rule.Property("type") == null && rule.Property("name") == null)
                foreach (var file in sourceFiles.Where(file => Matches(pattern.Value, Relative(file))))
                    excluded.Add(file);
            if (rule.Property("extension") is { } extension)
                foreach (var file in sourceFiles.Where(file => Path.GetExtension(file).Equals(extension.Value, StringComparison.OrdinalIgnoreCase)))
                    excluded.Add(file);
        }
        supersededImports = SupersededImports(assets);
        selected.Add(GameAssetCatalog.CatalogFilePath(project.AssetRoot));
        foreach (var scene in project.Scenes.Where(scene => scene.Enabled))
            Add(scene.Path);
        // Assets the project settings name (render pipeline, input actions) are loaded by the player, not by any scene.
        var settings = Projects.PlayerSettings.Load(project);
        foreach (var reference in settings.AllRenderPipelines.Append(settings.InputActions))
            if (reference.Length > 0 && assets.Assets.TryGetValue(reference, out var settingsAsset))
                Add(assets.Resolve(settingsAsset.Path));
        foreach (var rule in rules.Children("include"))
        {
            var matches = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (rule.Property("path") is { } pattern)
            {
                var patterns = pattern.Value.Contains("{scene-name}", StringComparison.Ordinal)
                    ? project.Scenes.Where(scene => scene.Enabled).Select(scene => pattern.Value.Replace("{scene-name}", scene.Name, StringComparison.Ordinal)).ToArray()
                    : [pattern.Value];
                foreach (var file in sourceFiles.Where(file => patterns.Any(value => Matches(value, Relative(file)))))
                    matches.Add(file);
            }
            else
            {
                // A name or type rule (include SM_BuffEnemy) also matches the prefab of every older reimport of that
                // model; only the current import is a root. An explicit ID reference still keeps an old one.
                foreach (var asset in assets.Assets.Values.Where(asset => MatchesAsset(rule, asset)))
                    if (assets.Resolve(asset.Path) is var path && !IsSuperseded(path))
                        matches.Add(path);
            }
            if ((bool?)rule.Property("required") == true && matches.Count == 0)
                throw new InvalidDataException("A required build content rule matched no files: " + rule);
            foreach (var file in matches)
                Add(file);
        }
        // Tagged assets are runtime addressable roots, including their full dependency closure.
        foreach (var asset in assets.Assets.Values.Where(asset => asset.Tags.Count > 0))
            if (assets.Resolve(asset.Path) is var path && !IsSuperseded(path))
                Add(path);
        while (pending.TryDequeue(out var file))
            Visit(file);
        // Imported catalogs register asset IDs at runtime, but are not roots for every package asset.
        foreach (var file in sourceFiles.Where(file => Path.GetFileName(file).Equals("assets.json", StringComparison.OrdinalIgnoreCase)))
        {
            if (excluded.Contains(file))
                continue;
            var directory = Path.GetDirectoryName(file)! + Path.DirectorySeparatorChar;
            if (!selected.Any(path => path.StartsWith(directory, StringComparison.OrdinalIgnoreCase)))
                continue;
            if (Read(file)?.Name != "assets")
                continue;
            selected.Add(file);
            catalogFiles.Add(file);
            // Nested weapon/enemy import packages need their manifest for discovery.
            // Keep the manifest without rooting every file listed by the importer.
            var manifest = AssetDocument.ResolvePath(Path.Combine(Path.GetDirectoryName(file)!, "import.json"));
            if (File.Exists(manifest) && !excluded.Contains(manifest))
                selected.Add(manifest);
        }
    }
    private GameAsset? RemapTarget(string id)
    {
        try
        {
            var target = assets.MaterialReference(id);
            return target != id && assets.Assets.TryGetValue(target, out var asset) ? asset : null;
        }
        catch (InvalidDataException) { return null; }
    }

    private bool IsSuperseded(string path) => supersededImports.Any(directory => path.StartsWith(directory, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Import packages replaced by a reimport: reimporting a model with other settings writes a new
    /// <c>Imported/&lt;model&gt;-&lt;fingerprint&gt;</c> folder beside the old one, each with a prefab of the same name.
    /// The game loads the one <see cref="GameAssetCatalog.ModelPrefabByName"/> picks; the others in that folder are
    /// superseded (directories, with a trailing separator).
    /// </summary>
    public static string[] SupersededImports(GameAssetCatalog assets)
    {
        string? Package(GameAsset asset)
        {
            var directory = Path.GetDirectoryName(assets.Resolve(asset.Path));
            return directory != null && File.Exists(AssetDocument.ResolvePath(Path.Combine(directory, "import.json"))) ? directory : null;
        }
        var superseded = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var group in assets.Assets.Values.Where(a => a.Type == "Engine.GameObject" && a.Id.StartsWith("assimp-", StringComparison.Ordinal))
                     .GroupBy(a => a.Name, StringComparer.OrdinalIgnoreCase).Where(group => group.Count() > 1))
        {
            if (assets.ModelPrefabByName(group.Key) is not { } chosen || Package(chosen) is not { } kept)
                continue;
            foreach (var other in group)
                if (Package(other) is { } directory && !directory.Equals(kept, StringComparison.OrdinalIgnoreCase)
                    && string.Equals(Path.GetDirectoryName(directory), Path.GetDirectoryName(kept), StringComparison.OrdinalIgnoreCase))
                    superseded.Add(directory + Path.DirectorySeparatorChar);
        }
        return [.. superseded];
    }

    public static ReferencedContent? Create(GameProject project)
    {
        var rules = GameProject.ReadDocument(project.FilePath).Child("build")?.Child("content");
        return (string?)rules?.Property("mode") == "referenced" ? new(project, rules) : null;
    }
    private static string GuidOf(string id)
    {
        var parts = id.Split('-');
        return parts.Length > 2 && parts[2].Length == 32 ? parts[2] : "";
    }
    private static bool Matches(string pattern, string value) => FileSystemName.MatchesSimpleExpression(pattern, value, true);
    private static bool MatchesAsset(AssetNode rule, GameAsset asset)
    {
        if (rule.Property("type") == null && rule.Property("name") == null && rule.Property("path") == null)
            return false;
        return (rule.Property("type") is not { } type || Matches(type.Value, asset.Type))
            && (rule.Property("name") is not { } name || Matches(name.Value, asset.Name))
            && (rule.Property("path") is not { } path || Matches(path.Value, asset.Path));
    }
    private string Relative(string file) => Path.GetRelativePath(project.AssetRoot, file).Replace('\\', '/');
    private void Add(string file, bool albedo = false)
    {
        file = AssetDocument.ResolvePath(file);
        if (!file.StartsWith(project.AssetRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) || !File.Exists(file) || excluded.Contains(file))
            return;
        (albedo ? albedoReferences : otherReferences).Add(file);
        if (selected.Add(file))
            pending.Enqueue(file);
    }
    private static AssetNode? Read(string file)
    {
        if (!AssetDocument.IsSource(file))
            return null;
        if (Path.GetExtension(file).Equals(".json", StringComparison.OrdinalIgnoreCase))
            try
            {
                return AssetDocument.Read(file);
            }
            catch (InvalidDataException error) { Console.Error.WriteLine("Skipping non-asset JSON: " + file + " (" + error.Message + ")"); return null; }
        var bytes = File.ReadAllBytes(file);
        return AssetDocument.IsNativeJson(bytes) ? AssetDocument.ParseJson(bytes)
            : null;
    }
    private void Visit(string file)
    {
        var document = Read(file);
        if (document == null || document.Name == "assets")
            return;
        foreach (var sidecar in rules.Children("sidecar"))
            Add(Path.ChangeExtension(file, (string)sidecar.Property("extension")!));
        // A level's lighting bake (StaticLighting) sits beside it.
        if (document.Name is "level" or "scene")
            Add(Path.ChangeExtension(file, ".bvl"));
        if (document.Name is "level" or "scene" && document.Property("name") is { } sceneName)
        {
            foreach (var rule in rules.Children("include").Where(rule => ((string?)rule.Property("path"))?.Contains("{scene-name}", StringComparison.Ordinal) == true))
            {
                var pattern = ((string)rule.Property("path")!).Replace("{scene-name}", sceneName.Value, StringComparison.Ordinal);
                foreach (var candidate in sourceFiles.Where(candidate => Matches(pattern, Relative(candidate))))
                    Add(candidate);
            }
        }
        var localIds = document.DescendantsAndSelf().Properties("id").Select(attribute => attribute.Value).ToHashSet(StringComparer.Ordinal);
        var albedo = false;
        foreach (var element in document.DescendantsAndSelf())
        {
            if (element.Name == "field" && rules.Children("ignore-field").Any(rule => Matches((string)rule.Property("name")!, (string?)element.Property("name") ?? "")))
                continue;
            albedo = document.Name == "material" && element.Name == "property" && AlbedoProperties.Contains((string?)element.Property("name") ?? "");
            foreach (var attribute in element.Properties().Where(attribute => attribute.Name is not ("id" or "source" or "sourceHash")))
                Reference(attribute.Value);
            if (!element.HasChildren && element.Value.Length > 0)
                Reference(element.Value);
        }
        void Reference(string value)
        {
            // State settings and nested CodeAsset fields store JSON inside the document value (a CodeAsset string property
            // is a quoted JSON string, e.g. a shading model's "Rendering/Shading/BlinnPhong.glsl").
            // Walk its string values before the scalar/path length checks below.
            var text = value.AsSpan().TrimStart();
            if (text.Length > 0 && text[0] is '{' or '[' or '"')
            {
                JsonDocument? json = null;
                try
                {
                    json = JsonDocument.Parse(value);
                }
                catch (JsonException) { }
                if (json != null)
                {
                    using (json)
                        JsonReferences(json.RootElement);
                    return;
                }
            }
            AssetReference(value);
        }
        void JsonReferences(JsonElement value)
        {
            switch (value.ValueKind)
            {
                case JsonValueKind.Object:
                    foreach (var property in value.EnumerateObject())
                        JsonReferences(property.Value);
                    break;
                case JsonValueKind.Array:
                    foreach (var item in value.EnumerateArray())
                        JsonReferences(item);
                    break;
                case JsonValueKind.String:
                    // Strings inside settings are scalar values, not another encoded JSON document.
                    AssetReference(value.GetString()!);
                    break;
            }
        }
        void AssetReference(string value)
        {
            if (value.Length == 0 || localIds.Contains(value))
                return;
            if (assets.Assets.TryGetValue(value, out var asset))
            {
                var path = assets.Resolve(asset.Path);
                if (asset.Type == "Engine.Mesh" && !excluded.Contains(path) && !File.Exists(path))
                    throw new InvalidDataException($"Missing mesh file '{asset.Path}' ({value}), referenced by '{Relative(file)}'. Restore or reimport the model before building.");
                Add(path, albedo);
                // An imported material remapped to a project material (catalog material-remap) loads the target instead.
                if (asset.Type == "Engine.Material" && RemapTarget(value) is { } remapped)
                    Add(assets.Resolve(remapped.Path));
                return;
            }
            if (value.StartsWith("assimp-", StringComparison.Ordinal) && value.Contains("-mesh-", StringComparison.Ordinal))
                throw new InvalidDataException($"Missing imported mesh reference '{value}' in '{Relative(file)}'. Restore or reimport the model before building.");
            if (value.StartsWith("GlobalObjectId_", StringComparison.Ordinal))
            {
                // Component/transform references can point into a prefab rather than at its root ID.
                var prefab = assets.PrefabForReference(value);
                if (prefab != null)
                {
                    Add(assets.PathFor(prefab));
                    return;
                }
                if (guidAssets.TryGetValue(GuidOf(value), out var candidates))
                foreach (var candidate in candidates)
                    Add(assets.Resolve(candidate.Path));
                return;
            }
            if (value.Length > 512 || Path.IsPathRooted(value) || !value.Contains('.'))
                return;
            foreach (var basis in new[] { project.AssetRoot, Path.GetDirectoryName(file)! })
            {
                try
                {
                    Add(Path.GetFullPath(Path.Combine(basis, value.Replace('/', Path.DirectorySeparatorChar))), albedo);
                }
                catch (ArgumentException) { }
            }
        }
    }
    public AssetNode FilterCatalog(string file)
    {
        var document = Read(file) ?? throw new InvalidDataException("Invalid build asset catalog: " + file);
        foreach (var asset in document.Children("asset").ToArray())
        {
            var path = assets.Resolve((string)asset.Property("path")!);
            if (!selected.Contains(path))
                asset.Remove();
        }
        return document;
    }
    public void WriteReport(string output)
    {
        var files = sourceFiles.Select(file => new { Path = Relative(file), Bytes = new FileInfo(file).Length, Included = selected.Contains(file), Reason = selected.Contains(file) ? "Runtime root or referenced dependency" : excluded.Contains(file) ? "Excluded source/editor data" : "Not reachable from build roots" }).OrderBy(file => file.Path, StringComparer.Ordinal).ToArray();
        var report = new
        {
            Format = "brutalforge.asset-usage",
            Version = 1,
            SourceRoot = project.AssetRoot,
            SourceBytes = files.Sum(file => file.Bytes),
            IncludedBytes = files.Where(file => file.Included).Sum(file => file.Bytes),
            IncludedFiles = files.Count(file => file.Included),
            ExcludedFiles = files.Count(file => !file.Included),
            Files = files
        };
        AssetDocument.AtomicWrite(output, JsonSerializer.SerializeToUtf8Bytes(report, new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase, WriteIndented = true }));
    }
}
