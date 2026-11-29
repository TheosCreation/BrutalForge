using System.Security.Cryptography;
using System.Text;
using BrutalForge.Runtime.Documents;
using BrutalForge.Editor.Contracts;
using BrutalForge.Runtime.Assets;
using BrutalForge.Runtime.Projects;

namespace BrutalForge.Editor;

internal sealed class ThumbnailDiskCache(GameProject project, GameAssetCatalog? catalog)
{
    internal sealed record Dependency(string Path, long Stamp, long Length)
    {
        internal bool Current
        {
            get
            {
                var file = new FileInfo(Path);
                return Length < 0 ? !file.Exists : file.Exists && file.LastWriteTimeUtc.Ticks == Stamp && file.Length == Length;
            }
        }
    }
    private string CachePath(string path, string type, string? id)
    {
        var key = path + "\n" + type + "\n" + id + "\n" + typeof(GameProject).Assembly.ManifestModule.ModuleVersionId + "\n" +
            project.PreviewVersion + "\n" + (project.PreviewAssembly is { } assembly ? File.GetLastWriteTimeUtc(assembly).Ticks : 0);
        return Path.Combine(project.AssetRoot, ".editor", "thumbnails-v1", Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key))) + ".bin");
    }
    internal (AssetPreviewImage Image, Dependency[] Dependencies)? Read(string path, string type, string? id)
    {
        try
        {
            using var reader = new BinaryReader(File.OpenRead(CachePath(path, type, id)));
            if (reader.ReadInt32() != 0x31485442)
                return null;
            var count = reader.ReadInt32();
            if (count < 1 || count > 10000)
                return null;
            var dependencies = new Dependency[count];
            for (var i = 0; i < count; i++)
            {
                dependencies[i] = new(reader.ReadString(), reader.ReadInt64(), reader.ReadInt64());
                if (!dependencies[i].Current)
                    return null;
            }
            var width = reader.ReadInt32();
            var height = reader.ReadInt32();
            var flip = reader.ReadBoolean();
            if (width < 1 || height < 1 || width > 128 || height > 128)
                return null;
            var pixels = reader.ReadBytes(width * height * 4);
            if (pixels.Length != width * height * 4)
                return null;
            return (new(width, height, pixels, flip), dependencies);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or FormatException) { return null; }
    }
    internal Dependency[] Dependencies(string path)
    {
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var pending = new Queue<string>();
        var result = new List<Dependency>();
        pending.Enqueue(path);
        var catalogPath = GameAssetCatalog.CatalogFilePath(project.AssetRoot);
        if (File.Exists(catalogPath))
        {
            var file = new FileInfo(catalogPath);
            visited.Add(catalogPath);
            result.Add(new(catalogPath, file.LastWriteTimeUtc.Ticks, file.Length));
        }
        while (pending.TryDequeue(out var next))
        {
            next = Path.GetFullPath(next);
            if (!visited.Add(next))
                continue;
            var file = new FileInfo(next);
            if (!file.Exists)
            {
                result.Add(new(next, 0, -1));
                continue;
            }
            result.Add(new(next, file.LastWriteTimeUtc.Ticks, file.Length));
            if (!BrutalForge.Runtime.Documents.AssetDocument.IsSource(next))
                continue;
            var xml = GameProject.ReadDocument(next);
            foreach (var value in xml.DescendantsAndSelf().Properties().Select(a => a.Value))
            {
                if (catalog?.Assets.TryGetValue(value, out var asset) == true)
                {
                    pending.Enqueue(catalog.PathFor(asset.Id));
                    continue;
                }
                if (value.Length > 512 || value.IndexOfAny(['\0', '\r', '\n', '"', '<', '>', '|']) >= 0 || Path.IsPathRooted(value))
                    continue;
                if (!value.Contains('.') || value.Contains(":", StringComparison.Ordinal))
                    continue;
                var relative = Path.GetFullPath(value, project.AssetRoot);
                if (File.Exists(relative))
                    pending.Enqueue(relative);
                else
                {
                    relative = Path.GetFullPath(value, Path.GetDirectoryName(next)!);
                    if (File.Exists(relative))
                        pending.Enqueue(relative);
                }
            }
        }
        return result.ToArray();
    }
    internal void Write(string path, string type, string? id, AssetPreviewImage image, Dependency[] dependencies)
    {
        if (dependencies.Any(d => !d.Current))
            return;
        var target = CachePath(path, type, id);
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        var temporary = target + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var writer = new BinaryWriter(File.Create(temporary)))
            {
                writer.Write(0x31485442);
                writer.Write(dependencies.Length);
                foreach (var dependency in dependencies)
                {
                    writer.Write(dependency.Path);
                    writer.Write(dependency.Stamp);
                    writer.Write(dependency.Length);
                }
                writer.Write(image.Width);
                writer.Write(image.Height);
                writer.Write(image.FlipY);
                writer.Write(image.Pixels);
            }
            File.Move(temporary, target, true);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }
}
