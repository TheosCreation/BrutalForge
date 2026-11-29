using BrutalForge.Runtime.Assets;
using BrutalForge.Runtime.Documents;

namespace BrutalForge.Runtime.Scenes;

/// <summary>
/// Brings the prefab copies a scene carries (e.g. a scene template's player and island) to their prefabs' current
/// state, so a scene made from saved content does not keep prefab versions from when that content was saved.
/// </summary>
public static class PrefabCopies
{
    /// <summary>
    /// Updates one outermost copy from its prefab entity and records that prefab as the copy's baseline
    /// (<see cref="SceneObjects.PrefabBaseline"/>); true when the copy changed. Registered by the authoring library, which
    /// owns the prefab merge; while it is null, copies are left as saved (the editor updates them when the scene is edited).
    /// </summary>
    public static Func<AssetNode, AssetNode, bool>? Update { get; set; }

    /// <summary>Updates every outermost copy in <paramref name="scene"/> whose prefab is in <paramref name="assets"/>; returns how many changed.</summary>
    public static int UpdateAll(AssetNode scene, GameAssetCatalog assets)
    {
        if (Update is not { } update)
            return 0;
        var prefabs = new Dictionary<string, AssetNode>(StringComparer.OrdinalIgnoreCase);
        var changed = 0;
        void Visit(AssetNode entity)
        {
            if (entity.Property("prefabPath") != null)
                return;
            if ((string?)entity.Property("prefabSource") is { } id && assets.Assets.TryGetValue(id, out var asset) && asset.Type == "Engine.GameObject")
            {
                var path = assets.PathFor(id);
                if (!File.Exists(path))
                    return;
                if (!prefabs.TryGetValue(path, out var prefab))
                    prefabs[path] = prefab = SceneDocument.Load(path).Root;
                if (prefab.DescendantsAndSelf("entity").FirstOrDefault(e => (string?)e.Property("id") == id) is { } source && update(entity, source))
                    changed++;
                return;
            }
            foreach (var child in entity.Children("entity").ToArray())
                Visit(child);
        }
        foreach (var entity in scene.Children("entity").ToArray())
            Visit(entity);
        return changed;
    }

    /// <summary>The game asset catalog that holds <paramref name="path"/> (the nearest folder with an assets.json), or null.</summary>
    public static GameAssetCatalog? CatalogFor(string path)
    {
        var folder = Directory.Exists(path) ? Path.GetFullPath(path) : Path.GetDirectoryName(Path.GetFullPath(path));
        while (folder != null && !File.Exists(Path.Combine(folder, "assets.json")))
            folder = Path.GetDirectoryName(folder);
        return folder == null ? null : new GameAssetCatalog(folder);
    }
}
