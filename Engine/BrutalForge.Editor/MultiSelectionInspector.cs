using System.Globalization;
using Brutal.Numerics;
using System.Text.Json.Nodes;
using BrutalForge.Runtime;
using BrutalForge.Runtime.Documents;
using Brutal.ImGuiApi;
using BrutalForge.Runtime.Events;
using BrutalForge.Runtime.Scenes;
using BrutalForge.Runtime.Text;
using BrutalForge.Runtime.UI;

namespace BrutalForge.Editor;

public sealed partial class EditorApp
{
    private sealed record SharedComponent(string Type, int Occurrence, AssetNode[] Values);

    private static SharedComponent[] CommonComponents(AssetNode[] nodes)
    {
        if (nodes.Length < 2)
            return [];
        var seen = new Dictionary<string, int>(StringComparer.Ordinal);
        var shared = new List<SharedComponent>();
        foreach (var component in nodes[0].Children("component"))
        {
            var type = (string?)component.Property("type") ?? "";
            var occurrence = seen.TryGetValue(type, out var count) ? count : 0;
            seen[type] = occurrence + 1;
            if (type is "Engine.Transform" or "Engine.RectTransform")
                continue;
            var others = nodes.Skip(1).Select(node => node.Children("component").Where(c => (string?)c.Property("type") == type).Skip(occurrence).FirstOrDefault()).ToArray();
            if (others.All(c => c != null))
                shared.Add(new(type, occurrence, [component, .. others!]));
        }
        return shared.ToArray();
    }
    private void EditShared(AssetNode[] elements, Action<AssetNode> edit) => Change(() =>
    {
        foreach (var element in elements)
        {
            edit(element);
            var component = element.Name == "component" ? element : element.Ancestors("component").FirstOrDefault();
            if ((string?)component?.Property("type") == "Engine.Renderer")
            {
                RendererComponent.EnsureFields(component);
                if (component.Parent is { } entity)
                    PrefabRendering.Synchronize(entity);
            }
        }
    });
    private static AssetNode[]? MatchingFields(AssetNode[] components, AssetNode field)
    {
        var name = (string?)field.Property("name");
        if (name == null)
            return null;
        var occurrence = field.SiblingsBefore().Count(e => e.Name == field.Name && (string?)e.Property("name") == name);
        var matches = components.Select(component => component.Children(field.Name).Where(e => (string?)e.Property("name") == name).Skip(occurrence).FirstOrDefault()).ToArray();
        return matches.All(e => e != null) ? matches.Select(e => e!).ToArray() : null;
    }
    private void DrawSharedComponents(AssetNode[] nodes)
    {
        DrawSharedTransforms(nodes);
        var groups = CommonComponents(nodes);
        if (groups.Length == 0)
        {
            ImGui.TextDisabled("No other components are shared by every selected object."u8);
            return;
        }
        ImGui.SeparatorText("Shared Components"u8);
        foreach (var group in groups)
        {
            ImGui.PushID(U8.Get(group.Type + "/" + group.Occurrence));
            var title = ComponentName(group.Type) + (group.Occurrence == 0 ? "" : " #" + (group.Occurrence + 1));
            if (ImGui.CollapsingHeader(U8.Get(title)))
            {
                var enabled = group.Values.All(c => (bool?)c.Property("enabled") != false);
                var mixedEnabled = group.Values.Any(c => (bool?)c.Property("enabled") == false) && group.Values.Any(c => (bool?)c.Property("enabled") != false);
                FieldLabel(mixedEnabled ? "Enabled (mixed)" : "Enabled");
                if (ImGui.Checkbox("##enabled"u8, ref enabled))
                    EditShared(group.Values, c =>
                    {
                        c.SetProperty("enabled", enabled);
                        var native = c.Children().FirstOrDefault(f => (string?)f.Property("name") == "m_Enabled");
                        if (native != null)
                            native.Value = enabled.ToString().ToLowerInvariant();
                    });
                var fieldIndex = 0;
                foreach (var field in group.Values[0].Children().Where(e => e.Name is var n && (n == "field" || n == "property") && !InternalField((string?)e.Property("name") ?? ""))
                    .Where(e => group.Type != "Engine.Renderer" || group.Values.All(c => RendererComponent.VisibleField(c, (string?)e.Property("name") ?? "")))
                    .Where(e => group.Type != "Engine.UI.Button" || !ClickBinding.Fields.Contains((string?)e.Property("name"))
                        && ((string?)e.Property("name")) is not ("background" or "buttonColor" or "hoverColor" or "pressedColor" or "disabledColor"))
                    .Where(e => group.Type != "Engine.UI.Toggle" || (string?)e.Property("name") != "color").ToArray())
                {
                    if (MatchingFields(group.Values, field) is not { } matches)
                        continue;
                    ImGui.PushID(fieldIndex++);
                    DrawSharedField(matches, group.Type + "/" + group.Occurrence + "/" + (string?)field.Property("name"));
                    ImGui.PopID();
                }
                if (group.Type == "Engine.UI.Button")
                {
                    DrawSharedButtonBackground(group.Values);
                    DrawSharedButtonColors(group.Values);
                    DrawSharedButtonBinding(group.Values);
                }
                if (group.Type == "Engine.UI.Toggle")
                    DrawSharedToggleColors(group.Values);
            }
            ImGui.PopID();
        }
    }
    private void DrawSharedTransforms(AssetNode[] nodes)
    {
        nodes = nodes.Where(node => !IsPrefabRoot(node)).ToArray();
        if (nodes.Length == 0)
            return;
        if (nodes.All(node => RectData(node) != null))
        {
            if (!ImGui.CollapsingHeader("Rect Transform##multi-rect"u8))
                return;
            var values = nodes.Select(node => RectTransform.From(RectData(node)!, TopLeft)).ToArray();
            Pair("Position", r => r.Position, (r, v) => r.Position = v);
            Pair("Size Delta", r => r.SizeDelta, (r, v) => r.SizeDelta = v);
            Pair("Anchor Min", r => r.AnchorMin, (r, v) => r.AnchorMin = v);
            Pair("Anchor Max", r => r.AnchorMax, (r, v) => r.AnchorMax = v);
            Pair("Pivot", r => r.Pivot, (r, v) => r.Pivot = v);
            void Pair(string label, Func<RectTransform, float2> read, Action<RectTransform, float2> assign)
            {
                var first = read(values[0]);
                var mixed = values.Skip(1).Any(rect => read(rect) != first);
                ImGui.PushID(U8.Get(label));
                FieldLabel(label + (mixed ? " (mixed)" : ""));
                var edit = new float2(first.X, first.Y);
                if (ImGui.DragFloat2("##value"u8, ref edit, .1f))
                    Change(() =>
                    {
                        for (var i = 0; i < nodes.Length; i++)
                        {
                            assign(values[i], new(edit.X, edit.Y));
                            WriteRect(nodes[i], values[i]);
                        }
                    });
                ImGui.PopID();
            }
            return;
        }
        if (!nodes.All(node => node.Name == "entity" && RectData(node) == null && node.Child("transform") != null))
            return;
        if (!ImGui.CollapsingHeader("Transform##multi-transform"u8))
            return;
        void Vector(string key, string label, float3 fallback)
        {
            var values = nodes.Select(node => SceneDocument.Vector((string?)node.Child("transform")!.Property(key), fallback)).ToArray();
            var mixed = values.Skip(1).Any(value => value != values[0]);
            var edit = new float3(values[0].X, values[0].Y, values[0].Z);
            ImGui.PushID(U8.Get(key));
            FieldLabel(label + (mixed ? " (mixed)" : ""));
            if (ImGui.DragFloat3("##value"u8, ref edit, .05f))
            {
                Change(() =>
                {
                    foreach (var node in nodes)
                    {
                        node.Child("transform")!.SetProperty(key, SceneDocument.Text(new float3(edit.X, edit.Y, edit.Z)));
                        Rebuild(node);
                    }
                });
                foreach (var node in nodes)
                    PreviewAuthoredTransform(node);
            }
            ImGui.PopID();
        }
        Vector("position", "Position", float3.Zero);
        var quaternions = nodes.Select(node => ParseRotation((string?)node.Child("transform")!.Property("rotation"))).ToArray();
        var firstRotation = quaternions[0];
        float3 euler = EulerDegrees(firstRotation);
        var rotation = new float3(euler.X, euler.Y, euler.Z);
        ImGui.PushID("rotation"u8);
        FieldLabel("Rotation" + (quaternions.Skip(1).Any(value => value != firstRotation) ? " (mixed)" : ""));
        if (ImGui.DragFloat3("##value"u8, ref rotation, .5f))
        {
            Change(() =>
            {
                floatQuat q = floatQuat.CreateFromYawPitchRoll(rotation.Y * MathF.PI / 180, rotation.X * MathF.PI / 180, rotation.Z * MathF.PI / 180);
                var text = FormattableString.Invariant($"{q.X:R} {q.Y:R} {q.Z:R} {q.W:R}");
                foreach (var node in nodes)
                {
                    node.Child("transform")!.SetProperty("rotation", text);
                    Rebuild(node);
                }
            });
            foreach (var node in nodes)
                PreviewAuthoredTransform(node);
        }
        ImGui.PopID();
        Vector("scale", "Scale", float3.One);
    }
    private static floatQuat ParseRotation(string? text)
    {
        var parts = text?.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts?.Length != 4 || parts.Any(part => !float.TryParse(part, CultureInfo.InvariantCulture, out _)))
            return floatQuat.Identity;
        return floatQuat.Normalize(new(float.Parse(parts[0], CultureInfo.InvariantCulture), float.Parse(parts[1], CultureInfo.InvariantCulture), float.Parse(parts[2], CultureInfo.InvariantCulture), float.Parse(parts[3], CultureInfo.InvariantCulture)));
    }
    private static float3 EulerDegrees(floatQuat q)
    {
        var pitch = MathF.Asin(Math.Clamp(2 * (q.W * q.X - q.Y * q.Z), -1, 1));
        var yaw = MathF.Atan2(2 * (q.W * q.Y + q.X * q.Z), 1 - 2 * (q.X * q.X + q.Y * q.Y));
        var roll = MathF.Atan2(2 * (q.W * q.Z + q.X * q.Y), 1 - 2 * (q.X * q.X + q.Z * q.Z));
        return new float3(pitch, yaw, roll) * 180 / MathF.PI;
    }
    private static string ComponentProperty(AssetNode component, string name, string fallback = "")
    {
        var field = component.Children("property").FirstOrDefault(p => (string?)p.Property("name") == name);
        return field == null ? fallback : (string?)field.Property("ref") ?? field.Value;
    }
    private static void SetComponentProperty(AssetNode component, string name, string value, bool reference = false)
    {
        var field = component.Children("property").FirstOrDefault(p => (string?)p.Property("name") == name);
        if (field == null)
        {
            field = new AssetNode("property", new AssetProperty("name", name), new AssetProperty("type", "string"));
            component.Add(field);
        }
        if (reference)
        {
            field.Value = "";
            field.SetProperty("ref", value);
        }
        else
        {
            field.Property("ref")?.Remove();
            field.Value = value;
        }
    }
    private void DrawSharedButtonColors(AssetNode[] components)
    {
        Draw("Color", "buttonColor", BrutalForge.Runtime.Color.White);
        Draw("Hover Color", "hoverColor", BrutalForge.Runtime.Color.White);
        Draw("Pressed Color", "pressedColor", BrutalForge.Runtime.Color.Gray80);
        Draw("Disabled Color", "disabledColor", BrutalForge.Runtime.Color.Gray50);

        void Draw(string label, string name, BrutalForge.Runtime.Color fallback)
        {
            var colors = components.Select(component => ReadButtonColor(component, name, fallback)).ToArray();
            var first = colors[0];
            var mixed = colors.Skip(1).Any(color => color != first);
            var value = new float4(first.R, first.G, first.B, first.A);
            ImGui.PushID(U8.Get(name));
            FieldLabel(label + (mixed ? " (mixed)" : ""));
            if (ImGui.ColorEdit4("##value"u8, ref value, ImGuiColorEditFlags.AlphaBar | ImGuiColorEditFlags.AlphaPreviewHalf))
            {
                var edited = new BrutalForge.Runtime.Color(value.X, value.Y, value.Z, value.W);
                EditShared(components, component => WriteButtonColor(component, name, edited));
            }
            ImGui.PopID();
        }
    }
    private void DrawSharedToggleColors(AssetNode[] components)
    {
        var colors = components.Select(ReadToggleColor).ToArray();
        var first = colors[0];
        var mixed = colors.Skip(1).Any(color => color != first);
        var value = new float4(first.R, first.G, first.B, first.A);
        FieldLabel(mixed ? "Color (mixed)" : "Color");
        if (ImGui.ColorEdit4("##toggle-color"u8, ref value, ImGuiColorEditFlags.AlphaBar | ImGuiColorEditFlags.AlphaPreviewHalf))
        {
            var edited = new BrutalForge.Runtime.Color(value.X, value.Y, value.Z, value.W);
            EditShared(components, component => WriteToggleColor(component, edited));
        }
    }
    private void DrawSharedButtonBackground(AssetNode[] components)
    {
        var references = components.Select(ReadButtonBackground).Distinct(StringComparer.Ordinal).ToArray();
        FieldLabel(references.Length > 1 ? "Background (mixed)" : "Background");
        ReferenceControl(references[0], value => EditShared(components, component => WriteButtonBackground(component, value)), "Engine.Sprite");
    }
    private void DrawSharedButtonBinding(AssetNode[] components)
    {
        ImGui.PushID("shared-button"u8);
        ImGui.SeparatorText("On Click"u8);
        string Read(string name, string fallback = "") => ComponentProperty(components[0], name, fallback);
        void Write(string name, string value, bool reference = false) => EditShared(components, c => SetComponentProperty(c, name, value, reference));
        void WriteDirect(string name, string value, bool reference = false)
        {
            foreach (var component in components)
                SetComponentProperty(component, name, value, reference);
        }
        var modes = components.Select(c => ComponentProperty(c, "clickMode", "String")).Distinct(StringComparer.Ordinal).ToArray();
        var mode = modes.Length == 1 ? modes[0] : "";
        FieldLabel("Connection");
        var modeLabel = mode switch
        {
            "Event" => "Event Asset",
            "Function" => "Function",
            "Bus" => "Event Bus",
            "String" => "String Action",
            _ => "Mixed connections"
        };
        if (ImGui.BeginCombo("##click-mode"u8, U8.Get(modeLabel)))
        {
            foreach (var (id, label) in new[] { ("Event", "Event Asset"), ("Bus", "Event Bus"), ("Function", "Function"), ("String", "String Action") })
                if (ImGui.Selectable(U8.Get(label), mode == id))
                {
                    Write("clickMode", id);
                    mode = id;
                }
            ImGui.EndCombo();
        }
        if (mode == "Bus")
        {
            var typeIds = components.Select(c => ComponentProperty(c, "clickEventType")).Distinct(StringComparer.Ordinal).ToArray();
            if (typeIds.Length > 1)
                ImGui.TextDisabled("Choose an event struct to make these buttons use the same payload."u8);
            DrawBusEventBinding(0, Read("clickBus", IEventBus.ApplicationBus), typeIds.Length == 1 ? typeIds[0] : "", Read("clickEventPayload", "{}"),
                value => Write("clickBus", value), value => Write("clickEventType", value), value => Write("clickEventPayload", value), value => WriteDirect("clickEventPayload", value));
        }
        else if (mode == "String")
            Input("multi/action", "Action", Read("action"), value => WriteDirect("action", value));
        else if (mode == "Event")
        {
            FieldLabel("Event Asset");
            EventAssetPicker(Read("clickEvent"), value => Write("clickEvent", value, true));
        }
        else if (mode == "Function")
        {
            EnsureEventFunctionCatalog();
            DrawEventFunctionCatalogStatus();
            var target = Read("clickTarget");
            FieldLabel("Target");
            if (ImGui.BeginCombo("##click-target"u8, U8.Get(target.Length == 0 ? "Select runtime target" : ReferenceName(target))))
            {
                EnsureObjectReferenceNames();
                if (ImGui.Selectable("None"u8, target.Length == 0))
                    Write("clickTarget", "", true);
                foreach (var candidate in eventFunctionSources.Where(f => f.Service).Select(f => f.Target).Distinct())
                    if (ImGui.Selectable(U8.Get(candidate), candidate == target))
                        Write("clickTarget", candidate, true);
                foreach (var candidate in document.Scene.Root.Descendants("component").Where(c => c.Property("id") != null && eventFunctionSources.Any(f => !f.Service && ((string?)c.Property("type") == f.Target || ((string?)c.Property("type"))?.EndsWith("." + f.Target, StringComparison.Ordinal) == true))))
                {
                    var id = (string)candidate.Property("id")!;
                    if (ImGui.Selectable(U8.Get(ReferenceName(id) + "##" + id), target == id))
                        Write("clickTarget", id, true);
                }
                ImGui.EndCombo();
            }
            var targetType = (string?)document.Scene.Root.Descendants("component").FirstOrDefault(c => (string?)c.Property("id") == target)?.Property("type") ?? target;
            var compatible = eventFunctionSources.Where(f => targetType == f.Target || targetType.EndsWith("." + f.Target, StringComparison.Ordinal)).ToArray();
            var function = Read("clickFunction");
            FieldLabel("Function");
            if (ImGui.BeginCombo("##click-function"u8, U8.Get(compatible.FirstOrDefault(f => f.Id == function)?.Label ?? "Select compatible function")))
            {
                if (ImGui.Selectable("None"u8, function.Length == 0))
                    Write("clickFunction", "");
                foreach (var candidate in compatible)
                if (ImGui.Selectable(U8.Get(candidate.Label + "##" + candidate.Id), function == candidate.Id))
                    Write("clickFunction", candidate.Id);
                ImGui.EndCombo();
            }
        }
        if (mode is "Event" or "Function" && ImGui.TreeNode("Arguments"u8))
        {
            foreach (var key in new[] { "String", "Float", "Int", "Bool", "Reference" })
                Input("multi/click-" + key, key, Read("click" + key, key is "Float" or "Int" ? "0" : key == "Bool" ? "false" : ""), value => WriteDirect("click" + key, value));
            ImGui.TreePop();
        }
        ImGui.PopID();
    }
    private void DrawSharedField(AssetNode[] fields, string key)
    {
        var first = fields[0];
        var name = (string?)first.Property("name") ?? first.Name;
        var kind = (string?)first.Property("kind") ?? (string?)first.Property("type") ?? "string";
        var mixed = fields.Skip(1).Any(field => !AssetNode.DeepEquals(first, field));
        var label = FieldName(name) + (mixed ? " (mixed)" : "");
        if (kind.Equals("event", StringComparison.OrdinalIgnoreCase))
        {
            if (ImGui.TreeNode(U8.Get(label)))
            {
                var typeIds = fields.Select(f => (string?)f.Property("eventType") ?? "").Distinct(StringComparer.Ordinal).ToArray();
                if (typeIds.Length > 1)
                    ImGui.TextDisabled("Choose an event struct to make this connection common."u8);
                DrawBusEventBinding(0, (string?)first.Property("bus") ?? IEventBus.ApplicationBus, typeIds.Length == 1 ? typeIds[0] : "", first.Value,
                    value => EditShared(fields, f => f.SetProperty("bus", value)),
                    value => EditShared(fields, f => f.SetProperty("eventType", value)),
                    value => EditShared(fields, f => f.Value = value), value => { foreach (var field in fields) field.Value = value; });
                ImGui.TreePop();
            }
            return;
        }
        if ((string?)first.Property("authoring") == "json" || kind == "list" && first.Property("elementType") != null || kind == "dictionary" && first.Property("keyType") != null)
        {
            try
            {
                Type type;
                if ((string?)first.Property("authoring") == "json")
                    type = ResolveMemberType((string?)first.Property("memberType") ?? throw new InvalidDataException("Missing member type."));
                else if (kind == "list")
                    type = typeof(List<>).MakeGenericType(ResolveMemberType((string)first.Property("elementType")!));
                else
                    type = typeof(Dictionary<,>).MakeGenericType(ResolveMemberType((string)first.Property("keyType")!), ResolveMemberType((string)first.Property("valueType")!));
                var schema = DescribePayloadType(label, type);
                var json = first.Value.Length == 0 ? kind == "list" ? "[]" : "{}" : first.Value;
                if (mixed)
                    ImGui.TextDisabled("Collection values differ; editing applies the resulting collection to all selected objects."u8);
                DrawRichEventPayload(schema, JsonNode.Parse(json), key, node => { foreach (var field in fields) field.Value = node?.ToJsonString() ?? "null"; });
            }
            catch (Exception error) { ImGui.TextWrapped(U8.Get(label + ": " + error.Message)); }
            return;
        }
        if (first.Property("ref") != null && fields.All(f => f.Property("ref") != null))
        {
            var assetType = (string?)first.Property("assetType");
            if (string.IsNullOrWhiteSpace(assetType))
            {
                var n = (string?)first.Property("name") ?? "";
                assetType = n is "m_Mesh" or "mesh" ? "Engine.Mesh" : n == "m_Sprite" ? "Engine.Sprite" : n.StartsWith("m_Materials", StringComparison.Ordinal) ? "Engine.Material" : null;
            }
            FieldLabel(label);
            ReferenceControl((string?)first.Property("ref") ?? "", value => EditShared(fields, f => f.SetProperty("ref", value)), assetType);
            return;
        }
        if (first.HasChildren && fields.All(f => f.HasChildren))
        {
            if (ImGui.TreeNode(U8.Get(label)))
            {
                var index = 0;
                foreach (var child in first.Children())
                {
                    var children = fields.Select(field => field.Children().Where(e => e.Name == child.Name && (string?)e.Property("name") == (string?)child.Property("name")).Skip(child.SiblingsBefore().Count(e => e.Name == child.Name && (string?)e.Property("name") == (string?)child.Property("name"))).FirstOrDefault()).ToArray();
                    if (children.All(c => c != null))
                    {
                        ImGui.PushID(index++);
                        DrawSharedField(children!, key + "/" + index);
                        ImGui.PopID();
                    }
                }
                ImGui.TreePop();
            }
            return;
        }
        if (InspectorEnums.IsEnum(first))
        {
            FieldLabel(label);
            if (DrawEnumCombo(first, first.Value, out var selected))
                EditShared(fields, f => f.Value = selected);
            return;
        }
        if (kind.Equals("Boolean", StringComparison.OrdinalIgnoreCase) || kind == "bool")
        {
            FieldLabel(label);
            var value = bool.TryParse(first.Value, out var parsed) && parsed;
            if (ImGui.Checkbox("##value"u8, ref value))
                EditShared(fields, f => f.Value = value.ToString().ToLowerInvariant());
            return;
        }
        if (kind is "Integer" or "int")
        {
            FieldLabel(label);
            var value = int.TryParse(first.Value, out var parsed) ? parsed : 0;
            if (ImGui.InputInt("##value"u8, ref value))
                EditShared(fields, f => f.Value = value.ToString(CultureInfo.InvariantCulture));
            return;
        }
        if (kind is "Float" or "float")
        {
            FieldLabel(label);
            var value = float.TryParse(first.Value, CultureInfo.InvariantCulture, out var parsed) ? parsed : 0;
            if (ImGui.DragFloat("##value"u8, ref value, .1f))
                EditShared(fields, f => f.Value = value.ToString("R", CultureInfo.InvariantCulture));
            return;
        }
        if (DrawSharedVector(fields, kind, label))
            return;
        Input(key, label, first.Value, value => { foreach (var field in fields) field.Value = value; }, name is "m_text" or "m_Text" or "text");
    }
    private bool DrawSharedVector(AssetNode[] fields, string kind, string label)
    {
        var integerDimensions = NativeNumericsSerialization.IntegerVectorDimension(kind);
        if (integerDimensions > 0)
        {
            var integerParts = fields[0].Value.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (integerParts.Length != integerDimensions || integerParts.Any(part => !int.TryParse(part, CultureInfo.InvariantCulture, out _)))
                return false;
            var integers = integerParts.Select(part => int.Parse(part, CultureInfo.InvariantCulture)).ToArray();
            string? integerValue = null;
            FieldLabel(label);
            if (integerDimensions == 2)
            {
                var integerVector = new int2(integers[0], integers[1]);
                if (ImGui.InputInt2("##value"u8, ref integerVector))
                    integerValue = FormattableString.Invariant($"{integerVector.X} {integerVector.Y}");
            }
            else if (integerDimensions == 3)
            {
                var integerVector = new int3(integers[0], integers[1], integers[2]);
                if (ImGui.InputInt3("##value"u8, ref integerVector))
                    integerValue = FormattableString.Invariant($"{integerVector.X} {integerVector.Y} {integerVector.Z}");
            }
            else
            {
                var integerVector = new int4(integers[0], integers[1], integers[2], integers[3]);
                if (ImGui.InputInt4("##value"u8, ref integerVector))
                    integerValue = FormattableString.Invariant($"{integerVector.X} {integerVector.Y} {integerVector.Z} {integerVector.W}");
            }
            if (integerValue != null)
                EditShared(fields, f => f.Value = integerValue);
            return true;
        }
        if (kind.ToLowerInvariant() != "color" && NativeNumericsSerialization.VectorDimension(kind) == 0)
            return false;
        var parts = fields[0].Value.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length is < 2 or > 4 || parts.Any(p => !float.TryParse(p, CultureInfo.InvariantCulture, out _)))
            return false;
        var numbers = parts.Select(p => float.Parse(p, CultureInfo.InvariantCulture)).ToArray();
        string? value = null;
        FieldLabel(label);
        if (kind.Equals("color", StringComparison.OrdinalIgnoreCase) && numbers.Length == 4)
        {
            var v = new float4(numbers[0], numbers[1], numbers[2], numbers[3]);
            if (ImGui.ColorEdit4("##value"u8, ref v))
                value = FormattableString.Invariant($"{v.X:R} {v.Y:R} {v.Z:R} {v.W:R}");
        }
        else if (kind.Equals("color", StringComparison.OrdinalIgnoreCase) && numbers.Length == 3)
        {
            var v = new float3(numbers[0], numbers[1], numbers[2]);
            if (ImGui.ColorEdit3("##value"u8, ref v))
                value = FormattableString.Invariant($"{v.X:R} {v.Y:R} {v.Z:R}");
        }
        else if (numbers.Length == 2)
        {
            var v = new float2(numbers[0], numbers[1]);
            if (ImGui.DragFloat2("##value"u8, ref v, .05f))
                value = FormattableString.Invariant($"{v.X:R} {v.Y:R}");
        }
        else if (numbers.Length == 3)
        {
            var v = new float3(numbers[0], numbers[1], numbers[2]);
            if (ImGui.DragFloat3("##value"u8, ref v, .05f))
                value = FormattableString.Invariant($"{v.X:R} {v.Y:R} {v.Z:R}");
        }
        else
        {
            var v = new float4(numbers[0], numbers[1], numbers[2], numbers[3]);
            if (ImGui.DragFloat4("##value"u8, ref v, .05f))
                value = FormattableString.Invariant($"{v.X:R} {v.Y:R} {v.Z:R} {v.W:R}");
        }
        if (value != null)
            EditShared(fields, f => f.Value = value);
        return true;
    }
}
