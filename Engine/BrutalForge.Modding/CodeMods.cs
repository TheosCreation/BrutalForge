using System.Reflection;
using System.Runtime.Loader;
using System.Text.Json;
using Brutal.Logging;
using BrutalForge.Runtime.Scenes;
using Microsoft.Extensions.DependencyInjection;

namespace BrutalForge.Modding;

/// <summary>Local code mods loaded by an opted-in game. Mod assemblies stay loaded for the life of the process.</summary>
public sealed class CodeMods
{
    private static readonly LogCategory Log = LogCategory.Make("CodeMods");
    private readonly List<(string Id, ICodeMod Entry)> mods = [];

    /// <summary>Loads the immediate mod folders in ordinal name order. Only call with a trusted local code directory.</summary>
    public static CodeMods Load(string root)
    {
        var result = new CodeMods();
        if (!Directory.Exists(root))
            return result;
        foreach (var directory in Directory.GetDirectories(Path.GetFullPath(root)).Order(StringComparer.Ordinal))
        {
            var id = Path.GetFileName(directory);
            var manifestPath = Path.Combine(directory, "code-mod.json");
            if (id.StartsWith('.') || !File.Exists(manifestPath))
                continue;
            try
            {
                var entry = LoadEntry(directory, manifestPath);
                result.mods.Add((id, entry));
                Log.Info($"Loaded code mod: {id}");
            }
            catch (Exception error)
            {
                Log.Warning($"Code mod {id}: {error.GetBaseException().Message}");
            }
        }
        return result;
    }

    private static ICodeMod LoadEntry(string directory, string manifestPath)
    {
        using var manifest = JsonDocument.Parse(File.ReadAllBytes(manifestPath));
        var root = manifest.RootElement;
        if (root.GetProperty("format"u8).GetString() != "brutalforge.code-mod" || root.GetProperty("version"u8).GetInt32() != 1)
            throw new InvalidDataException("Unsupported code mod manifest format or version.");
        var file = root.GetProperty("assembly"u8).GetString();
        if (string.IsNullOrWhiteSpace(file) || file.IndexOfAny(['/', '\\', ':']) >= 0
            || !file.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("The entry assembly must be a DLL filename in the mod folder.");
        var path = Path.Combine(directory, file);
        var assembly = new ModLoadContext(path).LoadFromAssemblyPath(path);
        var type = assembly.GetType(root.GetProperty("entryType"u8).GetString() ?? "", throwOnError: true)!;
        if (type.Assembly != assembly || type.IsAbstract || !typeof(ICodeMod).IsAssignableFrom(type))
            throw new InvalidDataException("The entry type must implement ICodeMod in the mod assembly.");
        System.Runtime.CompilerServices.RuntimeHelpers.RunModuleConstructor(assembly.ManifestModule.ModuleHandle);
        return (ICodeMod)Activator.CreateInstance(type)!;
    }

    /// <summary>Runs mod component registration after the game's own registrations.</summary>
    public void RegisterComponents(ComponentRegistry components) => Apply(mod => mod.RegisterComponents(components));

    /// <summary>Runs mod service registration when the host builds a scene container.</summary>
    public void ConfigureScene(IServiceCollection services) => Apply(mod => mod.ConfigureScene(services));

    /// <summary>Runs mod service registration after the game's session configuration.</summary>
    public void ConfigureSession(IServiceCollection services) => Apply(mod => mod.ConfigureSession(services));

    /// <summary>Notifies mods that a scene is running.</summary>
    public void SceneStarted(SceneWorld world) => Apply(mod => mod.SceneStarted(world));

    private void Apply(Action<ICodeMod> configure)
    {
        foreach (var (id, entry) in mods)
        {
            try { configure(entry); }
            catch (Exception error)
            {
                throw new InvalidOperationException($"Code mod {id} failed in a host callback.", error);
            }
        }
    }

    private sealed class ModLoadContext(string entryPath) : AssemblyLoadContext(Path.GetFileNameWithoutExtension(entryPath))
    {
        private readonly AssemblyDependencyResolver resolver = new(entryPath);
        private readonly string directory = Path.GetDirectoryName(entryPath)!;

        protected override Assembly? Load(AssemblyName name)
        {
            // Share host types, even if the mod packaged a second copy of a game or engine DLL.
            try { return Default.LoadFromAssemblyName(name); }
            catch (FileNotFoundException) { }
            var path = resolver.ResolveAssemblyToPath(name) ?? Path.Combine(directory, name.Name + ".dll");
            return File.Exists(path) ? LoadFromAssemblyPath(path) : null;
        }

        protected override IntPtr LoadUnmanagedDll(string name)
            => resolver.ResolveUnmanagedDllToPath(name) is { } path ? LoadUnmanagedDllFromPath(path) : IntPtr.Zero;
    }
}
