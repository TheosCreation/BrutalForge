using System.Globalization;
using Brutal.Numerics;
using BrutalForge.Runtime.Documents;
using Brutal.ImGuiApi;
using BrutalForge.Runtime.Assets;
using BrutalForge.Runtime.StateMachines;
using BrutalForge.Runtime.Text;

namespace BrutalForge.Editor;

public sealed partial class EditorApp
{
    private StateMachineGraphDocument? stateGraph;
    private StateMachine? stateGraphPreview;
    private bool stateGraphOpen, stateGraphFocused, stateGraphPlaying, stateGraphSight = true, stateGraphRestoreAttempted;
    private string? stateGraphSelected;
    private StateGraphCanvas? stateGraphCanvas;
    private int stateGraphEvent, stateGraphStage;
    private float stateGraphDistance = 10, stateGraphHeight;
    private readonly ImInputString stateGraphName = new(256);
    private readonly Dictionary<string, int> stateGraphMemory = new(StringComparer.Ordinal);
    private string stateGraphNewType = "IdleStateSO";
    private string stateGraphConditionType = "MemoryIntCompareConditionSO";
    private string? stateGraphError;
    private ContentDocument? stateGraphEditingDocument;

    private void OpenStateMachine(string reference)
    {
        if (embeddedAssets != null && embeddedAssets.Assets.ContainsKey(reference)) RequireWritable(embeddedAssets.PathFor(reference));
        if (stateGraph?.Dirty == true)
            stateGraph.Save();
        FlushContentAsset();
        stateGraph = new(project.AssetRoot, reference);
        if (!stateGraph.States.Any())
            throw new InvalidDataException("The selected asset is not a state machine state.");
        stateGraphOpen = true;
        stateGraphSelected = reference;
        stateGraphCanvas = new();
        stateGraphCanvas.SelectedNode = reference;
        stateGraphPreview = null;
        stateGraphPlaying = false;
        stateGraphError = null;
        buffers.Clear();
    }
    private void OpenSelectedStateMachine()
    {
        EnsureContentIndex();
        var selected = FindContentReference(contentSelection ?? "");
        var entry = selected != null && StateMachineAsset.IsStateType(selected.Type) ? selected : contentEntries.FirstOrDefault(asset => StateMachineAsset.IsStateType(asset.Type));
        if (entry?.Id is { } id)
            OpenStateMachine(id);
        else
        {
            var graph = new StateMachineGraphDocument(project.AssetRoot, "");
            var created = graph.Create("IdleStateSO", "Idle State");
            RefreshContentIndex();
            OpenStateMachine(created);
        }
    }
    private void SaveStateGraph()
    {
        stateGraph?.Save();
        stateGraphError = null;
        viewportDirty = true;
        lastEdit = DateTime.UtcNow;
        status = "Saved state machine assets.";
    }
    private void UndoStateGraph(bool redo)
    {
        if (stateGraph == null || stateGraphSelected == null)
            return;
        stateGraph.Undo(redo);
        stateGraphPreview = null;
        stateGraphPlaying = false;
        buffers.Clear();
    }
    private void StateGraphOperation(Action action)
    {
        try
        {
            stateGraphError = null;
            action();
        }
        catch (Exception error) { stateGraphError = error.Message; }
    }
    private void DrawStateMachineEditor()
    {
        if (!stateGraphOpen)
        {
            stateGraphFocused = false;
            stateGraphRestoreAttempted = false;
            return;
        }
        if (!stateGraphRestoreAttempted && stateGraph == null && preferences.StateGraphInitial is { } initial)
        {
            stateGraphRestoreAttempted = true;
            StateGraphOperation(() => OpenStateMachine(initial));
        }
        ImGui.SetNextWindowSize(new(1150, 740), ImGuiCond.FirstUseEver);
        if (!ImGui.Begin("State Machine"u8, ref stateGraphOpen))
        {
            ImGui.End();
            if (!stateGraphOpen && stateGraph?.Dirty == true)
            {
                StateGraphOperation(SaveStateGraph);
                if (stateGraphError != null)
                    stateGraphOpen = true;
            }
            return;
        }
        stateGraphFocused = ImGui.IsWindowFocused(ImGuiFocusedFlags.RootAndChildWindows);
        if (stateGraph == null)
        {
            if (ImGui.Button("Open State Machine"u8))
                StateGraphOperation(OpenSelectedStateMachine);
            ImGui.End();
            return;
        }
        var graph = stateGraph;
        var graphCanvas = stateGraphCanvas ??= new();
        if (ImGui.Button(U8.Get(graph.Dirty ? "Save All *" : "Save All")))
            StateGraphOperation(SaveStateGraph);
        ImGui.SameLine();
        if (ImGui.Button("Revert"u8))
        {
            StateGraphOperation(() => { stateGraph = new(project.AssetRoot, graph.Initial); stateGraphSelected = graph.Initial; stateGraphPreview = null; stateGraphPlaying = false; buffers.Clear(); });
            ImGui.End();
            return;
        }
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Reload source assets and discard unsaved graph edits."u8);
        ImGui.SameLine();
        if (ImGui.Button("Undo"u8))
            UndoStateGraph(false);
        ImGui.SameLine();
        if (ImGui.Button("Redo"u8))
            UndoStateGraph(true);
        ImGui.SameLine();
        if (ImGui.Button("Frame"u8))
            graphCanvas.Pan = new(40, 40);
        ImGui.SameLine();
        if (ImGui.Button("New State"u8))
            ImGui.OpenPopup("New state asset"u8);
        if (ImGui.BeginPopup("New state asset"u8))
        {
            ImGui.InputTextWithHint("##state-name"u8, "State name"u8, stateGraphName);
            if (ImGui.BeginCombo("Behaviour"u8, U8.Get(stateGraphNewType)))
            {
                foreach (var type in graph.Assets.Values.Select(asset => asset.Type).Where(StateMachineAsset.IsStateType).Append("IdleStateSO").Distinct().Order(StringComparer.Ordinal))
                    if (ImGui.Selectable(U8.Get(type), stateGraphNewType == type))
                        stateGraphNewType = type;
                ImGui.EndCombo();
            }
            ImGui.TextWrapped("Creates an independent asset from this behaviour's settings. Connect it to the graph using a transition."u8);
            if (ImGui.Button("Create State"u8))
                StateGraphOperation(() =>
                {
                    stateGraphSelected = graph.Create(stateGraphNewType, stateGraphName.ToString());
                    stateGraphName.SetValue(ReadOnlySpan<char>.Empty);
                    buffers.Clear();
                    RefreshContentIndex();
                    ImGui.CloseCurrentPopup();
                });
            ImGui.EndPopup();
        }
        ImGui.SameLine();
        if (ImGui.Button("New Condition"u8))
            ImGui.OpenPopup("New condition asset"u8);
        if (ImGui.BeginPopup("New condition asset"u8))
        {
            ImGui.InputTextWithHint("##condition-name"u8, "Condition name"u8, stateGraphName);
            if (ImGui.BeginCombo("Condition Type"u8, U8.Get(stateGraphConditionType)))
            {
                foreach (var type in graph.Assets.Values.Select(asset => asset.Type).Where(type => type.EndsWith("ConditionSO", StringComparison.Ordinal))
                    .Concat(["MemoryIntCompareConditionSO", "AxisConditionSO", "StageConditionSO"]).Distinct().Order(StringComparer.Ordinal))
                    if (ImGui.Selectable(U8.Get(type), stateGraphConditionType == type))
                        stateGraphConditionType = type;
                ImGui.EndCombo();
            }
            if (ImGui.Button("Create Condition"u8))
                StateGraphOperation(() =>
                {
                    graph.Create(stateGraphConditionType, stateGraphName.ToString());
                    stateGraphName.SetValue(ReadOnlySpan<char>.Empty);
                    RefreshContentIndex();
                    ImGui.CloseCurrentPopup();
                });
            ImGui.EndPopup();
        }
        ImGui.SameLine();
        if (ImGui.BeginCombo("##include-state"u8, "Add Existing State"u8))
        {
            foreach (var asset in graph.Assets.Values.Where(asset => StateMachineAsset.IsStateType(asset.Type)).OrderBy(asset => asset.Name, StringComparer.Ordinal))
                if (ImGui.Selectable(U8.Get(asset.Name + "##" + asset.Id)))
                    StateGraphOperation(() => { graph.Include(asset.Id); stateGraphSelected = asset.Id; buffers.Clear(); });
            ImGui.EndCombo();
        }
        ImGui.Separator();
        if (ImGui.Button(stateGraphPlaying ? "Pause Preview"u8 : "Preview Transitions"u8))
            StateGraphOperation(() =>
            {
                stateGraphPreview ??= new StateMachine(graph.Initial, graph.Resolve);
                stateGraphPlaying = !stateGraphPlaying;
            });
        ImGui.SameLine();
        if (ImGui.Button("Reset Preview"u8))
        {
            stateGraphPreview = null;
            stateGraphPlaying = false;
        }
        ImGui.SameLine();
        ImGui.SetNextItemWidth(85);
        ImGui.InputInt("Event ID"u8, ref stateGraphEvent);
        ImGui.SameLine();
        if (ImGui.Button("Send Event"u8))
            StateGraphOperation(() => { stateGraphPreview ??= new StateMachine(graph.Initial, graph.Resolve); ConfigureStatePreview(); stateGraphPreview.Publish(stateGraphEvent); });
        if (stateGraphPreview != null)
        {
            ConfigureStatePreview();
            if (stateGraphPlaying)
                StateGraphOperation(() => stateGraphPreview.Step(ImGui.GetIO().DeltaTime));
            ImGui.Text(U8.Get("Active: " + graph.Assets[stateGraphPreview.CurrentId].Name + "    State time: " + stateGraphPreview.StateTime.ToString("0.00", CultureInfo.InvariantCulture)));
        }
        if (stateGraphError != null)
            ImGui.TextWrapped(U8.Get(stateGraphError));
        var width = Math.Max(220, ImGui.GetContentRegionAvail().X - 385);
        ImGui.BeginChild("State graph"u8, new float2(width, 0), ImGuiChildFlags.Borders, ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse);
        DrawStateGraphCanvas();
        ImGui.EndChild();
        ImGui.SameLine();
        ImGui.BeginChild("State properties"u8, new float2(0));
        DrawStateGraphInspector();
        ImGui.EndChild();
        ImGui.End();
        if (!stateGraphOpen && graph.Dirty)
        {
            StateGraphOperation(SaveStateGraph);
            if (stateGraphError != null)
                stateGraphOpen = true;
        }
    }
    private void ConfigureStatePreview()
    {
        if (stateGraphPreview == null)
            return;
        stateGraphPreview.Context.Stage = stateGraphStage;
        stateGraphPreview.Context.Target = new float3(stateGraphDistance, stateGraphHeight, 0);
        stateGraphPreview.Context.HasLineOfSight = () => stateGraphSight;
        stateGraphPreview.Context.Diagnostic = message => stateGraphError = message;
        foreach (var pair in stateGraphMemory)
            stateGraphPreview.Context.Integers[pair.Key] = pair.Value;
    }
    private float2 StateNodePosition(string id, int index)
    {
        var xml = stateGraph!.Get(id).Root;
        return new(Parse((string?)xml.Property("editorX"), index % 4 * 275), Parse((string?)xml.Property("editorY"), index / 4 * 145));
        static float Parse(string? value, float fallback) => float.TryParse(value, CultureInfo.InvariantCulture, out var number) && float.IsFinite(number) ? number : fallback;
    }
    private void DrawStateGraphCanvas()
    {
        var graph = stateGraph!;
        var canvas = stateGraphCanvas ??= new();
        var nodes = graph.States.ToArray();
        var visualNodes = nodes.Select((node, index) =>
        {
            var data = new GameComponentData(node.Value.Root);
            var choices = StateMachineAsset.Candidates(data).Length;
            return new StateGraphNode(node.Key, graph.Assets[node.Key].Name, graph.Assets[node.Key].Type + "  " + StateMachineAsset.Transitions(data).Length + " transitions" + (choices > 0 ? ", " + choices + " choices" : ""),
                StateNodePosition(node.Key, index), node.Key == graph.Initial, stateGraphPreview?.CurrentId == node.Key);
        }).ToArray();
        var visualEdges = nodes.SelectMany(node =>
        {
            var data = new GameComponentData(node.Value.Root);
            return StateMachineAsset.Transitions(data).Select(transition => new StateGraphEdge(
                TransitionGraphId(node.Key, transition.Index), node.Key, transition.Target, "Event " + transition.Event));
        }).Concat(nodes.SelectMany(node => StateMachineAsset.Candidates(new(node.Value.Root)).Select(candidate =>
            new StateGraphEdge(CandidateGraphId(node.Key, candidate.Index), node.Key, candidate.Target, "Choice", Alternate: true))))
            .ToArray();
        var available = ImGui.GetContentRegionAvail();
        canvas.Draw(available, visualNodes, visualEdges, new(225, 82), "Drag states; drag an output port to an input port to connect. Middle-drag to pan.",
            (id, position) =>
            {
                var index = Array.FindIndex(nodes, node => node.Key == id);
                if (index < 0)
                    return;
                var document = nodes[index].Value;
                graph.Change(document, () =>
                {
                    document.Root.SetProperty("editorX", position.X.ToString("R", CultureInfo.InvariantCulture));
                    document.Root.SetProperty("editorY", position.Y.ToString("R", CultureInfo.InvariantCulture));
                }, true);
            },
            (from, to) =>
            {
                var source = graph.Get(from);
                var candidate = (string?)source.Root.Property("type") == "ContextSelectStateSO";
                var index = candidate ? StateMachineAsset.Candidates(new(source.Root)).Length : StateMachineAsset.Transitions(new(source.Root)).Length;
                graph.Change(source, () => { if (candidate) StateMachineAsset.AddCandidate(source.Root, to); else StateMachineAsset.AddTransition(source.Root, to); });
                graph.Include(to);
                stateGraphSelected = from;
                canvas.SelectedNode = from;
                canvas.SelectedEdge = candidate ? CandidateGraphId(from, index) : TransitionGraphId(from, index);
                buffers.Clear();
            });
        if (!ImGui.GetIO().MouseDown[0])
            graph.EndGesture();
        if (canvas.SelectedNode is { } selectedNode && graph.Assets.ContainsKey(selectedNode) && stateGraphSelected != selectedNode)
        {
            stateGraphSelected = selectedNode;
            buffers.Clear();
        }
        if (canvas.SelectedEdge is { } selectedEdge)
        {
            var source = visualEdges.FirstOrDefault(edge => edge.Id == selectedEdge)?.Source;
            if (source != null && stateGraphSelected != source)
            {
                stateGraphSelected = source;
                buffers.Clear();
            }
        }
    }
    private static string TransitionGraphId(string state, int index) => "transition:" + state + ":" + index;
    private static string CandidateGraphId(string state, int index) => "candidate:" + state + ":" + index;
    private void DrawStateGraphInspector()
    {
        var graph = stateGraph!;
        ImGui.SetNextItemWidth(90);
        ImGui.InputInt("Preview Stage"u8, ref stateGraphStage);
        ImGui.SetNextItemWidth(90);
        ImGui.DragFloat("Target Distance"u8, ref stateGraphDistance, .5f);
        ImGui.SetNextItemWidth(90);
        ImGui.DragFloat("Target Height"u8, ref stateGraphHeight, .5f);
        ImGui.Checkbox("Line of Sight"u8, ref stateGraphSight);
        foreach (var key in graph.Assets.Values.Where(asset => asset.Type == "MemoryIntCompareConditionSO").ToArray().Select(condition => new GameComponentData(graph.Get(condition.Id).Root).Text("key")).Where(key => key.Length > 0).Distinct())
        {
            var value = stateGraphMemory.GetValueOrDefault(key);
            ImGui.PushID(U8.Get(key));
            ImGui.SetNextItemWidth(90);
            if (ImGui.InputInt(U8.Get("Memory: " + key), ref value))
                stateGraphMemory[key] = value;
            ImGui.PopID();
        }
        if (stateGraphSelected is not { } id)
            return;
        var document = graph.Get(id);
        var data = new GameComponentData(document.Root);
        ImGui.SeparatorText(U8.Get(graph.Assets[id].Name));
        ImGui.TextWrapped(U8.Get(data.Type));
        if (ImGui.Button("Reveal Asset"u8))
            Try(() => SelectAsset(id));
        ImGui.TextDisabled("Transition order is priority. The first passing link wins."u8);
        foreach (var transition in StateMachineAsset.Transitions(data))
        {
            ImGui.PushID(transition.Index);
            if (ImGui.TreeNodeEx(U8.Get("Event " + transition.Event + " -> " + (graph.Assets.GetValueOrDefault(transition.Target)?.Name ?? "Missing target") + "###transition"),
                stateGraphCanvas?.SelectedEdge == TransitionGraphId(id, transition.Index) ? ImGuiTreeNodeFlags.DefaultOpen : ImGuiTreeNodeFlags.None))
            {
                var prefix = $"transitions.Array.data[{transition.Index}].";
                var eventId = transition.Event;
                if (ImGui.InputInt("Event"u8, ref eventId))
                    graph.Change(document, () => StateMachineAsset.Set(document.Root, prefix + "eventID", eventId.ToString(CultureInfo.InvariantCulture), "Integer"));
                if (ImGui.BeginCombo("Target State"u8, U8.Get(graph.Assets.GetValueOrDefault(transition.Target)?.Name ?? "Choose state")))
                {
                    foreach (var target in graph.Assets.Values.Where(asset => StateMachineAsset.IsStateType(asset.Type)).OrderBy(asset => asset.Name, StringComparer.Ordinal))
                        if (ImGui.Selectable(U8.Get(target.Name + "##" + target.Id), target.Id == transition.Target))
                            StateGraphOperation(() =>
                            {
                                graph.Change(document, () => StateMachineAsset.Set(document.Root, prefix + "targetState", target.Id, "ObjectReference", true));
                                graph.Include(target.Id);
                            });
                    ImGui.EndCombo();
                }
                var cooldown = transition.Cooldown;
                if (ImGui.DragFloat("Cooldown"u8, ref cooldown, .05f, 0, 3600))
                    graph.Change(document, () => StateMachineAsset.Set(document.Root, prefix + "cooldown", Math.Max(0, cooldown).ToString("R", CultureInfo.InvariantCulture), "Float"), true);
                var sight = transition.RequireLineOfSight;
                if (ImGui.Checkbox("Require Line of Sight"u8, ref sight))
                    graph.Change(document, () => StateMachineAsset.Set(document.Root, prefix + "requireLineOfSight", sight.ToString().ToLowerInvariant(), "Boolean"));
                for (var i = 0; i < transition.Conditions.Length; i++)
                {
                    var condition = transition.Conditions[i];
                    ImGui.PushID(i);
                    ImGui.TextWrapped(U8.Get(graph.Assets.GetValueOrDefault(condition)?.Name ?? "Missing condition"));
                    if (ImGui.SmallButton("Remove Condition"u8))
                    {
                        var remove = i;
                        graph.Change(document, () => StateMachineAsset.RemoveCondition(document.Root, transition.Index, remove));
                    }
                    if (graph.Assets.ContainsKey(condition) && ImGui.TreeNode("Condition Settings"u8))
                    {
                        DrawStateGraphFields(graph.Get(condition), "condition/" + condition);
                        ImGui.TreePop();
                    }
                    ImGui.PopID();
                }
                if (ImGui.BeginCombo("Add Condition"u8, "Select condition asset"u8))
                {
                    foreach (var condition in graph.Assets.Values.Where(asset => asset.Type.EndsWith("ConditionSO", StringComparison.Ordinal)).OrderBy(asset => asset.Name, StringComparer.Ordinal))
                        if (ImGui.Selectable(U8.Get(condition.Name + "##" + condition.Id)))
                            graph.Change(document, () => StateMachineAsset.AddCondition(document.Root, transition.Index, condition.Id));
                    ImGui.EndCombo();
                }
                if (ImGui.Button("Remove Transition"u8))
                    graph.Change(document, () => StateMachineAsset.RemoveTransition(document.Root, transition.Index));
                if (transition.Index > 0)
                {
                    ImGui.SameLine();
                    if (ImGui.Button("Priority Up"u8))
                        graph.Change(document, () => StateMachineAsset.MoveTransition(document.Root, transition.Index, transition.Index - 1));
                }
                if (transition.Index + 1 < StateMachineAsset.Transitions(new(document.Root)).Length)
                {
                    ImGui.SameLine();
                    if (ImGui.Button("Priority Down"u8))
                        graph.Change(document, () => StateMachineAsset.MoveTransition(document.Root, transition.Index, transition.Index + 1));
                }
                ImGui.TreePop();
            }
            ImGui.PopID();
        }
        if (ImGui.Button("Add Transition"u8))
            graph.Change(document, () => StateMachineAsset.AddTransition(document.Root, id));
        if (data.Type == "ContextSelectStateSO")
            DrawStateCandidates(document, id);
        if (ImGui.CollapsingHeader("State Settings"u8, ImGuiTreeNodeFlags.DefaultOpen))
            DrawStateGraphFields(document, "state/" + id);
        foreach (var error in graph.Validate())
            ImGui.TextWrapped(U8.Get(error));
    }
    private void DrawStateGraphFields(ContentDocument graphDocument, string key)
    {
        var previousDocument = stateGraphEditingDocument;
        try
        {
            stateGraphEditingDocument = graphDocument;
            foreach (var field in graphDocument.Root.Children("field").Where(field => !InternalField((string?)field.Property("name") ?? "") && ((string?)field.Property("name"))?.StartsWith("transitions.", StringComparison.Ordinal) != true && ((string?)field.Property("name"))?.StartsWith("candidates.", StringComparison.Ordinal) != true).ToArray())
            {
                var name = (string?)field.Property("name") ?? "";
                ImGui.PushID(U8.Get(name));
                if (name == "op" && ((string?)graphDocument.Root.Property("type")) is "AxisConditionSO" or "StageConditionSO" or "MemoryIntCompareConditionSO")
                {
                    var options = new[] { "Less Than", "Less Than or Equal", "Greater Than", "Greater Than or Equal", "Equal", "Not Equal" };
                    var value = int.TryParse(field.Value, out var parsed) ? parsed : -1;
                    if (ImGui.BeginCombo("Comparison"u8, U8.Get(value >= 0 && value < options.Length ? options[value] : "Unknown comparison")))
                    {
                        for (var i = 0; i < options.Length; i++)
                        if (ImGui.Selectable(U8.Get(options[i]), value == i))
                        {
                            var selected = i;
                            Change(() => field.Value = selected.ToString(CultureInfo.InvariantCulture));
                        }
                        ImGui.EndCombo();
                    }
                }
                else
                    DrawSharedField([field], key + "/" + name);
                ImGui.PopID();
            }
        }
        finally { stateGraphEditingDocument = previousDocument; }
    }
}
