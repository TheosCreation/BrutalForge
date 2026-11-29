using System.Text.Json;
using System.Text.Json.Nodes;
using Brutal.ImGuiApi;
using BrutalForge.Runtime.Text;

namespace BrutalForge.Editor;

public sealed partial class EditorApp
{
    private readonly ImInputString eventTypeReferenceSearch = new(256);
    private static JsonNode? DefaultPayloadMember(EventPayloadField field) => field.Kind switch
    {
        "bool" => JsonValue.Create(false),
        "int" or "float" or "number" => JsonValue.Create(0),
        "string" => JsonValue.Create(""),
        "enum" => JsonValue.Create(field.Options.FirstOrDefault() ?? "0"),
        "list" => new JsonArray(),
        "dictionary" => new JsonObject(),
        "struct" => new JsonObject(field.Children.Select(f => new KeyValuePair<string, JsonNode?>(f.Name, DefaultPayloadMember(f)))),
        _ => null
    };
    private void ClearPayloadBuffers(string prefix)
    {
        foreach (var key in buffers.Keys.Where(k => k.StartsWith(prefix, StringComparison.Ordinal)).ToArray())
            buffers.Remove(key);
    }
    private void DrawRichEventPayload(EventPayloadField field, JsonNode? value, string key, Action<JsonNode?> write)
    {
        Draw(field, value?.DeepClone(), key, write);
        void Draw(EventPayloadField schema, JsonNode? node, string path, Action<JsonNode?> set)
        {
            ImGui.PushID(U8.Get(path));
            if (schema.Kind == "reference")
            {
                FieldLabel(schema.Name);
                var id = node is JsonObject reference ? reference["$ref"]?.ToString() ?? "" : "";
                ReferenceControl(id, next => Change(() => set(next.Length == 0 ? null : new JsonObject { ["$ref"] = next })));
            }
            else if (schema.Kind == "type")
            {
                FieldLabel(schema.Name);
                var id = node?.ToString() ?? "";
                var label = eventTypeSources.FirstOrDefault(candidate => candidate.Id == id).Label;
                if (ImGui.BeginCombo("##type-reference"u8, U8.Get(label ?? (id.Length == 0 ? "Select script/type" : "Missing: " + id))))
                {
                    ImGui.InputTextWithHint("##type-search"u8, "Search scripts and types..."u8, eventTypeReferenceSearch);
                    if (ImGui.Selectable("None"u8, id.Length == 0))
                        Change(() => set(null));
                    var filter = eventTypeReferenceSearch.ToString();
                    foreach (var candidate in eventTypeSources.Where(candidate => candidate.Label.Contains(filter, StringComparison.OrdinalIgnoreCase)).OrderBy(candidate => candidate.Label, StringComparer.Ordinal).Take(200))
                        if (ImGui.Selectable(U8.Get(candidate.Label + "##" + candidate.Id), candidate.Id == id))
                            Change(() => set(JsonValue.Create(candidate.Id)));
                    ImGui.EndCombo();
                }
            }
            else if (schema.Kind == "list")
            {
                var list = node as JsonArray ?? new JsonArray();
                if (ImGui.TreeNodeEx(U8.Get(schema.Name + " (" + list.Count + ")###list"), ImGuiTreeNodeFlags.DefaultOpen))
                {
                    for (var i = 0; i < list.Count; i++)
                    {
                        var index = i;
                        ImGui.PushID(index);
                        if (ImGui.SmallButton("-"u8))
                        {
                            Change(() => { list.RemoveAt(index); set(list); });
                            ClearPayloadBuffers(path);
                            ImGui.PopID();
                            break;
                        }
                        if (ImGui.IsItemHovered())
                            ImGui.SetTooltip("Remove element"u8);
                        ImGui.SameLine();
                        Draw(schema.Element! with
                        {
                            Name = "Element " + index
                        }, list[index], path + "/" + index, next => { list[index] = next; set(list); });
                        ImGui.PopID();
                    }
                    if (ImGui.SmallButton("Add Element"u8))
                        Change(() => { list.Add(DefaultPayloadMember(schema.Element!)); set(list); });
                    ImGui.TreePop();
                }
            }
            else if (schema.Kind == "dictionary")
            {
                var map = node as JsonObject ?? new JsonObject();
                if (ImGui.TreeNodeEx(U8.Get(schema.Name + " (" + map.Count + ")###dictionary"), ImGuiTreeNodeFlags.DefaultOpen))
                {
                    foreach (var name in map.Select(p => p.Key).ToArray())
                    {
                        ImGui.PushID(U8.Get(name));
                        var inputKey = path + "/key/" + name;
                        void Rename(string next)
                        {
                            if (next == name || map.ContainsKey(next))
                                return;
                            var item = map[name];
                            map.Remove(name);
                            map.Add(next, item);
                            set(map);
                            ClearPayloadBuffers(path);
                        }
                        if (schema.KeyKind == "choice")
                        {
                            FieldLabel("Key");
                            if (ImGui.BeginCombo("##key"u8, U8.Get(name)))
                            {
                                foreach (var option in schema.KeyOptions)
                                {
                                    ImGui.BeginDisabled(option != name && map.ContainsKey(option));
                                    if (ImGui.Selectable(U8.Get(option), name == option))
                                        Change(() => Rename(option));
                                    ImGui.EndDisabled();
                                }
                                ImGui.EndCombo();
                            }
                        }
                        else
                            Input(inputKey, "Key", name, Rename);
                        if (buffers.TryGetValue(inputKey, out var draft) && draft.ToString() != name && map.ContainsKey(draft.ToString()))
                            ImGui.TextWrapped("That key already exists."u8);
                        if (ImGui.SmallButton("Remove Entry"u8))
                        {
                            Change(() => { map.Remove(name); set(map); });
                            ClearPayloadBuffers(path);
                            ImGui.PopID();
                            break;
                        }
                        if (map.ContainsKey(name))
                            Draw(schema.Element!, map[name], path + "/value/" + name, next => { map[name] = next; set(map); });
                        ImGui.Separator();
                        ImGui.PopID();
                    }
                    ImGui.BeginDisabled(schema.KeyKind == "choice" && schema.KeyOptions.All(map.ContainsKey));
                    if (ImGui.SmallButton("Add Entry"u8))
                        Change(() =>
                        {
                            var number = 0;
                            string name;
                            if (schema.KeyKind == "choice")
                                name = schema.KeyOptions.First(option => !map.ContainsKey(option));
                            else if (schema.KeyKind == "guid")
                                name = Guid.NewGuid().ToString();
                            else
                            do
                            {
                                name = schema.KeyKind == "string" ? "Key" + number++ : (number++).ToString(System.Globalization.CultureInfo.InvariantCulture);
                            } while (map.ContainsKey(name));
                            map.Add(name, DefaultPayloadMember(schema.Element!));
                            set(map);
                        });
                    ImGui.EndDisabled();
                    ImGui.TreePop();
                }
            }
            else if (schema.Kind == "struct")
            {
                var data = node as JsonObject ?? (JsonObject)DefaultPayloadMember(schema)!;
                if (ImGui.TreeNode(U8.Get(schema.Name)))
                {
                    foreach (var child in schema.Children)
                        Draw(child, data[child.Name], path + "/" + child.Name, next => { data[child.Name] = next; set(data); });
                    ImGui.TreePop();
                }
            }
            else if (schema.Kind == "bool")
            {
                FieldLabel(schema.Name);
                var enabled = node?.ToString().Equals("true", StringComparison.OrdinalIgnoreCase) == true;
                if (ImGui.Checkbox("##value"u8, ref enabled))
                    Change(() => set(JsonValue.Create(enabled)));
            }
            else if (schema.Kind == "int")
            {
                FieldLabel(schema.Name);
                var number = int.TryParse(node?.ToString(), out var parsed) ? parsed : 0;
                if (ImGui.InputInt("##value"u8, ref number))
                    Change(() => set(JsonValue.Create(number)));
            }
            else if (schema.Kind == "float")
            {
                FieldLabel(schema.Name);
                var number = float.TryParse(node?.ToString(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var parsed) ? parsed : 0;
                if (ImGui.DragFloat("##value"u8, ref number, .1f))
                    Change(() => set(JsonValue.Create(number)));
            }
            else if (schema.Kind == "enum")
            {
                FieldLabel(schema.Name);
                var selected = node?.ToString() ?? "";
                if (ImGui.BeginCombo("##value"u8, U8.Get(selected)))
                {
                    foreach (var option in schema.Options)
                    if (ImGui.Selectable(U8.Get(option), selected == option))
                        Change(() => set(JsonValue.Create(option)));
                    ImGui.EndCombo();
                }
            }
            else if (schema.Kind == "number")
            {
                Input(path, schema.Name + " (" + schema.TypeName + ")", node?.ToString() ?? "0", text =>
                {
                    try
                    {
                        var number = JsonNode.Parse(text);
                        if (number?.GetValueKind() == JsonValueKind.Number)
                            set(number);
                    }
                    catch (JsonException) { }
                });
            }
            else if (schema.Kind == "string")
                Input(path, schema.Name, node?.ToString() ?? "", text => set(JsonValue.Create(text)));
            else
                ImGui.TextWrapped(U8.Get(schema.Name + ": unsupported payload type " + schema.TypeName));
            ImGui.PopID();
        }
    }
}
