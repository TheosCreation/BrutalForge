using BrutalForge.Runtime.Documents;
using BrutalForge.Runtime;
using Brutal.ImGuiApi;
using Brutal.Numerics;
using BrutalForge.Runtime.Text;
using BrutalForge.Runtime.Player;
using System.Globalization;

namespace BrutalForge.Editor;

public sealed partial class EditorApp
{
    private string? runtimeSelected, runtimeSceneName;
    private sealed class LiveEditBuffer(string value)
    {
        public ImInputString Text = new(65536); public bool Active; public string Original = value;
    }
    private readonly Dictionary<string, LiveEditBuffer> liveEditBuffers = [];
    private readonly Dictionary<string, (string Value, long Revision)> pendingLiveEdits = [];
    private long nextLiveEdit;
    private readonly Stack<(SceneValueEdit Edit, SceneValueEdit Undo)> liveUndo = [], liveRedo = [];
    private AssetNode? runtimeMethod;
    private int runtimeMethodComponentIndex;
    private bool runtimeOpenMethodPopup;
    private readonly List<ImInputString> runtimeMethodArguments = [];
    private void ResetLiveEdits()
    {
        liveEditBuffers.Clear();
        pendingLiveEdits.Clear();
        liveUndo.Clear();
        liveRedo.Clear();
        nextLiveEdit = 0;
    }
    private void SendLiveEdit(SceneValueEdit edit)
    {
        var revision = Math.Max(nextLiveEdit, play?.Inspection?.EditRevision ?? 0) + 1;
        nextLiveEdit = revision;
        pendingLiveEdits[edit.ObjectId + "/" + edit.Path] = (edit.Value, revision);
        play?.EditValue(edit);
    }
    private void UndoLiveEdit(bool redo)
    {
        var source = redo ? liveRedo : liveUndo;
        var destination = redo ? liveUndo : liveRedo;
        if (!source.TryPop(out var entry))
            return;
        SendLiveEdit(redo ? entry.Edit : entry.Undo);
        destination.Push(entry);
    }
    private void LiveValue(AssetValue target, string label, bool readOnly = false)
    {
        var field = target as AssetNode ?? ((AssetProperty)target).Parent!;
        var value = target is AssetProperty a ? a.Value : field.Value;
        var path = SceneValueEdit.PathTo(target);
        var key = runtimeSelected + "/" + path;
        if (pendingLiveEdits.TryGetValue(key, out var pending))
        {
            if ((play?.Inspection?.EditRevision ?? 0) >= pending.Revision)
                pendingLiveEdits.Remove(key);
            else
                value = pending.Value;
        }
        if (readOnly || (bool?)field.Property("readOnly") == true)
        {
            FieldLabel(label);
            ImGui.TextWrapped(U8.Get(value.StartsWith("GlobalObjectId_", StringComparison.Ordinal) ? ReferenceName(value) : value));
            return;
        }
        if (!liveEditBuffers.TryGetValue(key, out var state))
        {
            state = new(value);
            state.Text.SetValue(value.AsSpan());
            liveEditBuffers[key] = state;
        }
        if (!state.Active)
        {
            state.Text.SetValue(value.AsSpan());
            state.Original = value;
        }
        var draft = state.Text.ToString();
        var kind = ((string?)field.Property("kind") ?? (string?)field.Property("type") ?? "").ToLowerInvariant();
        ImGui.PushID(U8.Get(key));
        FieldLabel(label);
        bool changed = false, submit = false;
        var integerDimensions = NativeNumericsSerialization.IntegerVectorDimension(kind);
        var integerParts = draft.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (integerDimensions > 0 && integerParts.Length == integerDimensions && integerParts.All(part => int.TryParse(part, CultureInfo.InvariantCulture, out _)))
        {
            var numbers = integerParts.Select(part => int.Parse(part, CultureInfo.InvariantCulture)).ToArray();
            string? integerValue = null;
            if (integerDimensions == 2)
            {
                var vector = new int2(numbers[0], numbers[1]);
                changed = ImGui.InputInt2("##value"u8, ref vector);
                if (changed)
                    integerValue = FormattableString.Invariant($"{vector.X} {vector.Y}");
            }
            else if (integerDimensions == 3)
            {
                var vector = new int3(numbers[0], numbers[1], numbers[2]);
                changed = ImGui.InputInt3("##value"u8, ref vector);
                if (changed)
                    integerValue = FormattableString.Invariant($"{vector.X} {vector.Y} {vector.Z}");
            }
            else
            {
                var vector = new int4(numbers[0], numbers[1], numbers[2], numbers[3]);
                changed = ImGui.InputInt4("##value"u8, ref vector);
                if (changed)
                    integerValue = FormattableString.Invariant($"{vector.X} {vector.Y} {vector.Z} {vector.W}");
            }
            if (changed && integerValue != null)
                draft = integerValue;
        }
        else if (target is AssetProperty { Name: "ref" })
        {
            ReferenceControl(draft, v => CommitLiveValue(target, v));
            ImGui.PopID();
            return;
        }
        if (target is AssetProperty { Name: "rotation", Parent.Name: "transform" })
        {
            var values = draft.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(v => float.Parse(v, CultureInfo.InvariantCulture)).ToArray();
            floatQuat q = floatQuat.Normalize(new(values[0], values[1], values[2], values[3]));
            var degrees = 180 / MathF.PI;
            var euler = new float3(MathF.Asin(Math.Clamp(2 * (q.W * q.X - q.Y * q.Z), -1, 1)) * degrees, MathF.Atan2(2 * (q.W * q.Y + q.X * q.Z), 1 - 2 * (q.X * q.X + q.Y * q.Y)) * degrees, MathF.Atan2(2 * (q.W * q.Z + q.X * q.Y), 1 - 2 * (q.X * q.X + q.Z * q.Z)) * degrees);
            changed = ImGui.DragFloat3("##value"u8, ref euler, .5f);
            if (changed)
            {
                q = floatQuat.CreateFromYawPitchRoll(euler.Y / degrees, euler.X / degrees, euler.Z / degrees);
                draft = FormattableString.Invariant($"{q.X:R} {q.Y:R} {q.Z:R} {q.W:R}");
            }
        }
        else if (InspectorEnums.IsEnum(field))
        {
            changed = DrawEnumCombo(field, draft, out draft);
            submit = changed;
        }
        else if (bool.TryParse(draft, out var boolean))
        {
            changed = ImGui.Checkbox("##value"u8, ref boolean);
            if (changed)
            {
                draft = boolean.ToString().ToLowerInvariant();
                submit = true;
            }
        }
        else if ((kind is "integer" or "int") && int.TryParse(draft, CultureInfo.InvariantCulture, out var integer))
        {
            changed = ImGui.InputInt("##value"u8, ref integer);
            if (changed)
                draft = integer.ToString(CultureInfo.InvariantCulture);
        }
        else if ((kind is "float" or "double") && float.TryParse(draft, CultureInfo.InvariantCulture, out var scalar))
        {
            changed = ImGui.DragFloat("##value"u8, ref scalar, .05f);
            if (changed)
                draft = scalar.ToString("R", CultureInfo.InvariantCulture);
        }
        else if ((NativeNumericsSerialization.VectorDimension(kind) > 0 || kind == "color" || target is AssetProperty vectorAttribute && vectorAttribute.Name is "position" or "rotation" or "scale" or "anchorMin" or "anchorMax" or "pivot" or "sizeDelta") && draft.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length is >= 2 and <= 4)
        {
            var numbers = draft.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(v => float.TryParse(v, CultureInfo.InvariantCulture, out var number) ? number : 0).ToArray();
            if (kind == "color" && numbers.Length == 4)
            {
                var color = new float4(numbers[0], numbers[1], numbers[2], numbers[3]);
                changed = ImGui.ColorEdit4("##value"u8, ref color, ImGuiColorEditFlags.AlphaBar | ImGuiColorEditFlags.AlphaPreviewHalf);
                if (changed)
                {
                    draft = FormattableString.Invariant($"{color.X:R} {color.Y:R} {color.Z:R} {color.W:R}");
                    submit = true;
                }
            }
            else if (kind == "color" && numbers.Length == 3)
            {
                var color = new float3(numbers[0], numbers[1], numbers[2]);
                changed = ImGui.ColorEdit3("##value"u8, ref color);
                if (changed)
                {
                    draft = FormattableString.Invariant($"{color.X:R} {color.Y:R} {color.Z:R}");
                    submit = true;
                }
            }
            else if (numbers.Length == 2)
            {
                var vector = new float2(numbers[0], numbers[1]);
                changed = ImGui.DragFloat2("##value"u8, ref vector, .05f);
                if (changed)
                    draft = FormattableString.Invariant($"{vector.X:R} {vector.Y:R}");
            }
            else if (numbers.Length == 3)
            {
                var vector = new float3(numbers[0], numbers[1], numbers[2]);
                changed = ImGui.DragFloat3("##value"u8, ref vector, .05f);
                if (changed)
                    draft = FormattableString.Invariant($"{vector.X:R} {vector.Y:R} {vector.Z:R}");
            }
            else
            {
                var vector = new float4(numbers[0], numbers[1], numbers[2], numbers[3]);
                changed = ImGui.DragFloat4("##value"u8, ref vector, .05f);
                if (changed)
                    draft = FormattableString.Invariant($"{vector.X:R} {vector.Y:R} {vector.Z:R} {vector.W:R}");
            }
        }
        else
        {
            var multiline = label is "text" or "m_text" or "m_Text" || draft.Contains('\n');
            if (multiline)
            {
                changed = ImGui.InputTextMultiline("##value"u8, state.Text, new float2(ImGui.CalcItemWidth(), 90));
                submit = ImGui.GetIO().KeyCtrl && ImGui.IsKeyPressed(ImGuiKey.Enter, false) && ImGui.IsItemActive();
            }
            else
                submit = ImGui.InputText("##value"u8, state.Text, ImGuiInputTextFlags.EnterReturnsTrue);
            draft = state.Text.ToString();
        }
        if (changed)
            state.Text.SetValue(draft.AsSpan());
        submit |= ImGui.IsItemDeactivatedAfterEdit();
        state.Active = ImGui.IsItemActive();
        if (submit && draft != state.Original)
        {
            var edit = new SceneValueEdit(runtimeSelected!, path, draft);
            liveUndo.Push((edit, edit with
            {
                Value = state.Original
            }));
            liveRedo.Clear();
            SendLiveEdit(edit);
            state.Original = draft;
        }
        ImGui.PopID();
    }
    private void RuntimeHierarchy()
    {
        var snapshot = play?.Inspection;
        if (snapshot == null)
        {
            if (playHierarchySnapshot != null)
                HierarchyTree(playHierarchySnapshot, true);
            return;
        }
        var scene = snapshot.Hierarchy;
        var name = (string?)scene.Property("name") ?? "Runtime";
        if (runtimeSceneName != name)
        {
            runtimeSceneName = name;
            runtimeSelected = null;
            ResetLiveEdits();
        }
        HierarchyTree(scene, true);
    }
    private void SelectRuntimeObject(string id)
    {
        LeaveContentInspector();
        runtimeSelected = id;
        play?.InspectObject(id);
    }
    private void RuntimeInspector()
    {
        if (play?.Inspection?.EditError is { } error)
            ImGui.TextWrapped(U8.Get("Edit failed: " + error));
        if (runtimeSelected == null)
        {
            ImGui.TextWrapped("Select an object in the Hierarchy."u8);
            return;
        }
        var playerStalled = play is { Ready: true, IsPlayerResponsive: false };
        var snapshot = play?.Inspection;
        if (snapshot?.Hierarchy.Descendants().Any(e => (string?)e.Property("id") == runtimeSelected) != true)
        {
            ImGui.TextWrapped("This object is no longer in the scene."u8);
            return;
        }
        var node = play?.GetInspectionSelection(runtimeSelected);
        if ((string?)node?.Property("id") != runtimeSelected)
        {
            if (playerStalled)
                ImGui.TextWrapped("The player is not responding. Resume execution to retrieve this object's properties."u8);
            else
                ImGui.Text("Receiving object details..."u8);
            return;
        }
        if (playerStalled)
            ImGui.TextWrapped("The player is not responding. Showing the last received properties; edits will be applied when execution resumes."u8);
        else if ((string?)snapshot.Selection?.Property("id") != runtimeSelected)
            ImGui.TextWrapped("Showing the last cached properties while refreshing this object's current values."u8);
        foreach (var attribute in node!.Properties().Where(a => a.Name is not ("id" or "source" or "prefabSource" or "activeInHierarchy")))
            LiveValue(attribute, attribute.Name, attribute.Name == "activeInHierarchy" || runtimeSelected == "runtime-objects" || runtimeSelected == "runtime-menu-ui" && attribute.Name == "name");
        void Values(AssetNode element)
        {
            foreach (var attribute in element.Properties().Where(a => a.Name is not ("type" or "id" or "kind" or "name" or "readOnly" or "options" or "native" or "enabled" or "world")))
                LiveValue(attribute, attribute.Name, attribute.Name == "world");
            var index = 0;
            foreach (var child in element.Children().Where(child => child.Name != "method"))
            {
                var label = (string?)child.Property("name") ?? child.Name;
                if (InternalField(label))
                    continue;
                ImGui.PushID(index++);
                if (child.HasChildren)
                {
                    if (ImGui.TreeNode(U8.Get(FieldName(label))))
                    {
                        Values(child);
                        ImGui.TreePop();
                    }
                }
                else
                    LiveValue(child.Property("ref") is { } reference ? reference : child, label);
                ImGui.PopID();
            }
        }
        var rectComponent = node.Children("component").FirstOrDefault(c => (string?)c.Property("type") == "Engine.RectTransform");
        var rect = node.Child("rect-transform") ?? rectComponent;
        var transform = node.Child("transform");
        if (rect != null)
        {
            if (ComponentHeaderFor("Engine.RectTransform", rect))
            {
                if (rect.Name == "component")
                {
                    foreach (var (attribute, name) in rectFields)
                    {
                        var field = rect.Children("field").FirstOrDefault(f => (string?)f.Property("name") == name);
                        if (field != null)
                            LiveValue(field, attribute == "position" ? "Position" : attribute);
                    }
                }
                else
                    Values(rect);
                if (transform != null)
                foreach (var attribute in transform.Properties().Where(a => a.Name is "rotation" or "scale"))
                    LiveValue(attribute, attribute.Name);
            }
        }
        else if (transform != null && ComponentHeaderFor("Engine.Transform", transform))
            Values(transform);
        var index = 0;
        foreach (var component in node.Children("component").OrderByDescending(c => ((string?)c.Property("type"))?.StartsWith("Runtime.", StringComparison.Ordinal) == true))
        {
            var type = (string?)component.Property("type") ?? "Component";
            if (type is "Engine.Transform" or "Engine.RectTransform")
                continue;
            ImGui.PushID(index++);
            var enabledField = component.Children().FirstOrDefault(f => (string?)f.Property("name") == "m_Enabled");
            var enabled = (AssetValue?)enabledField ?? component.Property("enabled");
            bool Enabled() => bool.TryParse(enabledField?.Value ?? (string?)component.Property("enabled"), out var value) ? value : enabledField?.Value != "0";
            if (ComponentHeaderFor(type, component, enabled == null ? null : Enabled, enabled == null ? null : value => CommitLiveValue(enabled, value.ToString().ToLowerInvariant())))
                Values(component);
            ImGui.PopID();
        }
        RuntimeMethodPopup();
    }
    private void RuntimeComponentFunctions()
    {
        if (play == null || headerComponent == null)
            return;
        var methods = headerComponent.Children("method").ToArray();
        if (methods.Length == 0)
            return;
        if (ImGui.BeginMenu("Functions"u8))
        {
            foreach (var method in methods)
            {
                var parameters = method.Children("parameter").ToArray();
                var label = (string?)method.Property("name") + "(" + string.Join(", ", parameters.Select(parameter => (string?)parameter.Property("type"))) + ")";
                if (ImGui.MenuItem(U8.Get(label)))
                {
                    var componentIndex = headerComponent.Parent!.Children("component").TakeWhile(component => !ReferenceEquals(component, headerComponent)).Count();
                    if (parameters.Length == 0)
                        play.CallMethod(new(runtimeSelected!, componentIndex, (string)method.Property("id")!, []));
                    else
                    {
                        runtimeMethod = method;
                        runtimeMethodComponentIndex = componentIndex;
                        runtimeMethodArguments.Clear();
                        foreach (var parameter in parameters)
                        {
                            var input = new ImInputString(2048);
                            input.SetValue(parameter.Value.AsSpan());
                            runtimeMethodArguments.Add(input);
                        }
                        runtimeOpenMethodPopup = true;
                    }
                }
            }
            ImGui.EndMenu();
        }
    }
    private void RuntimeMethodPopup()
    {
        if (runtimeMethod == null)
            return;
        if (runtimeOpenMethodPopup)
        {
            ImGui.OpenPopup("Call Component Function"u8);
            runtimeOpenMethodPopup = false;
        }
        if (ImGui.BeginPopupModal("Call Component Function"u8))
        {
            ImGui.Text(U8.Get((string?)runtimeMethod.Property("name") ?? "Function"));
            var parameters = runtimeMethod.Children("parameter").ToArray();
            for (var index = 0; index < parameters.Length; index++)
            {
                var parameter = parameters[index];
                FieldLabel((string?)parameter.Property("name") ?? "value");
                var type = (string?)parameter.Property("type") ?? "String";
                if (type is "GameObject" || !type.Contains('?') && play?.Inspection?.Selection?.Children("component").Any(component => ((string?)component.Property("type"))?.EndsWith(type, StringComparison.Ordinal) == true) == true)
                {
                    var value = runtimeMethodArguments[index].ToString();
                    ReferenceControl(value, next => runtimeMethodArguments[index].SetValue(next.AsSpan()));
                }
                else
                    ImGui.InputText(U8.Get("##argument-" + index), runtimeMethodArguments[index]);
            }
            if (ImGui.Button("Call"u8))
            {
                play?.CallMethod(new(runtimeSelected!, runtimeMethodComponentIndex, (string)runtimeMethod.Property("id")!, runtimeMethodArguments.Select(argument => argument.ToString()).ToArray()));
                runtimeMethod = null;
                ImGui.CloseCurrentPopup();
            }
            ImGui.SameLine();
            if (ImGui.Button("Cancel"u8))
            {
                runtimeMethod = null;
                ImGui.CloseCurrentPopup();
            }
            ImGui.EndPopup();
        }
    }
    private void CommitLiveValue(AssetValue target, string value)
    {
        var original = target is AssetProperty a ? a.Value : ((AssetNode)target).Value;
        if (value == original)
            return;
        var edit = new SceneValueEdit(runtimeSelected!, SceneValueEdit.PathTo(target), value);
        liveUndo.Push((edit, edit with
        {
            Value = original
        }));
        liveRedo.Clear();
        SendLiveEdit(edit);
    }
}
