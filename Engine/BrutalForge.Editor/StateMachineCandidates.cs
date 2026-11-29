using System.Globalization;
using Brutal.ImGuiApi;
using BrutalForge.Runtime.Assets;
using BrutalForge.Runtime.StateMachines;
using BrutalForge.Runtime.Text;

namespace BrutalForge.Editor;

public sealed partial class EditorApp
{
    private void DrawStateCandidates(ContentDocument document, string id)
    {
        var graph = stateGraph!;
        ImGui.SeparatorText("Context Choices"u8);
        foreach (var candidate in StateMachineAsset.Candidates(new(document.Root)))
        {
            ImGui.PushID(candidate.Index);
            if (ImGui.TreeNodeEx(U8.Get((graph.Assets.GetValueOrDefault(candidate.Target)?.Name ?? "Missing state") + "###candidate"),
                stateGraphCanvas?.SelectedEdge == CandidateGraphId(id, candidate.Index) ? ImGuiTreeNodeFlags.DefaultOpen : ImGuiTreeNodeFlags.None))
            {
                var prefix = $"candidates.Array.data[{candidate.Index}].";
                if (ImGui.BeginCombo("State"u8, U8.Get(graph.Assets.GetValueOrDefault(candidate.Target)?.Name ?? "Select state")))
                {
                    foreach (var target in graph.Assets.Values.Where(asset => StateMachineAsset.IsStateType(asset.Type)).OrderBy(asset => asset.Name, StringComparer.Ordinal))
                        if (ImGui.Selectable(U8.Get(target.Name + "##" + target.Id), target.Id == candidate.Target))
                            StateGraphOperation(() =>
                            {
                                graph.Change(document, () => StateMachineAsset.Set(document.Root, prefix + "state", target.Id, "ObjectReference", true));
                                graph.Include(target.Id);
                            });
                    ImGui.EndCombo();
                }
                var weight = candidate.Weight;
                if (ImGui.DragFloat("Weight"u8, ref weight, .1f, 0, 100000))
                    graph.Change(document, () => StateMachineAsset.Set(document.Root, prefix + "baseWeight", Math.Max(0, weight).ToString("R", CultureInfo.InvariantCulture), "Float"), true);
                for (var i = 0; i < candidate.Conditions.Length; i++)
                {
                    ImGui.PushID(i);
                    var condition = candidate.Conditions[i];
                    ImGui.TextWrapped(U8.Get(graph.Assets.GetValueOrDefault(condition)?.Name ?? "Missing condition"));
                    if (ImGui.SmallButton("Remove Condition"u8))
                    {
                        var remove = i;
                        graph.Change(document, () => StateMachineAsset.RemoveCandidateCondition(document.Root, candidate.Index, remove));
                    }
                    if (graph.Assets.ContainsKey(condition) && ImGui.TreeNode("Condition Settings"u8))
                    {
                        DrawStateGraphFields(graph.Get(condition), "candidate-condition/" + condition);
                        ImGui.TreePop();
                    }
                    ImGui.PopID();
                }
                if (ImGui.BeginCombo("Add Condition"u8, "Select condition asset"u8))
                {
                    foreach (var condition in graph.Assets.Values.Where(asset => asset.Type.EndsWith("ConditionSO", StringComparison.Ordinal)).OrderBy(asset => asset.Name, StringComparer.Ordinal))
                        if (ImGui.Selectable(U8.Get(condition.Name + "##" + condition.Id)))
                            graph.Change(document, () => StateMachineAsset.AddCandidateCondition(document.Root, candidate.Index, condition.Id));
                    ImGui.EndCombo();
                }
                if (ImGui.Button("Remove Choice"u8))
                    graph.Change(document, () => StateMachineAsset.RemoveCandidate(document.Root, candidate.Index));
                ImGui.TreePop();
            }
            ImGui.PopID();
        }
        if (ImGui.Button("Add Choice"u8))
            graph.Change(document, () => StateMachineAsset.AddCandidate(document.Root, id));
        ImGui.TextWrapped("Only choices whose conditions pass participate. Weights control their relative probability; Avoid Repeat skips the previous choice when another is available."u8);
    }
}
