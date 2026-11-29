using System.Text.RegularExpressions;
using System.Security;
using BrutalForge.Runtime.Rendering;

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
if (args.Length < 3 || args[0] != "new") { Console.WriteLine("BrutalForge new <ProjectName> <destination> [--engine <engine-folder>]"); return; }
var name = args[1];
if (!Regex.IsMatch(name, @"^[A-Za-z_][A-Za-z0-9_]*$")) throw new ArgumentException("Use a C# identifier as the project name.");
var destination = Path.GetFullPath(args[2]);
if (Directory.Exists(destination) && Directory.EnumerateFileSystemEntries(destination).Any()) throw new IOException("Destination must be empty.");
var index = Array.IndexOf(args, "--engine");
string? engine = index >= 0 && index + 1 < args.Length ? Path.GetFullPath(args[index + 1]) : null;
if (engine == null) for (var d = new DirectoryInfo(AppContext.BaseDirectory); d != null; d = d.Parent) if (File.Exists(Path.Combine(d.FullName, "Engine", "BrutalForge.Runtime", "BrutalForge.Runtime.csproj"))) { engine = Path.Combine(d.FullName, "Engine"); break; }
if (engine == null || !File.Exists(Path.Combine(engine, "BrutalForge.Runtime", "BrutalForge.Runtime.csproj"))) throw new DirectoryNotFoundException("Pass --engine with the BrutalForge Engine folder.");
var template = Path.Combine(AppContext.BaseDirectory, "Templates", "EmptyGame");
if (!Directory.Exists(template)) throw new DirectoryNotFoundException("Game templates are missing.");
foreach (var source in Directory.EnumerateFiles(template, "*", SearchOption.AllDirectories))
{
    var relative = Path.GetRelativePath(template, source);
    if (relative.Split(Path.DirectorySeparatorChar).Any(p => p.StartsWith('.') && p != ".gitignore" && p != ".gitattributes"))
        continue;
    var target = Path.Combine(destination, relative.Replace("TemplateGame", name));
    Directory.CreateDirectory(Path.GetDirectoryName(target)!);
    var runtime = Path.GetRelativePath(Path.GetDirectoryName(target)!, Path.Combine(engine, "BrutalForge.Runtime", "BrutalForge.Runtime.csproj"));
    var editor = Path.GetRelativePath(Path.GetDirectoryName(target)!, Path.Combine(engine, "BrutalForge.Editor", "BrutalForge.Editor.csproj"));
    var cooking = Path.GetRelativePath(Path.GetDirectoryName(target)!, Path.Combine(engine, "BrutalForge.AssetCooking.targets"));
    var contents = File.ReadAllText(source).Replace("TemplateGame", name).Replace("ENGINE_RUNTIME_PROJECT", SecurityElement.Escape(runtime)).Replace("ENGINE_EDITOR_PROJECT", SecurityElement.Escape(editor)).Replace("ENGINE_ASSET_COOKING_TARGETS", SecurityElement.Escape(cooking));
    File.WriteAllText(target, contents);
}
Console.WriteLine($"Created {name}: {destination}");
Console.WriteLine($"Standalone: dotnet run --project \"{Path.Combine(destination, "Player", name + ".Player.csproj")}\"");
Console.WriteLine($"Editor: dotnet run --project \"{Path.Combine(destination, "Editor", name + ".Editor.csproj")}\"");
