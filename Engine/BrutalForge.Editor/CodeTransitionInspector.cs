using BrutalForge.Runtime.Documents;
using Brutal.ImGuiApi;
using BrutalForge.Runtime.StateMachines;
using BrutalForge.Runtime.Text;

namespace BrutalForge.Editor;

public sealed partial class EditorApp
{
    private void StateEnum<T>(string label, T value, Action<T> write) where T : struct, Enum
    {
        FieldLabel(label);
        if (!ImGui.BeginCombo(U8.Get("##" + label), U8.Get(value.ToString())))
            return;
        foreach (var option in Enum.GetValues<T>())
        if (ImGui.Selectable(U8.Get(option.ToString()), EqualityComparer<T>.Default.Equals(option, value)))
            write(option);
        ImGui.EndCombo();
    }
    private void DrawCodeTransitions(ICodeStateController controller, AssetNode data, Action save)
    {
        if (!ImGui.TreeNodeEx("Transitions and conditions"u8, ImGuiTreeNodeFlags.DefaultOpen))
            return;
        var container = data.Child("transitions")!;
        var nodes = container.Children("transition").ToArray();
        var states = controller.AuthoredStates.ToDictionary(s => (string)s.GetType().GetProperty("Id")!.GetValue(s)!, StringComparer.Ordinal);
        void StatePicker(string label, string selected, Action<string> write)
        {
            FieldLabel(label);
            if (!ImGui.BeginCombo(U8.Get("##" + label), U8.Get(selected)))
                return;
            foreach (var id in states.Keys)
            if (ImGui.Selectable(U8.Get(id), selected == id))
                write(id);
            ImGui.EndCombo();
        }
        for (var i = 0; i < nodes.Length; i++)
        {
            var node = nodes[i];
            var transition = CodeStateAuthoring.ReadTransition(node);
            void SaveRule()
            {
                node.Value = CodeStateAuthoring.WriteTransition(transition).Value;
                save();
            }
            ImGui.PushID(U8.Get(transition.Id));
            var open = ImGui.TreeNodeEx(U8.Get(transition.From + " -> " + transition.To + "##transition"), ImGuiTreeNodeFlags.DefaultOpen);
            ImGui.SameLine();
            var remove = ImGui.SmallButton("Remove"u8);
            ImGui.SameLine();
            ImGui.BeginDisabled(i == 0);
            if (ImGui.SmallButton("Up"u8))
            {
                node.Remove();
                nodes[i - 1].InsertBefore(node);
                save();
            }
            ImGui.EndDisabled();
            ImGui.SameLine();
            ImGui.BeginDisabled(i == nodes.Length - 1);
            if (ImGui.SmallButton("Down"u8))
            {
                node.Remove();
                nodes[i + 1].InsertAfter(node);
                save();
            }
            ImGui.EndDisabled();
            if (open)
            {
                StatePicker("From", transition.From, value => { transition.From = value; SaveRule(); });
                StatePicker("To", transition.To, value => { transition.To = value; SaveRule(); });
                StateEnum("Kind", transition.Kind, value => { transition.Kind = value; SaveRule(); });
                var cooldown = transition.Cooldown;
                FieldLabel("Cooldown (seconds)");
                if (ImGui.DragFloat("##cooldown"u8, ref cooldown, .1f, 0, float.MaxValue))
                {
                    transition.Cooldown = Math.Max(0, cooldown);
                    SaveRule();
                }
                var sight = transition.RequireSight;
                FieldLabel("Require line of sight");
                if (ImGui.Checkbox("##sight"u8, ref sight))
                {
                    transition.RequireSight = sight;
                    SaveRule();
                }
                if (transition.Kind == CodeTransitionKind.WeightedChoice)
                {
                    var weight = transition.Weight;
                    FieldLabel("Weight");
                    if (ImGui.DragFloat("##weight"u8, ref weight, .1f, 0, float.MaxValue))
                    {
                        transition.Weight = Math.Max(0, weight);
                        SaveRule();
                    }
                }
                ImGui.TextDisabled("All conditions must pass"u8);
                for (var index = 0; index < transition.Conditions.Length; index++)
                {
                    var condition = transition.Conditions[index];
                    ImGui.PushID(index);
                    StateEnum("Read from", condition.Source, value => { condition.Source = value; condition.Member = ""; SaveRule(); });
                    Type? memberType = null;
                    if (condition.Source == CodeConditionSource.Constant)
                    {
                        var constant = (float)condition.Constant;
                        FieldLabel("Constant");
                        if (ImGui.DragFloat("##constant"u8, ref constant, .1f))
                        {
                            condition.Constant = constant;
                            SaveRule();
                        }
                    }
                    else
                    {
                        var sourceType = condition.Source == CodeConditionSource.Context ? controller.ContextType : states.GetValueOrDefault(transition.From)?.GetType();
                        var members = sourceType == null ? [] : CodeStateCondition.Members(sourceType);
                        memberType = members.FirstOrDefault(m => m.Name == condition.Member)?.PropertyType;
                        FieldLabel("Property");
                        if (ImGui.BeginCombo("##property"u8, U8.Get(condition.Member)))
                        {
                            foreach (var member in members)
                            if (ImGui.Selectable(U8.Get(member.Name), condition.Member == member.Name))
                            {
                                condition.Member = member.Name;
                                SaveRule();
                            }
                            ImGui.EndCombo();
                        }
                    }
                    StateEnum("Comparison", condition.Comparison, value => { condition.Comparison = value; SaveRule(); });
                    if (memberType == typeof(bool))
                    {
                        var expected = condition.Value != 0;
                        FieldLabel("Expected");
                        if (ImGui.Checkbox("##expected"u8, ref expected))
                        {
                            condition.Value = expected ? 1 : 0;
                            SaveRule();
                        }
                    }
                    else
                    {
                        var threshold = (float)condition.Value;
                        FieldLabel("Value");
                        if (ImGui.DragFloat("##threshold"u8, ref threshold, .1f))
                        {
                            condition.Value = threshold;
                            SaveRule();
                        }
                    }
                    if (ImGui.SmallButton("Remove condition"u8))
                    {
                        transition.Conditions = transition.Conditions.Where((_, j) => j != index).ToArray();
                        SaveRule();
                        ImGui.PopID();
                        break;
                    }
                    ImGui.Separator();
                    ImGui.PopID();
                }
                if (ImGui.SmallButton("Add condition"u8))
                {
                    transition.Conditions = [.. transition.Conditions, new() { Source = CodeConditionSource.Constant }];
                    SaveRule();
                }
                if (transition.Conditions.Length == 0)
                    ImGui.TextDisabled("Always (subject to minimum duration and cooldown)"u8);
                ImGui.TreePop();
            }
            if (remove)
            {
                node.Remove();
                save();
            }
            ImGui.PopID();
        }
        if (ImGui.Button("Add Transition"u8))
        {
            var ids = states.Keys.ToArray();
            container.Add(CodeStateAuthoring.WriteTransition(new CodeTransition
            {
                From = ids.FirstOrDefault() ?? "",
                To = ids.Skip(1).FirstOrDefault() ?? ids.FirstOrDefault() ?? "",
                Conditions = [new() { Source = CodeConditionSource.Constant }]
            }));
            save();
        }
        ImGui.TreePop();
    }
}
