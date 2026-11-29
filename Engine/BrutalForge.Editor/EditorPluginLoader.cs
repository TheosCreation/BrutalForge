using System.Reflection;
using System.Runtime.Loader;
using BrutalForge.Editor.Contracts;
using BrutalForge.Runtime.Logging;
using BrutalForge.Runtime.Plugins;
using BrutalForge.Runtime.Projects;
using BrutalForge.Runtime.Scenes;

namespace BrutalForge.Editor;

/// <summary>Loads enabled project plugins that expose an editor entry point.</summary>
internal static class EditorPluginLoader
{
    /// <summary>
    /// Loads the editor side of the project's plugins, then of plugins from <paramref name="extraLocks"/> (e.g. the game's
    /// own plugins for its in-game Workshop editor, whose project has none). A plugin id loads once.
    /// </summary>
    internal static void Load(GameProject project, EditorPluginContext context, IEnumerable<string>? extraLocks = null)
    {
        var done = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var locks = new List<string>();
        if (PluginRuntime.LockFile(project.Root) is { } own) locks.Add(own);
        locks.AddRange(extraLocks ?? []);
        foreach (var lockPath in locks.Distinct(StringComparer.OrdinalIgnoreCase))
            Load(lockPath, context, done);
    }

    private static void Load(string lockPath, EditorPluginContext context, HashSet<string> done)
    {
        // The lock sits in <project>/Packages or <player>/Plugins; local plugin builds are found from that root.
        var projectRoot = Path.GetDirectoryName(Path.GetDirectoryName(Path.GetFullPath(lockPath)))!;
        if (!File.Exists(lockPath))
            return;
        PluginLock manifestLock;
        try
        {
            manifestLock = PluginJson.Read<PluginLock>(lockPath);
            if (manifestLock.Version != 1 || manifestLock.Plugins == null)
                return;
        }
        catch (Exception error)
        {
            DebugConsole.Runtime.Warning($"Editor plugins: {error.Message}");
            return;
        }
        foreach (var installed in manifestLock.Plugins.Where(plugin => plugin.Enabled))
        {
            if (!done.Add(installed.Id))
                continue;
            try
            {
                var directory = Path.GetDirectoryName(lockPath)!;
                var root = PluginManager.Inside(Path.Combine(directory, "Installed"), installed.Id, installed.Version);
                var manifest = PluginJson.Read<PluginManifest>(Path.Combine(root, "plugin.json"));
                if (manifest.EntryAssembly.Length == 0 && manifest.EditorAssembly.Length == 0)
                    continue;
                root = PluginRuntime.LocalBuild(projectRoot,manifest,root,manifest.EditorAssembly.Length > 0 ? manifest.EditorAssembly : manifest.EntryAssembly) ?? root;
                var loadContext = new EditorPluginLoadContext(root);
                var assembly = loadContext.LoadFromAssemblyPath(PluginManager.Inside(root, manifest.EditorAssembly.Length > 0 ? manifest.EditorAssembly : manifest.EntryAssembly));
                foreach (var type in assembly.GetTypes().Where(type => !type.IsAbstract && typeof(IEditorPlugin).IsAssignableFrom(type)))
                {
                    var plugin = (IEditorPlugin)Activator.CreateInstance(type)!;
                    plugin.Initialize(context);
                    DebugConsole.Runtime.Info($"Loaded editor plugin: {plugin.Name}");
                }
            }
            catch (Exception error)
            {
                DebugConsole.Runtime.Warning($"Editor plugin {installed.Id}: {error.GetBaseException().Message}");
            }
        }
    }

    private sealed class EditorPluginLoadContext(string root) : AssemblyLoadContext("Editor plugin: " + root)
    {
        protected override Assembly? Load(AssemblyName name)
        {
            // Resolve engine and contract assemblies to the editor's loaded instances to keep type identity.
            foreach (var loaded in AppDomain.CurrentDomain.GetAssemblies())
                if (AssemblyName.ReferenceMatchesDefinition(loaded.GetName(), name))
                    return loaded;
            var path = PluginManager.Inside(root, name.Name + ".dll");
            return File.Exists(path) ? LoadFromAssemblyPath(path) : null;
        }
    }
}
