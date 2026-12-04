using System.Text.RegularExpressions;
using System.Security;
using System.Xml.Linq;
using BrutalForge.Runtime.Rendering;

// Google Play: google-play-key <game.project.json> <service-account.json> stores the key for this Windows user;
// google-play-version <game.project.json> prints the highest uploaded version code;
// google-play-upload <game.project.json> <bundle.aab> [native-debug-symbols.zip] [--track <name>] releases a bundle
// (track: --track, else ProjectSettings/Android.json "playTrack", else alpha = closed testing).
if (args.Length >= 2 && args[0] is "google-play-key" or "google-play-version" or "google-play-upload")
{
    var projectFile = Path.GetFullPath(args[1]);
    var gameRoot = Path.GetDirectoryName(projectFile)!;
    var game = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(projectFile))!;
    var projectId = game["attributes"]?["id"]?.GetValue<string>() is { Length: > 0 } id ? id : Path.GetFileName(gameRoot);
    var androidPath = Path.Combine(gameRoot, "ProjectSettings", "Android.json");
    var android = File.Exists(androidPath) ? System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(androidPath)) : null;
    if (args[0] == "google-play-key" && args.Length == 3)
    {
        Console.WriteLine($"Saved the Google Play key for {BrutalForge.Editor.GooglePlayPublisher.StoreKey(projectId, args[2])} ({BrutalForge.Editor.GooglePlayPublisher.KeyPath(projectId)}).");
        return;
    }
    var key = BrutalForge.Editor.GooglePlayPublisher.FindKey(projectId)
        ?? throw new InvalidOperationException($"No Google Play service account key: run google-play-key, or set {BrutalForge.Editor.GooglePlayPublisher.KeyVariable}.");
    var package = android?["applicationId"]?.GetValue<string>() is { Length: > 0 } applicationId ? applicationId
        : throw new InvalidOperationException("Set \"applicationId\" in ProjectSettings/Android.json.");
    if (args[0] == "google-play-version")
    {
        Console.WriteLine(await BrutalForge.Editor.GooglePlayPublisher.HighestVersionCode(key, package));
        return;
    }
    var trackIndex = Array.IndexOf(args, "--track");
    var track = trackIndex > 0 && trackIndex + 1 < args.Length ? args[trackIndex + 1] : android?["playTrack"]?.GetValue<string>() is { Length: > 0 } saved ? saved : "alpha";
    var files = args.Skip(2).Where((arg, i) => arg != "--track" && (trackIndex < 0 || i + 2 != trackIndex + 1)).ToArray();
    if (files.Length is < 1 or > 2)
        throw new ArgumentException("usage: google-play-upload <game.project.json> <bundle.aab> [native-debug-symbols.zip] [--track <name>]");
    Console.WriteLine(await BrutalForge.Editor.GooglePlayPublisher.UploadAsync(key, package, track, Path.GetFullPath(files[0]),
        files.Length == 2 ? Path.GetFullPath(files[1]) : null, null, Console.WriteLine));
    return;
}

if (args.Length == 3 && args[0] == "audit-assets")
{
    BrutalForge.Runtime.Documents.AssetPipeline.AuditProject(args[1], args[2]);
    Console.WriteLine($"Asset usage report: {Path.GetFullPath(args[2])}");
    return;
}

if (args.Length >= 4 && args[0] == "compile-shader")
{
    if (!Enum.TryParse<ShaderStage>(args[2], true, out var stage))
        throw new ArgumentException("Shader stage must be Vertex, Fragment, Compute, Geometry, TessellationControl, or TessellationEvaluation.");
    var target = args.Contains("--opengl") ? ShaderTarget.OpenGl : ShaderTarget.Vulkan;
    var binary = SpirvShaderCompiler.CompileFile(args[1], stage, target, args.Contains("--debug"));
    var output = Path.GetFullPath(args[3]);
    Directory.CreateDirectory(Path.GetDirectoryName(output)!);
    File.WriteAllBytes(output, binary);
    Console.WriteLine($"Compiled {stage} for {target}: {output} ({binary.Length} bytes).");
    return;
}

if (args.Length is 3 or 4 && args[0] == "package-plugins")
{
    var count = BrutalForge.Runtime.Plugins.PluginRuntime.Package(Path.GetDirectoryName(Path.GetFullPath(args[1]))!, args[2], args.Length == 4 && args[3].Length > 0 ? args[3] : null);
    Console.WriteLine($"Packaged {count} enabled project plugins.");
    return;
}

if (args.Length is 3 or 4 && args[0] == "android-icons")
{
    // android-icons <game.project.json> <Android Resources folder> [fallback image]: the player icon as launcher icons.
    var project = new BrutalForge.Runtime.Projects.GameProject(Path.GetFullPath(args[1]));
    var settings = BrutalForge.Runtime.Projects.PlayerSettings.Load(project);
    BrutalForge.Runtime.Projects.PlayerSettings.WriteAndroidIcons(project, settings.Icon, args[2], args.Length == 4 ? args[3] : null);
    Console.WriteLine($"Wrote Android launcher icons to {args[2]}.");
    return;
}

if (args.Length == 3 && args[0] == "strip-platform-natives")
{
    // Project references copy every platform's natives beside the player; a published build keeps only its own.
    foreach (var file in Directory.EnumerateFiles(Path.GetFullPath(args[1]), "*", SearchOption.TopDirectoryOnly))
        if (BrutalForge.Runtime.Plugins.PluginRuntime.IsOtherPlatformNative(file, args[2]))
        {
            File.Delete(file);
            Console.WriteLine($"Removed {Path.GetFileName(file)}: native library for another platform than {args[2]}.");
        }
    return;
}

if (args.Length == 4 && args[0] == "arrange-player")
{
    // Unity-style layout: executable at the top, content in <name>_Data, natives in <name>_Data/Plugins/x86_64.
    var data = BrutalForge.Runtime.Projects.PlayerLayout.Arrange(args[1], args[2], args[3]);
    Console.WriteLine($"Arranged player content into {Path.GetFileName(data)}.");
    return;
}

if (args.Length == 3 && args[0] == "package-assets")
{
    var count = BrutalForge.Runtime.Documents.AssetPipeline.PackageProject(args[1], args[2]);
    Console.WriteLine($"Packaged {count} binary assets into a loose content directory; editable JSON remains in the source project.");
    return;
}

if (args.Length == 3 && args[0] == "package-mod")
{
    var count = BrutalForge.Runtime.Documents.AssetPipeline.PackageMod(args[1], args[2]);
    Console.WriteLine($"Packaged mod content with {count} compiled assets.");
    return;
}

if (args.Length >= 2 && args[0] == "migrate-assets")
{
    var result = BrutalForge.Runtime.Documents.AssetPipeline.MigrateProject(args[1], !args.Contains("--dry-run"));
    Console.WriteLine($"JSON migration: {result.Migrated} documents; {result.References} rewritten references; backup: {result.BackupDirectory ?? "dry run / no changes"}.");
    return;
}
if (args.Length >= 2 && args[0] == "cook-assets")
{
    var outputIndex = Array.IndexOf(args, "--output");
    var output = outputIndex >= 0 ? args[outputIndex + 1] : null;
    var count = BrutalForge.Runtime.Documents.AssetPipeline.CookProject(args[1], output);
    Console.WriteLine($"Compiled {count} JSON assets to FlatBuffers ({output ?? "local .cache"}).");
    return;
}

if (args.Length == 2 && args[0] == "upgrade-scene")
{
    var path = Path.GetFullPath(args[1]);
    var scene = BrutalForge.Runtime.Scenes.SceneDocument.Load(path);
    scene.Save(path);
    Console.WriteLine($"Upgraded scene: {path}; {scene.Entities.Count()} objects.");
    return;
}
if (args.Length >= 3 && args[0] == "new-plugin")
{
    // Creates <plugins-folder>/<Area>/<Name> (runtime) and <Area>/<Name>.Editor from Templates/Plugin.
    var pluginName = args[1];
    if (!Regex.IsMatch(pluginName, @"^[A-Za-z_][A-Za-z0-9_]*(\.[A-Za-z_][A-Za-z0-9_]*)*$"))
        throw new ArgumentException("Use a C# namespace as the plugin name, for example BrutalForge.Water.");
    // Each plugin gets its own folder under Plugins/, named without a "BrutalForge." prefix:
    // Plugins/Water/BrutalForge.Water and Plugins/Water/BrutalForge.Water.Editor.
    var pluginFolder = pluginName.StartsWith("BrutalForge.", StringComparison.Ordinal) ? pluginName["BrutalForge.".Length..] : pluginName;
    var pluginsFolder = Path.Combine(Path.GetFullPath(args[2]), pluginFolder);
    var pluginEngineIndex = Array.IndexOf(args, "--engine");
    var pluginEngine = pluginEngineIndex >= 0 && pluginEngineIndex + 1 < args.Length ? Path.GetFullPath(args[pluginEngineIndex + 1]) : FindEngine();
    if (pluginEngine == null || !File.Exists(Path.Combine(pluginEngine, "BrutalForge.Runtime", "BrutalForge.Runtime.csproj")))
        throw new DirectoryNotFoundException("Pass --engine with the BrutalForge Engine folder.");
    var pluginTemplate = Path.Combine(AppContext.BaseDirectory, "Templates", "Plugin");
    if (!Directory.Exists(pluginTemplate)) throw new DirectoryNotFoundException("Plugin template is missing.");
    foreach (var folder in new[] { pluginName, pluginName + ".Editor" })
        if (Directory.Exists(Path.Combine(pluginsFolder, folder))) throw new IOException($"{Path.Combine(pluginsFolder, folder)} already exists.");
    var pluginClass = pluginName[(pluginName.LastIndexOf('.') + 1)..];
    foreach (var source in Directory.EnumerateFiles(pluginTemplate, "*", SearchOption.AllDirectories))
    {
        var relative = Path.GetRelativePath(pluginTemplate, source);
        if (relative.Split(Path.DirectorySeparatorChar).Any(p => p.StartsWith('.'))) continue;
        var target = Path.Combine(pluginsFolder, relative.Replace("PluginFolder", pluginFolder).Replace("PluginClass", pluginClass).Replace("TemplatePlugin", pluginName));
        var targetFolder = Path.GetDirectoryName(target)!;
        Directory.CreateDirectory(targetFolder);
        string Engine(string project) => SecurityElement.Escape(Path.GetRelativePath(targetFolder, Path.Combine(pluginEngine, project)).Replace('\\', '/'))!;
        File.WriteAllText(target, File.ReadAllText(source)
            .Replace("PluginFolder", pluginFolder).Replace("PluginClass", pluginClass).Replace("TemplatePlugin", pluginName)
            .Replace("TEMPLATE_PLUGIN_ID", pluginName.ToLowerInvariant())
            .Replace("ENGINE_RUNTIME_PROJECT", Engine("BrutalForge.Runtime/BrutalForge.Runtime.csproj"))
            .Replace("ENGINE_GENERATORS_PROJECT", Engine("BrutalForge.Generators/BrutalForge.Generators.csproj"))
            .Replace("ENGINE_AUTHORING_PROJECT", Engine("BrutalForge.Authoring/BrutalForge.Authoring.csproj")));
    }
    Console.WriteLine($"Created plugin {pluginName}: {Path.Combine(pluginsFolder, pluginName)}");
    Console.WriteLine(Path.Combine(pluginsFolder, pluginName, pluginName + ".csproj"));
    Console.WriteLine(Path.Combine(pluginsFolder, pluginName + ".Editor", pluginName + ".Editor.csproj"));
    return;
}
if (args.Length < 3 || args[0] != "new")
{
    Console.WriteLine("BrutalForge new <ProjectName> <destination> [--engine <engine-folder>]");
    Console.WriteLine("BrutalForge new-plugin <PluginName> <plugins-folder> [--engine <engine-folder>]");
    return;
}
var name = args[1];
if (!Regex.IsMatch(name, @"^[A-Za-z_][A-Za-z0-9_]*$")) throw new ArgumentException("Use a C# identifier as the project name.");
var destination = Path.GetFullPath(args[2]);
if (Directory.Exists(destination) && Directory.EnumerateFileSystemEntries(destination).Any()) throw new IOException("Destination must be empty.");
var index = Array.IndexOf(args, "--engine");
string? engine = index >= 0 && index + 1 < args.Length ? Path.GetFullPath(args[index + 1]) : null;
var sdk = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "Sdk"));
var useSdk = engine == null && File.Exists(Path.Combine(sdk, "Runtime.props"));
if (!useSdk)
{
    engine ??= FindEngine();
    if (engine == null || !File.Exists(Path.Combine(engine, "BrutalForge.Runtime", "BrutalForge.Runtime.csproj")))
        throw new DirectoryNotFoundException("Pass --engine with the BrutalForge Engine folder.");
}
var template = Path.Combine(AppContext.BaseDirectory, "Templates", "EmptyGame");
if (!Directory.Exists(template)) throw new DirectoryNotFoundException("Game templates are missing.");
foreach (var source in Directory.EnumerateFiles(template, "*", SearchOption.AllDirectories))
{
    var relative = Path.GetRelativePath(template, source);
    if (relative.Split(Path.DirectorySeparatorChar).Any(p => p.StartsWith('.') && p != ".gitignore" && p != ".gitattributes"))
        continue;
    var target = Path.Combine(destination, relative.Replace("TemplateGame", name));
    Directory.CreateDirectory(Path.GetDirectoryName(target)!);
    if (useSdk)
    {
        var text = File.ReadAllText(source).Replace("TemplateGame", name);
        if (Path.GetExtension(target) == ".csproj")
            text = UseBinarySdk(text, sdk, target);
        File.WriteAllText(target, text);
        continue;
    }
    var runtime = Path.GetRelativePath(Path.GetDirectoryName(target)!, Path.Combine(engine!, "BrutalForge.Runtime", "BrutalForge.Runtime.csproj"));
    var generators = Path.GetRelativePath(Path.GetDirectoryName(target)!, Path.Combine(engine!, "BrutalForge.Generators", "BrutalForge.Generators.csproj"));
    var editor = Path.GetRelativePath(Path.GetDirectoryName(target)!, Path.Combine(engine!, "BrutalForge.Editor", "BrutalForge.Editor.csproj"));
    var cooking = Path.GetRelativePath(Path.GetDirectoryName(target)!, Path.Combine(engine!, "BrutalForge.AssetCooking.targets"));
    var installedPlugins = Path.GetRelativePath(Path.GetDirectoryName(target)!, Path.Combine(engine!, "BrutalForge.InstalledPlugins.targets"));
    var contents = File.ReadAllText(source).Replace("TemplateGame", name).Replace("ENGINE_RUNTIME_PROJECT", SecurityElement.Escape(runtime)).Replace("ENGINE_GENERATORS_PROJECT", SecurityElement.Escape(generators)).Replace("ENGINE_EDITOR_PROJECT", SecurityElement.Escape(editor)).Replace("ENGINE_ASSET_COOKING_TARGETS", SecurityElement.Escape(cooking)).Replace("ENGINE_INSTALLED_PLUGINS_TARGETS", SecurityElement.Escape(installedPlugins));
    File.WriteAllText(target, contents);
}
Console.WriteLine($"Created {name}: {destination}");
Console.WriteLine($"Standalone: dotnet run --project \"{Path.Combine(destination, "Player", name + ".Player.csproj")}\"");
Console.WriteLine($"Editor: dotnet run --project \"{Path.Combine(destination, "Editor", name + ".Editor.csproj")}\"");

static string UseBinarySdk(string text, string sdk, string target)
{
    var project = XElement.Parse(text);
    var references = project.Descendants("ProjectReference")
        .Where(node => ((string?)node.Attribute("Include"))?.StartsWith("ENGINE_", StringComparison.Ordinal) == true)
        .ToArray();
    var editor = references.Any(node => (string?)node.Attribute("Include") == "ENGINE_EDITOR_PROJECT");
    var generator = references.Any(node => (string?)node.Attribute("Include") == "ENGINE_GENERATORS_PROJECT");
    var cooking = project.Elements("Import").Any(node => (string?)node.Attribute("Project") == "ENGINE_ASSET_COOKING_TARGETS");
    foreach (var reference in references)
        reference.Remove();
    foreach (var import in project.Elements("Import").Where(node => ((string?)node.Attribute("Project"))?.Contains("ENGINE_", StringComparison.Ordinal) == true).ToArray())
        import.Remove();
    if (generator)
        project.Add(new XElement("PropertyGroup", new XElement("BrutalForgeGenerateSchema", "true")));
    project.Add(SdkImport(editor ? "Editor.props" : "Runtime.props"));
    if (cooking)
        project.Add(SdkImport("BrutalForge.AssetCooking.targets"));
    return project.ToString();

    XElement SdkImport(string file) => new("Import", new XAttribute("Project",
        Path.GetRelativePath(Path.GetDirectoryName(target)!, Path.Combine(sdk, file))));
}

// The engine folder that contains this CLI's source, found by walking up from the build output.
static string? FindEngine()
{
    for (var d = new DirectoryInfo(AppContext.BaseDirectory); d != null; d = d.Parent)
        if (File.Exists(Path.Combine(d.FullName, "Engine", "BrutalForge.Runtime", "BrutalForge.Runtime.csproj"))) return Path.Combine(d.FullName, "Engine");
    return null;
}
