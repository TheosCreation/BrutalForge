using BrutalForge.Runtime.Documents;
using Brutal.ImGuiApi;
using BrutalForge.Runtime.Scenes;
using BrutalForge.Runtime.Text;

namespace BrutalForge.Editor;

public sealed partial class EditorApp
{
    private void RendererTypeInspector(AssetNode component)
    {
        var current = RendererComponent.Kind(component);
        FieldLabel("Type");
        if (ImGui.BeginCombo("##renderer-type"u8, U8.Get(FieldName(current.ToString()))))
        {
            foreach (var kind in Enum.GetValues<RendererKind>())
            {
                if (ImGui.Selectable(U8.Get(FieldName(kind.ToString())), current == kind))
                    Change(() =>
                    {
                        RendererComponent.SetKind(component, kind);
                        if (component.Parent is { } entity)
                            PrefabRendering.Synchronize(entity);
                    });
                if (current == kind)
                    ImGui.SetItemDefaultFocus();
            }
            ImGui.EndCombo();
        }
        RendererArrayInspector(component, "m_Materials", "Materials", "ObjectReference", "");
        if (RendererComponent.Kind(component) == RendererKind.SkinnedMesh)
            RendererArrayInspector(component, "m_Bones", "Bones", "ObjectReference", "");
        if (RendererComponent.Kind(component) == RendererKind.Line)
            RendererArrayInspector(component, "m_Positions", "Points", "float3", "0 0 0");
    }
    private void RendererArrayInspector(AssetNode component, string prefix, string label, string kind, string initial)
    {
        var count = int.TryParse(RendererComponent.Field(component, prefix + ".Array.size")?.Value, out var value) ? value : 0;
        FieldLabel(label);
        if (ImGui.InputInt(U8.Get("##renderer-array-" + prefix), ref count))
            Change(() =>
            {
                RendererComponent.ResizeArray(component, prefix, count, kind, initial);
                if (component.Parent is { } entity)
                    PrefabRendering.Synchronize(entity);
            });
    }
}
