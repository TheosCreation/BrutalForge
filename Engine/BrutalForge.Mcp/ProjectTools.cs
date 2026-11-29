using System.ComponentModel;
using System.Security.Cryptography;
using System.Text.Json;
using BrutalForge.Runtime.Assets;
using BrutalForge.Runtime.Documents;
using BrutalForge.Runtime.Projects;
using BrutalForge.Runtime.Scenes;
using ModelContextProtocol.Server;

namespace BrutalForge.Mcp;

/// <summary>Project-scoped MCP tools. Reads operate on disk; writes require explicit server opt-in and a matching file hash.</summary>
[McpServerToolType]
public sealed class ProjectTools
{
    private readonly GameProject project;
    private readonly bool allowWrites;
    private readonly object gate = new();

    public ProjectTools(string projectPath, bool allowWrites)
    {
        project = new GameProject(Path.GetFullPath(projectPath));
        this.allowWrites = allowWrites;
    }

    [McpServerTool(Name = "project_info", ReadOnly = true), Description("Returns project identity, configured scenes and server capabilities. Operates on saved files, not unsaved editor state.")]
    public string ProjectInfo() => JsonSerializer.Serialize(new
    {
        project.Name, project.FilePath, project.AssetRoot, project.Scenes,
        WritesEnabled = allowWrites, LiveEditorConnected = false
    });

    [McpServerTool(Name = "list_assets", ReadOnly = true), Description("Searches the saved asset catalog by name, ID, path or type. Results are paginated.")]
    public string ListAssets(string search = "", int offset = 0, int limit = 50)
    {
        if (offset < 0 || limit is < 1 or > 200)
        {
            throw new ArgumentOutOfRangeException(nameof(limit), "Offset must be nonnegative; limit must be 1 through 200.");
        }
        var matches = new GameAssetCatalog(project.AssetRoot).Assets.Values
            .Where(asset => $"{asset.Id} {asset.Name} {asset.Path} {asset.Type}".Contains(search, StringComparison.OrdinalIgnoreCase))
            .OrderBy(asset => asset.Id, StringComparer.Ordinal).ToArray();
        return JsonSerializer.Serialize(new { Total = matches.Length, Assets = matches.Skip(offset).Take(limit) });
    }

    [McpServerTool(Name = "inspect_scene", ReadOnly = true), Description("Reads a saved scene or prefab under project assets. Returns SHA256 and a paginated entity/component summary. Pass the hash back for edits.")]
    public string InspectScene(string path, int offset = 0, int limit = 100)
    {
        if (offset < 0 || limit is < 1 or > 500)
        {
            throw new ArgumentOutOfRangeException(nameof(limit));
        }
        lock (gate)
        {
            var fullPath = Resolve(path);
            var bytes = File.ReadAllBytes(fullPath);
            var scene = new SceneDocument(AssetNode.Parse(System.Text.Encoding.UTF8.GetString(bytes)));
            var entities = scene.Entities.ToArray();
            return JsonSerializer.Serialize(new
            {
                Path = fullPath, Sha256 = Convert.ToHexString(SHA256.HashData(bytes)), Total = entities.Length,
                Entities = entities.Skip(offset).Take(limit).Select(entity => new
                {
                    Id = (string?)entity.Property("id"), Name = (string?)entity.Property("name"),
                    Parent = (string?)entity.Parent?.Property("id"),
                    Components = entity.Children("component").Select(component => new
                    {
                        Id = (string?)component.Property("id"), Type = (string?)component.Property("type")
                    })
                })
            });
        }
    }

    [McpServerTool(Name = "inspect_entity", ReadOnly = true), Description("Returns the saved document node for an entity, including component values. Does not execute gameplay or resolve external assets.")]
    public string InspectEntity(string path, string entityId)
    {
        lock (gate)
        {
            var scene = new SceneDocument(AssetDocument.Read(Resolve(path)));
            return Entity(scene, entityId).ToJson();
        }
    }

    [McpServerTool(Name = "component_template", ReadOnly = true), Description("Returns built-in component defaults and C# type. Leave type empty to list supported engine components.")]
    public string ComponentTemplate(string type = "")
    {
        if (type.Length == 0)
        {
            return JsonSerializer.Serialize(BuiltinComponents.All.Select(item => new { item.Type, Class = item.Class.FullName }));
        }
        return (BuiltinComponents.All.FirstOrDefault(item => item.Type == type)
            ?? throw new ArgumentException("Unknown built-in component type.")).CreateTemplate().ToJson();
    }

    [McpServerTool(Name = "rename_entity", Destructive = true), Description("Renames a saved scene/prefab entity. Requires --allow-writes and expectedSha256 from inspect_scene. Writes a backup first. Close the document in editor first; this does not participate in editor undo.")]
    public string RenameEntity(string path, string entityId, string name, string expectedSha256)
    {
        if (!allowWrites)
        {
            throw new InvalidOperationException("Server is read-only. Restart with --allow-writes to enable saved-file edits.");
        }
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        lock (gate)
        {
            var fullPath = Resolve(path);
            var bytes = File.ReadAllBytes(fullPath);
            if (!Convert.ToHexString(SHA256.HashData(bytes)).Equals(expectedSha256, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException("File changed. Inspect the scene again before editing.");
            }
            var scene = new SceneDocument(AssetNode.Parse(System.Text.Encoding.UTF8.GetString(bytes)));
            Entity(scene, entityId).SetProperty("name", name);
            var backupFolder = Path.Combine(project.Root, ".build", "McpBackups");
            Directory.CreateDirectory(backupFolder);
            var backup = Path.Combine(backupFolder, Guid.NewGuid().ToString("N") + ".json");
            File.WriteAllBytes(backup, bytes);
            scene.Save(fullPath);
            return JsonSerializer.Serialize(new { Path = fullPath, Backup = backup, Sha256 = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(fullPath))) });
        }
    }

    private static AssetNode Entity(SceneDocument scene, string id) => scene.Entities.SingleOrDefault(entity => (string?)entity.Property("id") == id)
        ?? throw new ArgumentException("Entity ID was not found.");

    private string Resolve(string path)
    {
        var root = Path.GetFullPath(project.AssetRoot);
        var fullPath = Path.GetFullPath(Path.IsPathRooted(path) ? path : Path.Combine(root, path));
        if (!fullPath.StartsWith(root + Path.DirectorySeparatorChar, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal)
            || !fullPath.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException("Expected a JSON document within this project's asset directory.");
        }
        // Resolve no links: project-scoped tools must not escape through junctions or symbolic links.
        for (var entry = new FileInfo(fullPath) as FileSystemInfo; entry != null; entry = entry is FileInfo file ? file.Directory : ((DirectoryInfo)entry).Parent)
        {
            if ((entry.Attributes & FileAttributes.ReparsePoint) != 0)
            {
                throw new ArgumentException("Linked paths are not supported by project tools.");
            }
        }
        return fullPath;
    }
}
