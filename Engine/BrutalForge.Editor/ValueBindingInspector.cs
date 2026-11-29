using Brutal.ImGuiApi;
using BrutalForge.Runtime.Documents;
using BrutalForge.Runtime.Text;
using BrutalForge.Runtime.UI;

namespace BrutalForge.Editor;

public sealed partial class EditorApp
{
    private void ValueBindingInspector(AssetNode component)
    {
        EnsureEventFunctionCatalog();
        DrawEventFunctionCatalogStatus();
        var expected = (string?)component.Property("type") switch
        {
            "Engine.UI.Toggle" => typeof(bool),
            "Engine.UI.Slider" => typeof(float),
            _ => typeof(int)
        };
        var binding = ValueBinding.Read(component);
        void Write(string name, string value, bool reference = false) => Change(() =>
        {
            var field = component.Children("property").FirstOrDefault(p => (string?)p.Property("name") == name);
            if (field == null)
            {
                field = new("property", new AssetProperty("name", name), new AssetProperty("type", "string"));
                component.Add(field);
            }
            field.Value = reference ? "" : value;
            if (reference)
                field.SetProperty("ref", value);
            else
                field.Property("ref")?.Remove();
        });
        ImGui.SeparatorText("Value Binding"u8);
        ImGui.TextWrapped(U8.Get("Reads and writes a public " + expected.Name + " property on a runtime component or registered service."));
        var compatible = valuePropertySources.Where(p => p.Type == expected).ToArray();
        FieldLabel("Target");
        if (ImGui.BeginCombo("##value-target"u8, U8.Get(binding.Target.Length == 0 ? "Select runtime target" : compatible.Any(p => p.Service && p.Target == binding.Target) ? binding.Target + " (Service)" : ReferenceName(binding.Target))))
        {
            EnsureObjectReferenceNames();
            if (ImGui.Selectable("None"u8, binding.Target.Length == 0))
            {
                Write("valueTarget", "", true);
                Write("valueProperty", "");
            }
            foreach (var target in compatible.Where(p => p.Service).Select(p => p.Target).Distinct())
                if (ImGui.Selectable(U8.Get(target), binding.Target == target))
                {
                    Write("valueTarget", target, true);
                    Write("valueProperty", "");
                }
            foreach (var candidate in document.Scene.Root.Descendants("component").Where(c => c.Property("id") != null && compatible.Any(p => !p.Service && ((string?)c.Property("type") == p.Target || ((string?)c.Property("type"))?.EndsWith("." + p.Target, StringComparison.Ordinal) == true))))
            {
                var id = (string)candidate.Property("id")!;
                if (ImGui.Selectable(U8.Get(ReferenceName(id) + "##" + id), binding.Target == id))
                {
                    Write("valueTarget", id, true);
                    Write("valueProperty", "");
                }
            }
            ImGui.EndCombo();
        }
        binding = ValueBinding.Read(component);
        var targetType = (string?)document.Scene.Root.Descendants("component").FirstOrDefault(c => (string?)c.Property("id") == binding.Target)?.Property("type") ?? binding.Target;
        var properties = compatible.Where(p => targetType == p.Target || targetType.EndsWith("." + p.Target, StringComparison.Ordinal)).Select(p => p.Name).Distinct().ToArray();
        FieldLabel("Property");
        if (ImGui.BeginCombo("##value-property"u8, U8.Get(binding.Property.Length == 0 ? "Select compatible property" : binding.Property)))
        {
            foreach (var name in properties)
            if (ImGui.Selectable(U8.Get(name), binding.Property == name))
                Write("valueProperty", name);
            ImGui.EndCombo();
        }
        if (binding.IsConfigured && !properties.Contains(binding.Property))
            ImGui.TextWrapped("Missing target or incompatible property. Rebuild the game and refresh the catalog."u8);
        if (ImGui.SmallButton("Refresh Properties"u8))
            Try(() => RequestEventFunctionRefresh(true));
    }
}
