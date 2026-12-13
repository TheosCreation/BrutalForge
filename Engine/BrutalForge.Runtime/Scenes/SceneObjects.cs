using Brutal.Numerics;
using BrutalForge.Runtime.Documents;
using BrutalForge.Runtime.UI;

namespace BrutalForge.Runtime.Scenes;

// Legacy flat UI files are an import format. Editing uses the same entities as every other scene.
/// <summary>Scene Objects.</summary>
/// <remarks>Full reference: <seealso href="https://deviousdevs.co.nz/brutalforge/reference/BrutalForge.Runtime.Scenes.SceneObjects.html">Open in Script Reference</seealso>.</remarks>
public static class SceneObjects
{
    /// <summary>
    /// Child node of a prefab instance holding the source prefab's root entity (JSON) as it was when the instance was made or
    /// last updated. Editors merge prefab changes made since then into the instance; players never do.
    /// </summary>
    public const string PrefabBaseline = "prefab-baseline";
    /// <summary>Clones a prefab with fresh identities while preserving source IDs for instance overrides and refresh.</summary>
    public static AssetNode ClonePrefab(AssetNode source)
    {
        var instance = CloneHierarchy(source);
        var original = source;
        for (var copy = instance; copy != null; copy = copy.NextInSubtree(instance), original = original!.NextInSubtree(source))
        {
            if (copy.Name != "entity")
                continue;
            copy.SetProperty("prefabSource", (string?)original!.Property("id"));
            copy.Property("activeInHierarchy")?.Remove();
            if (copy.Child("transform") is { } transform && transform.Property("world") == null) transform.SetProperty("native", "true");
        }
        return instance;
    }
    internal static AssetNode CloneHierarchy(AssetNode source)
    {
        var copy = new AssetNode(source);
        Dictionary<string, string>? ids = null;
        CollectCloneIds(copy, ref ids);
        if (ids != null)
            RemapCloneIds(copy, ids);
        return copy;
    }

    /// <summary>Clones complete hierarchies with fresh identities and remapped internal references.</summary>
    public static AssetNode[] CloneHierarchy(IEnumerable<AssetNode> nodes)
    {
        var copies = nodes.Select(node => new AssetNode(node)).ToArray();
        Dictionary<string, string>? ids = null;
        foreach (var copy in copies)
            CollectCloneIds(copy, ref ids);
        if (ids != null)
            foreach (var copy in copies)
                RemapCloneIds(copy, ids);
        return copies;
    }

    private static void CollectCloneIds(AssetNode root, ref Dictionary<string, string>? ids)
    {
        for (var node = root; node != null; node = node.NextInSubtree(root))
        {
            if (node.Property("id") is not { } id)
                continue;
            ids ??= new(StringComparer.Ordinal);
            ref var replacement = ref System.Runtime.InteropServices.CollectionsMarshal.GetValueRefOrAddDefault(ids, id.Value, out var exists);
            if (!exists)
                replacement = Guid.NewGuid().ToString("N");
        }
    }

    private static void RemapCloneIds(AssetNode root, Dictionary<string, string> ids)
    {
        for (var element = root; element != null; element = element.NextInSubtree(root))
        {
            foreach (var attribute in element.PropertySpan)
                if (ids.TryGetValue(attribute.Value, out var replacement)) attribute.Value = replacement;
            if (!element.HasChildren && ids.TryGetValue(element.Value, out var reference)) element.Value = reference;
        }
    }
    public static bool Has(AssetNode entity, string type) => entity.Children("component").Any(c => BuiltinComponents.Normalize((string?)c.Property("type") ?? "") == BuiltinComponents.Normalize(type));
    public static bool Canvas(AssetNode entity) => Has(entity, "Engine.Canvas") || Has(entity, "Engine.UI.Canvas");
    public static AssetNode? CanvasFor(AssetNode entity) => entity.AncestorsAndSelf("entity").FirstOrDefault(Canvas);
    public static AssetNode? RectData(AssetNode entity)
    {
        if (entity.Child("rect-transform") is { } rect)
            return rect;
        var component = entity.Children("component").FirstOrDefault(c => (string?)c.Property("type") == "Engine.RectTransform");
        if (component == null)
            return null;
        string Field(string name, string fallback) => component.Children("field").FirstOrDefault(f => (string?)f.Property("name") == name)?.Value ?? fallback;
        return new("rect-transform", new AssetProperty("anchorMin", Field("m_AnchorMin", "0 0")), new AssetProperty("anchorMax", Field("m_AnchorMax", "0 0")), new AssetProperty("pivot", Field("m_Pivot", ".5 .5")), new AssetProperty("position", Field("m_AnchoredPosition", "0 0")), new AssetProperty("sizeDelta", Field("m_SizeDelta", "160 30")));
    }
    public static void SetRectTransform(AssetNode entity, bool rect)
    {
        if (entity.Name != "entity")
            throw new InvalidOperationException("Select a scene object.");
        var transform = entity.Child("transform");
        if (transform == null)
        {
            transform = new("transform", new AssetProperty("position", "0 0 0"), new AssetProperty("rotation", "0 0 0 1"), new AssetProperty("scale", "1 1 1"));
            entity.AddFirst(transform);
        }
        if (rect)
        {
            if (RectData(entity) != null)
                return;
            float3 position = SceneTransform.ReadPosition(transform);
            var value = new RectTransform { AnchorMin = new(.5f), AnchorMax = new(.5f), SizeDelta = Canvas(entity) ? new(1920, 1080) : new(160, 30), Position = new(position.X, position.Y), Rotation = Euler(ReadRotation(transform)), Scale = SceneDocument.Vector((string?)transform.Property("scale"), float3.One) };
            if (entity.Ancestors("entity").FirstOrDefault(e => RectData(e) != null) is { } parent)
                value.Position -= ResolveRect(parent).Size * (new float2(.5f) - RectTransform.From(RectData(parent)!).Pivot);
            var data = new AssetNode("rect-transform");
            value.Write(data);
            entity.Add(data);
        }
        else
        {
            if (RectData(entity) is { } data)
            {
                var value = RectTransform.From(data);
                float3 position = LocalPosition(entity);
                transform.SetProperty("position", SceneDocument.Text(position));
                if (data.Property("rotation") != null)
                {
                    floatQuat rotation = floatQuat.CreateFromYawPitchRoll(value.Rotation.Y * MathF.PI / 180, value.Rotation.X * MathF.PI / 180, value.Rotation.Z * MathF.PI / 180);
                    transform.SetProperty("rotation", FormattableString.Invariant($"{rotation.X:R} {rotation.Y:R} {rotation.Z:R} {rotation.W:R}"));
                }
                if (data.Property("scale") != null)
                    transform.SetProperty("scale", SceneDocument.Text(value.Scale));
            }
            entity.Children("rect-transform").Remove();
            entity.Children("component").Where(c => (string?)c.Property("type") == "Engine.RectTransform").Remove();
        }
    }
    public static floatQuat ReadRotation(AssetNode? transform)
        => floatQuat.Normalize(SceneTransform.ReadLocalRotation(transform));
    public static float3 Euler(floatQuat rotation) => new float3(MathF.Asin(Math.Clamp(2 * (rotation.W * rotation.X - rotation.Y * rotation.Z), -1, 1)), MathF.Atan2(2 * (rotation.W * rotation.Y + rotation.X * rotation.Z), 1 - 2 * (rotation.X * rotation.X + rotation.Y * rotation.Y)), MathF.Atan2(2 * (rotation.W * rotation.Z + rotation.X * rotation.Y), 1 - 2 * (rotation.X * rotation.X + rotation.Z * rotation.Z))) * 180 / MathF.PI;
    public static Rect ResolveRect(AssetNode entity)
        => UiLayoutSystem.Resolve(entity);
    public static Rect ResolveRectWithoutLayout(AssetNode entity)
    {
        var parent = entity.Ancestors("entity").FirstOrDefault(e => RectData(e) != null);
        var bounds = parent == null ? new Rect(float2.Zero, new(1920, 1080)) : ResolveRect(parent);
        return RectData(entity) is { } data ? RectTransform.From(data).Resolve(bounds) : bounds;
    }
    public static float3 LocalPosition(AssetNode entity)
    {
        float3 position = SceneTransform.ReadPosition(entity.Child("transform"));
        if (entity.Child("rect-transform") is not { } data || Canvas(entity))
            return position;
        var rect = RectTransform.From(data);
        var parent = entity.Ancestors("entity").FirstOrDefault(e => RectData(e) != null);
        var offset = parent == null ? rect.Position : rect.Position + ResolveRect(parent).Size * (rect.AnchorMin + (rect.AnchorMax - rect.AnchorMin) * rect.Pivot - RectTransform.From(RectData(parent)!).Pivot);
        return new(offset.X, offset.Y, position.Z);
    }
    public static AssetNode ImportLayout(AssetNode layout)
    {
        if (layout.Name != "ui-layout")
            return new(layout);
        if ((int?)layout.Property("version") != 1)
            throw new InvalidDataException("Unsupported UI layout version.");
        var scene = new AssetNode("scene", new AssetProperty("version", 1), new AssetProperty("name", (string?)layout.Property("name") ?? "Main Menu"));
        scene.Add(layout.Properties().Where(a => a.Name is not ("version" or "name" or "complete")).Select(a => new AssetProperty(a)));
        var canvasId = "__ui_canvas__";
        while (layout.Descendants().Properties("id").Any(a => a.Value == canvasId))
            canvasId += "_";
        var canvas = new AssetNode("entity", new AssetProperty("id", canvasId), new AssetProperty("name", "Canvas"), new AssetProperty("active", true), new AssetNode("component", new AssetProperty("type", "Engine.Canvas"), new AssetNode("property", new AssetProperty("name", "referenceResolution"), new AssetProperty("type", "vector2"), "1920 1080")));
        SetRectTransform(canvas, true);
        scene.Add(canvas);
        var nodes = new Dictionary<string, AssetNode>();
        foreach (var source in layout.Children("rect"))
        {
            var id = (string)source.Property("id")!;
            if (!nodes.TryAdd(id, new AssetNode("entity", new AssetProperty("id", id), new AssetProperty("name", (string?)source.Property("name") ?? id), new AssetProperty("active", (bool?)source.Property("active") ?? true))))
                throw new InvalidDataException("Duplicate UI object: " + id);
            var entity = nodes[id];
            var rect = new AssetNode("rect-transform");
            RectTransform.From(source, true).Write(rect);
            entity.Add(new AssetNode("transform", new AssetProperty("position", "0 0 0"), new AssetProperty("rotation", "0 0 0 1"), new AssetProperty("scale", "1 1 1")), rect);
            var kind = (string?)source.Property("kind") ?? "text";
            entity.SetProperty("uiKind", kind);
            if (kind != "container")
            {
                var text = new AssetNode("component", new AssetProperty("type", "Engine.UI.Text"),
                    new AssetNode("property", new AssetProperty("name", "text"), new AssetProperty("type", "string"), (string?)source.Property("text") ?? ""),
                    new AssetNode("property", new AssetProperty("name", "fontSize"), new AssetProperty("type", "float"), (string?)source.Property("fontSize") ?? "30"));
                foreach (var (name, type) in new[] { ("autoSize", "bool"), ("maxSize", "float"), ("minSize", "float") })
                    if (source.Property(name) is { } property)
                        text.Add(new AssetNode("property", new AssetProperty("name", name), new AssetProperty("type", type), property.Value));
                entity.Add(text);
            }
            if (kind == "button")
                entity.Add(new AssetNode("component", new AssetProperty("type", "Engine.UI.Button")));
            // Unknown extension components are retained during migration.
            entity.Add(source.Children("component").Select(c => new AssetNode(c)));
        }
        foreach (var source in layout.Children("rect"))
        {
            var entity = nodes[(string)source.Property("id")!];
            var parent = (string?)source.Property("parent") ?? "";
            if (parent.Length == 0)
                canvas.Add(entity);
            else
            {
                if (!nodes.TryGetValue(parent, out var owner))
                    throw new InvalidDataException("Missing UI parent: " + parent);
                var seen = new HashSet<string> { (string)source.Property("id")! };
                var cursor = source;
                while (((string?)cursor.Property("parent")) is { Length: > 0 } next)
                {
                    if (!seen.Add(next))
                        throw new InvalidDataException("UI hierarchy cycle.");
                    cursor = layout.Children("rect").First(e => (string?)e.Property("id") == next);
                }
                owner.Add(entity);
            }
        }
        scene.Add(layout.Children().Where(e => e.Name != "rect").Select(e => new AssetNode(e)));
        return scene;
    }
    public static AssetNode ExportLayout(AssetNode scene)
    {
        if (scene.Name == "ui-layout")
            return new(scene);
        if (scene.Name != "scene" && scene.Name != "level" && scene.Name != "prefab")
            throw new InvalidDataException("Expected a scene or UI layout.");
        var layout = new AssetNode("ui-layout", new AssetProperty("version", 1), new AssetProperty("complete", true));
        foreach (var entity in scene.Descendants("entity"))
        {
            var canvas = CanvasFor(entity);
            if (canvas == null || RectData(entity) is not { } data)
                continue;
            var parent = entity.Ancestors("entity").FirstOrDefault(e => CanvasFor(e) != null && RectData(e) != null);
            var enabled = entity.AncestorsAndSelf("entity").TakeWhile(e => e != parent).All(e => (bool?)e.Property("active") != false) && (!Canvas(entity) || entity.Children("component").Where(c => (string?)c.Property("type") is "Engine.Canvas" or "Engine.UI.Canvas").All(c => (bool?)c.Property("enabled") != false));
            var rect = new AssetNode("rect", new AssetProperty("id", (string)entity.Property("id")!), new AssetProperty("parent", (string?)parent?.Property("id") ?? ""), new AssetProperty("active", enabled));
            RectTransform.From(data).Write(rect, true);
            var text = entity.Children("component").FirstOrDefault(c => (string?)c.Property("type") == "Engine.UI.Text");
            var button = entity.Children("component").FirstOrDefault(c => (string?)c.Property("type") == "Engine.UI.Button");
            var buttonLabel = button?.Children("property").FirstOrDefault(p => (string?)p.Property("name") == "label");
            string Value(string name, string fallback)
            {
                var labelName = name == "text" ? "content" : name;
                var value = buttonLabel?.Children("property").FirstOrDefault(p => (string?)p.Property("name") == labelName)?.Value;
                value ??= button?.Children().FirstOrDefault(f => (string?)f.Property("name") == name)?.Value;
                if (string.IsNullOrEmpty(value) && name == "text")
                    value = text?.Children().FirstOrDefault(f => (string?)f.Property("name") == name)?.Value;
                return value ?? text?.Children().FirstOrDefault(f => (string?)f.Property("name") == name)?.Value ?? fallback;
            }
            var kind = button != null ? "button" : text == null ? "container" : (string?)entity.Property("uiKind") is "prompt" ? "prompt" : "text";
            rect.SetProperty("kind", kind);
            rect.SetProperty("text", Value("text", ""));
            rect.SetProperty("fontSize", Value("fontSize", "30"));
            rect.SetProperty("autoSize", Value("autoSize", "false"));
            rect.SetProperty("maxSize", Value("maxSize", Value("fontSize", "30")));
            rect.SetProperty("minSize", Value("minSize", "1"));
            layout.Add(rect);
        }
        return layout;
    }
    public static void UpdateLayout(AssetNode scene, AssetNode layout)
    {
        foreach (var rect in layout.Children("rect"))
        {
            var entity = scene.Descendants("entity").FirstOrDefault(e => (string?)e.Property("id") == (string?)rect.Property("id"));
            if (entity == null)
                continue;
            if (entity.Child("rect-transform") is { } data)
                RectTransform.From(rect, true).Write(data);
            entity.SetProperty("active", (bool?)rect.Property("active") ?? true);
            var text = entity.Children("component").FirstOrDefault(c => (string?)c.Property("type") == "Engine.UI.Text");
            var button = entity.Children("component").FirstOrDefault(c => (string?)c.Property("type") == "Engine.UI.Button");
            var label = button?.Children("property").FirstOrDefault(p => (string?)p.Property("name") == "label");
            foreach (var name in new[] { "text", "fontSize", "autoSize", "maxSize", "minSize" })
            {
                var value = (string?)rect.Property(name);
                if (value == null)
                    continue;
                var labelName = name == "text" ? "content" : name;
                var property = label?.Children("property").FirstOrDefault(p => (string?)p.Property("name") == labelName)
                    ?? text?.Children().FirstOrDefault(p => (string?)p.Property("name") == name);
                if (property != null)
                    property.Value = value;
            }
        }
    }
    public static void Reparent(AssetNode entity, AssetNode? parent, AssetNode scene)
    {
        if (parent != null && (parent.Name != "entity" || parent == entity || parent.Ancestors().Contains(entity) || !parent.Ancestors().Contains(scene)))
            throw new InvalidOperationException("An object cannot be parented to itself or its children.");
        var rectData = RectData(entity);
        float2 rectSize = rectData == null ? float2.Zero : ResolveRect(entity).Size;
        float4x4 world = SceneDocument.World(entity);
        float4x4 parentWorld = parent == null ? float4x4.Identity : SceneDocument.World(parent);
        if (!float4x4.Invert(parentWorld, out float4x4 inverse) || !float4x4.Decompose(world * inverse, out float3 scale, out floatQuat rotation, out float3 position))
            throw new InvalidOperationException("Parent transform is singular.");
        entity.Remove();
        (parent ?? scene).Add(entity);
        var transform = entity.Child("transform")!;
        transform.SetProperty("position", SceneDocument.Text(position));
        transform.SetProperty("rotation", FormattableString.Invariant($"{rotation.X:R} {rotation.Y:R} {rotation.Z:R} {rotation.W:R}"));
        transform.SetProperty("scale", SceneDocument.Text(scale));
        if (rectData is { } data)
        {
            var rect = RectTransform.From(data);
            var owner = entity.Ancestors("entity").FirstOrDefault(e => RectData(e) != null);
            float2 parentSize = owner == null ? new float2(1920, 1080) : ResolveRect(owner).Size;
            rect.SizeDelta = rectSize - parentSize * (rect.AnchorMax - rect.AnchorMin);
            var anchor = owner == null ? float2.Zero : parentSize * (rect.AnchorMin + (rect.AnchorMax - rect.AnchorMin) * rect.Pivot - RectTransform.From(RectData(owner)!).Pivot);
            rect.Position = new float2(position.X, position.Y) - anchor;
            rect.Rotation = Euler(rotation);
            rect.Scale = scale;
            rect.Write(data);
            if (data.Parent == null && entity.Children("component").FirstOrDefault(c => (string?)c.Property("type") == "Engine.RectTransform") is { } component)
            {
                foreach (var (attribute, field) in new[] { ("anchorMin", "m_AnchorMin"), ("anchorMax", "m_AnchorMax"), ("pivot", "m_Pivot"), ("position", "m_AnchoredPosition"), ("sizeDelta", "m_SizeDelta") })
                {
                    var value = component.Children("field").FirstOrDefault(e => (string?)e.Property("name") == field);
                    if (value != null)
                        value.Value = (string)data.Property(attribute)!;
                }
            }
        }
    }
}
