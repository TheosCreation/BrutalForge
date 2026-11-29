using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using BrutalForge.Runtime.Documents;
using Brutal.ImGuiApi;
using BrutalForge.Runtime.StateMachines;
using BrutalForge.Runtime.Text;

namespace BrutalForge.Editor;

public sealed partial class EditorApp
{
    private readonly Dictionary<string, Type?> codeControllerTypes = new(StringComparer.Ordinal);
    private int codeControllerAssemblyCount;
    private BrutalForge.Runtime.Assets.GameAssetCatalog? stateAuthoringAssets;
    private bool DrawCodeStateAsset(AssetNode document)
    {
        if (document.Name != "code-state" || document.Child("state") is not { } state)
        {
            return false;
        }
        BuildComponentCatalog();
        var typeName = (string?)state.Property("type") ?? "";
        var type = AppDomain.CurrentDomain.GetAssemblies().Select(assembly => assembly.GetType(typeName)).FirstOrDefault(candidate => candidate != null);
        if (type == null)
        {
            ImGui.TextWrapped("Build the game module to edit this state's C# properties."u8);
            return true;
        }
        var json = JsonNode.Parse(state.Value)?.AsObject() ?? throw new InvalidDataException("State definition must be a JSON object.");
        ImGui.TextDisabled(U8.Get(type.Name));
        foreach (var property in json.ToArray())
        {
            if (property.Key == "Id")
            {
                continue;
            }
            StateJsonValue(property.Key, property.Value, type.GetProperty(property.Key)?.PropertyType, "state-asset/" + property.Key,
                value => Change(() =>
                {
                    json[property.Key] = value;
                    state.Value = json.ToJsonString();
                }), BrutalForge.Runtime.Scenes.AssetReferenceAttribute.TypeFor(type.GetProperty(property.Key)));
        }
        return true;
    }
    private Type? CodeControllerType(string name)
    {
        var assemblies = AppDomain.CurrentDomain.GetAssemblies();
        if (codeControllerAssemblyCount == assemblies.Length)
            return codeControllerTypes.GetValueOrDefault(name);
        codeControllerTypes.Clear();
        codeControllerAssemblyCount = assemblies.Length;
        foreach (var assembly in assemblies.Where(a => !a.IsDynamic && !a.IsCollectible))
        {
            Type[] types;
            try
            {
                types = assembly.GetTypes();
            }
            catch (ReflectionTypeLoadException error) { types = error.Types.OfType<Type>().ToArray(); }
            foreach (var type in types.Where(t => typeof(ICodeStateController).IsAssignableFrom(t) && !t.IsAbstract && t.GetConstructor(Type.EmptyTypes) != null))
                codeControllerTypes.TryAdd(type.Name, type);
        }
        return codeControllerTypes.GetValueOrDefault(name);
    }
    private void DrawCodeStates(AssetNode component)
    {
        if (!CodeStateControllerAsset.IsAsset(component))
            return;
        var name = (string?)component.Property("implementation") ?? "";
        if (CodeControllerType(name) is not { } implementation)
        {
            BuildComponentCatalog();
            ImGui.TextWrapped("Build the game module to load this controller's state classes."u8);
            return;
        }
        try
        {
            var controller = (ICodeStateController)Activator.CreateInstance(implementation)!;
            stateAuthoringAssets ??= BrutalForge.Runtime.Assets.GameAssetCatalog.ForProject(project);
            CodeStateAuthoring.ApplyResolved(controller, CodeStateControllerAsset.ExpandStateReferences(component, stateAuthoringAssets), stateAuthoringAssets.ResolveAsset);
            var data = CodeStateAuthoring.Write(controller);
            void Save() => Change(() =>
            {
                var saved = new AssetNode(data);
                foreach (var state in saved.Children("state").ToArray())
                {
                    var source = component.Child("code-states")?.Children("state")
                        .FirstOrDefault(item => (string?)item.Property("id") == (string?)state.Property("id") && item.Property("ref") != null);
                    if (source != null)
                    {
                        state.ReplaceWith(new AssetNode(source));
                    }
                }
                if (component.Child("code-states") is { } existing)
                    existing.ReplaceWith(saved);
                else
                    component.Add(saved);
            });
            Input("controller-name", "Controller name", controller.ControllerName, value => { data.SetProperty("name", value); Save(); });
            var states = data.Children("state").ToArray();
            FieldLabel("Initial state");
            if (ImGui.BeginCombo("##initial-code-state"u8, U8.Get((string?)data.Property("initial") ?? "")))
            {
                foreach (var state in controller.AuthoredStates)
                {
                    var id = (string?)state.GetType().GetProperty("Id")?.GetValue(state) ?? state.GetType().Name;
                    if (ImGui.Selectable(U8.Get(id), id == controller.InitialState))
                    {
                        data.SetProperty("initial", id);
                        Save();
                    }
                }
                ImGui.EndCombo();
            }
            for (var i = 0; i < states.Length; i++)
            {
                var state = states[i];
                var instance = controller.AuthoredStates[i];
                var type = instance.GetType();
                var json = JsonNode.Parse(state.Value)!.AsObject();
                var id = json["Id"]?.GetValue<string>() ?? type.Name;
                ImGui.PushID(i);
                var open = ImGui.TreeNode(U8.Get(type.Name + "##code-state"));
                ImGui.SameLine();
                ImGui.TextDisabled(U8.Get(id == type.Name ? "" : "(" + id + ")"));
                ImGui.SameLine();
                var remove = ImGui.SmallButton("Remove"u8);
                if (ImGui.IsItemHovered())
                    ImGui.SetTooltip("Remove this state and its incoming/outgoing transitions."u8);
                if (open)
                {
                    var reference = component.Child("code-states")?.Children("state")
                        .FirstOrDefault(item => (string?)item.Property("id") == id)?.Property("ref")?.Value;
                    if (reference != null && ImGui.SmallButton("Open State Asset"u8))
                    {
                        RevealContentReference(reference);
                    }
                    ImGui.BeginDisabled(reference != null);
                    foreach (var property in json.ToArray())
                    {
                        StateJsonValue(property.Key, property.Value, type.GetProperty(property.Key)?.PropertyType,
                            "code/" + i + "/" + property.Key, value =>
                            {
                                if (property.Key == "Id")
                                {
                                    var next = value?.GetValue<string>() ?? "";
                                    if (string.IsNullOrWhiteSpace(next) || data.Children("state").Any(s => s != state && (string?)s.Property("id") == next))
                                        throw new InvalidDataException("State IDs must be nonempty and unique.");
                                    if ((string?)data.Property("initial") == id)
                                        data.SetProperty("initial", next);
                                    foreach (var node in data.Child("transitions")!.Children("transition"))
                                    {
                                        var rule = CodeStateAuthoring.ReadTransition(node);
                                        if (rule.From == id)
                                            rule.From = next;
                                        if (rule.To == id)
                                            rule.To = next;
                                        node.Value = CodeStateAuthoring.WriteTransition(rule).Value;
                                    }
                                    state.SetProperty("id", next);
                                }
                                json[property.Key] = value;
                                state.Value = json.ToJsonString();
                                Save();
                            }, BrutalForge.Runtime.Scenes.AssetReferenceAttribute.TypeFor(type.GetProperty(property.Key)));
                    }
                    ImGui.EndDisabled();
                    ImGui.TreePop();
                }
                if (remove)
                {
                    state.Remove();
                    foreach (var node in data.Child("transitions")!.Children("transition").ToArray())
                    {
                        var rule = CodeStateAuthoring.ReadTransition(node);
                        if (rule.From == id || rule.To == id)
                            node.Remove();
                    }
                    if ((string?)data.Property("initial") == id)
                        data.SetProperty("initial", (string?)data.Children("state").FirstOrDefault()?.Property("id") ?? "");
                    Save();
                    buffers.Clear();
                }
                ImGui.PopID();
            }
            if (ImGui.Button("Add State"u8))
                ImGui.OpenPopup("Add C# state"u8);
            if (ImGui.BeginPopup("Add C# state"u8))
            {
                foreach (var type in CodeStateAuthoring.AvailableStates(controller.StateBaseType))
                {
                    if (!ImGui.Selectable(U8.Get(type.Name + "##" + type.FullName)))
                        continue;
                    var state = Activator.CreateInstance(type)!;
                    var values = controller.AuthoredStates.Concat([state]).ToArray();
                    var ids = states.Select(s => JsonNode.Parse(s.Value)?["Id"]?.GetValue<string>()).ToHashSet();
                    var id = type.Name;
                    for (var suffix = 2; ids.Contains(id); suffix++)
                        id = type.Name + suffix;
                    type.GetProperty("Id")!.SetValue(state, id);
                    controller.SetStates(values);
                    data.Add(CodeStateAuthoring.Write(controller).Children("state").Last());
                    if (string.IsNullOrEmpty((string?)data.Property("initial")))
                        data.SetProperty("initial", id);
                    Save();
                    buffers.Clear();
                    ImGui.CloseCurrentPopup();
                }
                ImGui.EndPopup();
            }
            DrawCodeTransitions(controller, data, Save);
            foreach (var error in controller.Validate())
                ImGui.TextWrapped(U8.Get(error));
        }
        catch (Exception error) { ImGui.TextWrapped(U8.Get("Cannot read code states: " + error.Message)); }
    }
    private Type[] CodeControllerImplementations()
    {
        BuildComponentCatalog();
        _ = CodeControllerType("");
        return codeControllerTypes.Values.OfType<Type>().Distinct().OrderBy(t => t.Name, StringComparer.Ordinal).ToArray();
    }
    private string CreateCodeStateControllerAsset(string implementation)
    {
        var type = CodeControllerType(implementation) ?? throw new InvalidDataException("Unknown state controller implementation: " + implementation);
        var controller = (ICodeStateController)Activator.CreateInstance(type)!;
        var folder = Path.GetFullPath(Path.Combine(project.AssetRoot, contentFolder));
        var relative = Path.GetRelativePath(project.AssetRoot, folder);
        if (Path.IsPathRooted(relative) || relative == ".." || relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            throw new InvalidDataException("Controller asset folder leaves the project assets.");
        Directory.CreateDirectory(folder);
        var name = "New " + FieldName(implementation);
        var path = Path.Combine(folder, name + ".controller.json");
        var suffix = 1;
        while (File.Exists(path))
            path = Path.Combine(folder, name + " " + suffix++ + ".controller.json");
        var id = Guid.NewGuid().ToString("D");
        controller.ControllerName = Path.GetFileName(path)[..^".controller.json".Length];
        var xml = CodeStateControllerAsset.Create(id, controller.ControllerName, controller);
        var catalogPath = BrutalForge.Runtime.Assets.GameAssetCatalog.CatalogFilePath(project.AssetRoot);
        var catalog = File.Exists(catalogPath) ? BrutalForge.Runtime.Assets.GameAssetCatalog.ReadDocument(catalogPath) : new AssetNode("assets", new AssetProperty("version", 1));
        catalog.Add(new AssetNode("asset", new AssetProperty("id", id), new AssetProperty("name", controller.ControllerName), new AssetProperty("type", CodeStateControllerAsset.AssetType),
            new AssetProperty("path", Path.GetRelativePath(project.AssetRoot, path).Replace('\\', '/'))));
        FlushContentAsset();
        SaveContentXml(path, xml);
        try
        {
            SaveContentXml(catalogPath, catalog);
        }
        catch { File.Delete(path); throw; }
        RefreshContentIndex();
        referenceNamesLoaded = false;
        status = "Created " + controller.ControllerName;
        return id;
    }
    private void DrawJsonSerializedMember(string label, JsonNode? value, MemberInfo member, string key, Action<JsonNode?> write, AssetNode? clipboardField = null, Action? edited = null)
        => StateJsonValue(label, value, BrutalForge.Runtime.Scenes.SerializationRules.MemberType(member), key, write,
            BrutalForge.Runtime.Scenes.AssetReferenceAttribute.TypeFor(member), BrutalForge.Runtime.Scenes.SerializationRules.ReferenceOverride(member), clipboardField, edited);
    private void DrawJsonSerializedMember(string label, JsonNode? value, BrutalForge.Runtime.Scenes.ComponentMemberSchema member, string key, Action<JsonNode?> write, AssetNode? clipboardField = null, Action? edited = null)
        => StateJsonValue(label, value, member.Type, key, write, member.AssetType,
            BrutalForge.Runtime.Scenes.SerializationRules.ReferenceOverride(member), clipboardField, edited);
    private void StateJsonValue(string label, JsonNode? value, Type? type, string key, Action<JsonNode?> write, string? assetType = null, bool? referenceOverride = null, AssetNode? clipboardField = null, Action? clipboardEdited = null)
    {
        if (type != null && typeof(BrutalForge.Runtime.Assets.AssetObject).IsAssignableFrom(type) && referenceOverride == false)
        {
            var bridge = new AssetNode("field", new AssetProperty("name", label), new AssetProperty("embeddedAssetType", type.AssemblyQualifiedName!));
            if (value != null)
                bridge.Add(AssetNode.Parse(value.ToJsonString()));
            DrawEmbeddedAsset(bridge, key, () => write(bridge.Child("embedded-asset") is { } envelope
                ? JsonNode.Parse(AssetDocument.Serialize(envelope)) : null));
            return;
        }
        if (type != null && typeof(BrutalForge.Runtime.Scenes.ComponentDocument).IsAssignableFrom(type) && referenceOverride == true)
        {
            var bridge = new AssetNode("field", new AssetProperty("name", label), new AssetProperty("componentType", type.FullName!),
                new AssetProperty("ref", value is JsonObject referenceMap ? (string?)referenceMap["$ref"] ?? "" : ""));
            DrawComponentReference(bridge, key, () => write(new JsonObject { ["$ref"] = (string?)bridge.Property("ref") ?? "" }));
            return;
        }
        ImGui.PushID(U8.Get(key));
        if (type != null && typeof(BrutalForge.Runtime.Assets.AssetObject).IsAssignableFrom(type))
        {
            assetType ??= new BrutalForge.Runtime.Scenes.AssetReferenceAttribute().TypeFor(type);
            FieldLabel(label, clipboardField, clipboardEdited);
            ReferenceControl(value?.GetValue<string>() ?? "", s => write(JsonValue.Create(s)), assetType);
            ImGui.PopID();
            return;
        }
        if (type != null && Nullable.GetUnderlyingType(type) is { } underlying)
        {
            var enabled = value != null;
            FieldLabel(label + " enabled", clipboardField, clipboardEdited);
            if (ImGui.Checkbox("##optional"u8, ref enabled))
                write(enabled ? DefaultStateValue(underlying) : null);
            if (!enabled)
            {
                ImGui.PopID();
                return;
            }
            type = underlying;
        }
        if (type == typeof(BrutalForge.Runtime.Color) && value is JsonObject channels)
        {
            // Colours are stored as {"R","G","B","A"}; edit them with the colour picker like every other colour field.
            float Channel(string name, float fallback)
            {
                var node = channels.FirstOrDefault(pair => pair.Key.Equals(name, StringComparison.OrdinalIgnoreCase)).Value;
                return node is JsonValue number && number.TryGetValue<double>(out var channel) && double.IsFinite(channel) ? (float)channel : fallback;
            }
            FieldLabel(label, clipboardField, clipboardEdited);
            var picked = new Brutal.Numerics.float4(Channel("R", 1), Channel("G", 1), Channel("B", 1), Channel("A", 1));
            if (ImGui.ColorEdit4("##color"u8, ref picked, ImGuiColorEditFlags.AlphaBar | ImGuiColorEditFlags.AlphaPreviewHalf))
                write(new JsonObject { ["R"] = picked.X, ["G"] = picked.Y, ["B"] = picked.Z, ["A"] = picked.W });
            ImGui.PopID();
            return;
        }
        if (value is JsonObject map)
        {
            var expanded = ImGui.TreeNode(U8.Get(label));
            if (clipboardField != null)
                InspectorFieldContextMenu(clipboardField, clipboardEdited);
            if (expanded)
            {
                foreach (var field in map.ToArray())
                {
                    var member = type?.GetMembers(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
                        .FirstOrDefault(candidate => (candidate is FieldInfo or PropertyInfo)
                            && (candidate.Name.Equals(field.Key, StringComparison.OrdinalIgnoreCase)
                                || candidate.GetCustomAttribute<BrutalForge.Runtime.Scenes.JsonSerializationAttribute>()?.Name == field.Key
                                || candidate.GetCustomAttribute<JsonPropertyNameAttribute>()?.Name == field.Key));
                    void Store(JsonNode? node)
                    {
                        map[field.Key] = node;
                        write(map.DeepClone());
                    }
                    if (member != null)
                        DrawJsonSerializedMember(field.Key, field.Value, member, key + "/" + field.Key, Store);
                    else
                        StateJsonValue(field.Key, field.Value, null, key + "/" + field.Key, Store);
                }
                ImGui.TreePop();
            }
        }
        else if (value is JsonArray array)
        {
            var expanded = ImGui.TreeNode(U8.Get(label));
            if (clipboardField != null)
                InspectorFieldContextMenu(clipboardField, clipboardEdited);
            if (expanded)
            {
                for (var i = 0; i < array.Count; i++)
                {
                    ImGui.PushID(i);
                    var elementType = type == null ? null : BrutalForge.Runtime.Events.EventStructPayload.SequenceElement(type);
                    var index = i;
                    StateJsonValue("Element " + i, array[i], elementType, key + "/" + i, node => { array[index] = node; write(array.DeepClone()); }, assetType, referenceOverride);
                    if (ImGui.SmallButton("Remove element"u8))
                    {
                        array.RemoveAt(i--);
                        write(array.DeepClone());
                        buffers.Clear();
                    }
                    ImGui.PopID();
                }
                if (ImGui.SmallButton("Add element"u8))
                {
                    array.Add(referenceOverride == false || referenceOverride == true && type != null && BrutalForge.Runtime.Scenes.SerializationRules.IsComponent(type) ? null : DefaultStateValue(type == null ? typeof(string) : BrutalForge.Runtime.Events.EventStructPayload.SequenceElement(type) ?? typeof(string)));
                    write(array.DeepClone());
                    buffers.Clear();
                }
                ImGui.TreePop();
            }
        }
        else if (type?.IsEnum == true)
        {
            FieldLabel(label, clipboardField, clipboardEdited);
            if (ImGui.BeginCombo("##enum"u8, U8.Get(value?.GetValue<string>() ?? "")))
            {
                foreach (var option in Enum.GetNames(type))
                if (ImGui.Selectable(U8.Get(option)))
                    write(JsonValue.Create(option));
                ImGui.EndCombo();
            }
        }
        else if (value is JsonValue scalar && scalar.TryGetValue<bool>(out var boolean))
        {
            FieldLabel(label, clipboardField, clipboardEdited);
            if (ImGui.Checkbox("##bool"u8, ref boolean))
                write(JsonValue.Create(boolean));
        }
        else if (value is JsonValue number && number.TryGetValue<float>(out var floating))
        {
            FieldLabel(label, clipboardField, clipboardEdited);
            if (type == typeof(int) && IsPhysicsLayerField(label))
            {
                var layer = (int)floating;
                // A Rigidbody's layer may follow its colliders (-1).
                var inherit = (string?)clipboardField?.Parent?.Property("type") == "Engine.Rigidbody";
                if (PhysicsLayerCombo("##layer", ref layer, inherit))
                    write(JsonValue.Create(layer));
            }
            else if (type == typeof(int))
            {
                var integer = (int)floating;
                if (ImGui.InputInt("##int"u8, ref integer))
                    write(JsonValue.Create(integer));
            }
            else if (ImGui.DragFloat("##number"u8, ref floating, .1f))
                write(JsonValue.Create(floating));
        }
        else if (value is JsonValue text && text.TryGetValue<string>(out var stringValue))
        {
            if (assetType != null || label is "Asset" or "VoiceLine" or "Particle" or "EffectPrefab" or "Sound")
            {
                FieldLabel(label, clipboardField, clipboardEdited);
                ReferenceControl(stringValue, s => write(JsonValue.Create(s)), assetType);
            }
            else
                Input(key, label, stringValue, s => write(JsonValue.Create(s)), clipboardField: clipboardField, edited: clipboardEdited);
        }
        else
        {
            Input(key, label, value?.ToJsonString() ?? "null", text => write(JsonNode.Parse(text)), clipboardField: clipboardField, edited: clipboardEdited);
        }
        ImGui.PopID();
    }
    private static JsonNode? DefaultStateValue(Type type)
    {
        if (typeof(BrutalForge.Runtime.Assets.AssetObject).IsAssignableFrom(type))
            return JsonValue.Create("");
        if (type == typeof(string))
            return JsonValue.Create("");
        if (type.IsArray)
            return new JsonArray();
        object? value;
        if (type.IsValueType || type.GetConstructor(Type.EmptyTypes) != null)
            value = Activator.CreateInstance(type);
        else
        {
            var constructor = type.GetConstructors().OrderBy(c => c.GetParameters().Length).FirstOrDefault()
                ?? throw new InvalidDataException("State setting has no public constructor: " + type.Name);
            value = constructor.Invoke(constructor.GetParameters().Select(p => p.HasDefaultValue ? p.DefaultValue
                : p.ParameterType == typeof(string) ? "" : p.ParameterType.IsValueType ? Activator.CreateInstance(p.ParameterType) : null).ToArray());
        }
        return JsonSerializer.SerializeToNode(value, type, BrutalForge.Runtime.Assets.CodeAsset.JsonOptions);
    }
}
