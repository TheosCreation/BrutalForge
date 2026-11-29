using System.Text.RegularExpressions;
using System.Reflection;
using BrutalForge.Runtime.Documents;
using Brutal.ImGuiApi;
using BrutalForge.Runtime.Events;
using BrutalForge.Runtime.Threading;
using BrutalForge.Runtime.Text;

namespace BrutalForge.Editor;

public sealed partial class EditorApp
{
    private sealed record EventFunctionSource(string Target, string Id, string Label, bool Service);
    private readonly List<EventFunctionSource> eventFunctionSources = [];
    private sealed record ValuePropertySource(string Target, string Name, Type Type, bool Service);
    private readonly List<ValuePropertySource> valuePropertySources = [];
    private sealed record EventFunctionCatalog(EventFunctionSource[] Functions, ValuePropertySource[] Properties, EventStructSource[] Structs,
        (string Id, string Label)[] Types, string[] Buses, string[] Warnings);
    private Task<EventFunctionCatalog>? eventFunctionRefreshTask;
    private int eventFunctionRefreshVersion, eventFunctionRefreshTaskVersion;
    private bool eventFunctionsAttempted, eventFunctionsLoading;
    private string? eventFunctionsLoadError;
    private sealed record EventPayloadField(string Name, string Kind, string[] Options)
    {
        public EventPayloadField[] Children { get; init; } = [];
        public EventPayloadField? Element
        {
            get; init;
        }
        public string TypeName { get; init; } = "";
        public string KeyKind { get; init; } = "string";
        public string[] KeyOptions { get; init; } = [];
    }
    private sealed record EventStructSource(string Id, string Label, string DefaultPayload, EventPayloadField[] Fields);
    private readonly List<EventStructSource> eventStructSources = [];
    private readonly List<(string Id, string Label)> eventTypeSources = [];
    private readonly HashSet<string> eventBusNames = new(EventBusRegistry.DefaultNames, StringComparer.Ordinal);
    private bool eventFunctionsLoaded;
    private static EventFunctionCatalog BuildEventFunctionCatalog(string root, string? moduleAssembly, string? moduleType)
    {
        var functionsCatalog = new List<EventFunctionSource>();
        var propertiesCatalog = new List<ValuePropertySource>();
        var structsCatalog = new List<EventStructSource>();
        var typesCatalog = new List<(string Id, string Label)>();
        var busesCatalog = new HashSet<string>(EventBusRegistry.DefaultNames, StringComparer.Ordinal);
        var warnings = new List<string>();
        ReadReflectedEventCatalog(moduleAssembly, moduleType, functionsCatalog, propertiesCatalog, structsCatalog, typesCatalog, busesCatalog, warnings);
        var classes = new Regex(@"(?:\[EventTarget\(""(?<target>[^""]+)""\)\]\s*)?(?:(?:public|internal|private|protected|sealed|abstract|partial|static)\s+)*class\s+(?<class>\w+)");
        var functions = new Regex(@"(?:\[(?<attribute>EventFunction|AnimationEvent)(?:Attribute)?(?:\(""(?<id>[^""]+)""\))?\]\s*)?public\s+(?:(?:virtual|override|sealed|new|async)\s+)*void\s+(?<method>\w+)\s*\((?<args>[^)]*)\)");
        foreach (var path in EnumerateAnimationSourceFiles(root))
        {
            var source = File.ReadAllText(path);
            var types = classes.Matches(source).Cast<Match>().ToArray();
            foreach (Match function in functions.Matches(source))
            {
                var type = types.LastOrDefault(c => c.Index < function.Index);
                if (type == null)
                    continue;
                var args = function.Groups["args"].Value.Trim();
                if (args.Length > 0 && !Regex.IsMatch(args, @"^(?:EventContext|string|float|int|bool)\s+\w+$"))
                    continue;
                var method = function.Groups["method"].Value;
                var argument = args.Length == 0 ? "" : args.Split(' ', StringSplitOptions.RemoveEmptyEntries)[0];
                var parameter = argument switch
                {
                    "string" => typeof(string).FullName,
                    "float" => typeof(float).FullName,
                    "int" => typeof(int).FullName,
                    "bool" => typeof(bool).FullName,
                    "EventContext" => typeof(EventContext).FullName,
                    _ => ""
                };
                var id = function.Groups["id"].Success ? function.Groups["id"].Value : function.Groups["attribute"].Value == "AnimationEvent" ? method : method + "(" + parameter + ")";
                var target = type.Groups["target"].Success ? type.Groups["target"].Value : type.Groups["class"].Value;
                if (!functionsCatalog.Any(f => (f.Target == target || f.Target.EndsWith("." + target, StringComparison.Ordinal) || f.Target.EndsWith("+" + target, StringComparison.Ordinal)) && f.Id == id))
                    functionsCatalog.Add(new(target, id, method + "(" + args + ")", type.Groups["target"].Success));
            }
        }
        return new(functionsCatalog.ToArray(), propertiesCatalog.ToArray(), structsCatalog.ToArray(), typesCatalog.ToArray(), busesCatalog.ToArray(), warnings.ToArray());
    }
    private void ApplyEventFunctionCatalog(EventFunctionCatalog catalog)
    {
        eventFunctionSources.Clear();
        eventFunctionSources.AddRange(catalog.Functions);
        valuePropertySources.Clear();
        valuePropertySources.AddRange(catalog.Properties);
        eventStructSources.Clear();
        eventStructSources.AddRange(catalog.Structs);
        eventTypeSources.Clear();
        eventTypeSources.AddRange(catalog.Types);
        eventBusNames.Clear();
        eventBusNames.UnionWith(catalog.Buses);
        foreach (var warning in catalog.Warnings)
            AddConsoleMessage(warning, ConsoleSeverity.Warning);
        eventFunctionsLoaded = true;
        eventFunctionsLoading = false;
        eventFunctionsAttempted = true;
        eventFunctionsLoadError = null;
    }
    private void RefreshEventFunctions()
    {
        eventFunctionRefreshVersion++;
        eventFunctionRefreshTask = null;
        eventFunctionsLoading = false;
        eventFunctionsAttempted = true;
        ApplyEventFunctionCatalog(BuildEventFunctionCatalog(project.Root, project.ModuleAssembly, project.ModuleType));
    }
    private void RequestEventFunctionRefresh(bool force = false)
    {
        CompleteEventFunctionRefresh();
        if (eventFunctionRefreshTask != null || !force && eventFunctionsAttempted)
            return;
        var root = project.Root;
        var moduleAssembly = project.ModuleAssembly;
        var moduleType = project.ModuleType;
        var version = ++eventFunctionRefreshVersion;
        eventFunctionRefreshTask = BackgroundJobs.RunAsync(() => BuildEventFunctionCatalog(root, moduleAssembly, moduleType), "Index event functions");
        eventFunctionRefreshTaskVersion = version;
        eventFunctionsAttempted = true;
        eventFunctionsLoading = true;
        eventFunctionsLoadError = null;
    }
    private void CompleteEventFunctionRefresh()
    {
        var task = eventFunctionRefreshTask;
        if (task?.IsCompleted != true)
            return;
        eventFunctionRefreshTask = null;
        eventFunctionsLoading = false;
        if (eventFunctionRefreshTaskVersion != eventFunctionRefreshVersion)
            return;
        try
        {
            ApplyEventFunctionCatalog(task.GetAwaiter().GetResult());
        }
        catch (Exception error)
        {
            eventFunctionsLoadError = error.Message;
            AddConsoleMessage("Could not refresh the event catalog: " + error.Message, ConsoleSeverity.Error);
        }
    }
    private void EnsureEventFunctionCatalog()
    {
        CompleteEventFunctionRefresh();
        if (!eventFunctionsLoaded && !eventFunctionsAttempted)
            RequestEventFunctionRefresh();
    }
    private void DrawEventFunctionCatalogStatus()
    {
        if (eventFunctionsLoading)
            ImGui.TextDisabled("Loading project event functions and properties..."u8);
        else if (eventFunctionsLoadError is { } error)
            ImGui.TextWrapped(U8.Get("Could not load event catalog: " + error));
    }
    private void EventAssetPicker(string value, Action<string> write)
    {
        EnsureContentIndex();
        var entry = FindContentReference(value);
        if (ImGui.BeginCombo("##event-asset"u8, U8.Get(entry?.Name ?? (value.Length == 0 ? "Select event asset" : "Missing: " + value))))
        {
            if (ImGui.Selectable("None"u8, value.Length == 0))
                write("");
            foreach (var candidate in contentEntries.Where(e => e.Type == "Engine.Event"))
                if (ImGui.Selectable(U8.Get(candidate.Name + "##" + candidate.Id), candidate.Id == value))
                    write(candidate.Id!);
            ImGui.EndCombo();
        }
        if (AcceptContentAssetPayload() is { } dropped)
        {
            if (dropped.Type == "Engine.Event" && dropped.Id != null)
                write(dropped.Id);
            else
            {
                status = "Choose an Event asset for this connection.";
                AddConsoleMessage(status, ConsoleSeverity.Warning);
            }
        }
        if (value.Length > 0 && entry?.Type != "Engine.Event")
            ImGui.TextWrapped("This connection does not reference an Event asset."u8);
        if (ImGui.SmallButton("New Event Asset"u8))
            Try(() => write(CreateEventAsset()));
    }
    private string CreateEventAsset()
    {
        var folder = Path.Combine(project.AssetRoot, contentFolder);
        Directory.CreateDirectory(folder);
        var name = "New Event";
        var path = Path.Combine(folder, name + ".event.json");
        var suffix = 1;
        while (File.Exists(path))
        {
            name = "New Event " + suffix++;
            path = Path.Combine(folder, name + ".event.json");
        }
        var id = Guid.NewGuid().ToString("D");
        var xml = new AssetNode("eventAsset", new AssetProperty("id", id), new AssetProperty("version", 1), new AssetProperty("name", name));
        var catalogPath = BrutalForge.Runtime.Assets.GameAssetCatalog.CatalogFilePath(project.AssetRoot);
        var catalog = File.Exists(catalogPath) ? BrutalForge.Runtime.Assets.GameAssetCatalog.ReadDocument(catalogPath) : new AssetNode("assets", new AssetProperty("version", 1));
        catalog.Add(new AssetNode("asset", new AssetProperty("id", id), new AssetProperty("name", name), new AssetProperty("type", "Engine.Event"), new AssetProperty("path", Path.GetRelativePath(project.AssetRoot, path).Replace('\\', '/'))));
        FlushContentAsset();
        SaveContentXml(path, xml);
        try
        {
            SaveContentXml(catalogPath, catalog);
        }
        catch { File.Delete(path); throw; }
        RefreshContentIndex();
        referenceNamesLoaded = false;
        status = "Created " + name;
        return id;
    }
    private void ButtonEventsInspector(AssetNode component, int index)
    {
        string Read(string key, string fallback = "")
        {
            var p = component.Children("property").FirstOrDefault(e => (string?)e.Property("name") == key);
            return p == null ? fallback : (string?)p.Property("ref") ?? p.Value;
        }
        void Write(string key, string value, bool reference = false) => Change(() =>
        {
            var p = component.Children("property").FirstOrDefault(e => (string?)e.Property("name") == key);
            if (p == null)
            {
                p = new AssetNode("property", new AssetProperty("name", key), new AssetProperty("type", "string"));
                component.Add(p);
            }
            if (reference)
            {
                p.Value = "";
                p.SetProperty("ref", value);
            }
            else
            {
                p.Property("ref")?.Remove();
                p.Value = value;
            }
        });
        ImGui.SeparatorText("On Click"u8);
        var mode = Read("clickMode", "String");
        FieldLabel("Connection");
        if (ImGui.BeginCombo("##click-mode"u8, U8.Get(mode switch
        {
            "Event" => "Event Asset",
            "Function" => "Function",
            "Bus" => "Event Bus",
            _ => "String Action"
        })))
        {
            foreach (var (id, label) in new[] { ("Event", "Event Asset"), ("Bus", "Event Bus"), ("Function", "Function"), ("String", "String Action") })
                if (ImGui.Selectable(U8.Get(label), mode == id))
                {
                    Write("clickMode", id);
                    mode = id;
                }
            ImGui.EndCombo();
        }
        if (mode == "String")
        {
            Input(index + "/click-action", "Action", Read("action"), s => Write("action", s));
            ImGui.TextDisabled("Handled by game code; unhandled actions are reported at runtime."u8);
            return;
        }
        if (mode == "Bus")
        {
            ImGui.TextWrapped("Publishes a typed IEvent struct on the selected bus. Receivers subscribe to that same type and bus in code."u8);
            BusButtonInspector(component, index);
            return;
        }
        if (mode == "Event")
        {
            FieldLabel("Event Asset");
            EventAssetPicker(Read("clickEvent"), s => Write("clickEvent", s, true));
            ImGui.TextWrapped("Raises a named signal. Code must subscribe to this asset's ID on the button's runtime dispatcher. Select the asset to see setup instructions and a listener example."u8);
        }
        else
        {
            ImGui.TextWrapped("Calls a public void method directly on the selected runtime component or registered service."u8);
            EnsureEventFunctionCatalog();
            DrawEventFunctionCatalogStatus();
            var target = Read("clickTarget");
            FieldLabel("Target");
            var targetLabel = target.Length == 0 ? "Select runtime target" : eventFunctionSources.Any(f => f.Service && f.Target == target) ? target + " (Service)" : ReferenceName(target);
            if (ImGui.BeginCombo("##click-target"u8, U8.Get(targetLabel)))
            {
                EnsureObjectReferenceNames();
                if (ImGui.Selectable("None"u8, target.Length == 0))
                {
                    Write("clickTarget", "", true);
                    target = "";
                }
                foreach (var candidate in eventFunctionSources.Where(f => f.Service).Select(f => f.Target).Distinct())
                    if (ImGui.Selectable(U8.Get(candidate), candidate == target))
                    {
                        Write("clickTarget", candidate, true);
                        target = candidate;
                    }
                foreach (var candidate in document.Scene.Root.Descendants("component").Where(c => c.Property("id") != null && eventFunctionSources.Any(f => !f.Service && ((string?)c.Property("type") == f.Target || ((string?)c.Property("type"))?.EndsWith("." + f.Target, StringComparison.Ordinal) == true))))
                {
                    var id = (string)candidate.Property("id")!;
                    if (ImGui.Selectable(U8.Get(ReferenceName(id) + "##" + id), target == id))
                    {
                        Write("clickTarget", id, true);
                        target = id;
                    }
                }
                ImGui.EndCombo();
            }
            if (AcceptContentAssetPayload() is { } dropped)
                status = "Function targets are runtime objects, not asset files.";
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
            if (!compatible.Any(f => f.Id == function))
                ImGui.TextWrapped("Missing function or target. Choose a compatible public void method; attributes are optional."u8);
            if (ImGui.SmallButton("Refresh Functions"u8))
                Try(() => RequestEventFunctionRefresh(true));
        }
        if (ImGui.TreeNode("Arguments"u8))
        {
            foreach (var key in new[] { "String", "Float", "Int", "Bool", "Reference" })
                Input(index + "/click-" + key, key, Read("click" + key, key is "Float" or "Int" ? "0" : key == "Bool" ? "false" : ""), s => Write("click" + key, s));
            ImGui.TreePop();
        }
        var error = ClickBinding.Read(component, "Inspector").Error;
        if (error != null)
            ImGui.TextWrapped(U8.Get(error));
    }
}
