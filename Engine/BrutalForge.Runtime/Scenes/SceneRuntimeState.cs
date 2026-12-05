using Brutal.Numerics;
using BrutalForge.Runtime.Assets;
using BrutalForge.Runtime.Documents;

namespace BrutalForge.Runtime.Scenes;

/// <summary>
/// The running state of a loaded scene's entities, by their scene IDs: where each one is now (authored world, gameplay
/// overrides and editor previews), whether it is active and visible, and material swaps. Renderers and physics read it;
/// gameplay and the editor write it. Runtime identity uses the scene's entity IDs, including component and transform IDs
/// that persisted references name.
/// </summary>
public class SceneRuntimeState
{
    protected SceneGeometry Scene
    {
        get;
    }
    protected readonly Dictionary<string, AssetNode> references = [];
    protected readonly Dictionary<string, string[]> ancestry = [];
    protected readonly Dictionary<string, List<string>> descendants = [];
    protected readonly Dictionary<string, bool> active = [];
    protected readonly Dictionary<string, float4x4> originalWorld = [], transformOverrides = [], previewTransforms = [];

    /// <summary>An entity moved (null: any number of them).</summary>
    public event Action<string?>? TransformChanged;
    /// <summary>Entities were shown or hidden.</summary>
    public event Action? VisibilityChanged;
    /// <summary>Entities drawn see-through (0 to 1) by ID, such as collected pickups fading out.</summary>
    /// <summary>Opacity an entity's surfaces fade to (1 or missing = opaque), e.g. a collected item fading out.</summary>
    public Dictionary<string, float> EntityOpacity { get; } = [];
    /// <summary>How grey an entity's surfaces are drawn (0 or missing = full colour, 1 = greyscale), e.g. an owned pickup.</summary>
    public Dictionary<string, float> EntityDesaturation { get; } = [];
    /// <summary>Material swaps by entity ID.</summary>
    public Dictionary<string, string> MaterialOverrides { get; } = [];
    /// <summary>Changes whenever the scene is reset or restored from a snapshot, so caches keyed on it can rebuild.</summary>
    public int RestoreVersion
    {
        get; protected set;
    }

    public SceneRuntimeState(SceneGeometry scene)
    {
        Scene = scene;
        foreach (var e in scene.GameData!.Descendants("entity"))
        {
            var id = (string)e.Property("id")!;
            references[id] = e;
            originalWorld[id] = NativeWorld(e);
            ancestry[id] = e.AncestorsAndSelf("entity").Select(a => (string)a.Property("id")!).ToArray();
            foreach (var ancestor in ancestry[id])
            {
                if (!descendants.TryGetValue(ancestor, out var children)) descendants[ancestor] = children = [];
                children.Add(id);
            }
            foreach (var c in e.Children().Where(c => c.Name == "component" || c.Name == "transform"))
                if (c.Property("id") is { } key)
                    references[key.Value] = e;
        }
    }

    protected void RaiseTransformChanged(string? id) => TransformChanged?.Invoke(id);
    protected void RaiseVisibilityChanged() => VisibilityChanged?.Invoke();
    /// <summary>Entities moved by an editor preview; derived states move what follows them.</summary>
    protected virtual void PreviewMoved() { }
    /// <summary>Authored transforms were re-read after an edit.</summary>
    protected virtual void TransformsRefreshed() { }

    /// <summary>The entity an entity, component or transform ID names.</summary>
    public AssetNode? Resolve(string reference) => references.GetValueOrDefault(reference);

    /// <summary>
    /// Editor incremental update: forgets <paramref name="removed"/> entities and (re)registers <paramref name="entities"/>,
    /// which must already be in the scene's GameData. Their authored world becomes the new original, so earlier live
    /// previews of them are dropped.
    /// </summary>
    public void SyncEntities(IEnumerable<AssetNode> entities, IEnumerable<string> removed)
    {
        void Forget(string id)
        {
            if (references.TryGetValue(id, out var old))
                foreach (var key in old.Children().Where(c => c.Name is "component" or "transform").Select(c => (string?)c.Property("id")).OfType<string>())
                    if (ReferenceEquals(references.GetValueOrDefault(key), old))
                        references.Remove(key);
            references.Remove(id);
            originalWorld.Remove(id);
            transformOverrides.Remove(id);
            previewTransforms.Remove(id);
            active.Remove(id);
            Scene.HiddenEntities.Remove(id);
            if (ancestry.Remove(id, out var parents))
                foreach (var parent in parents)
                    if (descendants.TryGetValue(parent, out var list))
                        list.Remove(id);
            descendants.Remove(id);
        }
        foreach (var id in removed)
            Forget(id);
        foreach (var e in entities.ToArray())
        {
            var id = (string)e.Property("id")!;
            // Keep this entity's own descendant list (children not re-imported stay registered under it).
            var children = descendants.GetValueOrDefault(id);
            if (ancestry.Remove(id, out var parents))
                foreach (var parent in parents)
                    if (parent != id && descendants.TryGetValue(parent, out var list))
                        list.Remove(id);
            references[id] = e;
            foreach (var c in e.Children().Where(c => c.Name is "component" or "transform"))
                if (c.Property("id") is { } key)
                    references[key.Value] = e;
            originalWorld[id] = NativeWorld(e);
            transformOverrides.Remove(id);
            previewTransforms.Remove(id);
            active[id] = (bool?)e.Property("active") != false;
            ancestry[id] = e.AncestorsAndSelf("entity").Select(a => (string)a.Property("id")!).ToArray();
            descendants[id] = children ?? [];
            foreach (var ancestor in ancestry[id])
            {
                if (!descendants.TryGetValue(ancestor, out var list)) descendants[ancestor] = list = [];
                if (!list.Contains(id)) list.Add(id);
            }
        }
        TransformChanged?.Invoke(null);
        VisibilityChanged?.Invoke();
    }

    public bool ActiveSelf(string id) => active.GetValueOrDefault(id, true);
    /// <summary>The entity's runtime transform relative to its authored world (identity when it has not moved).</summary>
    public float4x4 RenderTransform(string id) => transformOverrides.TryGetValue(id, out var runtime) ? runtime : previewTransforms.GetValueOrDefault(id, float4x4.Identity);
    /// <summary>Where the entity is now.</summary>
    public float4x4 RuntimeWorld(string id) => originalWorld.TryGetValue(id, out var original) ? original * RenderTransform(id) : float4x4.Identity;

    /// <summary>Moves an entity and its children for an editor preview, without changing gameplay overrides.</summary>
    public bool SetPreviewWorld(string id, float4x4 world)
    {
        if (!originalWorld.TryGetValue(id, out var original) || !float4x4.Invert(original, out float4x4 inverse))
            return false;
        float4x4 transform = inverse * world;
        foreach (var descendant in descendants.GetValueOrDefault(id) ?? [])
        {
            previewTransforms[descendant] = transform;
            TransformChanged?.Invoke(descendant);
        }
        PreviewMoved();
        return true;
    }

    public void SetRuntimePosition(string id, float3 position)
    {
        if (!references.TryGetValue(id, out var entity))
            return;
        float4x4 runtime = NativeWorld(entity);
        runtime.Translation = position;
        SetRuntimeWorld(id, runtime);
    }

    /// <summary>Moves an entity and its children at runtime.</summary>
    public void SetRuntimeWorld(string id, float4x4 world)
    {
        if (!originalWorld.TryGetValue(id, out var original) || !float4x4.Invert(original, out float4x4 inverse))
            return;
        float4x4 transform = inverse * world;
        // A world equal to the authored one is no override: keeping near-identity overrides (every entity of an editor
        // Animate preview) splits static batches and hides nothing.
        if (NearIdentity(transform))
        {
            foreach (var descendant in descendants.GetValueOrDefault(id) ?? [])
                if (transformOverrides.Remove(descendant))
                    TransformChanged?.Invoke(descendant);
            return;
        }
        foreach (var descendant in descendants.GetValueOrDefault(id) ?? [])
            if (!transformOverrides.TryGetValue(descendant, out var current) || current != transform)
            {
                transformOverrides[descendant] = transform;
                TransformChanged?.Invoke(descendant);
            }
    }

    private static bool NearIdentity(float4x4 m)
    {
        const float rotation = 1e-5f, translation = 1e-4f;
        return MathF.Abs(m.M11 - 1) < rotation && MathF.Abs(m.M22 - 1) < rotation && MathF.Abs(m.M33 - 1) < rotation && MathF.Abs(m.M44 - 1) < rotation
            && MathF.Abs(m.M12) < rotation && MathF.Abs(m.M13) < rotation && MathF.Abs(m.M14) < rotation
            && MathF.Abs(m.M21) < rotation && MathF.Abs(m.M23) < rotation && MathF.Abs(m.M24) < rotation
            && MathF.Abs(m.M31) < rotation && MathF.Abs(m.M32) < rotation && MathF.Abs(m.M34) < rotation
            && MathF.Abs(m.M41) < translation && MathF.Abs(m.M42) < translation && MathF.Abs(m.M43) < translation;
    }

    public void ClearRuntimeOverrides()
    {
        if (transformOverrides.Count == 0)
            return;
        transformOverrides.Clear();
        TransformChanged?.Invoke(null);
    }

    public void ClearPreviewTransform(string id)
    {
        transformOverrides.Remove(id);
        previewTransforms.Remove(id);
        TransformChanged?.Invoke(id);
    }

    /// <summary>Re-reads an edited entity's authored transforms as runtime overrides.</summary>
    public void RefreshTransforms(AssetNode entity)
    {
        foreach (var child in entity.DescendantsAndSelf("entity"))
        {
            var id = (string)child.Property("id")!;
            if (originalWorld.TryGetValue(id, out var original) && float4x4.Invert(original, out float4x4 inverse))
            {
                transformOverrides[id] = inverse * NativeWorld(child);
                TransformChanged?.Invoke(id);
            }
        }
        TransformsRefreshed();
    }

    /// <summary>
    /// Weight (0 to 1) of an entity's surface morph (<see cref="Rendering.MapSurface.Morph"/>), or null when its surfaces do
    /// not change at runtime. Entities with a weight are never static-batched. Games with morphing surfaces override this.
    /// </summary>
    public virtual float? SurfaceMorph(string id) => null;

    /// <summary>
    /// Adds every entity drawn differently from its authored, unmoved self: inactive or hidden ones with their descendants
    /// (not <see cref="Visible"/>), moved ones (<see cref="RenderTransform"/> not identity), material swaps and fading ones.
    /// Renderers test static batches against this small set instead of checking each member.
    /// </summary>
    public void CollectChangedEntities(ISet<string> into)
    {
        foreach (var (id, isActive) in active)
            if (!isActive)
                AddWithDescendants(id);
        foreach (var id in Scene.HiddenEntities)
            AddWithDescendants(id);
        foreach (var (id, transform) in transformOverrides)
            if (transform != float4x4.Identity)
                into.Add(id);
        foreach (var (id, transform) in previewTransforms)
            if (!transformOverrides.ContainsKey(id) && transform != float4x4.Identity)
                into.Add(id);
        foreach (var id in MaterialOverrides.Keys)
            into.Add(id);
        foreach (var (id, opacity) in EntityOpacity)
            if (opacity < 1)
                into.Add(id);
        foreach (var (id, amount) in EntityDesaturation)
            if (amount > 0)
                into.Add(id);
        void AddWithDescendants(string id)
        {
            into.Add(id);
            if (descendants.TryGetValue(id, out var below))
                foreach (var descendant in below)
                    into.Add(descendant);
        }
    }

    /// <summary>Whether the entity and every ancestor are active and not hidden.</summary>
    public bool Visible(string id)
    {
        if (!ancestry.TryGetValue(id, out var parents))
            return true;
        foreach (var parent in parents)
            if (!active.GetValueOrDefault(parent, true) || Scene.HiddenEntities.Contains(parent))
                return false;
        return true;
    }

    /// <summary>Back to the authored scene: every entity's own active flag, no overrides or material swaps.</summary>
    /// <summary>The scene has been loaded and reset; its scripts start next.</summary>
    internal virtual void SceneLoaded()
    {
    }
    public virtual void Reset()
    {
        MaterialOverrides.Clear();
        RestoreVersion++;
        active.Clear();
        transformOverrides.Clear();
        previewTransforms.Clear();
        TransformChanged?.Invoke(null);
        foreach (var e in references.Values.Distinct())
            active[(string)e.Property("id")!] = (bool?)e.Property("active") != false;
    }

    /// <summary>Sets an entity's active flag (showing a hidden one again); returns the entity, or null when none matches.</summary>
    protected AssetNode? SetActiveFlag(string reference, bool value)
    {
        var e = Resolve(reference);
        if (e == null)
            return null;
        active[(string)e.Property("id")!] = value;
        if (value)
            foreach (var descendant in e.DescendantsAndSelf("entity"))
                Scene.HiddenEntities.Remove((string)descendant.Property("id")!);
        return e;
    }

    /// <summary>The active and hidden flags, for checkpoints.</summary>
    public virtual Dictionary<string, bool> Capture() => active
        .Concat(Scene.HiddenEntities.Select(id => new KeyValuePair<string, bool>("hidden:" + id, true))).ToDictionary();

    /// <summary>Restores what <see cref="Capture"/> recorded; keys with a prefix this state does not own are left to derived states.</summary>
    protected void RestoreFlags(Dictionary<string, bool> snapshot)
    {
        RestoreVersion++;
        Scene.HiddenEntities.Clear();
        foreach (var (id, value) in snapshot)
        {
            if (id.StartsWith("hidden:", StringComparison.Ordinal))
                Scene.HiddenEntities.Add(id[7..]);
            else if (!id.Contains(':'))
                active[id] = value;
        }
    }

    private sealed class LegacyWorld
    {
        internal string? Text; internal float4x4 Matrix; internal bool Initialized;
    }
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<AssetNode, LegacyWorld> legacyWorlds = new();

    /// <summary>An entity's authored world in render space (imported transforms are mirrored from source space).</summary>
    public static float4x4 NativeWorld(AssetNode e)
    {
        if ((bool?)e.Child("transform")?.Property("native") == true)
            return SceneDocument.World(e);
        var text = (string?)e.Child("transform")?.Property("world");
        var cached = legacyWorlds.GetValue(e, static _ => new());
        if (cached.Initialized && cached.Text == text)
            return cached.Matrix;
        float4x4 reflection = float4x4.CreateScale(1, 1, -1);
        cached.Text = text;
        cached.Initialized = true;
        return cached.Matrix = reflection * GameAssetCatalog.Matrix(text) * reflection;
    }

    /// <summary>Whether a box collider (grown by a radius and half height) contains a point.</summary>
    public static bool Contains(AssetNode collider, float3 position, float radius = 0, float height = 0, bool includeDisabled = false)
    {
        if ((string?)collider.Property("type") != "BoxCollider" || !includeDisabled && (bool?)collider.Property("enabled") == false)
            return false;
        var entity = collider;
        while (entity != null && entity.Name != "entity")
            entity = entity.Parent;
        var native = entity != null && ((bool?)entity.Child("transform")?.Property("native") == true || collider.Property("world") == null);
        float4x4 world = native && entity != null ? NativeWorld(entity) : GameAssetCatalog.Matrix((string?)collider.Property("world"));
        if (!float4x4.Invert(world, out float4x4 inv))
            return false;
        // Same spaces as the scene's physics colliders: NativeWorld is render space; only a baked collider world on a
        // non-native entity is source space (mirrored Z).
        if (!native)
            position.Z = -position.Z;
        float3 p = float3.Transform(position, inv);
        p -= GameAssetCatalog.Vector((string?)collider.Property("center"));
        float3 half = GameAssetCatalog.Vector((string?)collider.Property("size")) * .5f;
        float3 margin = new float3(Math.Abs(inv.M11) * radius + Math.Abs(inv.M21) * height + Math.Abs(inv.M31) * radius, Math.Abs(inv.M12) * radius + Math.Abs(inv.M22) * height + Math.Abs(inv.M32) * radius, Math.Abs(inv.M13) * radius + Math.Abs(inv.M23) * height + Math.Abs(inv.M33) * radius);
        return float3.Abs(p).X <= half.X + margin.X && Math.Abs(p.Y) <= half.Y + margin.Y && Math.Abs(p.Z) <= half.Z + margin.Z;
    }
}
