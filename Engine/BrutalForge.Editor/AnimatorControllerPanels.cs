using System.Globalization;
using BrutalForge.Runtime.Documents;
using Brutal.ImGuiApi;
using Brutal.Numerics;
using BrutalForge.Runtime.Text;
namespace BrutalForge.Editor;

public sealed partial class EditorApp
{
    private readonly Dictionary<string, ContentDocument> controllerSubAssets = new(StringComparer.Ordinal);
    private string? controllerGraphSelection;
    private readonly Dictionary<string, DateTime> controllerSubAssetStamps = new(StringComparer.Ordinal);
    private ContentDocument? ControllerDocument(string reference)
    {
        if (reference.Length == 0)
            return null;
        if (controllerSubAssets.TryGetValue(reference, out var loaded))
            return loaded;
        if (FindContentReference(reference) is not { } asset || !File.Exists(ContentFullPath(asset)))
            return null;
        var document = new ContentDocument(ContentFullPath(asset));
        controllerSubAssets.Add(reference, document);
        controllerSubAssetStamps[reference] = File.GetLastWriteTimeUtc(document.Path);
        return document;
    }
    private (string Type, AssetNode Xml)? ResolveControllerReference(string reference)
    {
        if (FindContentReference(reference) is not { } asset)
            return null;
        if (controllerEditorXml != null && string.Equals(ContentFullPath(asset), controllerEditorPath, StringComparison.OrdinalIgnoreCase))
            return (asset.Type, controllerEditorXml);
        return ControllerDocument(reference) is { } document ? (asset.Type, Xml: document.Root) : null;
    }
    private void ControllerChange(ContentDocument? owner, Action action)
    {
        if (owner == null)
            action();
        else
            owner.Change(action);
        controllerEditorDirty = true;
    }
    private void ControllerText(AssetNode xml, string field, string label, ContentDocument? owner = null)
    {
        ImGui.PushID(U8.Get(field));
        FieldLabel(label);
        var buffer = EditorBuffer("animator/" + (owner?.Path ?? controllerEditorPath) + "/" + field, AnimatorControllerData.Value(xml, field).AsSpan());
        if (ImGui.InputText("##value"u8, buffer))
            ControllerChange(owner, () => AnimatorControllerData.Set(xml, field, buffer.ToString()));
        ImGui.PopID();
    }
    private void ControllerFloat(AssetNode xml, string field, string label, float fallback, ContentDocument? owner = null)
    {
        var value = float.TryParse(AnimatorControllerData.Value(xml, field), NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed) && float.IsFinite(parsed) ? parsed : fallback;
        ImGui.PushID(U8.Get(field));
        FieldLabel(label);
        if (ImGui.DragFloat("##value"u8, ref value, .01f, 0, 100, flags: ImGuiSliderFlags.AlwaysClamp))
        {
            var captured = value;
            ControllerChange(owner, () => AnimatorControllerData.Set(xml, field, captured.ToString("R", CultureInfo.InvariantCulture)));
        }
        ImGui.PopID();
    }
    private void ControllerBool(AssetNode xml, string field, string label, ContentDocument? owner = null)
    {
        var value = AnimatorControllerData.Value(xml, field) == "true";
        ImGui.PushID(U8.Get(field));
        if (ImGui.Checkbox(U8.Get(label), ref value))
        {
            var captured = value;
            ControllerChange(owner, () => AnimatorControllerData.Set(xml, field, captured ? "true" : "false"));
        }
        ImGui.PopID();
    }
    private void ControllerClip(AssetNode xml, string field, string label, ContentDocument? owner = null)
    {
        var reference = AnimatorControllerData.Reference(xml, field);
        ImGui.PushID(U8.Get(field));
        FieldLabel(label);
        ReferenceControl(reference, value => ControllerChange(owner, () => AnimatorControllerData.Set(xml, field, value, true)), "Engine.AnimationClip");
        ImGui.PopID();
    }
    private void DrawOverrideController(AssetNode xml)
    {
        ControllerText(xml, "m_Name", "Name");
        var baseReference = AnimatorControllerData.Reference(xml, "m_Controller");
        ImGui.TextWrapped("Override animation clips while inheriting the base controller. An empty replacement uses the original clip. Save preserves the prefab's existing controller reference."u8);
        FieldLabel("Base Controller");
        if (ImGui.BeginCombo("##override-base"u8, U8.Get(FindContentReference(baseReference)?.Name ?? "Choose controller")))
        {
            foreach (var asset in contentEntries.Where(e => AnimatorControllerData.IsAsset(e.Type, e.Name) && e.Id != null && !string.Equals(ContentFullPath(e), controllerEditorPath, StringComparison.OrdinalIgnoreCase)))
            {
                if (ImGui.Selectable(U8.Get(asset.Name + "##" + asset.Path), asset.Id == baseReference))
                    ControllerChange(null, () => AnimatorControllerData.Set(xml, "m_Controller", asset.Id!, true));
            }
            ImGui.EndCombo();
        }
        if (baseReference.Length > 0)
        {
            ImGui.SameLine();
            if (ImGui.SmallButton("Open Base"u8) && FindContentReference(baseReference) is { } asset)
            {
                Try(() => OpenControllerEditor(ContentFullPath(asset)));
                return;
            }
        }
        var slots = AnimatorControllerData.Overrides(xml);
        if (ImGui.Button("Add Missing Base Clips"u8))
        {
            foreach (var clip in AnimatorControllerData.Clips(baseReference, ResolveControllerReference))
                if (!slots.Any(s => s.Original == clip))
                    ControllerChange(null, () => AnimatorControllerData.SetOverride(xml, clip, ""));
        }
        ImGui.SameLine();
        if (ImGui.Button("Reset All Overrides"u8))
        foreach (var slot in slots)
            ControllerChange(null, () => AnimatorControllerData.SetOverride(xml, slot.Original, ""));
        if (ImGui.BeginTable("Override clips"u8, 2, ImGuiTableFlags.Borders | ImGuiTableFlags.Resizable))
        {
            ImGui.TableSetupColumn("Original Clip"u8);
            ImGui.TableSetupColumn("Replacement (None = original)"u8);
            ImGui.TableHeadersRow();
            for (var i = 0; i < slots.Length; i++)
            {
                var slot = slots[i];
                ImGui.PushID(i);
                ImGui.TableNextRow();
                ImGui.TableNextColumn();
                ImGui.TextWrapped(U8.Get(FindContentReference(slot.Original)?.Name ?? slot.Original));
                if (ImGui.SmallButton("Open Clip"u8) && FindContentReference(slot.Original) is { } clip)
                    Try(() => OpenAnimationEditor(ContentFullPath(clip)));
                ImGui.TableNextColumn();
                ReferenceControl(slot.Replacement, value => ControllerChange(null, () => AnimatorControllerData.SetOverride(xml, slot.Original, value)), "Engine.AnimationClip");
                ImGui.PopID();
            }
            ImGui.EndTable();
        }
    }
    private void CreateOverrideController()
    {
        if (controllerEditorPath == null || contentEntries.FirstOrDefault(e => string.Equals(ContentFullPath(e), controllerEditorPath, StringComparison.OrdinalIgnoreCase)) is not { Id: not null } parent)
            throw new InvalidOperationException("Open a catalogued base controller first.");
        if (controllerEditorDirty)
            SaveControllerEditor();
        var name = controllerFileName.ToString().Trim();
        if (name.Length == 0)
            name = parent.Name + " Overrides";
        if (name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || name.Contains('/') || name.Contains('\\'))
            throw new InvalidDataException("Enter a valid override controller name.");
        var path = Path.Combine(Path.GetDirectoryName(controllerEditorPath)!, name + ".overrideController.json");
        if (File.Exists(path))
            throw new IOException("That override controller already exists.");
        var xml = new AssetNode("data", new AssetProperty("type", "Engine.AnimatorOverrideController"));
        AnimatorControllerData.Set(xml, "m_Name", name);
        AnimatorControllerData.Set(xml, "m_Controller", parent.Id, true);
        AnimatorControllerData.Set(xml, "m_Clips.Array.size", "0");
        foreach (var clip in AnimatorControllerData.Clips(parent.Id, ResolveControllerReference))
            AnimatorControllerData.SetOverride(xml, clip, "");
        SaveContentXml(path, xml);
        var catalogPath = BrutalForge.Runtime.Assets.GameAssetCatalog.CatalogFilePath(project.AssetRoot);
        var catalog = File.Exists(catalogPath) ? BrutalForge.Runtime.Projects.GameProject.ReadDocument(catalogPath) : new AssetNode("assets", new AssetProperty("version", 1));
        catalog.Add(new AssetNode("asset", new AssetProperty("id", "animator-override-" + Guid.NewGuid().ToString("N")), new AssetProperty("name", name), new AssetProperty("type", "Engine.AnimatorOverrideController"), new AssetProperty("path", Path.GetRelativePath(project.AssetRoot, path).Replace('\\', '/'))));
        SaveContentXml(catalogPath, catalog);
        RefreshContentIndex();
        OpenControllerEditor(path);
    }
    private void ValidateControllerLinks()
    {
        if (controllerEditorXml == null || !AnimatorControllerData.IsOverride(controllerEditorXml))
            return;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var next = AnimatorControllerData.Reference(controllerEditorXml, "m_Controller");
        if (controllerEditorPath != null)
            seen.Add(Path.GetFullPath(controllerEditorPath));
        while (next.Length > 0)
        {
            var asset = FindContentReference(next) ?? throw new InvalidDataException("The base controller is missing.");
            if (!AnimatorControllerData.IsAsset(asset.Type, asset.Name))
                throw new InvalidDataException("The base asset must be an animation controller.");
            if (!seen.Add(Path.GetFullPath(ContentFullPath(asset))))
                throw new InvalidDataException("Override controllers cannot contain a base-controller cycle.");
            var resolved = ResolveControllerReference(next) ?? throw new InvalidDataException("The base controller could not be loaded.");
            next = AnimatorControllerData.IsOverride(resolved.Xml) ? AnimatorControllerData.Reference(resolved.Xml, "m_Controller") : "";
        }
        foreach (var slot in AnimatorControllerData.Overrides(controllerEditorXml))
        foreach (var clip in new[] { slot.Original, slot.Replacement })
            if (clip.Length > 0 && FindContentReference(clip)?.Type != "Engine.AnimationClip")
                throw new InvalidDataException("Override slots must reference existing animation clips.");
    }
    private void DrawImportedControllerGraph(AssetNode xml)
    {
        ImGui.TextWrapped("Weapon playback evaluates these states, conditions, exit times and transition blends. Overrides inherit this graph and replace clip slots only."u8);
        ControllerText(xml, "m_Name", "Name");
        if (ImGui.BeginTabBar("Animator editor tabs"u8))
        {
            if (ImGui.BeginTabItem("Layers and States"u8))
            {
                for (var layer = 0; layer < AnimatorControllerData.Count(xml, "m_AnimatorLayers.Array.size"); layer++)
                {
                    var prefix = $"m_AnimatorLayers.Array.data[{layer}]";
                    ImGui.PushID(layer);
                    ImGui.SeparatorText(U8.Get(AnimatorControllerData.Value(xml, prefix + ".m_Name", "Layer " + layer)));
                    ControllerText(xml, prefix + ".m_Name", "Layer Name");
                    ControllerFloat(xml, prefix + ".m_DefaultWeight", "Weight", 1);
                    ControllerBool(xml, prefix + ".m_IKPass", "IK Pass");
                    var machine = ControllerDocument(AnimatorControllerData.Reference(xml, prefix + ".m_StateMachine"));
                    if (machine != null)
                        DrawAnimatorMachine(machine, new HashSet<string>(StringComparer.Ordinal));
                    else
                        ImGui.TextDisabled("State-machine asset is missing."u8);
                    ImGui.PopID();
                }
                ImGui.EndTabItem();
            }
            if (ImGui.BeginTabItem("Parameters"u8))
            {
                var count = AnimatorControllerData.Count(xml, "m_AnimatorParameters.Array.size");
                for (var i = 0; i < count; i++)
                {
                    var prefix = $"m_AnimatorParameters.Array.data[{i}]";
                    ImGui.PushID(i);
                    ControllerText(xml, prefix + ".m_Name", "Name");
                    var values = new[] { "1", "3", "4", "9" };
                    var names = new[] { "Float", "Integer", "Boolean", "Trigger" };
                    var value = AnimatorControllerData.Value(xml, prefix + ".m_Type", "1");
                    if (ImGui.BeginCombo("Type"u8, U8.Get(names[Math.Max(0, Array.IndexOf(values, value))])))
                    {
                        for (var j = 0; j < values.Length; j++)
                        if (ImGui.Selectable(U8.Get(names[j]), value == values[j]))
                        {
                            var v = values[j];
                            ControllerChange(null, () => AnimatorControllerData.Set(xml, prefix + ".m_Type", v));
                        }
                        ImGui.EndCombo();
                    }
                    if (value == "4")
                        ControllerBool(xml, prefix + ".m_DefaultBool", "Default");
                    else if (value != "9")
                        ControllerText(xml, prefix + (value == "3" ? ".m_DefaultInt" : ".m_DefaultFloat"), "Default");
                    ImGui.Separator();
                    ImGui.PopID();
                }
                if (ImGui.Button("Add Parameter"u8))
                    ControllerChange(null, () => { var prefix = $"m_AnimatorParameters.Array.data[{count}]"; AnimatorControllerData.Set(xml, "m_AnimatorParameters.Array.size", (count + 1).ToString()); AnimatorControllerData.Set(xml, prefix + ".m_Name", "Parameter" + count); AnimatorControllerData.Set(xml, prefix + ".m_Type", "9"); });
                ImGui.EndTabItem();
            }
            ImGui.EndTabBar();
        }
    }
    private void DrawAnimatorMachine(ContentDocument machine, HashSet<string> visited)
    {
        if (!visited.Add(machine.Path))
            return;
        var xml = machine.Root;
        var states = Enumerable.Range(0, AnimatorControllerData.Count(xml, "m_ChildStates.Array.size"))
            .Select(i => AnimatorControllerData.Reference(xml, $"m_ChildStates.Array.data[{i}].m_State")).Where(r => r.Length > 0).ToArray();
        var entry = AnimatorControllerData.Reference(xml, "m_DefaultState");
        FieldLabel("Default State");
        if (ImGui.BeginCombo("##entry-state"u8, U8.Get(ControllerStateName(entry))))
        {
            foreach (var id in states)
            if (ImGui.Selectable(U8.Get(ControllerStateName(id) + "##" + id), id == entry))
                ControllerChange(machine, () => AnimatorControllerData.Set(xml, "m_DefaultState", id, true));
            ImGui.EndCombo();
        }
        DrawAnimatorStateGraph(machine, states, entry);
        if (ImGui.Button("Add State"u8))
        {
            AddImportedAnimatorState(machine);
            return;
        }
        ImGui.SameLine();
        ImGui.BeginDisabled(controllerGraphSelection == null);
        if (ImGui.Button("Remove Selected State"u8) && controllerGraphSelection is { } remove)
            RemoveImportedAnimatorState(machine, remove);
        ImGui.EndDisabled();
        if (controllerGraphSelection == null || !states.Contains(controllerGraphSelection))
            controllerGraphSelection = states.FirstOrDefault();
        if (controllerGraphSelection is { } selected && ControllerDocument(selected) is { } state)
        {
            var data = state.Root;
            ImGui.SeparatorText("Selected State"u8);
            ControllerText(data, "m_Name", "Name", state);
            ControllerClip(data, "m_Motion", "Motion", state);
            ControllerFloat(data, "m_Speed", "Speed", 1, state);
            ControllerText(data, "m_Tag", "Tag", state);
            ControllerBool(data, "m_Mirror", "Mirror", state);
            ControllerBool(data, "m_WriteDefaultValues", "Write Defaults", state);
            if (ImGui.Button("Add Transition"u8))
                AddImportedAnimatorTransition(state, states);
            for (var i = 0; i < AnimatorControllerData.Count(data, "m_Transitions.Array.size"); i++)
                DrawAnimatorTransition(AnimatorControllerData.Reference(data, $"m_Transitions.Array.data[{i}]"), states);
        }
        if (controllerTransitionToRemove is { } removed)
        {
            RemoveImportedAnimatorTransition(machine, states, removed);
            controllerTransitionToRemove = null;
        }
        if (ImGui.TreeNodeEx("Any State transitions"u8))
        {
            for (var i = 0; i < AnimatorControllerData.Count(xml, "m_AnyStateTransitions.Array.size"); i++)
                DrawAnimatorTransition(AnimatorControllerData.Reference(xml, $"m_AnyStateTransitions.Array.data[{i}]"), states);
            ImGui.TreePop();
        }
        for (var i = 0; i < AnimatorControllerData.Count(xml, "m_ChildStateMachines.Array.size"); i++)
        {
            var id = AnimatorControllerData.Reference(xml, $"m_ChildStateMachines.Array.data[{i}].m_StateMachine");
            if (ControllerDocument(id) is { } child && ImGui.TreeNodeEx(U8.Get(AnimatorControllerData.Value(child.Root, "m_Name", "Sub-state machine") + "##" + id)))
            {
                DrawAnimatorMachine(child, visited);
                ImGui.TreePop();
            }
        }
    }
    private string ControllerStateName(string reference) => ControllerDocument(reference) is { } state ? AnimatorControllerData.Value(state.Root, "m_Name", reference) : reference.Length == 0 ? "None" : "Missing state";
    private void DrawAnimatorTransition(string reference, string[] states)
    {
        if (ControllerDocument(reference) is not { } transition)
            return;
        var xml = transition.Root;
        var to = AnimatorControllerData.Reference(xml, "m_DstState");
        if (!ImGui.TreeNodeEx(U8.Get("Transition to " + ControllerStateName(to) + "##" + reference),
            controllerTransitionSelection == reference ? ImGuiTreeNodeFlags.DefaultOpen : ImGuiTreeNodeFlags.None))
            return;
        if (ImGui.BeginCombo("Destination"u8, U8.Get(ControllerStateName(to))))
        {
            foreach (var id in states)
            if (ImGui.Selectable(U8.Get(ControllerStateName(id) + "##" + id), id == to))
                ControllerChange(transition, () => AnimatorControllerData.Set(xml, "m_DstState", id, true));
            ImGui.EndCombo();
        }
        ControllerFloat(xml, "m_TransitionDuration", "Duration", .1f, transition);
        ControllerBool(xml, "m_HasExitTime", "Has Exit Time", transition);
        ControllerFloat(xml, "m_ExitTime", "Exit Time", 1, transition);
        ControllerBool(xml, "m_HasFixedDuration", "Fixed Duration", transition);
        ControllerBool(xml, "m_CanTransitionToSelf", "Allow Self Transition", transition);
        var count = AnimatorControllerData.Count(xml, "m_Conditions.Array.size");
        for (var i = 0; i < count; i++)
        {
            var prefix = $"m_Conditions.Array.data[{i}]";
            ImGui.PushID(i);
            ControllerText(xml, prefix + ".m_ConditionEvent", "Parameter", transition);
            var modes = new[] { "1", "2", "3", "4", "6", "7" };
            var names = new[] { "If", "If Not", "Greater", "Less", "Equals", "Not Equal" };
            var mode = AnimatorControllerData.Value(xml, prefix + ".m_ConditionMode", "1");
            if (ImGui.BeginCombo("Condition"u8, U8.Get(names[Math.Max(0, Array.IndexOf(modes, mode))])))
            {
                for (var j = 0; j < modes.Length; j++)
                if (ImGui.Selectable(U8.Get(names[j]), mode == modes[j]))
                {
                    var v = modes[j];
                    ControllerChange(transition, () => AnimatorControllerData.Set(xml, prefix + ".m_ConditionMode", v));
                }
                ImGui.EndCombo();
            }
            ControllerText(xml, prefix + ".m_EventTreshold", "Threshold", transition);
            ImGui.PopID();
        }
        if (ImGui.SmallButton("Add Condition"u8))
            ControllerChange(transition, () => { AnimatorControllerData.Set(xml, "m_Conditions.Array.size", (count + 1).ToString()); var prefix = $"m_Conditions.Array.data[{count}]"; AnimatorControllerData.Set(xml, prefix + ".m_ConditionEvent", "Attack"); AnimatorControllerData.Set(xml, prefix + ".m_ConditionMode", "1"); AnimatorControllerData.Set(xml, prefix + ".m_EventTreshold", "0"); });
        if (ImGui.SmallButton("Remove Transition"u8))
        {
            controllerTransitionToRemove = reference;
            if (controllerTransitionSelection == reference)
                controllerTransitionSelection = null;
        }
        ImGui.TreePop();
    }
}
