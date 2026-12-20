using Brutal.Numerics;
using BrutalForge.Runtime.Documents;
using BrutalForge.Runtime.Animation;
using BrutalForge.Runtime.Assets;
using BrutalForge.Runtime.Scenes;
using System.Runtime.CompilerServices;

namespace BrutalForge.Runtime.Rendering;

// Native hierarchy and four-influence skinning. Authored transforms and animation
// curves remain in Unity coordinates until the final Z reflection.
/// <summary>Game Model.</summary>
/// <remarks>Full reference: <seealso href="https://deviousdevs.co.nz/brutalforge/docs/api/BrutalForge.Runtime.Rendering.GameModel.html">Open in Script Reference</seealso>.</remarks>
public sealed partial class GameModel
{
    private sealed record Node(string Id, string Path, int Parent, JointTransform Rest)
    {
        public bool Active { get; init; } = true;
        public bool RenderEnabled { get; init; } = true;
    }
    /// <summary>Part.</summary>
    /// <remarks>Full reference: <seealso href="https://deviousdevs.co.nz/brutalforge/docs/api/BrutalForge.Runtime.Rendering.Part.html">Open in Script Reference</seealso>.</remarks>
    public sealed record Part(string Material, GameMaterial Settings, string? Texture, SceneVertex[] Vertices, uint[] Indices)
    {
        public bool Visible { get; set; } = true;
        public bool RendererEnabled { get; set; } = true;
        public bool Clockwise { get; set; } = true;
    }
    private sealed record Binding(int Node, GameMesh Mesh, int[] Bones, int Part, int Submesh)
    {
        public bool Enabled { get; init; } = true;
        public float3 SpriteScale { get; init; } = float3.One;
        public readonly float4x4[] SkinMatrices = new float4x4[Bones.Length];
        public readonly float4x4[] NormalMatrices = new float4x4[Bones.Length];
    }
    private readonly Node[] nodes;
    private readonly JointTransform[] pose;
    private readonly float4x4[] globals;
    private readonly float4x4[] unrotatedGlobals;
    private readonly Dictionary<int, (floatQuat Rotation, bool AffectChildren)> nodeRotations = [];
    private readonly bool[] activeNodes, enabledRenderers;
    private readonly HashSet<int> animatedRenderers = [];
    private readonly Binding[] bindings;
    private enum CurveKind
    {
        None, Position, Scale, Rotation, Euler, Active, Enabled
    }
    private readonly record struct BoundCurve(GameAnimationCurve Curve, int Node, CurveKind Kind, int Axis);
    private sealed record BoundAnimation(GameAnimationClip Clip, string Root, BoundCurve[] Curves, (GameObjectCurve Curve, int Node)[] Objects);
    private readonly Dictionary<string, BoundAnimation> boundAnimations = new(StringComparer.OrdinalIgnoreCase);
    private readonly float3[] eulerValues;
    private readonly int[] eulerGenerations, eulerNodes;
    private int eulerGeneration;
    private readonly Dictionary<string, GameAnimationClip> clips = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> clipRoots = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, (GameAnimationClip Clip, string Root)> importedClips = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, (string Clip, float Time)> animationLayers = [];
    public void SetAnimationLayer(string layer, string? clipName, float time = 0)
    {
        if (clipName == null)
        {
            animationLayers.Remove(layer);
            return;
        }
        if (!clips.ContainsKey(clipName))
            throw new ArgumentException("Animation clip is missing: " + clipName, nameof(clipName));
        animationLayers[layer] = (clipName, time);
    }
    private GameAssetCatalog? spriteAssets;
    private readonly Dictionary<int, string> spriteDefaults = [], spriteCurrent = [];
    private readonly Dictionary<string, (GameMesh Mesh, string Texture)> spriteFrames = [];
    private readonly Dictionary<(int Part, string Sprite), (Binding Binding, Part Part)> spriteParts = [];
    public IReadOnlyDictionary<string, GameAnimationClip> Clips => clips;
    public Part[] Parts
    {
        get;
    }
    public int[] RendererParts(string path) => nodePaths.TryGetValue(path, out var node)
        ? bindings.Where(binding => binding.Node == node).Select(binding => binding.Part).Distinct().ToArray() : [];
    private readonly Dictionary<string, int> nodePaths;
    private readonly Dictionary<string, float3> attachments = [];
    private readonly Dictionary<string, bool> rendererOverrides = [];
    private readonly Dictionary<int, SpriteController> spriteControllers = [];
    private readonly Dictionary<int, float> spriteAlpha = [];
    public float SpriteAlpha(int part) => spriteAlpha.GetValueOrDefault(part, 1);
    public float? SpriteTime
    {
        get; set;
    }
    private bool unitySkin = true;
    private float4x4 nativeRotation = float4x4.Identity;
    public void SetNativeAttachment(string reference, float3? position)
    {
        if (position is { } p)
        {
            p = float3.Transform(p, float4x4.Transpose(nativeRotation));
            attachments[reference] = new(p.X, p.Y, -p.Z);
        }
        else
            attachments.Remove(reference);
    }
    public void SetRendererVisible(string entityId, bool visible)
    {
        if (entityId.Length > 0)
            rendererOverrides[entityId] = visible;
    }
    public bool SetRendererVisibleByPath(string entityPath, bool visible)
    {
        if (!nodePaths.TryGetValue(entityPath, out var node))
            return false;
        SetRendererVisible(nodes[node].Id, visible);
        return true;
    }
    public bool SetNativeNodeRotationByPath(string entityPath, floatQuat? rotation, bool affectChildren = true)
    {
        if (!nodePaths.TryGetValue(entityPath, out var node))
            return false;
        if (rotation is { } value)
        {
            if (!float.IsFinite(value.LengthSquared()) || value.LengthSquared() < 1e-12f)
                throw new ArgumentException("Node rotation must be finite and nonzero.", nameof(rotation));
            nodeRotations[node] = (floatQuat.Normalize(value), affectChildren);
        }
        else
            nodeRotations.Remove(node);
        return true;
    }
    private GameModel(Node[] nodes, Binding[] bindings, Part[] parts)
    {
        this.nodes = nodes;
        this.bindings = bindings;
        Parts = parts;
        eulerValues = new float3[nodes.Length];
        eulerGenerations = new int[nodes.Length];
        eulerNodes = new int[nodes.Length];
        pose = new JointTransform[nodes.Length];
        globals = new float4x4[nodes.Length];
        unrotatedGlobals = new float4x4[nodes.Length];
        activeNodes = new bool[nodes.Length];
        enabledRenderers = new bool[nodes.Length];
        nodePaths = nodes.Select((n, i) => (n.Path, i)).GroupBy(p => p.Path).ToDictionary(g => g.Key, g => g.First().i);
    }
    private AnimatorController? installedController;
    private JointTransform[]? controllerBlendPose;
    private bool controllerBlending;
    private float controllerBlendAmount;
    private static readonly ConditionalWeakTable<AnimatorState, string> controllerClipKeys = new();
    public static string ControllerClip(AnimatorState state)
        => controllerClipKeys.GetValue(state, static state => "controller/" + state.Name + "/" + state.Id);
    public void InstallController(GameAssetCatalog assets, AnimatorController controller)
    {
        if (ReferenceEquals(installedController, controller))
            return;
        installedController = controller;
        foreach (var state in controller.States.Values)
        {
            var key = ControllerClip(state);
            var root = "";
            if (assets.Assets.TryGetValue(state.OriginalClip, out var original) && original.Type == "Engine.AnimationClip")
                root = clipRoots.GetValueOrDefault(GameAnimationClip.Load(assets.Resolve(original.Path)).Name, "");
            var clip = state.Clip;
            // Reimported meshes have their own hierarchy and coordinate conversion.
            // The override chooses the clip; its imported counterpart supplies curves
            // bound to this model. Keep the controller's authored loop/timing settings.
            if (clip != null && importedClips.TryGetValue(clip.Name, out var imported))
            {
                clip = imported.Clip with
                {
                    Duration = clip.Duration,
                    Loop = clip.Loop
                };
                root = imported.Root;
            }
            clips[key] = clip != null ? clip with
            {
                Name = key
            } : new(key, 0, false, []);
            clipRoots[key] = root;
        }
    }
    public void SampleController(AnimatorPlayback playback, bool skin = true)
        => SampleControllerInternal(playback, skin, null);
    private void SampleControllerInternal(AnimatorPlayback playback, bool skin, bool[]? skipped)
    {
        var target = ControllerClip(playback.State);
        if (playback.PreviousStateId is { } previous && playback.Blend < 1)
        {
            SampleTransforms(ControllerClip(playback.Controller.States[previous]), playback.PreviousTime);
            controllerBlendPose ??= new JointTransform[pose.Length];
            Array.Copy(pose, controllerBlendPose, pose.Length);
            controllerBlendAmount = playback.Blend;
            controllerBlending = true;
        }
        try
        {
            if (skipped != null)
                SampleInternal(target, playback.Time, null, skipped);
            else if (skin)
                Sample(target, playback.Time);
            else
                SampleTransforms(target, playback.Time);
        }
        finally { controllerBlending = false; }
    }
    public void ApplyAnimationOverrides(GameAssetCatalog assets, string controller)
    {
        var visited = new HashSet<string>(StringComparer.Ordinal);
        var replacements = new Dictionary<string, string>(StringComparer.Ordinal);
        void Visit(string id)
        {
            if (!visited.Add(id) || !assets.Assets.TryGetValue(id, out var asset) || !asset.Type.EndsWith("AnimatorOverrideController", StringComparison.Ordinal))
                return;
            var data = new GameComponentData(GameAssetCatalog.ReadDocument(assets.Resolve(asset.Path)));
            for (var i = 0; i < data.Integer("m_Clips.Array.size"); i++)
            {
                var original = data.Reference($"m_Clips.Array.data[{i}].m_OriginalClip");
                var target = data.Reference($"m_Clips.Array.data[{i}].m_OverrideClip");
                if (original.Length > 0 && target.Length > 0)
                    replacements.TryAdd(original, target);
            }
            Visit(data.Reference("m_Controller"));
        }
        Visit(controller);
        foreach (var (original, target) in replacements)
        {
            if (original == target || !assets.Assets.TryGetValue(original, out var source) || !assets.Assets.TryGetValue(target, out var replacement) || source.Type != "Engine.AnimationClip" || replacement.Type != "Engine.AnimationClip")
                continue;
            var name = GameAnimationClip.Load(assets.Resolve(source.Path)).Name;
            if (clips.ContainsKey(name))
                clips[name] = GameAnimationClip.Load(assets.Resolve(replacement.Path)) with
                {
                    Name = name
                };
        }
    }
    public static GameModel Load(GameAssetCatalog assets, string prefabId)
    {
        var xml = GameAssetCatalog.ReadDocument(assets.PathFor(prefabId));
        var root = xml.Child("entity") ?? throw new InvalidDataException("Expected a prefab entity.");
        return Load(assets, root, prefabId);
    }

    /// <summary>
    /// Builds a model from an entity subtree: a prefab root, or an object in a scene (the editor uses this so scene
    /// objects skin and animate exactly as in the game). Node rest poses are the subtree's current transforms.
    /// </summary>
    /// <param name="prefabId">The source prefab, for imported-model settings; empty for a scene object.</param>
    /// <param name="meshCache">Optional cache of loaded meshes shared between rebuilds.</param>
    /// <param name="nativeLocals">
    /// Whether a native transform's local values are render space (mirrored on Z), as in a hierarchy converted to native
    /// transforms. By default every local is read as imported (source) space, as the authored rigs expect.
    /// </param>
    public static GameModel Load(GameAssetCatalog assets, AssetNode root, string prefabId, Dictionary<string, GameMesh>? meshCache = null, bool nativeLocals = false)
    {
        var entities = root.DescendantsAndSelf("entity").ToArray();
        var nodes = new List<Node>();
        var nodeIds = new Dictionary<string, int>();
        var entityNodes = new Dictionary<AssetNode, int>();
        foreach (var entity in entities)
        {
            var t = entity.Child("transform")!;
            var parent = entity != root && entity.Parent?.Name == "entity" ? entityNodes[entity.Parent] : -1;
            float3 p = GameAssetCatalog.Vector((string?)t.Property("position"));
            float3 s = GameAssetCatalog.Vector((string?)t.Property("scale"));
            var q = GameAssetCatalog.Numbers((string?)t.Property("rotation"), 4);
            // The model poses in imported (source) space; a converted native transform's locals are mirrored back to it.
            if (nativeLocals && (bool?)t.Property("native") == true)
            {
                p.Z = -p.Z;
                q = [-q[0], -q[1], q[2], q[3]];
            }
            // Editor-authored entities (SceneDocument.CreateEntity) have no transform id; the entity id names the same node.
            var id = (string?)t.Property("id") ?? (string?)entity.Property("id") ?? throw new InvalidDataException("Prefab entity has no id.");
            var path = parent < 0 ? "" : (nodes[parent].Path.Length == 0 ? "" : nodes[parent].Path + "/") + (string?)entity.Property("name");
            nodeIds[id] = nodes.Count;
            entityNodes[entity] = nodes.Count;
            nodes.Add(new(id, path, parent, new(p, floatQuat.Normalize(new(q[0], q[1], q[2], q[3])), s))
            {
                Active = parent < 0 || (bool?)entity.Property("active") != false,
                RenderEnabled = entity.Children().Where(r => r.Name == "render" || r.Name == "spriteRender").Any(r => (bool?)r.Property("enabled") != false)
            });
        }
        var parts = new List<Part>();
        var bindings = new List<Binding>();
        meshCache ??= new Dictionary<string, GameMesh>();
        var sprites = new Dictionary<int, string>();
        foreach (var entity in entities)
        {
            foreach (var render in entity.Children("render"))
            {
                if ((bool?)render.Property("selected") == false)
                    continue;
                var id = (string?)render.Property("mesh");
                if (string.IsNullOrEmpty(id))
                    continue;
                if (!meshCache.TryGetValue(id, out var mesh))
                    meshCache[id] = mesh = GameMesh.Load(assets.PathFor(id));
                var materialIds = render.Children("material").Select(m => (string?)m.Property("ref") ?? "").ToArray();
                var bones = (bool?)render.Property("skinned") == false ? [] : render.Child("skin")?.Children("bone").Select(b => nodeIds.TryGetValue((string?)b.Property("ref") ?? "", out var n) ? n : -1).ToArray() ?? [];
                for (var p = 0; p < mesh.Parts.Length; p++)
                {
                    if (mesh.Parts[p].Length == 0)
                        continue;
                    var mat = materialIds.Length > p ? materialIds[p] : "";
                    var settings = GameMaterial.Load(assets, mat);
                    bindings.Add(new(entityNodes[entity], mesh, bones, parts.Count, p)
                    {
                        Enabled = (bool?)render.Property("enabled") != false
                    });
                    parts.Add(new(mat, settings, settings.Diffuse == null ? null : assets.Resolve(settings.Diffuse), new SceneVertex[mesh.Parts[p].Length], Enumerable.Range(0, mesh.Parts[p].Length).Select(i => (uint)i).ToArray()));
                }
            }
            foreach (var render in entity.Children("spriteRender"))
            {
                if ((bool?)render.Property("selected") == false)
                    continue;
                var spriteId = (string?)render.Property("sprite");
                if (string.IsNullOrEmpty(spriteId))
                    continue;
                var spriteAsset = assets.Load<Sprite>(spriteId!);
                if (spriteAsset == null)
                    continue;
                sprites[parts.Count] = spriteId!;
                var texturePath = spriteAsset.Texture.Length > 0 && assets.Assets.TryGetValue(spriteAsset.Texture, out var textureAsset) ? textureAsset.Path : spriteAsset.Texture;
                var rgba = GameAssetCatalog.Numbers((string?)render.Property("color") ?? "1 1 1 1", 4);
                var settings = new GameMaterial { Shader = "Native/Sprites/Lit", Diffuse = texturePath, Transparent = true, CullMode = 0, AlphaCutoff = .01f, Color = new(rgba[0], rgba[1], rgba[2], rgba[3]) };
                if ((string?)render.Property("material") is { Length: > 0 } material && assets.Assets.ContainsKey(material))
                {
                    var authored = GameMaterial.Load(assets, material);
                    settings = authored with
                    {
                        Diffuse = texturePath,
                        Color = authored.Color * settings.Color
                    };
                }
                var (positions, uvs, indices) = spriteAsset.GenerateGeometry();
                var vertices = positions.Zip(uvs, (p, uv) => new SceneVertex(new(p.X, p.Y, 0), float3.UnitZ, new(uv.X, uv.Y), float3.One)).ToArray();
                bindings.Add(new(entityNodes[entity], new(vertices, [indices]), [], parts.Count, 0)
                {
                    Enabled = (bool?)render.Property("enabled") != false,
                    SpriteScale = new((bool?)render.Property("flipX") == true ? -1 : 1, (bool?)render.Property("flipY") == true ? -1 : 1, 1)
                });
                parts.Add(new("sprite", settings, assets.Resolve(settings.Diffuse ?? texturePath), new SceneVertex[indices.Length], Enumerable.Range(0, indices.Length).Select(i => (uint)i).ToArray()));
            }
        }
        var model = new GameModel(nodes.ToArray(), bindings.ToArray(), parts.ToArray());
        foreach (var entity in entities)
        {
            var data = GameComponentData.Find(entity, "SpriteController");
            if (data == null || !data.Boolean("m_Enabled", true) || (bool?)data.Element.Property("enabled") == false)
                continue;
            var binding = bindings.FirstOrDefault(b => b.Node == entityNodes[entity] && parts[b.Part].Material == "sprite");
            if (binding == null)
                continue;
            model.spriteControllers[binding.Node] = SpriteController.From(data, parts[binding.Part].Settings.Color.W, nodes[binding.Node].Rest.Scale);
        }
        model.unitySkin = !prefabId.StartsWith("assimp-", StringComparison.Ordinal);
        model.nativeRotation = prefabId.Length == 0 ? float4x4.Identity : SourceModelCatalog.NativeRotation(assets, prefabId);
        model.spriteAssets = assets;
        foreach (var (part, sprite) in sprites)
        {
            model.spriteDefaults[part] = sprite;
            model.spriteCurrent[part] = sprite;
            model.spriteParts[(part, sprite)] = (bindings.First(binding => binding.Part == part), parts[part]);
        }
        var visited = new HashSet<string>();
        void AnimationReferences(string id, string rootPath, Dictionary<string, string>? overrides = null)
        {
            var originalId = id;
            if (overrides?.TryGetValue(id, out var replacement) == true)
                id = replacement;
            if (!visited.Add(originalId + "@" + rootPath) || !assets.Assets.TryGetValue(id, out var asset))
                return;
            if (asset.Type == "Engine.AnimationClip")
            {
                var clip = GameAnimationClip.Load(assets.Resolve(asset.Path));
                // Gameplay addresses clip roles by their original names (equip, fire, idle).
                // Retain that role when an override substitutes a differently named clip.
                if (originalId != id && assets.Assets.TryGetValue(originalId, out var original) && original.Type == "Engine.AnimationClip")
                {
                    var name = GameAnimationClip.Load(assets.Resolve(original.Path)).Name;
                    if (model.clips.TryAdd(name, clip with
                    {
                        Name = name
                    }))
                        model.clipRoots[name] = rootPath;
                }
                if (model.clips.TryAdd(clip.Name, clip))
                    model.clipRoots[clip.Name] = rootPath;
                return;
            }
            if (!asset.Type.Contains("Animator", StringComparison.Ordinal) && !asset.Type.Contains("Animation", StringComparison.Ordinal))
                return;
            var data = GameAssetCatalog.ReadDocument(assets.Resolve(asset.Path));
            if (asset.Type.EndsWith("AnimatorOverrideController", StringComparison.Ordinal))
            {
                var fields = new GameComponentData(data);
                var map = overrides == null ? new Dictionary<string, string>() : new(overrides);
                for (var i = 0; i < fields.Integer("m_Clips.Array.size"); i++)
                {
                    var original = fields.Reference($"m_Clips.Array.data[{i}].m_OriginalClip");
                    var target = fields.Reference($"m_Clips.Array.data[{i}].m_OverrideClip");
                    if (original.Length > 0 && target.Length > 0)
                        map.TryAdd(original, target);
                }
                AnimationReferences(fields.Reference("m_Controller"), rootPath, map);
                return;
            }
            foreach (var reference in data.Descendants().Properties("ref"))
            if (reference.Value.Length > 0)
                AnimationReferences(reference.Value, rootPath, overrides);
        }
        foreach (var entity in entities)
        {
            var animator = GameComponentData.Find(entity, "Engine.Animator");
            if (animator != null)
                AnimationReferences(animator.Reference("m_Controller"), nodes[entityNodes[entity]].Path);
        }
        if (!model.unitySkin)
            foreach (var (name, clip) in model.clips)
                model.importedClips[name] = (clip, model.clipRoots.GetValueOrDefault(name, ""));
        if (prefabId.Length > 0 && SourceModelCatalog.ControllerPrefab(assets, prefabId) is { } controllerPrefab && assets.Assets.ContainsKey(controllerPrefab))
        {
            var authored = GameAssetCatalog.ReadDocument(assets.PathFor(controllerPrefab));
            foreach (var animator in authored.Descendants("component").Where(c => (string?)c.Property("type") == "Engine.Animator"))
                model.ApplyAnimationOverrides(assets, new GameComponentData(animator).Reference("m_Controller"));
        }
        model.Sample(null, 0);
        return model;
    }
    private string? MatchClip(string hint)
    {
        foreach (var name in clips.Keys)
        if (name.Contains(hint, StringComparison.OrdinalIgnoreCase))
            return name;
        return null;
    }
    private string? FirstClip()
    {
        foreach (var name in clips.Keys)
            return name;
        return null;
    }
    public string? FindClip(string hint) => MatchClip(hint) ?? FirstClip();
    public string? FindClip(string first, string second) => MatchClip(first) ?? MatchClip(second) ?? FirstClip();
    public string? FindClip(string first, string second, string third) => MatchClip(first) ?? MatchClip(second) ?? MatchClip(third) ?? FirstClip();
    public string? FindClip(params string[] hints)
    {
        foreach (var hint in hints)
        if (MatchClip(hint) is { } name)
            return name;
        return FirstClip();
    }
    public float4x4 RootTransform => NativeMatrix(nodes[0].Rest.Matrix) * nativeRotation;
    public float3 RootScale => nodes[0].Rest.Scale;
    public float4x4 RootOrientation => NativeMatrix(float4x4.CreateFromQuaternion(nodes[0].Rest.Rotation)) * nativeRotation;
    private static float4x4 NativeMatrix(float4x4 value)
    {
        float4x4 reflection = float4x4.CreateScale(1, 1, -1);
        return reflection * value * reflection;
    }
    public IEnumerable<string> NodePaths => nodePaths.Keys;
    public bool TryTransform(string reference, out float4x4 matrix)
    {
        for (var node = 0; node < nodes.Length; node++)
        if (nodes[node].Id == reference)
        {
            matrix = NativeMatrix(globals[node]) * nativeRotation;
            return true;
        }
        matrix = float4x4.Identity;
        return false;
    }
    public bool TryTransformByPath(string path, out float4x4 matrix)
    {
        if (nodePaths.TryGetValue(path, out var node))
        {
            matrix = NativeMatrix(globals[node]) * nativeRotation;
            return true;
        }
        matrix = float4x4.Identity;
        return false;
    }
    private BoundAnimation? BindAnimation(string name)
    {
        if (!clips.TryGetValue(name, out var clip))
            return null;
        var root = clipRoots.GetValueOrDefault(name, "");
        if (boundAnimations.TryGetValue(name, out var cached) && ReferenceEquals(cached.Clip, clip) && cached.Root == root)
            return cached;
        return boundAnimations[name] = BuildAnimation(clip, root);
    }
    private BoundAnimation BuildAnimation(GameAnimationClip clip, string root)
    {
        int NodeFor(string path) => nodePaths.GetValueOrDefault(root.Length == 0 ? path : path.Length == 0 ? root : root + "/" + path, -1);
        var curves = new BoundCurve[clip.Curves.Length];
        for (var i = 0; i < curves.Length; i++)
        {
            var curve = clip.Curves[i];
            var property = curve.Property;
            var axis = property.EndsWith(".x", StringComparison.Ordinal) ? 0 : property.EndsWith(".y", StringComparison.Ordinal) ? 1 : property.EndsWith(".z", StringComparison.Ordinal) ? 2 : 3;
            var kind = property == "m_IsActive" ? CurveKind.Active : property == "m_Enabled" ? CurveKind.Enabled
                : property.StartsWith("m_LocalPosition.", StringComparison.Ordinal) && axis < 3 ? CurveKind.Position
                : property.StartsWith("m_LocalScale.", StringComparison.Ordinal) && axis < 3 ? CurveKind.Scale
                : property.StartsWith("m_LocalRotation.", StringComparison.Ordinal) ? CurveKind.Rotation
                : property.StartsWith("localEulerAngles", StringComparison.Ordinal) && axis < 3 ? CurveKind.Euler : CurveKind.None;
            curves[i] = new(curve, NodeFor(curve.Path), kind, axis);
        }
        var objects = clip.Objects.Where(curve => curve.Property == "m_Sprite").Select(curve => (curve, NodeFor(curve.Path))).ToArray();
        return new(clip, root, curves, objects);
    }
    private void SampleAnimation(BoundAnimation animation, float time)
    {
        if (eulerGeneration == int.MaxValue)
        {
            Array.Clear(eulerGenerations);
            eulerGeneration = 0;
        }
        var generation = ++eulerGeneration;
        var eulerCount = 0;
        var clip = animation.Clip;
        var sample = clip.Duration <= 0 ? 0 : clip.Loop ? time % clip.Duration : Math.Min(time, clip.Duration);
        foreach (var binding in animation.Curves)
        {
            var node = binding.Node;
            if (node < 0 || binding.Kind == CurveKind.None)
                continue;
            var value = binding.Curve.Sample(sample);
            var transform = pose[node];
            var axis = binding.Axis;
            switch (binding.Kind)
            {
                case CurveKind.Active:
                    activeNodes[node] = value > .5f;
                    continue;
                case CurveKind.Enabled:
                    enabledRenderers[node] = value > .5f;
                    animatedRenderers.Add(node);
                    continue;
                case CurveKind.Position:
                    float3 p = transform.Position;
                    p[axis] = value;
                    transform = transform with
                    {
                        Position = p
                    };
                    break;
                case CurveKind.Scale:
                    float3 scale = transform.Scale;
                    scale[axis] = value;
                    transform = transform with
                    {
                        Scale = scale
                    };
                    break;
                case CurveKind.Rotation:
                    floatQuat q = transform.Rotation;
                    if (axis == 0)
                        q.X = value;
                    else if (axis == 1)
                        q.Y = value;
                    else if (axis == 2)
                        q.Z = value;
                    else
                        q.W = value;
                    transform = transform with
                    {
                        Rotation = q
                    };
                    break;
                case CurveKind.Euler:
                    if (eulerGenerations[node] != generation)
                    {
                        eulerGenerations[node] = generation;
                        eulerValues[node] = float3.Zero;
                        eulerNodes[eulerCount++] = node;
                    }
                    eulerValues[node][axis] = value;
                    break;
            }
            pose[node] = transform;
        }
        for (var i = 0; i < eulerCount; i++)
        {
            var node = eulerNodes[i];
            float3 euler = eulerValues[node];
            pose[node] = pose[node] with
            {
                Rotation = floatQuat.CreateFromYawPitchRoll(euler.Y * MathF.PI / 180, euler.X * MathF.PI / 180, euler.Z * MathF.PI / 180)
            };
        }
    }
    public void SampleTransforms(string? clipName, float time, IReadOnlyDictionary<string, float3>? scaleOverrides = null)
    {
        animatedRenderers.Clear();
        for (var i = 0; i < nodes.Length; i++)
        {
            pose[i] = nodes[i].Rest;
            activeNodes[i] = nodes[i].Active;
            enabledRenderers[i] = nodes[i].RenderEnabled;
        }
        if (clipName != null && BindAnimation(clipName) is { } primary)
            SampleAnimation(primary, time);
        foreach (var layer in animationLayers.Values)
        if (BindAnimation(layer.Clip) is { } animation)
            SampleAnimation(animation, layer.Time);
        if (scaleOverrides != null)
            for (var i = 0; i < nodes.Length; i++)
                if (scaleOverrides.TryGetValue(nodes[i].Path, out var scale))
                    pose[i] = pose[i] with
                    {
                        Scale = scale
                    };
        if (controllerBlending && controllerBlendPose != null)
        for (var i = 0; i < pose.Length; i++)
        {
            var from = controllerBlendPose[i];
            var to = pose[i];
            pose[i] = new(float3.Lerp(from.Position, to.Position, controllerBlendAmount), floatQuat.Slerp(from.Rotation, to.Rotation, controllerBlendAmount), float3.Lerp(from.Scale, to.Scale, controllerBlendAmount));
        }
        for (var i = 0; i < nodes.Length; i++)
        {
            var transform = pose[i];
            floatQuat q = transform.Rotation;
            if (spriteControllers.TryGetValue(i, out var sprite))
            {
                var spriteTime = SpriteTime ?? time;
                transform = transform with
                {
                    Scale = sprite.shrinkSpeed > 0 ? sprite.ScaleAt(spriteTime) : transform.Scale,
                    Rotation = floatQuat.Normalize(transform.Rotation * sprite.Rotation)
                };
                q = transform.Rotation;
                foreach (var binding in bindings)
                if (binding.Node == i)
                    spriteAlpha[binding.Part] = sprite.AlphaMultiplierAt(spriteTime);
            }
            transform = transform with
            {
                Rotation = q.LengthSquared() > 1e-12f ? floatQuat.Normalize(q) : nodes[i].Rest.Rotation
            };
            var parent = nodes[i].Parent;
            float4x4 parentGlobal = parent < 0 ? float4x4.Identity : nodeRotations.TryGetValue(parent, out var parentRotation) && !parentRotation.AffectChildren ? unrotatedGlobals[parent] : globals[parent];
            globals[i] = transform.Matrix * parentGlobal;
            if (attachments.TryGetValue(nodes[i].Id, out var attached))
            {
                Binding? renderer = null;
                if (unitySkin)
                foreach (var binding in bindings)
                if (binding.Bones.Contains(i) && nodes[binding.Node].Rest.Scale is { X: < 0, Y: < 0, Z: < 0 })
                {
                    renderer = binding;
                    break;
                }
                if (renderer != null)
                    attached = globals[renderer.Node].Translation * 2 - attached;
                float4x4 global = globals[i];
                global.Translation = attached;
                globals[i] = global;
            }
            unrotatedGlobals[i] = globals[i];
            if (nodeRotations.TryGetValue(i, out var adjustment))
            {
                float4x4 native = NativeMatrix(globals[i]) * nativeRotation;
                float3 pivot = native.Translation;
                native *= float4x4.CreateTranslation(-pivot) * float4x4.CreateFromQuaternion(adjustment.Rotation) * float4x4.CreateTranslation(pivot);
                globals[i] = NativeMatrix(native * float4x4.Transpose(nativeRotation));
            }
        }
    }
    public void Sample(string? clipName, float time, IReadOnlyDictionary<string, float3>? scaleOverrides = null)
        => SampleInternal(clipName, time, scaleOverrides, null);
    internal void SampleHybrid(string? clipName, float time, bool[] rigidParts)
        => SampleInternal(clipName, time, null, rigidParts);
    private void SampleInternal(string? clipName, float time, IReadOnlyDictionary<string, float3>? scaleOverrides, bool[]? rigidParts)
    {
        SampleTransforms(clipName, time, scaleOverrides);
        foreach (var (part, initial) in spriteDefaults)
        {
            var selected = initial;
            if (clipName != null && BindAnimation(clipName) is { } animation)
            {
                var clip = animation.Clip;
                var sample = clip.Duration <= 0 ? 0 : clip.Loop ? time % clip.Duration : Math.Min(time, clip.Duration);
                Binding? binding = null;
                foreach (var candidate in bindings)
                if (candidate.Part == part)
                {
                    binding = candidate;
                    break;
                }
                foreach (var (curve, node) in animation.Objects)
                if (node == binding!.Node)
                    foreach (var key in curve.Keys)
                    if (key.Time <= sample)
                        selected = key.Reference;
            }
            if (spriteCurrent.GetValueOrDefault(part) == selected || !spriteAssets!.Assets.ContainsKey(selected))
                continue;
            var index = 0;
            while (bindings[index].Part != part)
                index++;
            if (spriteParts.TryGetValue((part, selected), out var cachedPart))
            {
                bindings[index] = cachedPart.Binding;
                Parts[part] = cachedPart.Part;
                spriteCurrent[part] = selected;
                continue;
            }
            if (!spriteFrames.TryGetValue(selected, out var frame))
            {
                var sprite = spriteAssets.Load<Sprite>(selected);
                if (sprite == null)
                    continue;
                var (positions, uvs, triangles) = sprite.GenerateGeometry();
                var vertices = positions.Zip(uvs, (p, uv) => new SceneVertex(new(p.X, p.Y, 0), float3.UnitZ, new(uv.X, uv.Y), float3.One)).ToArray();
                var texture = spriteAssets.Assets.TryGetValue(sprite.Texture, out var textureAsset) ? textureAsset.Path : sprite.Texture;
                spriteFrames[selected] = frame = (new(vertices, [triangles]), texture);
            }
            bindings[index] = bindings[index] with
            {
                Mesh = frame.Mesh
            };
            var previous = Parts[part];
            var count = frame.Mesh.Parts[0].Length;
            Parts[part] = new(previous.Material, previous.Settings with
            {
                Diffuse = frame.Texture
            }, spriteAssets.Resolve(frame.Texture), new SceneVertex[count], Enumerable.Range(0, count).Select(i => (uint)i).ToArray());
            spriteParts[(part, selected)] = (bindings[index], Parts[part]);
            spriteCurrent[part] = selected;
        }
        foreach (var binding in bindings)
        {
            var mesh = binding.Mesh;
            var part = Parts[binding.Part];
            var indices = mesh.Parts[binding.Submesh];
            part.Visible = part.RendererEnabled = animatedRenderers.Contains(binding.Node) ? enabledRenderers[binding.Node] : binding.Enabled;
            for (var ancestor = binding.Node; ancestor >= 0; ancestor = nodes[ancestor].Parent)
                part.Visible &= activeNodes[ancestor];
            if (rendererOverrides.TryGetValue(nodes[binding.Node].Id, out var visible))
                part.Visible &= visible;
            if (rigidParts?[binding.Part] == true)
                continue;
            var matrices = binding.SkinMatrices;
            var normalMatrices = binding.NormalMatrices;
            for (var b = 0; b < binding.Bones.Length; b++)
            {
                matrices[b] = b < mesh.BindPoses.Length && binding.Bones[b] >= 0 ? mesh.BindPoses[b] * globals[binding.Bones[b]] : globals[binding.Node];
                normalMatrices[b] = float4x4.Invert(matrices[b], out float4x4 inv) ? float4x4.Transpose(inv) : float4x4.Identity;
            }
            float4x4 rigid = globals[binding.Node];
            float4x4.Invert(rigid, out float4x4 inverse);
            float4x4 rigidNormal = float4x4.Transpose(inverse);
            part.Clockwise = rigid.GetDeterminant() > 0;
            var mirrorSkin = unitySkin && binding.Bones.Length > 0 && nodes[binding.Node].Rest.Scale is { X: < 0, Y: < 0, Z: < 0 };
            if (mirrorSkin)
                part.Clockwise = !part.Clockwise;
            for (var i = 0; i < indices.Length; i++)
            {
                var index = indices[i];
                var vertex = mesh.Vertices[index];
                if (binding.SpriteScale != float3.One)
                    vertex = vertex with
                    {
                        Position = vertex.Position * binding.SpriteScale
                    };
                float3 p = default, n = default;
                float total = 0;
                if (binding.Bones.Length > 0 && index < mesh.Weights.Length)
                foreach (var (bone, weight) in mesh.Weights[index])
                {
                    if (weight <= 0 || bone >= matrices.Length)
                        continue;
                    p += float3.Transform(vertex.Position, matrices[bone]) * weight;
                    n += float3.TransformNormal(vertex.Normal, normalMatrices[bone]) * weight;
                    total += weight;
                }
                if (total <= 0)
                {
                    p = float3.Transform(vertex.Position, rigid);
                    n = float3.TransformNormal(vertex.Normal, rigidNormal);
                }
                else
                {
                    p /= total;
                    n /= total;
                }
                // Unity's mirrored skinned renderer retains its negative scale
                // after skinning. The left-hand renderer uses (-1,-1,-1).
                if (total > 0 && mirrorSkin)
                {
                    p = rigid.Translation * 2 - p;
                    n = -n;
                }
                p.Z = -p.Z;
                n.Z = -n.Z;
                p = float3.Transform(p, nativeRotation);
                n = float3.TransformNormal(n, nativeRotation);
                if (n.LengthSquared() > 1e-12f)
                    n = float3.Normalize(n);
                else
                    n = float3.UnitY;
                part.Vertices[i] = vertex with
                {
                    Position = p,
                    Normal = n,
                    UV = new(vertex.UV.X, 1 - vertex.UV.Y)
                };
            }
        }
    }
}
