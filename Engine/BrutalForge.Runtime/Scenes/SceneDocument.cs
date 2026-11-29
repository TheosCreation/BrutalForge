using Brutal.Numerics;
using System.Globalization;
using BrutalForge.Runtime.Documents;
using System.Runtime.CompilerServices;
using BrutalForge.Runtime.Projects;

namespace BrutalForge.Runtime.Scenes;

// Unknown components and properties survive load/edit/save. IDs are stable across renames.
/// <summary>Scene Document.</summary>
/// <remarks>Full reference: <seealso href="file:///C:/Users/Theo/RiderProjects/HelloBrutal/.build/ScriptReference/BrutalForge.Runtime.Scenes.SceneDocument.html">Open in Script Reference</seealso>.</remarks>
public sealed class SceneDocument
{
    private static readonly ConditionalWeakTable<AssetNode, WorldTransforms> worldTransforms = new();
    private sealed class WorldTransforms
    {
        public readonly Dictionary<AssetNode, float4x4> Values = [];
        public WorldTransforms(AssetNode root) => root.Changed += (_, _) => Values.Clear();
    }
    public AssetNode Root
    {
        get;
    }
    public BrutalForge.Runtime.Assets.PrimitiveMaterialLibrary? Materials { get; set; }
    private readonly Dictionary<string, BrutalForge.Runtime.Assets.GameMesh> runtimeMeshes = new(StringComparer.Ordinal);
    /// <summary>Scene-owned procedural meshes. Replace a mesh to update its render instances without disk imports.</summary>
    public IReadOnlyDictionary<string, BrutalForge.Runtime.Assets.GameMesh> RuntimeMeshes => runtimeMeshes;
    public void SetRuntimeMesh(string id, BrutalForge.Runtime.Assets.GameMesh mesh) => runtimeMeshes[id] = mesh;
    public void RemoveRuntimeMesh(string id) => runtimeMeshes.Remove(id);
    public string Name => (string?)Root.Property("name") ?? (Root.Name == "ui-layout" ? "UI Layout" : Root.Name == "prefab" ? (string?)Root.Child("entity")?.Property("name") ?? "Prefab" : "Untitled");
    public IEnumerable<AssetNode> Entities => Root.Descendants("entity");
    public SceneDocument(AssetNode xml)
    {
        Root = SceneObjects.ImportLayout(xml);
        BuiltinComponents.NormalizeDocument(Root);
        PrefabRendering.Synchronize(Root);
        if (Root.Name is var name && name != "scene" && name != "level" && name != "ui-layout" && name != "prefab")
            throw new InvalidDataException("Unsupported scene document.");
        if ((int?)Root.Property("version") != 1)
            throw new InvalidDataException("Unsupported scene version; expected version 1.");
        var ids = Entities.Select(e => (string?)e.Property("id")).ToArray();
        if (ids.Any(string.IsNullOrEmpty) || ids.Distinct().Count() != ids.Length)
            throw new InvalidDataException("Entity IDs must be present and unique.");
        if (Root.Name == "ui-layout")
        {
            var nodes = Root.Children("rect").ToArray();
            var names = nodes.Select(e => (string?)e.Property("id")).ToArray();
            if (names.Any(string.IsNullOrEmpty) || names.Distinct().Count() != names.Length)
                throw new InvalidDataException("UI IDs must be present and unique.");
            var index = nodes.ToDictionary(e => (string)e.Property("id")!);
            foreach (var node in nodes)
            {
                var seen = new HashSet<string> { (string)node.Property("id")! };
                var parent = (string?)node.Property("parent") ?? "";
                while (parent.Length > 0)
                {
                    if (!seen.Add(parent) || !index.TryGetValue(parent, out var ancestor))
                        throw new InvalidDataException("Invalid UI hierarchy at " + (string?)node.Property("id"));
                    parent = (string?)ancestor.Property("parent") ?? "";
                }
                _ = UI.RectTransform.From(node, true);
            }
        }
    }
    public static SceneDocument Load(string path, BrutalForge.Runtime.Assets.GameAssetCatalog? assets = null)
    {
        var xml = GameProject.ReadDocument(path);
        LinkedPrefabs.Refresh(xml, path, assets);
        return new(xml) { Materials = assets == null ? BrutalForge.Runtime.Assets.PrimitiveMaterialLibrary.Find(path) : new(assets) };
    }
    public bool BakedOcclusionOnly { get; set; }
    public SceneDocument Clone() => new(Root) { Materials = Materials, BakedOcclusionOnly = BakedOcclusionOnly };
    /// <summary>Instantiates an authored hierarchy into this document using engine identity/reference remapping.</summary>
    public AssetNode Instantiate(AssetNode source, AssetNode? parent = null, string? name = null)
    {
        if (source.Name != "entity") throw new ArgumentException("Expected an entity hierarchy.", nameof(source));
        if (parent != null && !parent.AncestorsAndSelf().Contains(Root)) throw new InvalidOperationException("Parent belongs to another scene.");
        var instance = SceneObjects.CloneHierarchy([source])[0];
        if (name != null) instance.SetProperty("name", name);
        (parent ?? Root).Add(instance);
        return instance;
    }
    public void Save(string path)
    {
        PrefabRendering.Synchronize(Root);
        Documents.AssetDocument.Save(path, Root);
    }
    public AssetNode CreateEntity(string name, AssetNode? parent = null)
    {
        if (Root.Name == "prefab" && parent == null)
            parent = Root.Child("entity");
        if (parent != null && !parent.AncestorsAndSelf().Contains(Root))
            throw new InvalidOperationException("The parent must belong to this document.");
        var entity = new AssetNode("entity", new AssetProperty("id", Guid.NewGuid().ToString("N")), new AssetProperty("name", name), new AssetProperty("active", true),
            new AssetNode("transform", new AssetProperty("position", "0 0 0"), new AssetProperty("rotation", "0 0 0 1"), new AssetProperty("scale", "1 1 1")));
        if (Root.Name == "level")
            entity.Child("transform")!.SetProperty("native", true);
        (parent ?? Root).Add(entity);
        if (parent != null && SceneObjects.CanvasFor(parent) != null)
            SceneObjects.SetRectTransform(entity, true);
        return entity;
    }
    public static float3 Vector(string? value, float3 fallback = default)
    {
        var parts = value?.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts?.Length != 3)
            return fallback;
        float3 v = new float3(float.Parse(parts[0], CultureInfo.InvariantCulture), float.Parse(parts[1], CultureInfo.InvariantCulture), float.Parse(parts[2], CultureInfo.InvariantCulture));
        if (!float.IsFinite(v.LengthSquared()))
            throw new InvalidDataException("Vectors must be finite.");
        return v;
    }
    public static string Text(float3 v) => FormattableString.Invariant($"{v.X:R} {v.Y:R} {v.Z:R}");
    public static float4x4 World(AssetNode entity)
    {
        var root = entity.Ancestors().LastOrDefault() ?? entity;
        var transforms = worldTransforms.GetValue(root, static key => new WorldTransforms(key)).Values;
        if (transforms.TryGetValue(entity, out var cached))
            return cached;
        var t = entity.Child("transform");
        var q = ((string?)t?.Property("rotation") ?? "0 0 0 1").Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(v => float.Parse(v, CultureInfo.InvariantCulture)).ToArray();
        float3 scale = Vector((string?)t?.Property("scale"), float3.One);
        floatQuat rotation = new floatQuat(q[0], q[1], q[2], q[3]);
        if (entity.Child("rect-transform") is { } rect)
        {
            var value = UI.RectTransform.From(rect);
            if (rect.Property("scale") != null)
                scale = value.Scale;
            if (rect.Property("rotation") != null)
                rotation = floatQuat.CreateFromYawPitchRoll(value.Rotation.Y * MathF.PI / 180, value.Rotation.X * MathF.PI / 180, value.Rotation.Z * MathF.PI / 180);
        }
        float4x4 local = float4x4.CreateScale(scale) * float4x4.CreateFromQuaternion(rotation) * float4x4.CreateTranslation(SceneObjects.LocalPosition(entity));
        return transforms[entity] = entity.Parent?.Name == "entity" ? local * World(entity.Parent) : local;
    }
}
