using System.Reflection;
using System.Runtime.Loader;
using BrutalForge.Runtime.Logging;

namespace BrutalForge.Runtime.Plugins;

/// <summary>Plugin Runtime.</summary>
/// <remarks>Full reference: <seealso href="https://deviousdevs.co.nz/brutalforge/reference/BrutalForge.Runtime.Plugins.PluginRuntime.html">Open in Script Reference</seealso>.</remarks>
public static class PluginRuntime
{
    private static readonly HashSet<string> loaded = new(StringComparer.OrdinalIgnoreCase);
    private static readonly List<AssemblyLoadContext> contexts = [];
    private static readonly List<string> lockFiles = [];
    /// <summary>Plugin lock files this process loaded runtime plugins from (a project's Packages, or a player's staged Plugins).</summary>
    public static IReadOnlyList<string> LockFiles { get { lock (loaded) return lockFiles.ToArray(); } }
    /// <summary>The plugin lock for a project root: its Packages lock, else a built player's staged Plugins lock.</summary>
    public static string? LockFile(string projectRoot)
    {
        var path = new PluginManager(projectRoot).LockPath;
        if (File.Exists(path)) return path;
        path = Path.Combine(projectRoot, "Plugins", "packages.lock.json");
        return File.Exists(path) ? path : null;
    }
    public static void Load(string projectRoot)
    {
        var manager = new PluginManager(projectRoot);
        var lockPath = manager.LockPath;
        if (!File.Exists(lockPath))
            lockPath = Path.Combine(projectRoot, "Plugins", "packages.lock.json");
        if (!File.Exists(lockPath))
            return;
        PluginLock manifestLock;
        try
        {
            manifestLock = PluginJson.Read<PluginLock>(lockPath);
            if (manifestLock.Version != 1 || manifestLock.Plugins == null)
                throw new InvalidDataException("Unsupported plugin lock file.");
        }
        catch (Exception error)
        {
            DebugConsole.Runtime.Warning($"Plugin lock: {error.Message}");
            return;
        }
        lock (loaded)
            if (!lockFiles.Contains(Path.GetFullPath(lockPath), StringComparer.OrdinalIgnoreCase))
                lockFiles.Add(Path.GetFullPath(lockPath));
        var enabled = manifestLock.Plugins.Where(plugin => plugin.Enabled).ToArray();
        foreach (var installed in DependencyOrder(Path.GetDirectoryName(lockPath)!, enabled))
        {
            lock (loaded)
            {
                if (loaded.Contains(installed.Id))
                    continue;
                try
                {
                    var directory = Path.GetDirectoryName(lockPath)!;
                    var root = PluginManager.Inside(Path.Combine(directory, "Installed"), installed.Id, installed.Version);
                    var manifest = PluginJson.Read<PluginManifest>(Path.Combine(root, "plugin.json"));
                    if (manifest.Id != installed.Id || manifest.Version != installed.Version)
                        throw new InvalidDataException("Installed plugin does not match its lock entry.");
                    // An Android-only plugin (built against the Android SDK, e.g. Google Play Games) cannot load on desktop;
                    // the editor still uses its editor assembly and settings. Skip it before the platform check so desktop
                    // players and editors do not warn about it.
                    if (manifest.Platforms.Length > 0 && !OperatingSystem.IsAndroid()
                        && manifest.Platforms.All(platform => platform.StartsWith("android-", StringComparison.OrdinalIgnoreCase)))
                    {
                        loaded.Add(installed.Id);
                        continue;
                    }
                    PluginManager.Validate(manifest);
                    var scope = "";
                    if (manifest.EntryAssembly.Length > 0 && manifest.EntryType.Length > 0)
                    {
                        root = LocalBuild(projectRoot, manifest, root) ?? root;
                        var context = new PluginLoadContext(root);
                        var entryName = Path.GetFileNameWithoutExtension(manifest.EntryAssembly);
                        var assembly = AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault(a => a.GetName().Name == entryName)
                            ?? ReferencedByApplication(entryName)
                            ?? context.LoadUnlocked(PluginManager.Inside(root, manifest.EntryAssembly));
                        if (assembly.GetType(manifest.EntryType) is not { } type || Activator.CreateInstance(type) is not IEnginePlugin plugin)
                            throw new InvalidDataException("Invalid plugin entry type.");
                        scope = AssemblyLoadContext.GetLoadContext(assembly) == AssemblyLoadContext.Default ? " (shared with application)" : " (isolated)";
                        plugin.Initialize(new(root));
                        contexts.Add(context);
                    }
                    loaded.Add(installed.Id);
                    DebugConsole.Runtime.Info($"Loaded plugin: {manifest.Name} {manifest.Version}{scope}");
                }
                catch (Exception error) { DebugConsole.Runtime.Warning($"Plugin {installed.Id}: {error.GetBaseException().Message}"); }
            }
        }
    }
    /// <summary>
    /// Orders enabled plugins so each loads after the plugins its manifest lists in <see cref="PluginManifest.Dependencies"/>,
    /// warning about dependencies that are not installed and enabled. Lock order is kept otherwise.
    /// </summary>
    private static IEnumerable<InstalledPlugin> DependencyOrder(string lockDirectory, InstalledPlugin[] enabled)
    {
        var byId = enabled.ToDictionary(plugin => plugin.Id, StringComparer.OrdinalIgnoreCase);
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var ordered = new List<InstalledPlugin>();
        void Visit(InstalledPlugin plugin)
        {
            if (!visited.Add(plugin.Id))
                return;
            string[] dependencies = [];
            try
            {
                var manifestPath = Path.Combine(PluginManager.Inside(Path.Combine(lockDirectory, "Installed"), plugin.Id, plugin.Version), "plugin.json");
                if (File.Exists(manifestPath))
                    dependencies = PluginJson.Read<PluginManifest>(manifestPath).Dependencies ?? [];
            }
            catch (Exception error) when (error is IOException or InvalidDataException or System.Text.Json.JsonException or UnauthorizedAccessException) { }
            foreach (var dependency in dependencies)
                if (byId.TryGetValue(dependency, out var required))
                    Visit(required);
                else
                    DebugConsole.Runtime.Warning($"Plugin {plugin.Id} needs plugin {dependency}; install and enable it in the Package Manager.");
            ordered.Add(plugin);
        }
        foreach (var plugin in enabled)
            Visit(plugin);
        return ordered;
    }
    /// <summary>
    /// Loads a plugin entry assembly the application itself references (for example one bundled in a single-file player)
    /// into the default context, so game code and the plugin share one copy and its static state. Returns null otherwise.
    /// </summary>
    private static Assembly? ReferencedByApplication(string name)
    {
        try { return AssemblyLoadContext.Default.LoadFromAssemblyName(new AssemblyName(name)); }
        catch (FileNotFoundException) { return null; }
    }

    public static string? LocalBuild(string projectRoot, PluginManifest manifest, string installedRoot, string? assemblyName = null)
    {
        assemblyName ??= manifest.EntryAssembly;
        var configuration = typeof(PluginRuntime).Assembly.GetCustomAttribute<AssemblyConfigurationAttribute>()?.Configuration ?? "Debug";
        for (var directory = new DirectoryInfo(Path.GetFullPath(projectRoot)); directory != null; directory = directory.Parent)
        {
            var sources = Path.Combine(directory.FullName, "Plugins");
            if (!Directory.Exists(sources)) continue;
            foreach (var source in Directory.EnumerateDirectories(sources))
            {
                var path = Path.Combine(source, "plugin.json");
                if (!File.Exists(path)) continue;
                var local = PluginJson.Read<PluginManifest>(path);
                if (local.Id != manifest.Id || local.Version != manifest.Version) continue;
                var binary = Path.Combine(directory.FullName, ".build", "bin", assemblyName == manifest.EntryAssembly ? Path.GetFileName(source) : Path.GetFileNameWithoutExtension(assemblyName), configuration, "net10.0");
                var assembly = Path.Combine(binary, assemblyName);
                var installed = Path.Combine(installedRoot, assemblyName);
                // User-supplied native SDK runtimes may exist only in the installed package (for example FMOD).
                if (!string.IsNullOrWhiteSpace(manifest.RuntimeFile) && !File.Exists(Path.Combine(binary, manifest.RuntimeFile)))
                    continue;
                // An older local configuration can implement an obsolete runtime interface.
                // Prefer the installed package until that local configuration is rebuilt.
                if (File.Exists(assembly) && (!File.Exists(installed) || File.GetLastWriteTimeUtc(assembly) >= File.GetLastWriteTimeUtc(installed))) return binary;
            }
        }
        return null;
    }

    /// <summary>
    /// Copies each enabled plugin's <see cref="PluginManifest.ProjectSettings"/> files into the player's ProjectSettings folder,
    /// without their editor-only <c>publishing</c> section, and removes the files of installed plugins that are not enabled.
    /// </summary>
    private static void StagePluginSettings(string projectRoot, string outputDirectory, PluginManager manager, IReadOnlyCollection<InstalledPlugin> enabled)
    {
        static string[] SettingsOf(PluginManager manager, InstalledPlugin plugin)
        {
            var manifest = PluginJson.Read<PluginManifest>(Path.Combine(manager.InstalledDirectory(plugin), "plugin.json"));
            // Steamworks packages before 1.3.1 do not declare their settings file.
            return manifest.ProjectSettings.Length == 0 && manifest.Id == "brutalforge.steamworks" ? ["steamworks.json"] : manifest.ProjectSettings;
        }
        var target = PluginManager.Inside(Path.GetFullPath(outputDirectory), "ProjectSettings");
        var staged = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var plugin in enabled)
        foreach (var name in SettingsOf(manager, plugin))
        {
            var source = PluginManager.Inside(Path.Combine(projectRoot, "ProjectSettings"), name);
            if (!File.Exists(source)) continue;
            var destination = PluginManager.Inside(target, name);
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            var text = File.ReadAllText(source);
            if (Path.GetExtension(name).Equals(".json", StringComparison.OrdinalIgnoreCase)
                && System.Text.Json.Nodes.JsonNode.Parse(text) is System.Text.Json.Nodes.JsonObject document
                && document.Remove("publishing"))
                text = document.ToJsonString(PluginJson.Options);
            File.WriteAllText(destination, text);
            staged.Add(name);
        }
        foreach (var plugin in manager.Installed.Where(plugin => !enabled.Contains(plugin)))
        foreach (var name in SettingsOf(manager, plugin))
        {
            var stale = PluginManager.Inside(target, name);
            if (!staged.Contains(name) && File.Exists(stale)) File.Delete(stale);
        }
    }

    /// <summary>Lists, one per line relative to the player directory, staged plugin files that also replace the same-named file beside the player.</summary>
    public const string RootVariantsFile = "root-variants.txt";
    public static int Package(string projectRoot, string outputDirectory, string? runtimeIdentifier = null)
    {
        var rootVariants = new List<string>();
        var manager = new PluginManager(projectRoot);
        runtimeIdentifier ??= PluginManager.CurrentRuntimeIdentifier;
        var enabled = manager.Installed.Where(plugin => plugin.Enabled).Where(plugin => {
            var manifest = PluginJson.Read<PluginManifest>(Path.Combine(manager.InstalledDirectory(plugin), "plugin.json"));
            if (manifest.Platforms.Length == 0 || manifest.Platforms.Contains(runtimeIdentifier, StringComparer.OrdinalIgnoreCase)) return true;
            var projectFile = Path.Combine(projectRoot, "game.project.json");
            if (File.Exists(projectFile))
            {
                var settings = Projects.PlayerSettings.Load(new Projects.GameProject(projectFile));
                if ((manifest.AudioBackendId.Length > 0 && manifest.AudioBackendId == settings.AudioBackendId)
                    || (manifest.PhysicsBackend3DId.Length > 0 && manifest.PhysicsBackend3DId == settings.PhysicsBackend3DId)
                    || (manifest.PhysicsBackend2DId.Length > 0 && manifest.PhysicsBackend2DId == settings.PhysicsBackend2DId))
                    throw new InvalidDataException($"Selected backend {manifest.Name} does not support {runtimeIdentifier}. Choose a supported backend in Player Settings.");
            }
            Console.WriteLine($"Skipping {manifest.Name}: no {runtimeIdentifier} runtime is declared.");
            return false;
        }).ToArray();
        foreach (var plugin in enabled)
        {
            var source = manager.InstalledDirectory(plugin);
            var manifest = PluginJson.Read<PluginManifest>(Path.Combine(source, "plugin.json"));
            PluginManager.Validate(manifest, runtimeIdentifier);
            var runtimeFile = manifest.RuntimeFileFor(runtimeIdentifier);
            if (runtimeFile.Length > 0 && !File.Exists(PluginManager.Inside(source, runtimeFile)))
                throw new InvalidDataException($"Missing {runtimeIdentifier} runtime for {plugin.Id}: {runtimeFile}. Add this file from your SDK in Plugin Manager.");
        }
        var output = PluginManager.Inside(Path.GetFullPath(outputDirectory), "Plugins");
        StagePluginSettings(projectRoot, outputDirectory, manager, enabled);
        if (Directory.Exists(output))
            Directory.Delete(output, true);
        // Plugin licenses sit with the engine's under ThirdParty/; only enabled plugins' are staged, so a removed plugin's go too.
        var licenses = PluginManager.Inside(Path.GetFullPath(outputDirectory), "ThirdParty", "Plugins");
        if (Directory.Exists(licenses))
            Directory.Delete(licenses, true);
        if (enabled.Length == 0)
            return 0;
        Directory.CreateDirectory(output);
        foreach (var plugin in enabled)
        {
            var source = manager.InstalledDirectory(plugin);
            var manifest = PluginJson.Read<PluginManifest>(Path.Combine(source, "plugin.json"));
            PluginManager.Validate(manifest, runtimeIdentifier);

            // Overlay the matching local build, including binding and native dependencies.
            var files = Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories)
                .ToDictionary(file => Path.GetRelativePath(source, file), file => file, StringComparer.OrdinalIgnoreCase);
            if (LocalBuild(projectRoot, manifest, source) is { } local)
                foreach (var file in Directory.EnumerateFiles(local, "*.dll"))
                    if (Path.GetFileName(file) != typeof(PluginRuntime).Assembly.GetName().Name + ".dll")
                        files[Path.GetFileName(file)] = file;
            var variants = Path.Combine(source, "runtimes", runtimeIdentifier);
            if (Directory.Exists(variants))
                foreach (var file in Directory.EnumerateFiles(variants, "*", SearchOption.TopDirectoryOnly))
                {
                    files[Path.GetFileName(file)] = file;
                    // A game that references the plugin's project also gets its dependencies beside the player, built
                    // without a runtime identifier, so the Windows copy (e.g. Steamworks.NET.dll, Pack 8 callbacks). The
                    // player loads that copy first and the plugin shares it, so replace it with this platform's variant.
                    var beside = Path.Combine(Path.GetFullPath(outputDirectory), Path.GetFileName(file));
                    if (File.Exists(beside))
                    {
                        File.Copy(file, beside, true);
                        // Incremental builds copy the dependency again without restaging; the build re-applies these.
                        rootVariants.Add(Path.GetRelativePath(Path.GetFullPath(outputDirectory), PluginManager.Inside(output, "Installed", plugin.Id, plugin.Version, Path.GetFileName(file))).Replace('\\', '/'));
                    }
                }
            var runtimeFile = manifest.RuntimeFileFor(runtimeIdentifier);
            foreach (var (relative, file) in files)
            {
                if (relative.StartsWith("runtimes/", StringComparison.OrdinalIgnoreCase) || relative.StartsWith("runtimes\\", StringComparison.OrdinalIgnoreCase)) continue;
                if (manifest.RuntimeFiles.Values.Any(name => name.Equals(Path.GetFileName(relative), StringComparison.OrdinalIgnoreCase)) && Path.GetFileName(relative) != runtimeFile) continue;
                if (IsOtherPlatformNative(file, runtimeIdentifier)) continue;
                var target = IsLicenseFile(relative)
                    ? PluginManager.Inside(licenses, plugin.Id, relative)
                    : PluginManager.Inside(output, "Installed", plugin.Id, plugin.Version, relative);
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                File.Copy(file, target, true);
            }
            var targetManifest = manifest with { RuntimeFile = runtimeFile, Platforms = [runtimeIdentifier] };
            File.WriteAllText(PluginManager.Inside(output, "Installed", plugin.Id, plugin.Version, "plugin.json"), System.Text.Json.JsonSerializer.Serialize(targetManifest, PluginJson.Options));
        }
        File.WriteAllText(Path.Combine(output, "packages.lock.json"), System.Text.Json.JsonSerializer.Serialize(new PluginLock(1, enabled), PluginJson.Options));
        // Staged plugin files that replace a same-named file beside the player (BrutalForgeApplyPluginRootVariants).
        File.WriteAllLines(Path.Combine(output, RootVariantsFile), rootVariants);
        return enabled.Length;
    }

    /// <summary>True for a plugin's license or notice text (manifold.LICENSE.txt, NOTICE.txt, BRUTAL-BOX3D-THIRD-PARTY-NOTICES.txt, COPYING).</summary>
    public static bool IsLicenseFile(string path)
    {
        var name = Path.GetFileName(path);
        var extension = Path.GetExtension(name);
        return (extension.Length == 0 || extension.Equals(".txt", StringComparison.OrdinalIgnoreCase) || extension.Equals(".md", StringComparison.OrdinalIgnoreCase))
            && System.Text.RegularExpressions.Regex.IsMatch(name, "licen[cs]e|notice|copying", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
    }

    /// <summary>
    /// True when the file is a native library for another OS than the target, such as a plugin's Linux .so in a
    /// Windows build or its native Windows DLLs in a Linux build. Managed .dll files are shared and never match.
    /// </summary>
    public static bool IsOtherPlatformNative(string file, string runtimeIdentifier)
    {
        var name = Path.GetFileName(file);
        if (name.EndsWith(".dylib", StringComparison.OrdinalIgnoreCase))
            return !runtimeIdentifier.StartsWith("osx", StringComparison.OrdinalIgnoreCase);
        if (System.Text.RegularExpressions.Regex.IsMatch(name, @"\.so(\.[0-9]+)*$", System.Text.RegularExpressions.RegexOptions.IgnoreCase))
            return !runtimeIdentifier.StartsWith("linux", StringComparison.OrdinalIgnoreCase);
        if (!name.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) || runtimeIdentifier.StartsWith("win", StringComparison.OrdinalIgnoreCase))
            return false;
        using var stream = File.OpenRead(file);
        try
        {
            using var reader = new System.Reflection.PortableExecutable.PEReader(stream);
            return !reader.HasMetadata;
        }
        catch (BadImageFormatException) { return false; }
    }
    private sealed class PluginLoadContext(string root) : AssemblyLoadContext("Plugin: " + root)
    {
        protected override Assembly? Load(AssemblyName name)
        {
            if (name.Name == typeof(IEnginePlugin).Assembly.GetName().Name)
                return typeof(IEnginePlugin).Assembly;
            // An assembly the application or another plugin already loaded is shared, so plugins that build on one another
            // (a transport on the Multiplayer plugin) see one copy of its types and static registries.
            var shared = Default.Assemblies.FirstOrDefault(assembly => AssemblyName.ReferenceMatchesDefinition(assembly.GetName(), name))
                ?? AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault(assembly => !assembly.IsDynamic && AssemblyName.ReferenceMatchesDefinition(assembly.GetName(), name));
            if (shared != null) return shared;
            var path = PluginManager.Inside(root, name.Name + ".dll");
            return File.Exists(path) ? LoadUnlocked(path) : null;
        }
        // Load from memory so local plugin builds can overwrite their output while the editor runs.
        public Assembly LoadUnlocked(string path)
        {
            using var assembly = new MemoryStream(File.ReadAllBytes(path));
            var pdbPath = Path.ChangeExtension(path, ".pdb");
            if (!File.Exists(pdbPath))
                return LoadFromStream(assembly);
            using var symbols = new MemoryStream(File.ReadAllBytes(pdbPath));
            return LoadFromStream(assembly, symbols);
        }
        protected override nint LoadUnmanagedDll(string name)
        {
            var path = PluginManager.Inside(root, Path.GetFileName(name));
            if (File.Exists(path))
                return LoadUnmanagedDllFromPath(path);
            if (OperatingSystem.IsWindows())
                return File.Exists(path + ".dll") ? LoadUnmanagedDllFromPath(path + ".dll") : 0;
            // Plugin assemblies load from memory, so the runtime has no assembly directory to probe: try the platform's
            // native names here (a "box3d" import is libbox3d.so on Linux, libbox3d.dylib on macOS).
            var extension = OperatingSystem.IsMacOS() ? ".dylib" : ".so";
            foreach (var candidate in new[] { "lib" + Path.GetFileName(name) + extension, Path.GetFileName(name) + extension })
            {
                var native = PluginManager.Inside(root, candidate);
                if (File.Exists(native))
                    return LoadUnmanagedDllFromPath(native);
            }
            return 0;
        }
    }
}
