using System.Globalization;
using BrutalForge.Runtime.Documents;
using Brutal.ImGuiApi;
using Brutal.Numerics;
using BrutalForge.Runtime.Text;
namespace BrutalForge.Editor;

public sealed partial class EditorApp
{
    private string? controllerTransitionToRemove;
    private void DrawAnimatorStateGraph(ContentDocument machine, string[] states, string entry)
    {
        if (!ImGui.BeginChild("State graph"u8, new float2(0, 260), ImGuiChildFlags.Borders))
        {
            ImGui.EndChild();
            return;
        }
        var canvas = ControllerGraphCanvas(machine.Path);
        var available = ImGui.GetContentRegionAvail();
        var cellWidth = Math.Max(220, (available.X - 20) / 3);
        float2 Position(int index) => new(index % 3 * cellWidth + 12, index / 3 * 100 + 16);
        var nodes = states.Select((id, index) =>
        {
            var stored = ParseAnimatorPosition(AnimatorControllerData.Value(machine.Root, $"m_ChildStates.Array.data[{index}].m_Position"), Position(index));
            var active = animatorPreviewPlayback?.StateId == id;
            return new StateGraphNode(id, (id == entry ? "[Entry] " : "") + ControllerStateName(id),
                "Motion: " + (ControllerDocument(id) is { } state ? AnimatorControllerData.Reference(state.Root, "m_Motion") : "missing"),
                stored, id == entry, active);
        }).ToArray();
        var edges = states.SelectMany(source => ControllerDocument(source) is { } state
            ? Enumerable.Range(0, AnimatorControllerData.Count(state.Root, "m_Transitions.Array.size")).Select(index =>
            {
                var reference = AnimatorControllerData.Reference(state.Root, $"m_Transitions.Array.data[{index}]");
                var transition = ControllerDocument(reference);
                var destination = transition == null ? "" : AnimatorControllerData.Reference(transition.Root, "m_DstState");
                var active = animatorPreviewPlayback?.PreviousStateId == source && animatorPreviewPlayback?.StateId == destination;
                return new StateGraphEdge(reference, source, destination, "Transition", active);
            }).Where(edge => edge.Id.Length > 0)
            : Enumerable.Empty<StateGraphEdge>()).ToArray();
        canvas.Draw(available, nodes, edges, new(190, 64), "Drag state ports to create transitions; click a line to inspect it. Middle-drag to pan.",
            (id, position) =>
            {
                var index = Array.IndexOf(states, id);
                if (index < 0)
                    return;
                ControllerChange(machine, () => AnimatorControllerData.Set(machine.Root, $"m_ChildStates.Array.data[{index}].m_Position",
                    $"{position.X.ToString("R", CultureInfo.InvariantCulture)} {position.Y.ToString("R", CultureInfo.InvariantCulture)} 0"));
            },
            (from, to) =>
            {
                if (ControllerDocument(from) is { } state)
                    AddImportedAnimatorTransition(state, states, to);
            });
        if (canvas.SelectedNode is { } selected && states.Contains(selected))
            controllerGraphSelection = selected;
        if (canvas.SelectedEdge is { } selectedTransition && edges.Any(edge => edge.Id == selectedTransition))
        {
            controllerTransitionSelection = selectedTransition;
            var source = edges.First(edge => edge.Id == controllerTransitionSelection).Source;
            controllerGraphSelection = source;
        }
        else if (canvas.SelectedNode != null)
            controllerTransitionSelection = null;
        ImGui.EndChild();
    }
    private StateGraphCanvas ControllerGraphCanvas(string key)
    {
        if (controllerGraphCanvases.TryGetValue(key, out var canvas))
            return canvas;
        canvas = new()
        {
            Pan = new(20, 15)
        };
        controllerGraphCanvases.Add(key, canvas);
        return canvas;
    }
    private static float2 ParseAnimatorPosition(string value, float2 fallback)
    {
        var parts = value.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return parts.Length >= 2
            && float.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var x) && float.IsFinite(x)
            && float.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var y) && float.IsFinite(y)
                ? new(x, y) : fallback;
    }
    private string CreateAnimatorSubAsset(string type, string name, AssetNode xml)
    {
        if (controllerEditorPath == null)
            throw new InvalidOperationException("Open a controller first.");
        var id = "animator-" + Guid.NewGuid().ToString("N");
        var folder = Path.Combine(Path.GetDirectoryName(controllerEditorPath)!, "States");
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, id + ".json");
        SaveContentXml(path, xml);
        var catalogPath = BrutalForge.Runtime.Assets.GameAssetCatalog.CatalogFilePath(project.AssetRoot);
        var catalog = File.Exists(catalogPath) ? BrutalForge.Runtime.Projects.GameProject.ReadDocument(catalogPath) : new AssetNode("assets", new AssetProperty("version", 1));
        catalog.Add(new AssetNode("asset", new AssetProperty("id", id), new AssetProperty("name", name), new AssetProperty("type", type), new AssetProperty("path", Path.GetRelativePath(project.AssetRoot, path).Replace('\\', '/'))));
        SaveContentXml(catalogPath, catalog);
        controllerSubAssets[id] = new(path);
        controllerSubAssetStamps[id] = File.GetLastWriteTimeUtc(path);
        RefreshContentIndex();
        return id;
    }
    private static void AnimatorReferenceArray(AssetNode xml, string prefix, IEnumerable<string> references)
    {
        var values = references.ToArray();
        xml.Children("field").Where(f => ((string?)f.Property("name"))?.StartsWith(prefix + ".Array.", StringComparison.Ordinal) == true).Remove();
        AnimatorControllerData.Set(xml, prefix + ".Array.size", values.Length.ToString());
        for (var i = 0; i < values.Length; i++)
            AnimatorControllerData.Set(xml, $"{prefix}.Array.data[{i}]", values[i], true);
    }
    private void AddImportedAnimatorState(ContentDocument machine)
    {
        var count = AnimatorControllerData.Count(machine.Root, "m_ChildStates.Array.size");
        var name = "State " + (count + 1);
        var xml = new AssetNode("data", new AssetProperty("type", "Imported.Animation.AnimatorState"));
        AnimatorControllerData.Set(xml, "m_Name", name);
        AnimatorControllerData.Set(xml, "m_Speed", "1");
        AnimatorControllerData.Set(xml, "m_Motion", "", true);
        AnimatorControllerData.Set(xml, "m_Transitions.Array.size", "0");
        var id = CreateAnimatorSubAsset("Imported.Animation.AnimatorState", name, xml);
        ControllerChange(machine, () =>
        {
            AnimatorControllerData.Set(machine.Root, "m_ChildStates.Array.size", (count + 1).ToString());
            AnimatorControllerData.Set(machine.Root, $"m_ChildStates.Array.data[{count}].m_State", id, true);
            AnimatorControllerData.Set(machine.Root, $"m_ChildStates.Array.data[{count}].m_Position", "0 0 0");
            if (AnimatorControllerData.Reference(machine.Root, "m_DefaultState").Length == 0)
                AnimatorControllerData.Set(machine.Root, "m_DefaultState", id, true);
        });
        controllerGraphSelection = id;
    }
    private void AddImportedAnimatorTransition(ContentDocument state, string[] states, string? destination = null)
    {
        var target = destination ?? states.FirstOrDefault(s => s != controllerGraphSelection) ?? states.FirstOrDefault() ?? "";
        var xml = new AssetNode("data", new AssetProperty("type", "Imported.Animation.AnimatorStateTransition"));
        AnimatorControllerData.Set(xml, "m_DstState", target, true);
        AnimatorControllerData.Set(xml, "m_TransitionDuration", "0.1");
        AnimatorControllerData.Set(xml, "m_HasExitTime", "false");
        AnimatorControllerData.Set(xml, "m_ExitTime", "1");
        AnimatorControllerData.Set(xml, "m_Conditions.Array.size", "0");
        var id = CreateAnimatorSubAsset("Imported.Animation.AnimatorStateTransition", "Transition", xml);
        ControllerChange(state, () => AnimatorReferenceArray(state.Root, "m_Transitions", Enumerable.Range(0, AnimatorControllerData.Count(state.Root, "m_Transitions.Array.size")).Select(i => AnimatorControllerData.Reference(state.Root, $"m_Transitions.Array.data[{i}]")).Append(id)));
        controllerGraphSelection = states.FirstOrDefault(id => ControllerDocument(id)?.Path == state.Path);
        controllerTransitionSelection = id;
    }
    private void RemoveImportedAnimatorTransition(ContentDocument machine, string[] states, string reference)
    {
        foreach (var id in states)
        if (ControllerDocument(id) is { } state)
            ControllerChange(state, () => AnimatorReferenceArray(state.Root, "m_Transitions", Enumerable.Range(0, AnimatorControllerData.Count(state.Root, "m_Transitions.Array.size")).Select(i => AnimatorControllerData.Reference(state.Root, $"m_Transitions.Array.data[{i}]")).Where(id => id != reference)));
        ControllerChange(machine, () => AnimatorReferenceArray(machine.Root, "m_AnyStateTransitions", Enumerable.Range(0, AnimatorControllerData.Count(machine.Root, "m_AnyStateTransitions.Array.size")).Select(i => AnimatorControllerData.Reference(machine.Root, $"m_AnyStateTransitions.Array.data[{i}]")).Where(id => id != reference)));
    }
    private void RemoveImportedAnimatorState(ContentDocument machine, string reference)
    {
        var xml = machine.Root;
        var states = Enumerable.Range(0, AnimatorControllerData.Count(xml, "m_ChildStates.Array.size")).Select(i => AnimatorControllerData.Reference(xml, $"m_ChildStates.Array.data[{i}].m_State")).ToArray();
        foreach (var owner in states.Select(ControllerDocument).OfType<ContentDocument>().Append(machine))
        {
            var prefix = ReferenceEquals(owner, machine) ? "m_AnyStateTransitions" : "m_Transitions";
            var links = Enumerable.Range(0, AnimatorControllerData.Count(owner.Root, prefix + ".Array.size")).Select(i => AnimatorControllerData.Reference(owner.Root, $"{prefix}.Array.data[{i}]")).ToArray();
            var keep = links.Where(id => ControllerDocument(id) is not { } transition || AnimatorControllerData.Reference(transition.Root, "m_DstState") != reference).ToArray();
            if (keep.Length != links.Length)
                ControllerChange(owner, () => AnimatorReferenceArray(owner.Root, prefix, keep));
        }
        var remaining = states.Where(id => id != reference).ToArray();
        var savedFields = remaining.Select(id => { var index = Array.IndexOf(states, id); var prefix = $"m_ChildStates.Array.data[{index}]."; return xml.Children("field").Where(f => ((string?)f.Property("name"))?.StartsWith(prefix, StringComparison.Ordinal) == true).Select(f => (Suffix: ((string)f.Property("name")!)[prefix.Length..], Xml: new AssetNode(f))).ToArray(); }).ToArray();
        ControllerChange(machine, () =>
        {
            xml.Children("field").Where(f => ((string?)f.Property("name"))?.StartsWith("m_ChildStates.Array.", StringComparison.Ordinal) == true).Remove();
            AnimatorControllerData.Set(xml, "m_ChildStates.Array.size", remaining.Length.ToString());
            for (var i = 0; i < remaining.Length; i++)
            foreach (var field in savedFields[i])
            {
                field.Xml.SetProperty("name", $"m_ChildStates.Array.data[{i}]." + field.Suffix);
                xml.Add(field.Xml);
            }
            if (AnimatorControllerData.Reference(xml, "m_DefaultState") == reference)
                AnimatorControllerData.Set(xml, "m_DefaultState", remaining.FirstOrDefault() ?? "", true);
        });
        controllerGraphSelection = remaining.FirstOrDefault();
    }
}
