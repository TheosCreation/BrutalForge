using BrutalForge.Runtime.Documents;
using BrutalForge.Runtime.Assets;

namespace BrutalForge.Runtime.Scenes;

// Document operations used by import and editor workflows. Defaults come from the serialized C# fields.
public sealed partial class RendererComponent
{
    public const string KindField = nameof(RendererType);
    private static readonly Dictionary<string, RendererKind> legacy = new(StringComparer.Ordinal)
    {
        ["Engine.MeshRenderer"] = RendererKind.Mesh,
        ["Engine.SkinnedMeshRenderer"] = RendererKind.SkinnedMesh,
        ["Engine.SpriteRenderer"] = RendererKind.Sprite,
        ["Engine.LineRenderer"] = RendererKind.Line,
        ["Engine.TrailRenderer"] = RendererKind.Trail,
        ["Engine.ParticleSystemRenderer"] = RendererKind.Particle
    };
    public static bool IsLegacy(string type) => legacy.ContainsKey(type) || type == "Engine.MeshFilter";
    public static RendererKind Kind(AssetNode component) => Enum.TryParse<RendererKind>(Field(component, KindField)?.Value, true, out var kind) ? kind : RendererKind.Mesh;
    private static bool IsRenderer(AssetNode component) => BuiltinComponents.Normalize((string?)component.Property("type") ?? "") == BuiltinComponents.TypeId<RendererComponent>();
    public static bool Is(AssetNode component, RendererKind kind) => IsRenderer(component) && Kind(component) == kind;
    public static GameComponentData? Find(AssetNode? entity, RendererKind kind) => entity?.Children("component").Where(c => Is(c, kind)).Select(c => new GameComponentData(c)).FirstOrDefault();
    public static GameComponentData? FindInChildren(AssetNode? entity, RendererKind kind, bool includeInactive = false)
    {
        if (entity == null)
            return null;
        foreach (var candidate in entity.DescendantsAndSelf("entity"))
        {
            if (!includeInactive && candidate.AncestorsAndSelf("entity").Any(e => (bool?)e.Property("active") == false))
                continue;
            if (Find(candidate, kind) is { } renderer)
                return renderer;
        }
        return null;
    }
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<RendererKind, AssetNode> defaults = new();
    private static AssetNode Defaults(RendererKind kind) => defaults.GetOrAdd(kind, static selected =>
    {
        var component = new RendererComponent { RendererType = selected }.Document;
        component.SetProperty("type", BuiltinComponents.TypeId<RendererComponent>());
        Field(component, KindField)!.SetProperty("options", string.Join('|', Enum.GetNames<RendererKind>()));
        return component;
    });
    private static AssetNode CreateRendererDocument(RendererKind kind) => new(Defaults(kind));
    public static AssetNode? Field(AssetNode component, string name) => component.Children().FirstOrDefault(f => (string?)f.Property("name") == name);
    public static void ResizeArray(AssetNode component, string prefix, int count, string kind = "ObjectReference", string initial = "")
    {
        count = Math.Clamp(count, 0, 1024);
        var size = Field(component, prefix + ".Array.size");
        if (size == null)
        {
            size = new("field", new AssetProperty("name", prefix + ".Array.size"), new AssetProperty("kind", "Integer"));
            component.Add(size);
        }
        size.Value = count.ToString(System.Globalization.CultureInfo.InvariantCulture);
        foreach (var field in component.Children().Where(f => ((string?)f.Property("name"))?.StartsWith(prefix + ".Array.data[", StringComparison.Ordinal) == true).ToArray())
            if (int.TryParse(((string)field.Property("name")!).AsSpan(prefix.Length + 12).TrimEnd(']'), out var index) && index >= count)
                field.Remove();
        for (var i = 0; i < count; i++)
        {
            var name = $"{prefix}.Array.data[{i}]";
            if (Field(component, name) != null)
                continue;
            var field = new AssetNode("field", new AssetProperty("name", name), new AssetProperty("kind", kind), initial);
            if (kind == "ObjectReference")
                field.SetProperty("ref", initial);
            component.Add(field);
        }
    }
    public static void SetKind(AssetNode component, RendererKind kind)
    {
        var selector = Field(component, KindField);
        if (selector == null)
        {
            selector = new AssetNode(Field(Defaults(kind), KindField)!);
            component.AddFirst(selector);
        }
        selector.Value = kind.ToString();
        EnsureFields(component);
    }
    public static void EnsureFields(AssetNode component)
    {
        var kind = Kind(component);
        foreach (var initial in Defaults(kind).Children())
        {
            var name = (string?)initial.Property("name") ?? "";
            var array = name.IndexOf(".Array.", StringComparison.Ordinal);
            var visibilityName = name.EndsWith(".Array.size", StringComparison.Ordinal)
                ? name[..^".Array.size".Length] + ".Array.data[0]" : name;
            if (!VisibleField(component, visibilityName) || Field(component, name) != null)
                continue;
            if (array >= 0 && !name.EndsWith(".Array.size", StringComparison.Ordinal))
            {
                var size = Field(component, name[..array] + ".Array.size");
                if (size != null && int.TryParse(size.Value, out var count)
                    && int.TryParse(name.AsSpan(name.LastIndexOf('[') + 1).TrimEnd(']'), out var index) && index >= count)
                    continue;
            }
            component.Add(new AssetNode(initial));
        }
        foreach (var size in component.Children().Where(field => ((string?)field.Property("name"))?.EndsWith(".Array.size", StringComparison.Ordinal) == true).ToArray())
        {
            var prefix = ((string)size.Property("name")!)[..^".Array.size".Length];
            if (!VisibleField(component, prefix + ".Array.data[0]") || !int.TryParse(size.Value, out var count))
                continue;
            var prototype = Field(Defaults(kind), prefix + ".Array.data[0]");
            if (prototype == null)
                continue;
            for (var i = 0; i < Math.Clamp(count, 0, 1024); i++)
            {
                var name = $"{prefix}.Array.data[{i}]";
                if (Field(component, name) != null)
                    continue;
                var item = new AssetNode(prototype);
                item.SetProperty("name", name);
                component.Add(item);
            }
        }
    }
    public static bool VisibleField(AssetNode component, string name)
    {
        if (name.EndsWith(".Array.size", StringComparison.Ordinal))
            return false;
        if (name == KindField || name.StartsWith("m_Materials.Array.", StringComparison.Ordinal))
            return true;
        return Kind(component) switch
        {
            RendererKind.Mesh => name is "m_Mesh" or "m_CastShadows" or "m_ReceiveShadows",
            RendererKind.SkinnedMesh => name is "m_Mesh" or "m_CastShadows" or "m_ReceiveShadows" or "m_RootBone" or "m_UpdateWhenOffscreen" || name.StartsWith("m_Bones.Array.", StringComparison.Ordinal) || name.StartsWith("m_BlendShapeWeights.Array.", StringComparison.Ordinal),
            RendererKind.Sprite => name is "m_Sprite" or "m_Color" or "m_FlipX" or "m_FlipY" or "m_SortingOrder" or "m_SortingLayerID" or "m_DrawMode" or "m_Size",
            RendererKind.Line => name is "m_UseWorldSpace" or "m_Loop" || name.StartsWith("m_Positions.Array.", StringComparison.Ordinal) || name.StartsWith("m_Parameters.", StringComparison.Ordinal),
            RendererKind.Trail => name is "m_Time" or "m_MinVertexDistance" or "m_Emitting" or "m_Autodestruct" || name.StartsWith("m_Parameters.", StringComparison.Ordinal),
            RendererKind.Particle => name is "m_RenderMode" or "m_MinParticleSize" or "m_MaxParticleSize" or "m_SortingFudge" or "m_CameraVelocityScale" || name == "m_Mesh" && Field(component, "m_RenderMode")?.Value == "4",
            _ => false
        };
    }
    public static void Upgrade(AssetNode document)
    {
        var remap = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var entity in document.DescendantsAndSelf("entity"))
        {
            var filter = entity.Children("component").FirstOrDefault(c => (string?)c.Property("type") == "Engine.MeshFilter");
            AssetNode? meshRenderer = null;
            foreach (var component in entity.Children("component").ToArray())
            {
                if (IsRenderer(component))
                    component.SetProperty("type", BuiltinComponents.TypeId<RendererComponent>());
                if (legacy.TryGetValue((string?)component.Property("type") ?? "", out var kind))
                {
                    component.SetProperty("type", BuiltinComponents.TypeId<RendererComponent>());
                    // Imported fields are retained for round-tripping, but only the selected mode's fields are shown.
                    if (kind == RendererKind.Mesh && filter != null)
                    {
                        foreach (var field in filter.Children().Where(f => (string?)f.Property("name") == "m_Mesh"))
                            if (Field(component, "m_Mesh") == null)
                                component.Add(new AssetNode(field));
                    }
                    if (kind == RendererKind.SkinnedMesh && Field(component, "m_Bones.Array.size") == null)
                        ImportBones(component, entity.Child("render"));
                    SetKind(component, kind);
                }
                if (Is(component, RendererKind.Mesh) || Is(component, RendererKind.SkinnedMesh))
                    meshRenderer ??= component;
            }
            if (filter != null && meshRenderer != null)
            {
                if (filter.Property("id") is { } old && meshRenderer.Property("id") is { } replacement)
                    remap[old.Value] = replacement.Value;
                filter.Remove();
            }
            if (filter?.Parent != null)
            {
                meshRenderer = CreateRendererDocument(RendererKind.Mesh);
                meshRenderer.SetProperty("id", (string?)filter.Property("id") ?? (string?)entity.Property("id") + "::renderer-mesh");
                meshRenderer.SetProperty("enabled", (bool?)entity.Child("render")?.Property("enabled") ?? false);
                if (Field(filter, "m_Mesh") is { } mesh)
                {
                    Field(meshRenderer, "m_Mesh")!.ReplaceWith(new AssetNode(mesh));
                }
                filter.ReplaceWith(meshRenderer);
            }
            if (!entity.Children("component").Any(IsRenderer))
            {
                var renderCount = 0;
                var spriteCount = 0;
                foreach (var render in entity.Children().Where(e => e.Name == "render" || e.Name == "spriteRender").ToArray())
                {
                    var component = CreateRendererDocument(render.Name == "render" ? RendererKind.Mesh : RendererKind.Sprite);
                    // Imported multi-material meshes carry one render record per submesh; each needs its own component id.
                    var ordinal = render.Name == "render" ? renderCount++ : spriteCount++;
                    component.SetProperty("id", (string?)entity.Property("id") + "::renderer-" + render.Name + (ordinal > 0 ? "-" + ordinal : ""));
                    component.SetProperty("enabled", (bool?)render.Property("enabled") ?? true);
                    if (render.Name == "render")
                    {
                        Field(component, "m_Mesh")!.SetProperty("ref", (string?)render.Property("mesh") ?? "");
                        var materials = render.Children("material").ToArray();
                        ResizeArray(component, "m_Materials", materials.Length);
                        for (var i = 0; i < materials.Length; i++)
                            Field(component, $"m_Materials.Array.data[{i}]")!.SetProperty("ref", (string?)materials[i].Property("ref") ?? "");
                        if (render.Child("skin") != null)
                        {
                            SetKind(component, RendererKind.SkinnedMesh);
                            ImportBones(component, render);
                        }
                    }
                    else
                    {
                        Field(component, "m_Sprite")!.SetProperty("ref", (string?)render.Property("sprite") ?? "");
                        Field(component, "m_Color")!.Value = (string?)render.Property("color") ?? "1 1 1 1";
                    }
                    entity.Add(component);
                }
            }
            foreach (var component in entity.Children("component").Where(IsRenderer))
                EnsureFields(component);
        }
        if (remap.Count > 0)
        foreach (var reference in document.DescendantsAndSelf().Properties("ref"))
        if (remap.TryGetValue(reference.Value, out var id))
            reference.Value = id;
        foreach (var baseline in document.Descendants("prefab-defaults"))
        {
            var original = AssetNode.Parse(baseline.Value);
            var upgraded = new AssetNode(original);
            Upgrade(upgraded);
            if (!AssetNode.DeepEquals(original, upgraded))
                baseline.Value = upgraded.ToJson();
        }
    }
    private static void ImportBones(AssetNode component, AssetNode? render)
    {
        var bones = render?.Child("skin")?.Children("bone").ToArray();
        if (bones == null)
            return;
        ResizeArray(component, "m_Bones", bones.Length);
        for (var i = 0; i < bones.Length; i++)
            Field(component, $"m_Bones.Array.data[{i}]")!.SetProperty("ref", (string?)bones[i].Property("ref") ?? "");
    }
}
