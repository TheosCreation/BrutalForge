using System.Text.Json;
using System.Text.Json.Nodes;
using BrutalForge.Runtime.Documents;
using BrutalForge.Runtime.Assets;
using BrutalForge.Runtime.Scenes;

namespace BrutalForge.Editor;

public sealed partial class EditorApp
{
    private bool DrawCodeAsset(AssetNode document, Action? edited = null)
    {
        var type = CodeAsset.Implementation((string?)document.Property("type"));
        if (type == null)
            return false;
        var defaults = GeneratedComponentSchemas.TryCreate(type, out var instance) && instance is CodeAsset asset
            ? asset.ToDocument() : throw new InvalidDataException($"Code asset type {type.FullName} has no generated factory.");
        var settings = CodeAsset.Settings(type).ToDictionary(member => member.Name, StringComparer.Ordinal);
        foreach (var template in defaults.Children())
        {
            var name = (string)template.Property("name")!;
            if (!settings.TryGetValue(name, out var property))
                continue;
            var memberType = property.Type;
            var reference = SerializationRules.IsAsset(memberType) && SerializationRules.IsReference(property);
            var current = document.Children().FirstOrDefault(f => (f.Name == "field" || f.Name == "property") && (string?)f.Property("name") == name) ?? template;
            var text = (string?)current.Property("ref") ?? current.Value;
            var value = reference && current.Property("ref") != null ? JsonValue.Create(text)
                : (string?)current.Property("authoring") == "json" || (string?)current.Property("kind") == "Json" ? JsonNode.Parse(text)
                : JsonSerializer.SerializeToNode(Convert.ChangeType(text, memberType, System.Globalization.CultureInfo.InvariantCulture), memberType, CodeAsset.JsonOptions);
            if (name == "Texture" && memberType == typeof(string))
            {
                FieldLabel("Texture");
                ReferenceControl(text, s => Change(() =>
                {
                    var next = new AssetNode(template);
                    next.Value = JsonSerializer.Serialize(s, CodeAsset.JsonOptions);
                    if (current != template)
                        current.ReplaceWith(next);
                    else
                        document.Add(next);
                    edited?.Invoke();
                }), "Engine.Texture2D");
                continue;
            }
            DrawJsonSerializedMember(FieldName(name), value, property, "code-asset/" + name, node => Change(() =>
            {
                var next = new AssetNode(template);
                if (next.Property("ref") != null)
                    next.SetProperty("ref", node?.GetValue<string>() ?? "");
                else
                    next.Value = (string?)next.Property("authoring") == "json" || (string?)next.Property("kind") == "Json"
                    ? node?.ToJsonString() ?? "null"
                    : node is JsonValue scalar && scalar.TryGetValue<string>(out var s) ? s : node?.ToJsonString() ?? "";
                if (current != template)
                    current.ReplaceWith(next);
                else
                    document.Add(next);
                edited?.Invoke();
            }), current == template ? null : current, edited);
        }
        return true;
    }
}
