using System.Collections.Concurrent;
using System.IO;
using System.Xml;

namespace BrutalForge.Editor;

internal sealed class CodeFileWatcher : IDisposable
{
    private readonly List<FileSystemWatcher> watchers = [];
    private readonly ConcurrentQueue<Exception> errors = [];
    private long version, lastChangeTicks;
    public long Version => Interlocked.Read(ref version);
    public DateTime LastChangeUtc => new(Interlocked.Read(ref lastChangeTicks), DateTimeKind.Utc);

    public CodeFileWatcher(string projectPath)
    {
        foreach (var directory in ProjectDirectories(projectPath))
        {
            if (!Directory.Exists(directory))
                continue;
            try
            {
                var watcher = new FileSystemWatcher(directory, "*.cs")
                {
                    IncludeSubdirectories = true,
                    NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.CreationTime,
                    InternalBufferSize = 64 * 1024
                };
                watcher.Changed += Changed;
                watcher.Created += Changed;
                watcher.Deleted += Changed;
                watcher.Renamed += Renamed;
                watcher.Error += (_, eventArgs) => errors.Enqueue(eventArgs.GetException());
                watcher.EnableRaisingEvents = true;
                watchers.Add(watcher);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException) { errors.Enqueue(error); }
        }
    }

    public bool TryDequeueError(out Exception error) => errors.TryDequeue(out error!);

    private static IEnumerable<string> ProjectDirectories(string projectPath)
    {
        var pending = new Queue<string>();
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        pending.Enqueue(Path.GetFullPath(projectPath));
        while (pending.TryDequeue(out var path))
        {
            if (!visited.Add(path))
                continue;
            yield return Path.GetDirectoryName(path)!;
            if (!File.Exists(path))
                continue;
            var document = new XmlDocument { XmlResolver = null };
            try
            {
                document.Load(path);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Xml.XmlException) { throw new InvalidDataException($"Could not inspect project references in '{path}'.", error); }
            foreach (var reference in document.GetElementsByTagName("ProjectReference").Cast<XmlElement>().Select(element => element.GetAttribute("Include")))
            {
                if (string.IsNullOrWhiteSpace(reference) || reference.Contains("$(", StringComparison.Ordinal))
                    continue;
                var target = Path.GetFullPath(reference, Path.GetDirectoryName(path)!);
                if (File.Exists(target))
                    pending.Enqueue(target);
            }
        }
    }

    private void Changed(object sender, FileSystemEventArgs eventArgs) => MarkChanged((FileSystemWatcher)sender, eventArgs.FullPath);
    private void Renamed(object sender, RenamedEventArgs eventArgs)
    {
        var watcher = (FileSystemWatcher)sender;
        MarkChanged(watcher, eventArgs.FullPath);
        MarkChanged(watcher, eventArgs.OldFullPath);
    }
    private void MarkChanged(FileSystemWatcher watcher, string path)
    {
        // A game can live under an extracted release in .build. Only ignore output folders inside the watched project.
        if (!path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase) || IsGenerated(Path.GetRelativePath(watcher.Path, path)))
            return;
        Interlocked.Exchange(ref lastChangeTicks, DateTime.UtcNow.Ticks);
        Interlocked.Increment(ref version);
    }
    private static bool IsGenerated(string path) => path.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar).Any(part => part.Equals("bin", StringComparison.OrdinalIgnoreCase) || part.Equals("obj", StringComparison.OrdinalIgnoreCase) || part.Equals(".build", StringComparison.OrdinalIgnoreCase) || part.Equals("artifacts", StringComparison.OrdinalIgnoreCase) || part.Equals(".git", StringComparison.OrdinalIgnoreCase));
    public void Dispose()
    {
        foreach (var watcher in watchers)
            watcher.Dispose();
        watchers.Clear();
    }
}
