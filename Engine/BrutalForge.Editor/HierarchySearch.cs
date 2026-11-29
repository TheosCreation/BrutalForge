using System.Text.RegularExpressions;
using BrutalForge.Runtime.Documents;
using BrutalForge.Runtime.Scenes;

namespace BrutalForge.Editor;

internal sealed class HierarchySearch
{
    private static readonly Regex typeToken = new("""(?<!\S)t:\s*(?:"(?<type>[^"]+)"|(?<type>[^\s]+))""", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);
    private readonly string name;
    private readonly string[] types;

    internal HierarchySearch(string text)
    {
        types = typeToken.Matches(text).Select(m => m.Groups["type"].Value.Replace(" ", "", StringComparison.Ordinal)).ToArray();
        name = Regex.Replace(typeToken.Replace(text, ""), @"\s+", " ").Trim();
    }
    internal bool Matches(AssetNode node, string displayName)
    {
        if (!displayName.Contains(name, StringComparison.OrdinalIgnoreCase))
            return false;
        if (types.Length == 0)
            return true;
        var components = ComponentTypes(node).ToArray();
        return types.All(type => components.Any(component => component.Contains(type, StringComparison.OrdinalIgnoreCase)));
    }
    internal static string[] SearchableTypes(AssetNode node) => ComponentTypes(node).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    private static IEnumerable<string> ComponentTypes(AssetNode node)
    {
        var hasRenderer = false;
        foreach (var component in node.Children("component"))
        {
            var type = (string?)component.Property("type") ?? "";
            yield return type;
            if (type == "Engine.Renderer")
            {
                hasRenderer = true;
                var kind = RendererComponent.Kind(component);
                yield return "Engine." + (kind == RendererKind.Particle ? "ParticleSystem" : kind.ToString()) + "Renderer";
            }
            else if (RendererComponent.IsLegacy(type) && type != "Engine.MeshFilter")
            {
                hasRenderer = true;
                yield return "Engine.Renderer";
            }
        }
        // Imported/runtime documents can contain portable render records without authoring components.
        if (!hasRenderer)
        {
            foreach (var render in node.Children("render"))
            {
                yield return "Engine.Renderer";
                yield return (bool?)render.Property("skinned") == true || render.Child("skin") != null ? "Engine.SkinnedMeshRenderer" : "Engine.MeshRenderer";
            }
            if (node.Children("spriteRender").Any())
            {
                yield return "Engine.Renderer";
                yield return "Engine.SpriteRenderer";
            }
        }
        foreach (var collider in node.Children("collider"))
            yield return "Engine." + ((string?)collider.Property("type") ?? "Collider");
        if (node.Child("transform") != null)
            yield return "Engine.Transform";
        if (node.Child("rect-transform") != null || node.Name == "rect")
            yield return "Engine.RectTransform";
    }
}
