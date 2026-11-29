using System.Text.Json;
using BrutalForge.Runtime.Documents;

namespace BrutalForge.Runtime.Projects;

/// <summary>Project Scene.</summary>
/// <remarks>Full reference: <seealso href="file:///C:/Users/Theo/RiderProjects/HelloBrutal/.build/ScriptReference/BrutalForge.Runtime.Projects.ProjectScene.html">Open in Script Reference</seealso>.</remarks>
public sealed record ProjectScene(string Id, string Name, string Path, string Format, bool Enabled);
/// <summary>Game Project.</summary>
/// <remarks>Full reference: <seealso href="file:///C:/Users/Theo/RiderProjects/HelloBrutal/.build/ScriptReference/BrutalForge.Runtime.Projects.GameProject.html">Open in Script Reference</seealso>.</remarks>
public sealed class GameProject
{
    public string FilePath
    {
        get;
    }
    public string Root => Path.GetDirectoryName(FilePath)!;
    public string Name
    {
        get;
    }
    public string PlayerProject
    {
        get;
    }
    public string? BuildRoot
    {
        get;
    }
    public string BuildOutputDirectory(string projectFile, string configuration = "Debug")
        => BuildRoot == null ? Path.Combine(Path.GetDirectoryName(projectFile)!, "bin", configuration, "net10.0")
            : Path.Combine(BuildRoot, "bin", Path.GetFileNameWithoutExtension(projectFile), configuration, "net10.0");
    public string SceneArgument
    {
        get;
    }
    public string? ServerProject { get; }
    public string? PreviewAssembly
    {
        get;
    }
    public string? PreviewType
    {
        get;
    }
    public string? PreviewVersion { get; }
    public string? PreviewFont
    {
        get;
    }
    public string? ModuleAssembly
    {
        get;
    }
    public string? ModuleType
    {
        get;
    }
    public string AssetRoot
    {
        get;
    }
    public string? BaseAssetRoot { get; }
    public ProjectScene[] Scenes
    {
        get; private set;
    }
    private readonly Dictionary<string, string> editorDocuments = new(StringComparer.OrdinalIgnoreCase), previewScenes = new(StringComparer.OrdinalIgnoreCase);
    public string EditorDocumentPath(string path)
    {
        path = Documents.AssetDocument.ResolvePath(path);
        return Documents.AssetDocument.ResolvePath(editorDocuments.GetValueOrDefault(path, path));
    }
    public string PreviewScenePath(string path)
    {
        path = Documents.AssetDocument.ResolvePath(path);
        return Documents.AssetDocument.ResolvePath(previewScenes.GetValueOrDefault(path, path));
    }
    public ProjectScene Startup => Scenes.First(s => s.Enabled);
    public GameProject(string path)
    {
        FilePath = Documents.AssetDocument.ResolvePath(path);
        var xml = ReadDocument(FilePath);
        if (xml.Name != "game-project" || (int?)xml.Property("version") != 1)
            throw new InvalidDataException("Expected a version 1 game-project document.");
        Name = (string?)xml.Property("name") ?? throw new InvalidDataException("Project name is missing.");
        PlayerProject = Resolve((string?)xml.Child("player")?.Property("project") ?? throw new InvalidDataException("Player project is missing."));
        ServerProject = (string?)xml.Child("server")?.Property("project") is { } serverProject ? Resolve(serverProject) : null;
        var buildRoot = (string?)xml.Child("build")?.Property("root");
        BuildRoot = buildRoot == null ? null : Resolve(buildRoot);
        SceneArgument = (string?)xml.Child("player")?.Property("sceneArgument") ?? "--scene";
        AssetRoot = Resolve((string?)xml.Child("assets")?.Property("root") ?? "Assets");
        BaseAssetRoot = (string?)xml.Child("assets")?.Property("baseRoot") is { } baseRoot ? Resolve(baseRoot) : null;
        var moduleAssembly = (string?)xml.Child("runtime")?.Property("assembly");
        ModuleAssembly = moduleAssembly == null ? null : Resolve(moduleAssembly);
        ModuleType = (string?)xml.Child("runtime")?.Property("module");
        PreviewAssembly = (string?)xml.Child("editor")?.Property("previewAssembly");
        if (PreviewAssembly != null)
            PreviewAssembly = Resolve(PreviewAssembly);
        PreviewType = (string?)xml.Child("editor")?.Property("previewType");
        PreviewVersion = (string?)xml.Child("editor")?.Property("previewVersion");
        foreach (var scene in xml.Child("editor")?.Children("scene") ?? [])
        {
            var source = Resolve((string)scene.Property("source")!);
            var document = Resolve((string)scene.Property("document")!);
            editorDocuments[source] = document;
            previewScenes[document] = source;
        }
        var font = (string?)xml.Child("editor")?.Property("previewFont");
        PreviewFont = font == null ? null : Resolve(font);
        Scenes = xml.Child("scenes")?.Children("scene").Select(e => new ProjectScene(
            (string)e.Property("id")!, (string?)e.Property("name") ?? Path.GetFileNameWithoutExtension((string)e.Property("path")!), Resolve((string)e.Property("path")!),
            (string?)e.Property("format") ?? "scene", (bool?)e.Property("enabled") ?? true)).ToArray() ?? [];
        if (Scenes.Length == 0 || !Scenes.Any(s => s.Enabled) || Scenes.Select(s => s.Id).Distinct().Count() != Scenes.Length)
            throw new InvalidDataException("Projects need an enabled startup scene and unique scene IDs.");
    }
    public string Resolve(string path) => Documents.AssetDocument.ResolvePath(Path.Combine(Root, path));
    public void AddScene(string path, string name)
    {
        path = Path.GetFullPath(path);
        if (Scenes.Any(s => string.Equals(s.Path, path, StringComparison.OrdinalIgnoreCase)))
            return;
        var scene = new ProjectScene(Guid.NewGuid().ToString("N"), name, path, "scene", true);
        var xml = ReadDocument(FilePath);
        xml.Child("scenes")!.Add(new AssetNode("scene", new AssetProperty("id", scene.Id), new AssetProperty("name", name), new AssetProperty("path", Path.GetRelativePath(Root, path).Replace('\\', '/')), new AssetProperty("format", "scene"), new AssetProperty("enabled", true)));
        Documents.AssetDocument.Save(FilePath, xml);
        Scenes = [.. Scenes, scene];
    }
    public static string FindProjectFile(string directory)
    {
        var json = Path.Combine(directory, "game.project.json");
        if (File.Exists(json))
            return json;
        var xml = Path.Combine(directory, "game.project.json");
        if (File.Exists(xml))
            return xml;
        throw new FileNotFoundException("game.project.json was not found.", json);
    }
    public static AssetNode ReadDocument(string path)
    {
        var document = Documents.AssetDocument.Read(path);
        BrutalForge.Runtime.Scenes.PrefabRendering.Synchronize(document);
        return document;
    }
}
