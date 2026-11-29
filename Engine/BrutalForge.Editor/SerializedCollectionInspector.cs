using System.Text.Json.Nodes;
using Brutal.ImGuiApi;
using BrutalForge.Runtime.Assets;
using BrutalForge.Runtime.Documents;
using BrutalForge.Runtime.Events;
using BrutalForge.Runtime.Scenes;
using BrutalForge.Runtime.Text;

namespace BrutalForge.Editor;

public sealed partial class EditorApp
{
    private bool DrawSerializedCollection(AssetNode field, string key, Action? edited = null)
    {
        if (!SerializedCollectionAuthoring.TryType(field, out var type))
            return false;
        var element = EventStructPayload.SequenceElement(type)!;
        var name = (string?)field.Property("name") ?? "Items";
        var values = SerializedCollectionAuthoring.Read(field, type);
        ImGui.PushID(U8.Get(key));
        var expanded = ImGui.TreeNode(U8.Get(FieldName(name)));
        InspectorFieldContextMenu(field, edited);
        if (expanded)
        {
            void Save(bool structure = false)
            {
                Change(() => { SerializedCollectionAuthoring.Write(field, type, values); edited?.Invoke(); });
                if (structure)
                    buffers.Clear();
            }
            var size = values.Count;
            FieldLabel("Size");
            if (ImGui.InputInt("##size"u8, ref size))
            {
                size = Math.Clamp(size, 0, 100000);
                while (values.Count > size)
                    values.RemoveAt(values.Count - 1);
                while (values.Count < size)
                    values.Add(DefaultStateValue(element));
                Save(true);
            }
            for (var i = 0; i < values.Count; i++)
            {
                ImGui.PushID(i);
                var index = i;
                StateJsonValue("Element " + i, values[i], element, key + "/" + i, value => { values[index] = value; Save(); },
                    (string?)field.Property("assetType"));
                ImGui.BeginDisabled(i == 0);
                if (ImGui.SmallButton("Move Up"u8))
                {
                    var first = values[i - 1]?.DeepClone();
                    values[i - 1] = values[i]?.DeepClone();
                    values[i] = first;
                    Save(true);
                }
                ImGui.EndDisabled();
                ImGui.SameLine();
                ImGui.BeginDisabled(i == values.Count - 1);
                if (ImGui.SmallButton("Move Down"u8))
                {
                    var next = values[i + 1]?.DeepClone();
                    values[i + 1] = values[i]?.DeepClone();
                    values[i] = next;
                    Save(true);
                }
                ImGui.EndDisabled();
                ImGui.SameLine();
                if (ImGui.SmallButton("Remove"u8))
                {
                    values.RemoveAt(i--);
                    Save(true);
                }
                ImGui.PopID();
            }
            if (ImGui.SmallButton("Add Element"u8))
            {
                values.Add(DefaultStateValue(element));
                Save(true);
            }
            ImGui.TreePop();
        }
        ImGui.PopID();
        return true;
    }
}

// The editor works on identities and values, so opening this inspector never loads assets or mutates source.
internal static class SerializedCollectionAuthoring
{
    internal static bool TryType(AssetNode field, out Type type)
    {
        type = null!;
        var component = field.Ancestors("component").FirstOrDefault();
        var implementation = component == null ? null : BuiltinComponents.Resolve((string?)component.Property("type"))?.Class;
        if (implementation != null)
        {
            var current = implementation;
            foreach (var node in field.AncestorsAndSelf().TakeWhile(node => node != component).Reverse())
            {
                if (EventStructPayload.SequenceElement(current) is { } element)
                {
                    current = element;
                    continue;
                }
                var member = Member(current, (string?)node.Property("name") ?? node.Name);
                if (member == null)
                {
                    current = null!;
                    break;
                }
                current = member.Type;
            }
            if (current != null && EventStructPayload.SequenceElement(current) is { } item && SupportedElement(item))
            {
                type = current;
                return true;
            }
        }
        if (field.Property("elementType") is { } metadata)
        {
            var element = metadata.Value.Contains(':') ? EventStructPayload.ResolveTypeReference(metadata.Value)
                : Type.GetType(metadata.Value, false) ?? AppDomain.CurrentDomain.GetAssemblies().Select(assembly => assembly.GetType(metadata.Value, false)).FirstOrDefault(value => value != null);
            if (element != null && SupportedElement(element))
            {
                type = element.MakeArrayType();
                return true;
            }
        }
        return false;
    }

    private static bool SupportedElement(Type type)
    {
        type = Nullable.GetUnderlyingType(type) ?? type;
        return type == typeof(string) || type.IsPrimitive || type == typeof(decimal) || type.IsEnum
            || typeof(AssetObject).IsAssignableFrom(type)
            || EventStructPayload.SequenceElement(type) is { } nested && SupportedElement(nested);
    }

    private static string Name(ComponentMemberSchema member) => member.Name;
    private static ComponentMemberSchema? Member(Type type, string name)
    {
        if (!GeneratedComponentSchemas.TryGet(type, out var members))
            return null;
        foreach (var member in members)
        {
            if (Name(member) == name)
                return member;
            if (member.Attribute.Flatten)
            {
                var nested = Member(member.Type, name);
                if (nested != null)
                    return nested;
            }
        }
        return null;
    }

    internal static JsonArray Read(AssetNode field, Type type)
    {
        var element = EventStructPayload.SequenceElement(type) ?? throw new ArgumentException("A collection type is required.", nameof(type));
        var values = new JsonArray();
        if (field.HasChildren)
        foreach (var item in field.Children())
            values.Add(ReadValue(item, element));
        else if (field.Value.Length > 0)
        foreach (var value in field.Value.Split(element == typeof(string) ? '|' : ' ', StringSplitOptions.RemoveEmptyEntries))
            values.Add(ReadValue(new AssetNode("item", value), element));
        return values;
    }

    private static JsonNode? ReadValue(AssetNode node, Type type)
    {
        if ((string?)node.Property("null") == "true")
            return null;
        type = Nullable.GetUnderlyingType(type) ?? type;
        if (EventStructPayload.SequenceElement(type) != null)
            return Read(node, type);
        if (typeof(AssetObject).IsAssignableFrom(type))
            return JsonValue.Create((string?)node.Property("ref") ?? node.Value);
        if (type == typeof(string) || type == typeof(char) || type.IsEnum)
            return JsonValue.Create(node.Value);
        if (type.IsPrimitive || type == typeof(decimal))
            return JsonNode.Parse(node.Value.Length == 0 ? "0" : node.Value.ToLowerInvariant());
        throw new InvalidDataException("This collection needs its structured member inspector.");
    }

    internal static void Write(AssetNode field, Type type, JsonArray values)
    {
        var element = EventStructPayload.SequenceElement(type) ?? throw new ArgumentException("A collection type is required.", nameof(type));
        var scalar = !field.HasChildren && ((string?)field.Property("type") ?? (string?)field.Property("kind")) == "string";
        field.Property("null")?.Remove();
        if (scalar && (element == typeof(string) || typeof(AssetObject).IsAssignableFrom(element))
            && values.All(value => value is JsonValue text && text.TryGetValue<string>(out var content) && content.Length > 0))
        {
            field.Value = string.Join(element == typeof(string) ? '|' : ' ', values.Select(value => value?.GetValue<string>() ?? ""));
            return;
        }
        field.Value = "";
        field.SetProperty("type", "array");
        field.SetProperty("elementType", element.FullName ?? element.Name);
        foreach (var value in values)
        {
            var item = new AssetNode("item");
            WriteValue(item, element, value);
            field.Add(item);
        }
    }
    private static void WriteValue(AssetNode node, Type type, JsonNode? value)
    {
        if (typeof(AssetObject).IsAssignableFrom(type))
        {
            node.SetProperty("type", "ObjectReference");
            node.SetProperty("assetType", new AssetReferenceAttribute().TypeFor(type));
            node.SetProperty("ref", value?.GetValue<string>() ?? "");
            return;
        }
        if (value == null)
        {
            node.SetProperty("null", "true");
            return;
        }
        type = Nullable.GetUnderlyingType(type) ?? type;
        if (value is JsonArray array)
        {
            node.SetProperty("type", "array");
            Write(node, type, array);
            return;
        }
        node.SetProperty("type", type == typeof(string) ? "string" : type == typeof(bool) ? "bool" : type == typeof(int) ? "int" : type.IsEnum ? "enum" : "float");
        node.Value = type == typeof(string) || type == typeof(char) || type.IsEnum ? value.GetValue<string>() : value.ToJsonString();
    }
}
