using BrutalForge.Runtime.Documents;

namespace BrutalForge.Runtime.Scenes;

// Imported component fields and their portable render records describe the same
// object. Keep them in sync when a prefab is edited, without running scripts.
/// <summary>Prefab Rendering.</summary>
/// <remarks>Full reference: <seealso href="file:///C:/Users/Theo/RiderProjects/HelloBrutal/.build/ScriptReference/BrutalForge.Runtime.Scenes.PrefabRendering.html">Open in Script Reference</seealso>.</remarks>
public static class PrefabRendering
{
    private static string Field(AssetNode? component, string name, string fallback = "") => component?.Children().FirstOrDefault(p => (string?)p.Property("name") == name) is { } field ? (string?)field.Property("ref") ?? field.Value : fallback;
    public static void Synchronize(AssetNode document)
    {
        RendererComponent.Upgrade(document);
        foreach (var entity in document.DescendantsAndSelf("entity"))
        {
            var components = entity.Children("component").ToArray();
            var meshRenderer = components.FirstOrDefault(c => RendererComponent.Is(c, RendererKind.Mesh) || RendererComponent.Is(c, RendererKind.SkinnedMesh));
            var mesh = meshRenderer;
            if (meshRenderer != null && mesh?.Children().Any(p => (string?)p.Property("name") == "m_Mesh") == true)
            {
                var meshRef = Field(mesh, "m_Mesh");
                var render = entity.Child("render");
                if (render == null)
                {
                    render = new("render");
                    entity.Add(render);
                }
                render.SetProperty("mesh", meshRef);
                render.SetProperty("enabled", meshRef.Length > 0 && Enabled(meshRenderer));
                render.SetProperty("selected", true);
                render.SetProperty("skinned", RendererComponent.Kind(meshRenderer) == RendererKind.SkinnedMesh);
                if (render.Property("world") == null && entity.Child("transform")?.Property("world") is { } world)
                    render.SetProperty("world", world.Value);
                var fields = meshRenderer.Children().Where(p => ((string?)p.Property("name"))?.StartsWith("m_Materials.Array.data[", StringComparison.Ordinal) == true).ToArray();
                if (fields.Length > 0 || Field(meshRenderer, "m_Materials.Array.size") == "0")
                {
                    var existing = render.Children("material").ToArray();
                    var ordered = fields.OrderBy(p => Index((string)p.Property("name")!)).ToArray();
                    for (var i = 0; i < ordered.Length; i++)
                    {
                        var material = i < existing.Length ? existing[i] : new AssetNode("material");
                        material.SetProperty("ref", (string?)ordered[i].Property("ref") ?? "");
                        if (material.Parent == null)
                            render.Add(material);
                    }
                    foreach (var extra in existing.Skip(ordered.Length))
                        extra.Remove();
                }
                if (RendererComponent.Kind(meshRenderer) == RendererKind.SkinnedMesh)
                {
                    var bones = meshRenderer.Children().Where(p => ((string?)p.Property("name"))?.StartsWith("m_Bones.Array.data[", StringComparison.Ordinal) == true).OrderBy(p => Index((string)p.Property("name")!)).ToArray();
                    if (bones.Length > 0 || Field(meshRenderer, "m_Bones.Array.size") == "0")
                    {
                        var skin = render.Child("skin");
                        if (skin == null)
                        {
                            skin = new("skin");
                            render.Add(skin);
                        }
                        skin.ReplaceChildren(bones.Select(b => new AssetNode("bone", new AssetProperty("ref", (string?)b.Property("ref") ?? ""))));
                    }
                }
            }
            var sprite = components.FirstOrDefault(c => RendererComponent.Is(c, RendererKind.Sprite));
            if (sprite != null && sprite.Children().Any(p => (string?)p.Property("name") == "m_Sprite"))
            {
                var spriteRef = Field(sprite, "m_Sprite");
                var render = entity.Child("spriteRender");
                if (render == null)
                {
                    render = new("spriteRender");
                    entity.Add(render);
                }
                render.SetProperty("sprite", spriteRef);
                render.SetProperty("enabled", spriteRef.Length > 0 && Enabled(sprite));
                render.SetProperty("color", Field(sprite, "m_Color", "1 1 1 1"));
                render.SetProperty("selected", true);
                render.SetProperty("flipX", Field(sprite, "m_FlipX", "false"));
                render.SetProperty("flipY", Field(sprite, "m_FlipY", "false"));
                render.SetProperty("material", Field(sprite, "m_Materials.Array.data[0]"));
                if (render.Property("world") == null && entity.Child("transform")?.Property("world") is { } world)
                    render.SetProperty("world", world.Value);
            }
            if (components.Any(c => (string?)c.Property("type") == "Engine.Renderer"))
            {
                if (meshRenderer == null)
                foreach (var render in entity.Children("render"))
                {
                    render.SetProperty("enabled", false);
                    render.SetProperty("selected", false);
                }
                if (sprite == null)
                foreach (var render in entity.Children("spriteRender"))
                {
                    render.SetProperty("enabled", false);
                    render.SetProperty("selected", false);
                }
            }
        }
    }
    private static bool Enabled(AssetNode component) => (bool?)component.Property("enabled") != false && (!bool.TryParse(Field(component, "m_Enabled"), out var value) || value);
    private static int Index(string name) => int.TryParse(name.AsSpan(name.LastIndexOf('[') + 1).TrimEnd(']'), out var value) ? value : 0;
}
