using System.Text.Json.Nodes;
using BrutalForge.Runtime.Documents;
using BrutalForge.Runtime.Assets;
using BrutalForge.Runtime.Scenes;
using Brutal.ImGuiApi;
using BrutalForge.Runtime.Events;
using BrutalForge.Runtime.Text;

namespace BrutalForge.Editor;

public sealed partial class EditorApp
{
    private void SynchronizeAuthoredFields(AssetNode component)
    {
        var template = AuthoredFieldTemplate((string?)component.Property("type"));
        if (template == null)
            return;
        var missing = ComponentValueSchema.MissingFields(component, template);
        var updated = new AssetNode(component);
        ComponentValueSchema.RefreshMetadata(updated, template);
        ComponentValueSchema.MarkRemovedFieldsHidden(updated, template);
        updated.Add(missing.Select(field => new AssetNode(field)));
        if (AssetNode.DeepEquals(component, updated))
            return;
        void Synchronize()
        {
            ComponentValueSchema.RefreshMetadata(component, template);
            ComponentValueSchema.MarkRemovedFieldsHidden(component, template);
            component.Add(missing);
        }
        // Schema fields are not authored data: on a scene object, selecting it must not make the scene unsaved or add an
        // undo step. Content assets, state graphs and animation recording keep their own change paths.
        if (drawingContentInspector && contentDocument != null || stateGraphEditingDocument != null && stateGraph != null
            || animationRecording && animationEditorOpen && animationEditorXml != null)
            Change(Synchronize);
        else
            document.Normalize(Synchronize);
    }
    /// <summary>Schema the inspector synchronizes a component against, or null when it has none (yet).</summary>
    private AssetNode? AuthoredFieldTemplate(string? type)
    {
        if (type == "Engine.UI.Button")
            return null; // Its optional settings are exposed by the dedicated inspector controls.
        var template = EditorComponents.Template(type);
        if (template == null)
        {
            if (projectComponentIndex?.IsCompleted != true)
                return null;
            BuildComponentCatalog();
            template = componentCatalog.FirstOrDefault(candidate => (string?)candidate.Template.Property("type") == type).Template;
        }
        return template;
    }
    private bool DrawAuthoredMember(AssetNode field, string key)
    {
        if ((bool?)field.Property("editorHidden") == true)
            return true;
        if (DrawEmbeddedAsset(field, key))
            return true;
        if (DrawComponentReference(field, key))
            return true;
        if ((string?)field.Property("authoring") != "json" || (string?)field.Property("type") == "event")
            return false;
        try
        {
            var type = ResolveMemberType((string?)field.Property("memberType") ?? throw new InvalidDataException("Missing member type."));
            if (field.Property("assetType") is { } assetType)
            {
                StateJsonValue((string?)field.Property("name") ?? "Value", JsonNode.Parse(field.Value), type, key,
                    node => Change(() => field.Value = node?.ToJsonString() ?? "null"), assetType.Value, clipboardField: field);
                return true;
            }
            StateJsonValue((string?)field.Property("name") ?? "Value", JsonNode.Parse(field.Value), type, key,
                node => Change(() => field.Value = node?.ToJsonString() ?? "null"), clipboardField: field);
        }
        catch (Exception error) { ImGui.TextWrapped(U8.Get("Invalid member schema or value: " + error.Message)); }
        return true;
    }

    private void DrawComponentEvent(AssetNode field, int index)
    {
        var name = (string?)field.Property("name") ?? "Event";
        if (!ImGui.TreeNode(U8.Get(FieldName(name))))
            return;
        DrawBusEventBinding(index, (string?)field.Property("bus") ?? IEventBus.ApplicationBus, (string?)field.Property("eventType") ?? "", field.Value,
            value => Change(() => field.SetProperty("bus", value)),
            value => Change(() => field.SetProperty("eventType", value)),
            value => Change(() => field.Value = value), value => field.Value = value);
        ImGui.TreePop();
    }

    private bool DrawComponentCollection(AssetNode field, string key)
    {
        if (DrawSerializedCollection(field, key))
            return true;
        var kind = (string?)field.Property("kind") ?? (string?)field.Property("type");
        if (kind is not ("list" or "dictionary"))
            return false;
        var element = (string?)field.Property("elementType");
        var keyType = (string?)field.Property("keyType");
        var valueType = (string?)field.Property("valueType");
        if (kind == "list" && element == null || kind == "dictionary" && (keyType == null || valueType == null))
            return false;
        try
        {
            var type = kind == "list" ? typeof(List<>).MakeGenericType(ResolveMemberType(element!))
                : typeof(Dictionary<,>).MakeGenericType(ResolveMemberType(keyType!), ResolveMemberType(valueType!));
            var schema = DescribePayloadType((string?)field.Property("name") ?? "Value", type, allowInlineObjects: true);
            var json = field.Value.Length == 0 ? kind == "list" ? "[]" : "{}" : field.Value;
            DrawRichEventPayload(schema, JsonNode.Parse(json), key, node => field.Value = node?.ToJsonString() ?? "null");
        }
        catch (Exception error) { ImGui.TextWrapped(U8.Get("Invalid collection schema or value: " + error.Message)); }
        return true;
    }

    internal static Type ResolveMemberType(string name)
    {
        name = name.Trim();
        name = BrutalForge.Runtime.NativeNumericsSerialization.ResolveLegacyName(name)?.FullName ?? name;
        var aliases = new Dictionary<string, Type>(StringComparer.OrdinalIgnoreCase)
        {
            ["string"] = typeof(string),
            ["bool"] = typeof(bool),
            ["int"] = typeof(int),
            ["long"] = typeof(long),
            ["float"] = typeof(float),
            ["double"] = typeof(double),
            ["decimal"] = typeof(decimal),
            ["Guid"] = typeof(Guid),
            ["Type"] = typeof(Type),
            ["object"] = typeof(object)
        };
        if (aliases.TryGetValue(name, out var alias))
            return alias;
        if (name.EndsWith("[]", StringComparison.Ordinal))
            return ResolveMemberType(name[..^2]).MakeArrayType();
        if (name.StartsWith("List<", StringComparison.Ordinal) && name.EndsWith('>'))
            return typeof(List<>).MakeGenericType(ResolveMemberType(name[5..^1]));
        if (name.StartsWith("Dictionary<", StringComparison.Ordinal) && name.EndsWith('>'))
        {
            var args = name[11..^1];
            var depth = 0;
            for (var i = 0; i < args.Length; i++)
            {
                if (args[i] == '<')
                    depth++;
                else if (args[i] == '>')
                    depth--;
                else if (args[i] == ',' && depth == 0)
                    return typeof(Dictionary<,>).MakeGenericType(ResolveMemberType(args[..i]), ResolveMemberType(args[(i + 1)..]));
            }
        }
        if (name.Contains(':'))
            return ProjectComponents.ResolveType(name) ?? EventStructPayload.ResolveTypeReference(name);
        return Type.GetType(name, false) ?? AppDomain.CurrentDomain.GetAssemblies().OrderBy(a => a.IsCollectible).Select(a => a.GetType(name, false)).FirstOrDefault(t => t != null)
            ?? throw new InvalidDataException("Unknown member type '" + name + "'. Use a full type name or assembly:type name.");
    }
}

internal static class ComponentValueSchema
{
    /// <summary>Additive schema refresh for existing components, including scalar fields introduced after authoring.</summary>
    internal static AssetNode[] MissingFields(AssetNode component, AssetNode template)
    {
        var existing = component.Children().Select(field => (string?)field.Property("name"))
            .Where(name => !string.IsNullOrWhiteSpace(name)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return template.Children()
            .Where(field => field.Name is "field" or "property"
                && (string?)field.Property("name") is { Length: > 0 } name && existing.Add(name))
            .Select(field => new AssetNode(field)).ToArray();
    }
    /// <summary>Refresh editor schema on existing scalar fields while retaining authored values and unknown enum values.</summary>
    internal static void RefreshMetadata(AssetNode component, AssetNode template)
    {
        foreach (var field in component.Children().Where(f => f.Name is "field" or "property"))
        {
            var schema = template.Children().FirstOrDefault(f => (string?)f.Property("name") == (string?)field.Property("name"));
            if (schema == null || schema.HasChildren || field.HasChildren) continue;
            if ((string?)schema.Property("authoring") == "json" && (string?)field.Property("authoring") != "json"
                && schema.Property("memberType") is { } memberType)
                field.Value = ImportedJsonValue(EditorApp.ResolveMemberType(memberType.Value), field.Value);
            field.SetProperty("editorHidden", null);
            foreach (var name in new[] { "type", "kind", "options", "assetType", "componentType", "authoring", "memberType", "referenceOverride", "elementType", "keyType", "valueType" })
                field.SetProperty(name, (string?)schema.Property(name));
            if (schema.Property("ref") != null && field.Property("ref") == null)
            {
                field.SetProperty("ref", field.Value);
                field.Value = "";
            }
        }
    }
    private static string ImportedJsonValue(Type type, string text)
    {
        object? value;
        if (type == typeof(Brutal.Numerics.float3)) value = SceneDocument.Vector(text);
        else if (type == typeof(Brutal.Numerics.float2) || type == typeof(Brutal.Numerics.float4) || type == typeof(Brutal.Numerics.floatQuat))
        {
            var numbers = BrutalForge.Runtime.Assets.GameAssetCatalog.Numbers(text, type == typeof(Brutal.Numerics.float2) ? 2 : 4);
            value = type == typeof(Brutal.Numerics.float2) ? (object)new Brutal.Numerics.float2(numbers[0], numbers[1])
                : type == typeof(Brutal.Numerics.float4) ? new Brutal.Numerics.float4(numbers[0], numbers[1], numbers[2], numbers[3])
                : new Brutal.Numerics.floatQuat(numbers[0], numbers[1], numbers[2], numbers[3]);
        }
        else if (type.IsEnum) value = Enum.Parse(type, text, true);
        else if (type.IsPrimitive || type == typeof(string) || type == typeof(decimal))
            value = Convert.ChangeType(text, type, System.Globalization.CultureInfo.InvariantCulture);
        else return text; // Existing structured values retain their serialized payload.
        return System.Text.Json.JsonSerializer.Serialize(value, type, AssetReferenceSerialization.ValueOptions());
    }

    internal static void MarkRemovedFieldsHidden(AssetNode component, AssetNode template)
    {
        var names = template.Children().Select(field => (string?)field.Property("name"))
            .Where(name => !string.IsNullOrWhiteSpace(name)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var field in component.Children().Where(field => field.Name is "field" or "property"))
        if ((string?)field.Property("name") is { } name && !names.Contains(name))
            field.SetProperty("editorHidden", "true");
    }
}
