using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace BrutalForge.Runtime.Plugins;

/// <summary>Plugin Manager.</summary>
/// <remarks>Full reference: <seealso href="file:///C:/Users/Theo/RiderProjects/HelloBrutal/.build/ScriptReference/BrutalForge.Runtime.Plugins.PluginManager.html">Open in Script Reference</seealso>.</remarks>
public sealed class PluginManager
{
    private static readonly HttpClient client = new() { Timeout = TimeSpan.FromMinutes(2) };
    private readonly SemaphoreSlim gate = new(1);
    private const long MaximumBytes = 128 * 1024 * 1024;
    public string ProjectRoot
    {
        get;
    }
    public string PackagesRoot => Path.Combine(ProjectRoot, "Packages");
    public string LockPath => Path.Combine(PackagesRoot, "packages.lock.json");
    public string RegistrySettingsPath => Path.Combine(ProjectRoot, "ProjectSettings", "plugin-registries.json");
    public PluginManager(string projectRoot) => ProjectRoot = Path.GetFullPath(projectRoot);
    public IReadOnlyList<InstalledPlugin> Installed => File.Exists(LockPath) ? PluginJson.Read<PluginLock>(LockPath).Plugins : [];
    public string InstalledDirectory(InstalledPlugin plugin) => Inside(Path.Combine(PackagesRoot, "Installed"), plugin.Id, plugin.Version);
    public static string? BundledCatalog()
    {
        var packaged = Path.Combine(EnginePaths.ContentRoot, "PluginRegistry", "catalog.json");
        if (File.Exists(packaged))
            return packaged;
        foreach (var start in new[] { Environment.CurrentDirectory, AppContext.BaseDirectory })
            for (var dir = new DirectoryInfo(start); dir != null; dir = dir.Parent)
            {
                var candidate = Path.Combine(dir.FullName, "Engine", "PackageRegistry", "catalog.json");
                if (File.Exists(candidate))
                    return candidate;
            }
        return null;
    }
    public string[] Registries => File.Exists(RegistrySettingsPath) ? PluginJson.Read<string[]>(RegistrySettingsPath) : [];
    public void AddRegistry(string location)
    {
        var uri = Location(location);
        ValidateUri(uri);
        Write(RegistrySettingsPath, Registries.Append(uri.AbsoluteUri).Distinct(StringComparer.Ordinal).ToArray());
    }
    public void RemoveRegistry(string location) => Write(RegistrySettingsPath, Registries.Where(value => value != location).ToArray());
    public async Task<PluginCatalogEntry[]> ReadCatalogAsync(string location, CancellationToken cancellation = default)
    {
        var uri = Location(location);
        var bytes = await Download(uri, cancellation);
        var catalog = JsonSerializer.Deserialize<PluginCatalog>(bytes, PluginJson.Options) ?? throw new InvalidDataException("The plugin catalog is empty.");
        if (catalog.Version != 1)
            throw new InvalidDataException("Unsupported plugin catalog version.");
        return catalog.Plugins.Select(entry =>
        {
            Validate(entry with
            {
                Platforms = []
            });
            return entry with
            {
                DownloadUrl = entry.DownloadUrl.Length == 0 ? "" : new Uri(uri, entry.DownloadUrl).AbsoluteUri
            };
        }).ToArray();
    }
    public async Task InstallAsync(PluginCatalogEntry entry, CancellationToken cancellation = default)
    {
        Validate(entry);
        if (entry.Builtin)
            throw new InvalidOperationException("Built-in plugins are already included.");
        if (!Regex.IsMatch(entry.Sha256, "^[a-fA-F0-9]{64}$"))
            throw new InvalidDataException("The registry must provide a SHA-256 checksum.");
        await gate.WaitAsync(cancellation);
        string? stage = null;
        try
        {
            if (Installed.Any(plugin => plugin.Id == entry.Id))
                throw new InvalidOperationException("Remove the installed version before installing a different version.");
            var bytes = await Download(Location(entry.DownloadUrl), cancellation);
            if (!Convert.ToHexString(SHA256.HashData(bytes)).Equals(entry.Sha256, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Plugin checksum does not match the registry.");
            stage = Inside(Path.Combine(PackagesRoot, "Installed"), ".staging-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(stage);
            using (var archive = new ZipArchive(new MemoryStream(bytes, false)))
            {
                long expanded = 0;
                var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var file in archive.Entries)
                {
                    cancellation.ThrowIfCancellationRequested();
                    expanded += file.Length;
                    if (expanded > MaximumBytes || archive.Entries.Count > 4096)
                        throw new InvalidDataException("Plugin archive is too large.");
                    var name = file.FullName.Replace('\\', '/');
                    if (name.Split('/').Any(part => part is ".." or ".") || name.Contains(':') || name.StartsWith('/') || (file.ExternalAttributes >> 16 & 0xF000) == 0xA000)
                        throw new InvalidDataException("Unsafe plugin archive path.");
                    if (!seen.Add(name))
                        throw new InvalidDataException("Duplicate plugin archive path.");
                    var target = Inside(stage, name);
                    if (name.EndsWith('/'))
                    {
                        Directory.CreateDirectory(target);
                        continue;
                    }
                    Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                    await using var output = File.Create(target);
                    await using var input = file.Open();
                    await input.CopyToAsync(output, cancellation);
                }
            }
            var manifest = PluginJson.Read<PluginManifest>(Path.Combine(stage, "plugin.json"));
            Validate(manifest);
            if (manifest.Id != entry.Id || manifest.Version != entry.Version || manifest.ApiVersion != entry.ApiVersion)
                throw new InvalidDataException("Plugin manifest does not match the registry entry.");
            if (manifest.EntryAssembly.Length > 0 && !File.Exists(Inside(stage, manifest.EntryAssembly)))
                throw new InvalidDataException("Plugin entry assembly is missing.");
            if (manifest.EditorAssembly.Length > 0 && !File.Exists(Inside(stage, manifest.EditorAssembly)))
                throw new InvalidDataException("Plugin editor assembly is missing.");
            var ready = manifest.RuntimeFile.Length == 0 || File.Exists(Inside(stage, manifest.RuntimeFile));
            var installed = new InstalledPlugin(entry.Id, entry.Version, entry.Sha256, ready);
            var destination = InstalledDirectory(installed);
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            if (Directory.Exists(destination))
                throw new IOException("Plugin directory already exists.");
            Directory.Move(stage, destination);
            stage = null;
            try
            {
                SaveLock(Installed.Append(installed));
            }
            catch { Directory.Delete(destination, true); throw; }
        }
        finally
        {
            if (stage != null && Directory.Exists(stage))
                Directory.Delete(stage, true);
            gate.Release();
        }
    }
    public async Task InstallFileAsync(string path, CancellationToken cancellation = default)
    {
        using var archive = ZipFile.OpenRead(path);
        var manifest = archive.GetEntry("plugin.json") ?? throw new InvalidDataException("Package has no plugin.json.");
        using var reader = new StreamReader(manifest.Open());
        var entry = JsonSerializer.Deserialize<PluginCatalogEntry>(await reader.ReadToEndAsync(cancellation), PluginJson.Options) ?? throw new InvalidDataException("Invalid plugin manifest.");
        await InstallAsync(entry with
        {
            DownloadUrl = new Uri(Path.GetFullPath(path)).AbsoluteUri,
            Sha256 = Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(path, cancellation)))
        }, cancellation);
    }
    public void SetEnabled(string id, bool enabled)
    {
        var selected = Installed.Single(plugin => plugin.Id == id);
        var root = InstalledDirectory(selected);
        var manifest = PluginJson.Read<PluginManifest>(Path.Combine(root, "plugin.json"));
        if (enabled && manifest.RuntimeFile.Length > 0 && !File.Exists(Inside(root, manifest.RuntimeFile)))
            throw new InvalidOperationException("Add " + manifest.RuntimeFile + " before enabling this plugin.");
        SaveLock(Installed.Select(plugin => plugin.Id == id ? plugin with { Enabled = enabled } : plugin));
    }
    public void Remove(string id)
    {
        var plugin = Installed.SingleOrDefault(plugin => plugin.Id == id) ?? throw new InvalidOperationException("Plugin is not installed.");
        var path = InstalledDirectory(plugin);
        if (Directory.Exists(path))
            Directory.Delete(path, true);
        SaveLock(Installed.Where(value => value.Id != id));
    }
    public void AddRuntime(string id, string source)
    {
        var installed = Installed.Single(plugin => plugin.Id == id);
        var root = InstalledDirectory(installed);
        var manifest = PluginJson.Read<PluginManifest>(Path.Combine(root, "plugin.json"));
        if (manifest.RuntimeFile.Length == 0)
            throw new InvalidOperationException("This plugin does not require an external runtime.");
        var filename = Path.GetFileName(source);
        var allowed = new[] { manifest.RuntimeFile }.Concat(manifest.RuntimeFiles.Values);
        if (!allowed.Contains(filename, StringComparer.OrdinalIgnoreCase))
            throw new InvalidDataException("Choose a native runtime named in the plugin manifest from your SDK.");
        File.Copy(source, Inside(root, filename), true);
        SetEnabled(id, true);
    }
    private void SaveLock(IEnumerable<InstalledPlugin> plugins) => Write(LockPath, new PluginLock(1, plugins.OrderBy(plugin => plugin.Id, StringComparer.Ordinal).ToArray()));
    private static void Write<T>(string path, T value)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var pending = path + ".pending-" + Guid.NewGuid().ToString("N");
        try
        {
            File.WriteAllText(pending, JsonSerializer.Serialize(value, PluginJson.Options) + "\n");
            File.Move(pending, path, true);
        }
        finally { if (File.Exists(pending)) File.Delete(pending); }
    }
    internal static string Inside(string root, params string[] segments)
    {
        var directory = Path.GetFullPath(root);
        var target = Path.GetFullPath(Path.Combine(new[] { directory }.Concat(segments).ToArray()));
        if (!target.StartsWith(directory + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Plugin path escapes its package directory.");
        return target;
    }
    private static Uri Location(string location) => Uri.TryCreate(location, UriKind.Absolute, out var uri) ? uri : new Uri(Path.GetFullPath(location));
    private static void ValidateUri(Uri uri)
    {
        if (!uri.IsFile && uri.Scheme != Uri.UriSchemeHttps)
            throw new InvalidDataException("Plugin registries and downloads must use HTTPS or a local file.");
    }
    private static async Task<byte[]> Download(Uri uri, CancellationToken cancellation)
    {
        ValidateUri(uri);
        if (uri.IsFile)
        {
            if (new FileInfo(uri.LocalPath).Length > MaximumBytes)
                throw new InvalidDataException("Plugin download is too large.");
            return await File.ReadAllBytesAsync(uri.LocalPath, cancellation);
        }
        using var response = await client.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, cancellation);
        response.EnsureSuccessStatusCode();
        ValidateUri(response.RequestMessage!.RequestUri!);
        if (response.Content.Headers.ContentLength > MaximumBytes)
            throw new InvalidDataException("Plugin download is too large.");
        await using var input = await response.Content.ReadAsStreamAsync(cancellation);
        using var result = new MemoryStream();
        var buffer = new byte[65536];
        int read;
        while ((read = await input.ReadAsync(buffer, cancellation)) > 0)
        {
            if (result.Length + read > MaximumBytes)
                throw new InvalidDataException("Plugin download is too large.");
            result.Write(buffer, 0, read);
        }
        return result.ToArray();
    }
    internal static void Validate(PluginManifest manifest, string? runtimeIdentifier = null)
    {
        if (!Regex.IsMatch(manifest.Id, "^[a-z0-9][a-z0-9.-]{1,79}$") || !Version.TryParse(manifest.Version, out _) || manifest.ApiVersion != 1)
            throw new InvalidDataException("Invalid plugin id/version or incompatible engine plugin API.");
        var rid = runtimeIdentifier ?? System.Runtime.InteropServices.RuntimeInformation.RuntimeIdentifier;
        if (manifest.Platforms.Length > 0 && !manifest.Platforms.Contains(rid, StringComparer.OrdinalIgnoreCase))
            throw new InvalidDataException("Plugin does not support " + rid + ".");
        foreach (var file in new[] { manifest.EntryAssembly, manifest.EditorAssembly, manifest.RuntimeFile }.Concat(manifest.RuntimeFiles.Values))
        if (file.Length > 0 && (file != Path.GetFileName(file) || file.Contains(':')))
            throw new InvalidDataException("Plugin entry and runtime files must be simple filenames.");
    }
}
