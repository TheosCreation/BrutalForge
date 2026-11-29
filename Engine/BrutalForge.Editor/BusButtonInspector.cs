using System.Reflection;
using System.Runtime.Loader;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using BrutalForge.Runtime.Documents;
using Brutal.ImGuiApi;
using BrutalForge.Runtime.Events;
using BrutalForge.Runtime.Text;
using BrutalForge.Runtime.Scenes;
using Microsoft.Extensions.DependencyInjection;

namespace BrutalForge.Editor;

public sealed partial class EditorApp
{
    private readonly ImInputString busTypeSearch = new(256);
    // Read from streams in a collectible context so refreshing does not lock build outputs.
    private sealed class EventCatalogContext(string path, string? gameAssemblyName = null) : AssemblyLoadContext(isCollectible: true)
    {
        private readonly string? gameAssemblyName = gameAssemblyName;
        private readonly AssemblyDependencyResolver resolver = new(path);
        protected override Assembly? Load(AssemblyName name)
        {
            if (gameAssemblyName != null && name.Name == gameAssemblyName)
            {
                var filePath = resolver.ResolveAssemblyToPath(name);
                return filePath == null ? null : LoadFromStream(new MemoryStream(File.ReadAllBytes(filePath)));
            }
            var shared = Default.Assemblies.FirstOrDefault(a => a.GetName().Name == name.Name);
            if (shared != null)
                return shared;
            var file = resolver.ResolveAssemblyToPath(name);
            return file == null ? null : LoadFromStream(new MemoryStream(File.ReadAllBytes(file)));
        }
    }
    private static EventPayloadField[] PayloadFields(Type type)
        => DescribePayloadMembers(type, 0);
    private static EventPayloadField[] DescribePayloadMembers(Type type, int depth, bool allowInlineObjects = false)
    {
        if (BrutalForge.Runtime.NativeNumericsSerialization.IsSupported(type))
            return BrutalForge.Runtime.NativeNumericsSerialization.Members(type)
            .Select(member => DescribePayloadType(member.Name, member is FieldInfo field ? field.FieldType : ((PropertyInfo)member).PropertyType, depth, allowInlineObjects)).ToArray();
        var flags = BindingFlags.Instance | BindingFlags.Public | (allowInlineObjects ? BindingFlags.NonPublic : 0);
        var attributedOnly = allowInlineObjects && typeof(ComponentDocument).IsAssignableFrom(type);
        bool Include(MemberInfo member) => !member.IsDefined(typeof(JsonIgnoreAttribute))
            && (!attributedOnly || member.IsDefined(typeof(JsonSerializationAttribute)));
        string Name(MemberInfo member) => member.GetCustomAttribute<JsonPropertyNameAttribute>()?.Name
            ?? (allowInlineObjects ? member.GetCustomAttribute<JsonSerializationAttribute>()?.Name : null) ?? member.Name;
        var fields = type.GetFields(flags).Where(f => !f.IsStatic && Include(f) && (f.IsPublic || f.IsDefined(typeof(JsonSerializationAttribute))))
            .Select(f => DescribePayloadType(Name(f), f.FieldType, depth, allowInlineObjects));
        var properties = type.GetProperties(flags)
            .Where(p => p.GetIndexParameters().Length == 0 && Include(p)
                && (p.GetMethod?.IsPublic == true || allowInlineObjects && p.IsDefined(typeof(JsonSerializationAttribute))))
            .Select(p => DescribePayloadType(Name(p), p.PropertyType, depth, allowInlineObjects));
        return fields.Concat(properties).ToArray();
    }
    private static EventPayloadField DescribePayloadType(string name, Type memberType, int depth = 0, bool allowInlineObjects = false)
    {
        string kind;
        if (memberType == typeof(string) || memberType == typeof(Guid) || memberType == typeof(DateTime) || memberType == typeof(char))
            kind = "string";
        else if (memberType == typeof(bool))
            kind = "bool";
        else if (memberType == typeof(int))
            kind = "int";
        else if (memberType == typeof(float))
            kind = "float";
        else if (memberType == typeof(Type))
            kind = "type";
        else if (memberType.IsEnum)
            kind = "enum";
        else if (memberType.IsPrimitive || memberType == typeof(decimal))
            kind = "number";
        else if (depth > 8)
            kind = "unsupported";
        else if (EventStructPayload.DictionaryTypes(memberType) != null)
            kind = "dictionary";
        else if (EventStructPayload.SequenceElement(memberType) != null)
            kind = "list";
        else if (allowInlineObjects && ComponentAuthoring.IsInlineSettingsType(memberType))
            kind = "struct";
        else if (!memberType.IsValueType)
            kind = "reference";
        else
            kind = "struct";
        var result = new EventPayloadField(name, kind, memberType.IsEnum ? Enum.GetNames(memberType) : []) { TypeName = memberType.Name };
        if (kind == "list")
            result = result with
            {
                Element = DescribePayloadType("Element", EventStructPayload.SequenceElement(memberType)!, depth + 1, allowInlineObjects)
            };
        if (kind == "dictionary")
        {
            var pair = EventStructPayload.DictionaryTypes(memberType)!;
            result = result with
            {
                Element = DescribePayloadType("Value", pair[1], depth + 1, allowInlineObjects),
                KeyKind = pair[0] == typeof(string) ? "string" : pair[0] == typeof(Guid) ? "guid" : pair[0].IsEnum || pair[0] == typeof(bool) ? "choice" : "number",
                KeyOptions = pair[0].IsEnum ? Enum.GetNames(pair[0]) : pair[0] == typeof(bool) ? ["False", "True"] : []
            };
        }
        if (kind == "struct")
            result = result with
            {
                Children = DescribePayloadMembers(memberType, depth + 1, allowInlineObjects)
            };
        return result;
    }
    private static void ReadReflectedEventCatalog(string? moduleAssembly, string? moduleType,
        List<EventFunctionSource> eventFunctionSources, List<ValuePropertySource> valuePropertySources,
        List<EventStructSource> eventStructSources, List<(string Id, string Label)> eventTypeSources,
        HashSet<string> eventBusNames, List<string> warnings)
    {
        if (moduleAssembly is not { } path || !File.Exists(path))
            return;
        var gameAssemblyName = Path.GetFileNameWithoutExtension(path);
        var context = new EventCatalogContext(path, gameAssemblyName);
        try
        {
            var assembly = context.LoadFromStream(new MemoryStream(File.ReadAllBytes(path)));
            try
            {
                if (moduleType is { } typeName && Activator.CreateInstance(assembly.GetType(typeName, true)!) is IGameModule module)
                {
                    var services = new ServiceCollection();
                    module.ConfigureServices(services);
                    eventBusNames.UnionWith(EventBusServices.RegisteredNames(services));
                }
            }
            catch (Exception e) { warnings.Add("Could not discover registered event buses: " + e.Message); }
            var pending = new Queue<Assembly>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            pending.Enqueue(assembly);
            while (pending.TryDequeue(out var candidate))
            {
                if (!seen.Add(candidate.GetName().Name!))
                    continue;
                foreach (var reference in candidate.GetReferencedAssemblies().Where(r => r.Name != null && !r.Name.StartsWith("System", StringComparison.Ordinal) && !r.Name.StartsWith("Microsoft", StringComparison.Ordinal) && !r.Name.StartsWith("Brutal", StringComparison.Ordinal) && r.Name is not ("netstandard" or "mscorlib" or "NLayer" or "NVorbis")))
                    try
                    {
                        pending.Enqueue(context.LoadFromAssemblyName(reference));
                    }
                    catch (FileNotFoundException) { }
                Type[] types;
                try
                {
                    types = candidate.GetTypes();
                }
                catch (ReflectionTypeLoadException e) { types = e.Types.OfType<Type>().ToArray(); }
                foreach (var type in types)
                {
                    if (!type.IsNestedPrivate && !type.ContainsGenericParameters && !type.IsByRef && !type.IsPointer && !type.IsDefined(typeof(System.Runtime.CompilerServices.CompilerGeneratedAttribute)))
                        eventTypeSources.Add((EventStructPayload.TypeId(type), type.FullName ?? type.Name));
                    if (EventStructPayload.IsEventType(type))
                        try
                        {
                            var defaults = EventStructPayload.DefaultJson(type);
                            eventStructSources.Add(new(EventStructPayload.TypeId(type), type.FullName ?? type.Name, defaults, PayloadFields(type)));
                        }
                        catch { /* Unsupported payload schemas remain unavailable in the picker. */ }
                    var service = type.GetCustomAttribute<EventTargetAttribute>();
                    var target = service?.Id ?? type.FullName ?? type.Name;
                    foreach (var property in type.GetProperties(BindingFlags.Instance | BindingFlags.Public))
                        if (BrutalForge.Runtime.UI.ValueBinding.Supports(property, typeof(bool)) || BrutalForge.Runtime.UI.ValueBinding.Supports(property, typeof(int)) || BrutalForge.Runtime.UI.ValueBinding.Supports(property, typeof(float)))
                            valuePropertySources.Add(new(target, property.Name, property.PropertyType, service != null));
                    foreach (var method in type.GetMethods(BindingFlags.Instance | BindingFlags.Public).Where(EventDispatcher.Supported))
                        eventFunctionSources.Add(new(target, EventDispatcher.FunctionId(method)!, method.Name + "(" + string.Join(", ", method.GetParameters().Select(p => p.ParameterType.Name + " " + p.Name)) + ")", service != null));
                }
            }
        }
        catch (Exception e) { warnings.Add("Could not read compiled event types: " + e.Message); }
        finally { context.Unload(); }
    }
    private void BusButtonInspector(AssetNode component, int index)
    {
        string Read(string name, string fallback = "") => component.Children("property").FirstOrDefault(p => (string?)p.Property("name") == name)?.Value ?? fallback;
        void Write(string name, string value) => Change(() =>
        {
            var field = component.Children("property").FirstOrDefault(p => (string?)p.Property("name") == name);
            if (field == null)
            {
                field = new AssetNode("property", new AssetProperty("name", name), new AssetProperty("type", "string"));
                component.Add(field);
            }
            field.Property("ref")?.Remove();
            field.Value = value;
        });
        DrawBusEventBinding(index, Read("clickBus", IEventBus.ApplicationBus), Read("clickEventType"), Read("clickEventPayload"),
            value => Write("clickBus", value), value => Write("clickEventType", value), value => Write("clickEventPayload", value),
            value => SetPayloadDirect(component, "clickEventPayload", value));
    }
    private static void SetPayloadDirect(AssetNode component, string name, string value)
    {
        var property = component.Children("property").FirstOrDefault(p => (string?)p.Property("name") == name);
        if (property == null)
        {
            property = new AssetNode("property", new AssetProperty("name", name), new AssetProperty("type", "string"));
            component.Add(property);
        }
        property.Property("ref")?.Remove();
        property.Value = value;
    }
    private void DrawBusEventBinding(int index, string bus, string typeId, string payload, Action<string> writeBus, Action<string> writeType, Action<string> writePayload, Action<string> writePayloadDirect)
    {
        EnsureEventFunctionCatalog();
        DrawEventFunctionCatalogStatus();
        FieldLabel("Bus");
        if (ImGui.BeginCombo("##click-bus"u8, U8.Get(eventBusNames.Contains(bus) ? bus : "Missing bus: " + bus)))
        {
            foreach (var name in eventBusNames.Order(StringComparer.Ordinal))
            if (ImGui.Selectable(U8.Get(name), name == bus))
                writeBus(name);
            ImGui.EndCombo();
        }
        var current = eventStructSources.FirstOrDefault(t => t.Id == typeId);
        FieldLabel("Event Struct");
        if (ImGui.BeginCombo("##click-event-type"u8, U8.Get(current?.Label ?? (typeId.Length == 0 ? "Select event struct" : "Missing: " + typeId))))
        {
            ImGui.InputTextWithHint("##event-type-search"u8, "Search structs..."u8, busTypeSearch);
            var filter = busTypeSearch.ToString();
            foreach (var type in eventStructSources.Where(t => t.Label.Contains(filter, StringComparison.OrdinalIgnoreCase)).OrderBy(t => t.Label, StringComparer.Ordinal))
                if (ImGui.Selectable(U8.Get(type.Label), type.Id == typeId))
                {
                    writeType(type.Id);
                    writePayload(type.DefaultPayload);
                    foreach (var key in buffers.Keys.Where(k => k.StartsWith(index + "/bus-payload/", StringComparison.Ordinal)).ToArray())
                        buffers.Remove(key);
                }
            ImGui.EndCombo();
        }
        if (current == null)
            ImGui.TextWrapped("Define a struct implementing IEvent, then build and refresh to list it here."u8);
        if (ImGui.SmallButton("Refresh Event Types and Buses"u8))
            Try(() => RequestEventFunctionRefresh(true));
        if (current is { Fields.Length: > 0 })
        {
            var shortName = current.Label.Split('.').Last().Split('+').Last();
            ImGui.SetNextItemOpen(false, ImGuiCond.FirstUseEver);
            if (ImGui.TreeNodeEx(U8.Get("Event Fields: " + shortName + "###event-fields-" + typeId), ImGuiTreeNodeFlags.SpanAvailWidth))
            {
                DrawEventPayload(index, current, payload.Length == 0 ? current.DefaultPayload : payload, writePayload, writePayloadDirect);
                ImGui.TreePop();
            }
        }
    }
    private void DrawEventPayload(int index, EventStructSource type, string json, Action<string> write, Action<string> writeDirect)
    {
        JsonObject payload;
        try
        {
            payload = JsonNode.Parse(json) as JsonObject ?? throw new JsonException("Payload must be a JSON object.");
        }
        catch (JsonException e)
        {
            FieldLabel("Payload");
            ImGui.TextWrapped(U8.Get("Invalid payload JSON: " + e.Message));
            if (ImGui.SmallButton("Reset Payload"u8))
            {
                foreach (var key in buffers.Keys.Where(k => k.StartsWith(index + "/bus-payload/", StringComparison.Ordinal)).ToArray())
                    buffers.Remove(key);
                write(type.DefaultPayload);
            }
            return;
        }
        var defaults = JsonNode.Parse(type.DefaultPayload) as JsonObject ?? new JsonObject();
        var addedDefaults = false;
        foreach (var field in type.Fields)
        if (!payload.ContainsKey(field.Name))
        {
            payload[field.Name] = defaults[field.Name]?.DeepClone();
            addedDefaults = true;
        }
        if (addedDefaults)
            write(payload.ToJsonString());
        void Set(string name, JsonNode? value)
        {
            payload[name] = value;
            write(payload.ToJsonString());
        }
        void SetFromInput(string name, JsonNode? value)
        {
            payload[name] = value;
            writeDirect(payload.ToJsonString());
        }
        foreach (var field in type.Fields)
        {
            var value = payload[field.Name];
            var key = index + "/bus-payload/" + type.Id + "/" + field.Name;
            ImGui.PushID(U8.Get(key));
            if (field.Kind is "list" or "dictionary" or "reference" or "type" or "struct" or "number" or "unsupported")
            {
                DrawRichEventPayload(field, value, key, node => SetFromInput(field.Name, node));
            }
            else if (field.Kind == "bool")
            {
                FieldLabel(field.Name);
                var enabled = bool.TryParse(value?.ToJsonString(), out var parsed) && parsed;
                if (ImGui.Checkbox("##value"u8, ref enabled))
                    Set(field.Name, JsonValue.Create(enabled));
            }
            else if (field.Kind == "int")
            {
                FieldLabel(field.Name);
                var number = int.TryParse(value?.ToString(), out var parsed) ? parsed : 0;
                if (ImGui.InputInt("##value"u8, ref number))
                    Set(field.Name, JsonValue.Create(number));
            }
            else if (field.Kind == "float")
            {
                FieldLabel(field.Name);
                var number = float.TryParse(value?.ToString(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var parsed) && float.IsFinite(parsed) ? parsed : 0;
                if (ImGui.DragFloat("##value"u8, ref number, .1f))
                    Set(field.Name, JsonValue.Create(number));
            }
            else if (field.Kind == "enum")
            {
                FieldLabel(field.Name);
                var selected = value?.ToString() ?? "";
                if (ImGui.BeginCombo("##value"u8, U8.Get(field.Options.Contains(selected, StringComparer.Ordinal) ? selected : "Select value")))
                {
                    foreach (var option in field.Options)
                    if (ImGui.Selectable(U8.Get(option), option == selected))
                        Set(field.Name, JsonValue.Create(option));
                    ImGui.EndCombo();
                }
            }
            else if (field.Kind == "string")
            {
                Input(key, field.Name, value?.ToString() ?? "", text => SetFromInput(field.Name, JsonValue.Create(text)));
            }
            else
            {
                var text = value?.ToJsonString(new JsonSerializerOptions { WriteIndented = true }) ?? "null";
                string? error = null;
                Input(key, field.Name + " (JSON)", text, raw =>
                {
                    try
                    {
                        SetFromInput(field.Name, JsonNode.Parse(raw));
                    }
                    catch (JsonException e) { error = e.Message; }
                }, true);
                if (buffers.TryGetValue(key, out var buffer))
                {
                    try
                    {
                        _ = JsonNode.Parse(buffer.ToString());
                    }
                    catch (JsonException e) { error = e.Message; }
                }
                if (error != null)
                    ImGui.TextWrapped(U8.Get("Invalid JSON value: " + error));
            }
            ImGui.PopID();
        }
        ImGui.TextDisabled("String members support {value} bindings."u8);
    }
}
