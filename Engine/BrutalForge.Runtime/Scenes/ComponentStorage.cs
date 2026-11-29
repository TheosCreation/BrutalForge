using System.Globalization;
using System.Reflection;
using BrutalForge.Runtime.Documents;
using BrutalForge.Runtime.UI;
using BrutalForge.Runtime.Audio;
using Brutal.Numerics;


namespace BrutalForge.Runtime.Scenes;

// Existing geometry/import layouts are storage adapters. Values and defaults come from C# settings.
internal static class ComponentStorage
{
    internal static AssetNode ResolveTarget(Type type, AssetNode document)
    {
        if (type != typeof(Transform) || document.Name != "entity")
            return document;
        if (document.Child("transform") is { } existing)
            return existing;
        var target = new AssetNode("transform");
        document.Add(target);
        return target;
    }
    private static bool Native(object owner, AssetNode document) => owner is Transform && document.Name == "transform"
        || owner is RectTransform && document.Name is "rect-transform" or "rect";
    internal static AssetProperty? ReadAttribute(object owner, AssetNode document, string name) => Native(owner, document) ? document.Property(name) : null;
    internal static AssetNode? ReadField(object owner, AssetNode document, string name, Type type)
    {

        if (owner is AudioSource && name == "m_Resource")
        {
            var clip = Find(document, name);
            if (clip == null || ((string?)clip.Property("ref") ?? clip.Value).Length == 0)
                return Find(document, "m_audioClip");
        }
        if (Events.EventStructPayload.SequenceElement(type) != null && Find(document, name + ".Array.size") is { } size)
        {
            var count = int.TryParse(size.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed) ? Math.Clamp(parsed, 0, 100000) : 0;
            var result = new AssetNode("property");
            for (var i = 0; i < count; i++)
                result.Add(Find(document, $"{name}.Array.data[{i}]") is { } item ? new AssetNode(item) : new AssetNode("item"));
            return result;
        }
        return null;
    }
    internal static bool WriteField(object owner, AssetNode document, string name, Type type, object? value, Func<object, string> format)
    {
        if (!Native(owner, document))
            return false;
        if (owner is RectTransform && document.Property(name) == null
            && (name == "rotation" && value is float3 rotation && rotation == float3.Zero
                || name == "scale" && value is float3 scale && scale == float3.One))
            return true;
        document.SetProperty(name, value == null ? "" : format(value));
        return true;
    }
    internal static void PreserveLayout(object owner, AssetNode node, string name, Type type, object? value, bool reference, Func<object, string> format)
    {
        var element = Events.EventStructPayload.SequenceElement(type);
        if (element != null && (owner is RendererComponent || Find(node.Parent!, name + ".Array.size") != null))
        {
            var parent = node.Parent!;
            var items = node.Children().ToArray();
            var size = Find(parent, name + ".Array.size");
            if (size == null)
            {
                size = Field(name + ".Array.size", "Integer");
                parent.Add(size);
            }
            size.Value = items.Length.ToString(CultureInfo.InvariantCulture);
            for (var i = 0; i < items.Length; i++)
            {
                var key = $"{name}.Array.data[{i}]";
                var target = Find(parent, key);
                var data = new AssetNode(items[i]);
                data.Name = "field";
                data.SetProperty("name", key);
                data.SetProperty("kind", Kind((string?)data.Property("type") ?? "string"));
                if (reference)
                {
                    var id = data.Value;
                    data.Value = "";
                    data.SetProperty("ref", id);
                    data.SetProperty("kind", "ObjectReference");
                }
                if (target == null)
                    parent.Add(data);
                else if (!AssetNode.DeepEquals(target, data))
                    target.ReplaceWith(data);
            }
            foreach (var field in parent.Children().Where(field => ((string?)field.Property("name"))?.StartsWith(name + ".Array.data[", StringComparison.Ordinal) == true).ToArray())
            {
                var key = (string)field.Property("name")!;
                if (int.TryParse(key.AsSpan(name.Length + 12).TrimEnd(']'), out var index) && index >= items.Length)
                    field.Remove();
            }
            node.Remove();
            return;
        }
        if (owner is AnimatedImage && name == "frames" && value is Assets.Sprite[] sprites && sprites.All(sprite => sprite != null))
        {
            node.Value = string.Join(' ', sprites.Select(sprite => sprite.Id));
            node.SetProperty("type", "string");
        }
        if (owner is Dropdown && name == "options" && value is string[] options && options.All(option => !string.IsNullOrEmpty(option)))
        {
            node.Value = string.Join('|', options);
            node.SetProperty("type", "string");
        }
        if (owner is Navigation.NavigationVolume or RendererComponent || owner is Light or AudioSource && name.StartsWith("m_", StringComparison.Ordinal))
        {
            node.Name = "field";
            node.SetProperty("kind", Kind((string?)node.Property("type") ?? "string"));
            if (type.IsEnum && name.StartsWith("m_", StringComparison.Ordinal))
            {
                node.Value = Convert.ToInt64(value, CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture);
                node.SetProperty("enumNames", string.Join('|', Enum.GetNames(type)));
                node.SetProperty("enumValues", string.Join('|', Enum.GetValues(type).Cast<object>().Select(item => Convert.ToInt64(item, CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture))));
            }
        }
        if (owner is AudioSource && name == "m_Resource" && Find(node.Parent!, "m_audioClip") is { } alias)
        {
            alias.Value = "";
            alias.SetProperty("ref", (value as Assets.AssetObject)?.Id ?? "");
        }
    }
    private static AssetNode? Find(AssetNode node, string name) => node.Children().FirstOrDefault(child => (string?)child.Property("name") == name);
    private static AssetNode Field(string name, string kind) => new("field", new AssetProperty("name", name), new AssetProperty("kind", kind));
    private static string Kind(string kind) => kind.ToLowerInvariant() switch { "float" => "Float", "int" => "Integer", "bool" => "Boolean", "enum" => "Enum", "color" => "Color", "vector" => "float4", "vector2" or "float2" => "float2", "vector3" or "float3" => "float3", "vector4" or "float4" => "float4", "quaternion" or "floatquat" => "floatQuat", "vector2int" or "int2" => "int2", "vector3int" or "int3" => "int3", "vector4int" or "int4" => "int4", "bounds" => "Bounds", _ => kind };
}
