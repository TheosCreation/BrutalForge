using System.Text;
using System.Text.Json;
using BrutalForge.Runtime.Documents;
using BrutalForge.Runtime.Projects;

namespace BrutalForge.Runtime.Documents;

/// <summary>Asset Pipeline.</summary>
/// <remarks>Full reference: <seealso href="file:///C:/Users/Theo/RiderProjects/HelloBrutal/.build/ScriptReference/BrutalForge.Runtime.Documents.AssetPipeline.html">Open in Script Reference</seealso>.</remarks>
public static class AssetPipeline
{
    /// <summary>Migration Result.</summary>
    /// <remarks>Full reference: <seealso href="file:///C:/Users/Theo/RiderProjects/HelloBrutal/.build/ScriptReference/BrutalForge.Runtime.Documents.MigrationResult.html">Open in Script Reference</seealso>.</remarks>
    public sealed record MigrationResult(int Migrated, int References, string? BackupDirectory);
    private sealed record ContentFile(string Path, long Size, string Sha256);
    private sealed record ContentManifest(string Format, int Version, ContentFile[] Files);
    private static readonly JsonSerializerOptions ContentJsonOptions = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase, WriteIndented = true };
    public static bool Equivalent(AssetNode a, AssetNode b)
    {
        if (a.Name != b.Name || !a.Properties().OrderBy(n => n.Name.ToString(), StringComparer.Ordinal).Select(n => (n.Name, n.Value)).SequenceEqual(b.Properties().OrderBy(n => n.Name.ToString(), StringComparer.Ordinal).Select(n => (n.Name, n.Value))))
            return false;
        var left = a.Children().ToArray();
        var right = b.Children().ToArray();
        if (left.Length != right.Length)
            return false;
        if (left.Length == 0)
            return a.Value == b.Value;
        return left.Select((node, i) => Equivalent(node, right[i])).All(equal => equal);
    }
    public static MigrationResult MigrateProject(string projectFile, bool apply = true)
    {
        var project = new GameProject(projectFile);
        if (!project.AssetRoot.StartsWith(project.Root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("The asset root must stay inside the project for migration.");
        var paths = Directory.EnumerateFiles(project.Root, "*.json", SearchOption.AllDirectories)
            .Where(p => !Hidden(project.Root, p)).Select(Path.GetFullPath).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        var targets = paths.ToDictionary(p => p, p => Path.ChangeExtension(p, ".json"), StringComparer.OrdinalIgnoreCase);
        foreach (var destination in targets.Values)
        if (File.Exists(destination))
            throw new IOException("Both legacy and JSON sources exist; resolve before migrating: " + destination);
        var jsonPaths = Directory.EnumerateFiles(project.Root, "*.json", SearchOption.AllDirectories)
            .Where(p => !Hidden(project.Root, p)).Select(Path.GetFullPath).ToArray();
        var backup = Path.Combine(project.Root, ".cache", "migrations", DateTime.UtcNow.ToString("yyyyMMdd-HHmmss") + "-" + Guid.NewGuid().ToString("N")[..8]);
        var outputs = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var rewritten = 0;
        void Stage(string path, byte[] bytes)
        {
            if (!apply)
                return;
            var staged = Path.Combine(backup, "staged", Path.GetRelativePath(project.Root, path));
            AssetDocument.AtomicWrite(staged, bytes);
            outputs[path] = staged;
        }
        foreach (var path in paths.Concat(jsonPaths).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var isLegacy = targets.ContainsKey(path);
            byte[]? sourceBytes = null;
            if (!isLegacy)
            {
                sourceBytes = File.ReadAllBytes(path);
                if (!AssetDocument.IsNativeJson(sourceBytes))
                    continue;
            }
            var xml = AssetDocument.Read(path);
            var changed = false;
            foreach (var attribute in xml.DescendantsAndSelf().Properties())
            {
                var value = attribute.Value;
                if (!value.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
                    continue;
                foreach (var basis in new[] { Path.GetDirectoryName(path)!, project.AssetRoot, project.Root })
                {
                    string candidate;
                    try
                    {
                        candidate = Path.GetFullPath(Path.Combine(basis, value.Replace('/', Path.DirectorySeparatorChar)));
                    }
                    catch (ArgumentException) { continue; }
                    if (!targets.ContainsKey(candidate))
                        continue;
                    attribute.Value = value[..^4] + ".json";
                    changed = true;
                    break;
                }
            }
            if (isLegacy)
            {
                var target = targets[path];
                var bytes = AssetDocument.Serialize(xml);
                var reconstructed = AssetDocument.ParseJson(bytes);
                if (!Equivalent(xml, reconstructed))
                    throw new InvalidDataException("Migration changed document data: " + path);
                if (!bytes.AsSpan().SequenceEqual(AssetDocument.Serialize(reconstructed)))
                    throw new InvalidDataException("Non-deterministic JSON serialization: " + path);
                Stage(target, bytes);
            }
            else if (changed)
            {
                var bytes = AssetDocument.Serialize(xml, sourceBytes);
                var reconstructed = AssetDocument.ParseJson(bytes);
                if (!Equivalent(xml, reconstructed))
                    throw new InvalidDataException("Reference rewrite changed document data: " + path);
                Stage(path, bytes);
                rewritten++;
            }
        }
        if (!apply || outputs.Count == 0)
            return new(targets.Count, rewritten, null);
        Directory.CreateDirectory(backup);
        var originals = targets.Keys.Concat(outputs.Keys.Where(File.Exists)).Distinct(StringComparer.OrdinalIgnoreCase).ToDictionary(p => p, p => Path.Combine(backup, "original", Path.GetRelativePath(project.Root, p)), StringComparer.OrdinalIgnoreCase);
        foreach (var (path, saved) in originals)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(saved)!);
            File.Copy(path, saved);
        }
        AssetDocument.AtomicWrite(Path.Combine(backup, "migration.json"), JsonSerializer.SerializeToUtf8Bytes(targets, new JsonSerializerOptions { WriteIndented = true }));
        try
        {
            foreach (var (path, staged) in outputs)
                AssetDocument.AtomicWrite(path, File.ReadAllBytes(staged));
            foreach (var (legacy, json) in targets)
            {
                var expected = AssetDocument.ParseJson(File.ReadAllBytes(outputs[json]));
                var loaded = AssetDocument.Read(json);
                if (!Equivalent(expected, loaded))
                    throw new InvalidDataException("Installed JSON validation failed: " + json);
            }
            foreach (var legacy in targets.Keys)
                File.Delete(legacy);
        }
        catch
        {
            foreach (var (path, saved) in originals)
                File.Copy(saved, path, true);
            foreach (var target in targets.Values)
            if (File.Exists(target))
                File.Delete(target);
            throw;
        }
        return new(targets.Count, rewritten, backup);
    }
    private static bool Hidden(string root, string path) => Path.GetRelativePath(root, path).Split(Path.DirectorySeparatorChar).Any(p => p.StartsWith('.') || p is "bin" or "obj");
    public static int CookProject(string projectFile, string? output = null)
    {
        var project = new GameProject(projectFile);
        var count = 0;
        foreach (var source in Directory.EnumerateFiles(project.AssetRoot, "*.json", SearchOption.AllDirectories).Where(p => !Hidden(project.AssetRoot, p)))
        {
            var bytes = File.ReadAllBytes(source);
            if (!AssetDocument.IsNativeJson(bytes))
                continue;
            var xml = AssetDocument.ParseJson(bytes);
            var hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes));
            var destination = output == null ? AssetDocument.CachePath(source) : Path.Combine(Path.GetFullPath(output), Path.GetRelativePath(project.AssetRoot, source) + ".bfbin");
            AssetDocument.AtomicWrite(destination, AssetDocument.Compile(xml, hash));
            count++;
        }
        return count;
    }
    public static int PackageProject(string projectFile, string outputRoot)
    {
        var project = new GameProject(projectFile);
        outputRoot = Path.GetFullPath(outputRoot);
        if (outputRoot.Equals(project.Root, StringComparison.OrdinalIgnoreCase) || project.Root.StartsWith(outputRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) || outputRoot.Equals(project.AssetRoot, StringComparison.OrdinalIgnoreCase) || outputRoot.StartsWith(project.AssetRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Package output must be separate from authored assets.");
        var relativeAssets = Path.GetRelativePath(project.Root, project.AssetRoot);
        if (relativeAssets.Split(Path.DirectorySeparatorChar).Contains(".."))
            throw new InvalidDataException("The project asset root must stay inside the project for packaging.");
        var destination = Path.Combine(outputRoot, relativeAssets);
        Directory.CreateDirectory(destination);
        if (ReferencedContent.Create(project) is { } content)
            return PackageReferencedContent(content, project, destination, outputRoot);
        foreach (var source in Directory.EnumerateFiles(project.AssetRoot, "*", SearchOption.AllDirectories).Where(p => !Hidden(project.AssetRoot, p)))
        {
            var published = Path.Combine(destination, Path.GetRelativePath(project.AssetRoot, source));
            Directory.CreateDirectory(Path.GetDirectoryName(published)!);
            if (!Path.GetFullPath(source).Equals(Path.GetFullPath(published), StringComparison.OrdinalIgnoreCase))
                File.Copy(source, published, true);
        }
        var count = CookProject(projectFile, destination);
        // Publish first copies source assets. Remove only JSON with a compiled peer in
        // the package, never from the authored project or an unvalidated directory.
        foreach (var source in Directory.EnumerateFiles(project.AssetRoot, "*.json", SearchOption.AllDirectories).Where(p => !Hidden(project.AssetRoot, p)))
        {
            if (!AssetDocument.IsNativeJson(File.ReadAllBytes(source)))
                continue;
            var published = Path.Combine(destination, Path.GetRelativePath(project.AssetRoot, source));
            if (File.Exists(published + ".bfbin") && File.Exists(published))
                File.Delete(published);
        }
        WriteContentManifest(destination);
        return count;
    }
    public static void AuditProject(string projectFile, string output)
    {
        var project = new GameProject(projectFile);
        var content = ReferencedContent.Create(project) ?? throw new InvalidDataException("The project has no referenced-content build rules.");
        content.WriteReport(Path.GetFullPath(output));
    }
    private sealed record TextureCookEntry(string Path, string Format, long SourceBytes, long CookedBytes, double Psnr, string? Skipped);
    private sealed record AudioCookEntry(string Path, int Channels, int SampleRate, long SourceBytes, long CookedBytes, string? Skipped);
    private static int PackageReferencedContent(ReferencedContent content, GameProject project, string destination, string outputRoot)
    {
        var written = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var count = 0;
        var files = content.Files.Order(StringComparer.Ordinal).ToArray();
        // Albedo-only images become deflated BC1/BC3 DDS with mips, stored under the source path so references and
        // loaders stay unchanged (TextureImage.Decode sniffs the cooked magic). Cooking is independent per file.
        var cooked = new System.Collections.Concurrent.ConcurrentDictionary<string, (BrutalForge.Runtime.Rendering.TextureCooker.Result Result, long SourceBytes)>(StringComparer.OrdinalIgnoreCase);
        if (content.CookTextures)
            Parallel.ForEach(files.Where(content.AlbedoOnly), file =>
            {
                var source = File.ReadAllBytes(file);
                cooked[file] = (BrutalForge.Runtime.Rendering.TextureCooker.Cook(source), source.Length);
            });
        // WAV clips become Ogg Vorbis under the same path (AudioDecoder sniffs the Ogg magic).
        var audio = new System.Collections.Concurrent.ConcurrentDictionary<string, (Audio.AudioCooker.Result Result, long SourceBytes)>(StringComparer.OrdinalIgnoreCase);
        if (content.CookAudio)
            Parallel.ForEach(files.Where(file => file.EndsWith(".wav", StringComparison.OrdinalIgnoreCase)), file =>
            {
                var source = File.ReadAllBytes(file);
                audio[file] = (Audio.AudioCooker.Cook(source), source.Length);
            });
        foreach (var file in files)
        {
            var target = Path.Combine(destination, Path.GetRelativePath(project.AssetRoot, file));
            var packaged = cooked.TryGetValue(file, out var texture) ? texture.Result.Packaged
                : audio.TryGetValue(file, out var clip) ? clip.Result.Packaged : null;
            if (packaged != null)
            {
                AssetDocument.AtomicWrite(target, packaged);
                written.Add(Path.GetFullPath(target));
                continue;
            }
            var bytes = File.ReadAllBytes(file);
            if (file.EndsWith(".json", StringComparison.OrdinalIgnoreCase) && AssetDocument.IsNativeJson(bytes))
            {
                var document = content.Catalogs.Contains(file) ? content.FilterCatalog(file) : AssetDocument.ParseJson(bytes);
                var hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes));
                target += ".bfbin";
                AssetDocument.AtomicWrite(target, AssetDocument.Compile(document, hash));
                count++;
            }
            else
            {
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                File.Copy(file, target, true);
            }
            written.Add(Path.GetFullPath(target));
        }
        // Publish may have copied all source assets before cooking. Remove stale and unreachable
        // package files, with the same separate-output guard as the regular packaging path.
        var boundary = Path.GetFullPath(destination) + Path.DirectorySeparatorChar;
        foreach (var file in Directory.EnumerateFiles(destination, "*", SearchOption.AllDirectories).ToArray())
        {
            var path = Path.GetFullPath(file);
            if (!path.StartsWith(boundary, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Package cleanup escaped its content directory.");
            if (!written.Contains(path))
                File.Delete(path);
        }
        var diagnosticsDirectory = Projects.PlayerLayout.DiagnosticsDirectory(outputRoot);
        Directory.CreateDirectory(diagnosticsDirectory);
        content.WriteReport(Path.Combine(diagnosticsDirectory, "asset-usage-report.json"));
        var textureReport = cooked.OrderBy(pair => pair.Key, StringComparer.Ordinal).Select(pair => new TextureCookEntry(
            Path.GetRelativePath(project.AssetRoot, pair.Key).Replace('\\', '/'), pair.Value.Result.Format, pair.Value.SourceBytes,
            pair.Value.Result.Packaged?.Length ?? pair.Value.SourceBytes, double.IsFinite(pair.Value.Result.Psnr) ? Math.Round(pair.Value.Result.Psnr, 2) : 99, pair.Value.Result.SkipReason)).ToArray();
        AssetDocument.AtomicWrite(Path.Combine(diagnosticsDirectory, "texture-cook-report.json"), JsonSerializer.SerializeToUtf8Bytes(new
        {
            Format = "brutalforge.texture-cook",
            Version = 1,
            Cooked = textureReport.Count(entry => entry.Skipped == null),
            Skipped = textureReport.Count(entry => entry.Skipped != null),
            SourceBytes = textureReport.Sum(entry => entry.SourceBytes),
            PackagedBytes = textureReport.Sum(entry => entry.CookedBytes),
            Textures = textureReport
        }, ContentJsonOptions));
        var audioReport = audio.OrderBy(pair => pair.Key, StringComparer.Ordinal).Select(pair => new AudioCookEntry(
            Path.GetRelativePath(project.AssetRoot, pair.Key).Replace('\\', '/'), pair.Value.Result.Channels, pair.Value.Result.SampleRate,
            pair.Value.SourceBytes, pair.Value.Result.Packaged?.Length ?? pair.Value.SourceBytes, pair.Value.Result.SkipReason)).ToArray();
        AssetDocument.AtomicWrite(Path.Combine(diagnosticsDirectory, "audio-cook-report.json"), JsonSerializer.SerializeToUtf8Bytes(new
        {
            Format = "brutalforge.audio-cook",
            Version = 1,
            Cooked = audioReport.Count(entry => entry.Skipped == null),
            Skipped = audioReport.Count(entry => entry.Skipped != null),
            SourceBytes = audioReport.Sum(entry => entry.SourceBytes),
            PackagedBytes = audioReport.Sum(entry => entry.CookedBytes),
            Clips = audioReport
        }, ContentJsonOptions));
        WriteContentManifest(destination);
        return count;
    }
    public static int PackageMod(string modDirectory, string outputRoot)
    {
        var source = Path.GetFullPath(modDirectory);
        outputRoot = Path.GetFullPath(outputRoot);
        if (!Directory.Exists(source))
            throw new DirectoryNotFoundException("Mod content directory was not found: " + source);
        var manifestPath = Path.Combine(source, "mod.json");
        var manifest = BrutalForge.Runtime.Assets.GameAssetCatalog.ReadModManifest(manifestPath);
        if (!Path.GetFileName(source).Equals(manifest.Id, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("A mod folder must match its manifest ID: " + manifest.Id);
        var destination = Path.Combine(outputRoot, manifest.Id);
        if (destination.Equals(source, StringComparison.OrdinalIgnoreCase) || destination.StartsWith(source + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Mod package output must be separate from its editable source.");
        var sourceCatalog = BrutalForge.Runtime.Assets.GameAssetCatalog.CatalogFilePath(source);
        if (!File.Exists(sourceCatalog))
            throw new InvalidDataException("Mod is missing its assets.json catalog.");
        var sourceAssets = BrutalForge.Runtime.Assets.GameAssetCatalog.ReadDocument(sourceCatalog);
        if (sourceAssets.Name != "assets" || (int?)sourceAssets.Property("version") != 1)
            throw new InvalidDataException("Invalid mod asset catalog.");
        foreach (var asset in sourceAssets.Children("asset"))
        {
            var relative = (string)asset.Property("path")!;
            if (Path.IsPathRooted(relative) || relative.Split('/', '\\').Any(part => part is "." or ".." || part.Length == 0))
                throw new InvalidDataException("Mod asset path must be relative to its content directory: " + relative);
            var assetPath = Path.GetFullPath(Path.Combine(source, relative.Replace('/', Path.DirectorySeparatorChar).Replace('\\', Path.DirectorySeparatorChar)));
            if (!assetPath.StartsWith(source.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) || !File.Exists(assetPath))
                throw new InvalidDataException("Mod asset is missing or leaves its content directory: " + relative);
        }
        if (outputRoot.Equals(source, StringComparison.OrdinalIgnoreCase) || outputRoot.StartsWith(source + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Mod package output must be separate from its editable source.");
        Directory.CreateDirectory(destination);
        foreach (var file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories).Where(p => !Hidden(source, p)))
        {
            var target = Path.Combine(destination, Path.GetRelativePath(source, file));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            if (!Path.GetFullPath(file).Equals(Path.GetFullPath(target), StringComparison.OrdinalIgnoreCase))
                File.Copy(file, target, true);
        }
        var count = CookDirectory(destination);
        foreach (var file in Directory.EnumerateFiles(destination, "*.json", SearchOption.AllDirectories).Where(p => !Hidden(destination, p)))
        {
            if (AssetDocument.IsNativeJson(File.ReadAllBytes(file)) && File.Exists(file + ".bfbin"))
                File.Delete(file);
        }
        WriteContentManifest(destination);
        return count;
    }
    private static int CookDirectory(string root)
    {
        var count = 0;
        foreach (var source in Directory.EnumerateFiles(root, "*.json", SearchOption.AllDirectories).Where(p => !Hidden(root, p)))
        {
            var bytes = File.ReadAllBytes(source);
            if (!AssetDocument.IsNativeJson(bytes))
                continue;
            var xml = AssetDocument.ParseJson(bytes);
            var hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes));
            AssetDocument.AtomicWrite(source + ".bfbin", AssetDocument.Compile(xml, hash));
            count++;
        }
        return count;
    }
    public static void WriteContentManifest(string root)
    {
        var manifestPath = Path.Combine(root, "content.json");
        var files = Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)
            .Where(path => !Hidden(root, path) && !Path.GetFullPath(path).Equals(Path.GetFullPath(manifestPath), StringComparison.OrdinalIgnoreCase))
            .Select(path => (Path: path, Relative: Path.GetRelativePath(root, path).Replace('\\', '/')))
            .OrderBy(file => file.Relative, StringComparer.Ordinal)
            .Select(file =>
            {
                using var stream = File.OpenRead(file.Path);
                return new ContentFile(file.Relative, stream.Length, Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(stream)));
            }).ToArray();
        var bytes = JsonSerializer.SerializeToUtf8Bytes(new ContentManifest("brutalforge.content", 1, files), ContentJsonOptions);
        AssetDocument.AtomicWrite(manifestPath, bytes);
    }
}
