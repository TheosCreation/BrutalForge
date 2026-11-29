using BrutalForge.Runtime.Documents;
using BrutalForge.Runtime.Projects;
using BrutalForge.Runtime.Scenes;
using System.Reflection;
using System.Runtime.Loader;

namespace BrutalForge.Editor;

internal static class ProjectComponents
{
    private static Assembly? catalogAssembly;
    internal static Type? ResolveType(string name)
    {
        var split = name.IndexOf(':');
        var assembly = catalogAssembly;
        return assembly != null && split > 0 && assembly.GetName().Name == name[..split]
            ? assembly.GetType(name[(split + 1)..], false) : null;
    }
    private static (Assembly Assembly, Dictionary<string, Type> Types)? componentTypes;
    /// <summary>A game component class by its scene type name (full or short C# name), from the loaded game assembly.</summary>
    internal static Type? ResolveComponentType(string name)
    {
        if (catalogAssembly is not { } assembly)
            return null;
        if (componentTypes?.Assembly != assembly)
        {
            var types = new Dictionary<string, Type>(StringComparer.Ordinal);
            Type[] all;
            try { all = assembly.GetTypes(); }
            catch (ReflectionTypeLoadException error) { all = error.Types.Where(type => type != null).ToArray()!; }
            foreach (var type in all.Where(type => !type.IsAbstract && typeof(ISceneBehaviour).IsAssignableFrom(type)))
            {
                types.TryAdd(type.FullName ?? type.Name, type);
                types.TryAdd(type.Name, type);
            }
            componentTypes = (assembly, types);
        }
        return componentTypes.Value.Types.GetValueOrDefault(name);
    }
    private sealed class ComponentCatalogContext(string path, string? gameAssemblyName = null) : AssemblyLoadContext(isCollectible: true)
    {
        private readonly string? gameAssemblyName = gameAssemblyName;
        private readonly AssemblyDependencyResolver resolver = new(path);
        protected override Assembly? Load(AssemblyName name)
        {
            if (gameAssemblyName != null && name.Name == gameAssemblyName)
            {
                var filePath = resolver.ResolveAssemblyToPath(name);
                return filePath == null ? null : LoadFromStream(new MemoryStream(File.ReadAllBytes(filePath)));
            }
            var shared = Default.Assemblies.FirstOrDefault(assembly => assembly.GetName().Name == name.Name);
            if (shared != null)
                return shared;
            var file = resolver.ResolveAssemblyToPath(name);
            return file == null ? null : LoadFromStream(new MemoryStream(File.ReadAllBytes(file)));
        }
    }

    internal static IReadOnlyList<AssetNode> Load(GameProject project, AssetNode current, IGameModule? trustedModule = null)
    {
        var types = EditorComponents.Builtins().Concat(EditorComponents.EngineBehaviours()).ToDictionary(c => (string)c.Property("type")!, StringComparer.Ordinal);

        var paths = project.Scenes.Select(s => s.Path).Concat(Directory.Exists(project.AssetRoot) ? Directory.EnumerateFiles(project.AssetRoot, "*", SearchOption.AllDirectories).Where(BrutalForge.Runtime.Documents.AssetDocument.IsSource).Where(p => !Path.GetRelativePath(project.AssetRoot, p).Split(Path.DirectorySeparatorChar).Any(part => part.StartsWith('.') || part is "bin" or "obj")) : []).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        // Hundreds of MB of documents: read them in parallel (half the cores, so the editor stays responsive), then merge in
        // file order so the first document using a component type still supplies its template.
        var found = new List<AssetNode>?[paths.Length];
        Parallel.For(0, paths.Length, new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount / 2) }, index =>
        {
            var path = paths[index];
            if (!File.Exists(path))
                return;
            var bytes = File.ReadAllBytes(path);
            // Documents without a component node never contain the word; skip parsing them.
            if (!AssetDocument.IsNativeJson(bytes) || bytes.AsSpan().IndexOf("component"u8) < 0)
                return;
            var local = new List<AssetNode>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var component in GameProject.ReadDocument(path).Descendants("component"))
                if (component.Property("type") is { Value.Length: > 0 } kind && seen.Add(kind.Value))
                    local.Add(new AssetNode(component));
            found[index] = local;
        });
        foreach (var templates in found)
            foreach (var template in templates ?? [])
                types.TryAdd((string)template.Property("type")!, template);
        foreach (var component in current.Descendants("component"))
        if (component.Property("type") is { Value.Length: > 0 } type && !types.ContainsKey(type.Value))
            types[type.Value] = new(component);
        var existingCatalog = Path.Combine(project.Root, "ProjectSettings", "Components.json");
        if (File.Exists(existingCatalog))
            foreach (var component in GameProject.ReadDocument(existingCatalog).Children("component"))
                if (component.Property("type") is { } type && component.Property("menu") is { } menu)
                {
                    if (!types.TryGetValue(type.Value, out var template))
                        types[type.Value] = template = new("component", new AssetProperty("type", type.Value));
                    template.SetProperty("menu", menu.Value);
                }
        void ApplyModule(IGameModule module, Assembly assembly)
        {
            catalogAssembly = assembly;
                    var registry = new ComponentRegistry();
                    module.Register(registry);
                    var catalog = new AssetNode("components", new AssetProperty("version", 1));
                    foreach (var type in registry.Types)
                    {
                        if (!types.TryGetValue(type, out var template))
                            types[type] = template = new("component", new AssetProperty("type", type));
                        if (!registry.AuthoredTypes.TryGetValue(type, out var implementation))
                            continue;
                        var generated = ComponentAuthoring.Template(type, implementation);
                        // C# defaults define templates; scene instances never supply defaults.
                        if (template.Property("menu") is { } menu)
                            generated.SetProperty("menu", menu.Value);
                        types[type] = generated;
                        catalog.Add(new AssetNode(generated));
                    }
                    var catalogPath = Path.Combine(project.Root, "ProjectSettings", "Components.json");
                    Directory.CreateDirectory(Path.GetDirectoryName(catalogPath)!);
                    if (!File.Exists(catalogPath) || !AssetNode.DeepEquals(GameProject.ReadDocument(catalogPath), catalog))
                        AssetDocument.Save(catalogPath, catalog);
        }
        if (trustedModule != null) ApplyModule(trustedModule, trustedModule.GetType().Assembly);
        else if (project.ModuleAssembly is { } assemblyPath && File.Exists(assemblyPath) && project.ModuleType is { } moduleType)
        {
            var gameAssemblyName = Path.GetFileNameWithoutExtension(assemblyPath);
            var context = new ComponentCatalogContext(assemblyPath, gameAssemblyName);
            try
            {
                using var stream = new MemoryStream(File.ReadAllBytes(assemblyPath));
                var assembly = context.LoadFromStream(stream);
                catalogAssembly = assembly;
                if (Activator.CreateInstance(assembly.GetType(moduleType, true)!) is IGameModule module)
                {
                    ApplyModule(module, assembly);
                }
            }
            finally { context.Unload(); }
        }
        return types.Values.Where(c => !RendererComponent.IsLegacy((string)c.Property("type")!) && (string?)c.Property("type") != "Engine.Mesh")
            .OrderBy(c => (string)c.Property("type")!, StringComparer.OrdinalIgnoreCase).ToArray();
    }

}
