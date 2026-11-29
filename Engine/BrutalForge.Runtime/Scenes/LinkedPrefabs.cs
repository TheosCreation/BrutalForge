using BrutalForge.Runtime.Documents;
using BrutalForge.Runtime.Assets;
using BrutalForge.Runtime.Projects;
using Brutal.Numerics;

namespace BrutalForge.Runtime.Scenes;

// Expanded instances remain editable in ordinary scene documents. Explicit
// asset-relative links refresh their source while retaining instance identities.
/// <summary>Linked Prefabs.</summary>
/// <remarks>Full reference: <seealso href="file:///C:/Users/Theo/RiderProjects/HelloBrutal/.build/ScriptReference/BrutalForge.Runtime.Scenes.LinkedPrefabs.html">Open in Script Reference</seealso>.</remarks>
public static class LinkedPrefabs
{
    private static string? AssetRoot(string path)
    {
        for (var directory = new DirectoryInfo(Path.GetDirectoryName(Path.GetFullPath(path))!); directory != null; directory = directory.Parent)
            if (File.Exists(GameAssetCatalog.CatalogFilePath(directory.FullName)))
                return directory.FullName;
        return null;
    }
    public static void Refresh(AssetNode document, string path, GameAssetCatalog? assets = null)
    {
        var root = AssetRoot(path);
        if (root == null)
            return; // Isolated play snapshots already contain their expanded instances.
        var visiting = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { Path.GetFullPath(path) };
        void Expand(AssetNode parent, string localRoot)
        {
            var links = parent.Descendants("entity").Where(e => e.Property("prefabPath") != null
                && !e.Ancestors("entity").TakeWhile(a => a != parent).Any(a => a.Property("prefabPath") != null)).ToArray();
            foreach (var instance in links)
            {
                var relative = (string)instance.Property("prefabPath")!;
                var localPath = Path.GetFullPath(Path.Combine(localRoot, relative));
                if (!localPath.StartsWith(localRoot.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("Prefab links must stay inside the asset folder.");
                var sourcePath = File.Exists(AssetDocument.ResolvePath(localPath)) ? AssetDocument.ResolvePath(localPath) : assets?.ResolvePrefabPath(relative) ?? localPath;
                if (!visiting.Add(sourcePath) || visiting.Count > 64)
                    throw new InvalidDataException("Circular prefab link: " + sourcePath);
                try
                {
                    var source = new SceneDocument(GameProject.ReadDocument(sourcePath)).Root;
                    if (source.Name != "prefab")
                        throw new InvalidDataException("Linked source must be a prefab: " + sourcePath);
                    var replacement = new AssetNode(source.Child("entity") ?? throw new InvalidDataException("Linked prefab has no root: " + sourcePath));
                    Expand(replacement, AssetRoot(sourcePath) ?? localRoot);
                    foreach (var transform in replacement.DescendantsAndSelf("entity").Select(e => e.Child("transform")).Where(t => t != null && t.Property("world") == null))
                        transform!.SetProperty("native", true);
                    var identities = instance.DescendantsAndSelf().Where(e => e.Property("id") != null && e.Property("prefabSource") != null)
                        .GroupBy(e => (string)e.Property("prefabSource")!).ToDictionary(g => g.Key, g => (string)g.First().Property("id")!);
                    var instanceId = (string)instance.Property("id")!;
                    var remap = new Dictionary<string, string>();
                    foreach (var node in replacement.DescendantsAndSelf().Where(e => e.Property("id") != null))
                    {
                        var id = (string)node.Property("id")!;
                        var sourceId = (string?)node.Property("prefabSource") ?? id;
                        var mapped = node == replacement ? instanceId : identities.GetValueOrDefault(sourceId) ?? instanceId + "::" + id;
                        remap[id] = mapped;
                        node.SetProperty("id", mapped);
                        node.SetProperty("prefabSource", sourceId);
                    }
                    foreach (var reference in replacement.DescendantsAndSelf().Properties("ref"))
                        if (remap.TryGetValue(reference.Value, out var mapped))
                            reference.Value = mapped;
                    foreach (var nestedDefaults in replacement.Descendants("prefab-defaults"))
                    {
                        var original = AssetNode.Parse(nestedDefaults.Value);
                        foreach (var attribute in original.DescendantsAndSelf().Properties().Where(a => a.Name is "id" or "ref"))
                            if (remap.TryGetValue(attribute.Value, out var mapped))
                                attribute.Value = mapped;
                        nestedDefaults.Value = original.ToJson();
                    }
                    foreach (var attribute in instance.Properties().Where(a => a.Name is "id" or "name" or "active" or "prefabSource" or "prefabPath" or "authored" or "uiGroup"))
                        replacement.SetProperty(attribute.Name, attribute.Value);
                    var defaults = new AssetNode(replacement);
                    defaults.Descendants("prefab-defaults").Remove();
                    if (instance.Child("prefab-defaults") is { } baseline)
                        ApplyOverrides(instance, AssetNode.Parse(baseline.Value), replacement);
                    if (instance.Child("transform") is { } placement)
                    {
                        // Baked worlds in the source are relative to the prefab's own origin; move them to the placement.
                        if (BakedWorld(replacement) is { } sourceWorld && BakedWorld(instance) is { } placedWorld
                            && float4x4.Invert(sourceWorld, out var inverse))
                            Rebase(replacement, inverse * placedWorld);
                        replacement.Child("transform")?.ReplaceWith(new AssetNode(placement));
                    }
                    replacement.Children("prefab-defaults").Remove();
                    replacement.Add(new AssetNode("prefab-defaults", defaults.ToJson()));
                    instance.ReplaceWith(replacement);
                }
                finally { visiting.Remove(sourcePath); }
            }
        }
        Expand(document, root);
    }
    private static float4x4? BakedWorld(AssetNode entity)
    {
        var transform = entity.Child("transform");
        if (transform == null)
            return null;
        return (string?)transform.Property("world") is { } world && (bool?)transform.Property("native") != true
            ? GameAssetCatalog.Matrix(world)
            : SceneDocument.World(entity);
    }
    private static void Rebase(AssetNode root, float4x4 delta)
    {
        foreach (var entity in root.DescendantsAndSelf("entity"))
        {
            // The root transform is replaced by the placement; descendants and all geometry follow it.
            var nodes = entity.Children().Where(n => n.Name is "render" or "spriteRender" or "collider"
                || (n.Name == "transform" && entity != root));
            foreach (var node in nodes)
            {
                if ((string?)node.Property("world") is not { } text)
                    continue;
                var m = GameAssetCatalog.Matrix(text) * delta;
                node.SetProperty("world", string.Join(' ', new[] { m.M11, m.M12, m.M13, m.M14, m.M21, m.M22, m.M23, m.M24,
                    m.M31, m.M32, m.M33, m.M34, m.M41, m.M42, m.M43, m.M44 }.Select(v => v.ToString("R", System.Globalization.CultureInfo.InvariantCulture))));
            }
        }
    }
    private static void ApplyOverrides(AssetNode instance, AssetNode baseline, AssetNode updated)
    {
        foreach (var name in instance.Properties().Concat(baseline.Properties()).Select(a => a.Name).Distinct()
                    .Where(n => n is not ("id" or "prefabSource" or "prefabPath" or "world" or "activeInHierarchy")))
        {
            var before = (string?)baseline.Property(name);
            var value = (string?)instance.Property(name);
            if (value != before)
                updated.SetProperty(name, value);
        }
        if (!instance.HasChildren && !baseline.HasChildren)
        {
            if (instance.Value != baseline.Value)
                updated.Value = instance.Value;
            return;
        }
        AssetNode? Match(AssetNode parent, AssetNode child)
        {
            var candidates = parent.Children(child.Name).ToArray();
            if (child.Property("id") is { } id)
                return candidates.FirstOrDefault(e => (string?)e.Property("id") == id.Value);
            if (child.Property("name") is { } name)
                return candidates.FirstOrDefault(e => (string?)e.Property("name") == name.Value);
            var index = child.SiblingsBefore(child.Name).Count();
            return candidates.ElementAtOrDefault(index);
        }
        foreach (var original in baseline.Children().Where(e => e.Name != "prefab-defaults"))
        {
            var current = Match(instance, original);
            var next = Match(updated, original);
            if (current == null)
                next?.Remove();
            else if (next != null)
                ApplyOverrides(current, original, next);
        }
        foreach (var added in instance.Children().Where(e => e.Name != "prefab-defaults" && Match(baseline, e) == null))
            if (Match(updated, added) == null)
                updated.Add(new AssetNode(added));
    }
    public static long DependencyStamp(AssetNode document, string path)
    {
        var root = AssetRoot(path);
        if (root == null)
            return 0;
        long stamp = 0;
        foreach (var link in document.Descendants("entity").Properties("prefabPath").Select(a => a.Value).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase))
            stamp = unchecked(stamp * 397 ^ File.GetLastWriteTimeUtc(Path.Combine(root, link)).Ticks);
        return stamp;
    }
}
