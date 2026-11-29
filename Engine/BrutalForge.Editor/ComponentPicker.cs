using BrutalForge.Runtime.Documents;
using Brutal.ImGuiApi;
using Brutal.Numerics;
using BrutalForge.Runtime.Projects;
using BrutalForge.Runtime.Text;
using BrutalForge.Runtime.Threading;

namespace BrutalForge.Editor;

public sealed partial class EditorApp
{
    private readonly ImInputString componentSearch = new(512);
    private AssetNode? componentCatalogScene;
    private Task<IReadOnlyList<AssetNode>>? projectComponentIndex;
    private bool componentIndexApplied;
    private readonly List<(string Label, AssetNode Template)> componentCatalog = [];
    private void StartComponentIndex()
    {
        var snapshot = new AssetNode(document.Scene.Root);
        componentIndexApplied = false;
        componentCatalogScene = null;
        projectComponentIndex = BackgroundJobs.RunAsync(() => ProjectComponents.Load(project, snapshot, embeddedOptions?.Module), "Index project components");
    }
    private void BuildComponentCatalog()
    {
        if (projectComponentIndex == null)
            StartComponentIndex();
        if (ReferenceEquals(componentCatalogScene, document.Scene.Root) && (projectComponentIndex?.IsCompleted != true || componentIndexApplied))
            return;
        componentCatalogScene = document.Scene.Root;
        componentCatalog.Clear();
        var types = EditorComponents.Builtins().Concat(EditorComponents.EngineBehaviours()).ToDictionary(c => (string)c.Property("type")!);
        if (projectComponentIndex?.IsCompleted == true)
        {
            componentIndexApplied = true;
            foreach (var component in projectComponentIndex.GetAwaiter().GetResult())
                types[(string)component.Property("type")!] = component;
        }
        foreach (var collider in EditorComponents.ColliderTemplates())
            types[(string)collider.Property("type")!] = collider;
        foreach (var component in document.Scene.Root.Descendants("component"))
        if (component.Property("type") is { } type && !types.ContainsKey(type.Value))
            types[type.Value] = component;
        componentCatalog.AddRange(types.Values.Where(c => !((string)c.Property("type")!).StartsWith("Imported.", StringComparison.Ordinal)).OrderBy(c => (string)c.Property("type")!, StringComparer.OrdinalIgnoreCase).Select(c => (((string?)c.Property("menu") ?? ComponentName((string)c.Property("type")!)), c)));
    }
    private void AddComponentPicker(params AssetNode[] nodes)
    {
        ImGui.Separator();
        ImGui.BeginDisabled(nodes.Length == 0);
        if (ImGui.Button("Add Component"u8, new float2(-1, ImGui.GetFrameHeight() + 6)))
            Try(() => { BuildComponentCatalog(); componentSearch.SetValue(ReadOnlySpan<char>.Empty); ImGui.OpenPopup("Add Component"u8); });
        ImGui.EndDisabled();
        AssetNode? chosen = null;
        ImGui.SetNextWindowSize(new float2(345, 0), ImGuiCond.Appearing);
        if (ImGui.BeginPopup("Add Component"u8))
        {
            Try(BuildComponentCatalog);
            if (ImGui.IsWindowAppearing())
                ImGui.SetKeyboardFocusHere();
            ImGui.SetNextItemWidth(-1);
            ImGui.InputTextWithHint("##component-search"u8, "Search components..."u8, componentSearch);
            if (nodes.Length > 1)
                ImGui.TextDisabled(U8.Get($"Add to {nodes.Length} selected objects. Existing components are kept."));
            ImGui.Separator();
            var candidates = componentCatalog.AsEnumerable();
            var filter = componentSearch.ToString();
            var count = 0;
            ImGui.TextDisabled(projectComponentIndex?.IsCompleted == false ? "Indexing project components..."u8 : U8.Get(componentCatalog.Count + " available component types"));
            ImGui.SameLine();
            if (ImGui.SmallButton("Refresh##components"u8))
                StartComponentIndex();
            if (ImGui.BeginChild("Component list"u8, new float2(0, 230)))
            foreach (var (label, template) in candidates.Where(c => c.Item1.Contains(filter, StringComparison.OrdinalIgnoreCase) || ((string?)c.Item2.Property("type"))?.Contains(filter, StringComparison.OrdinalIgnoreCase) == true))
            {
                var type = (string)template.Property("type")!;
                var exists = nodes.All(node => EditorComponents.Has(node, type));
                var supported = nodes.All(node => EditorComponents.Has(node, type) || EditorComponents.CanAdd(node, type));
                ImGui.BeginDisabled(exists || !supported);
                if (ImGui.Selectable(U8.Get(label + "##" + type)))
                {
                    chosen = template;
                    ImGui.CloseCurrentPopup();
                }
                ImGui.EndDisabled();
                if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                    ImGui.SetTooltip(U8.Get(!supported ? "This component is not supported by every selected object." : exists ? "Every selected object already has this component." : type));
                count++;
            }
            ImGui.EndChild();
            if (count == 0)
                ImGui.TextDisabled("No matching components"u8);
            if (nodes.Length > 0 && nodes.All(node => node.Name == "entity"))
            {
                ImGui.Separator();
                ImGui.SetNextItemWidth(-1);
                ImGui.InputTextWithHint("##custom-type"u8, "Custom component type identifier"u8, componentType);
                var type = componentType.ToString().Trim();
                ImGui.BeginDisabled(type.Length == 0 || nodes.All(node => EditorComponents.Has(node, type)));
                if (ImGui.Button("Add Custom Component"u8, new float2(-1, 0)))
                {
                    chosen = new AssetNode("component", new AssetProperty("type", type));
                    ImGui.CloseCurrentPopup();
                }
                ImGui.EndDisabled();
            }
            ImGui.EndPopup();
        }
        if (chosen is { } selectedTemplate)
            Try(() =>
            {
                var additions = new AssetNode("entity");
                foreach (var node in nodes.Where(node => !EditorComponents.Has(node, (string)selectedTemplate.Property("type")!)))
                    additions.Add(new AssetNode("entity", new AssetNode(selectedTemplate)));
                embeddedOptions?.ValidateAddition?.Invoke(document.Scene, additions);
                Change(() => EditorComponents.AddMissing(nodes, selectedTemplate));
                var type = (string)selectedTemplate.Property("type")!;
                preferences.ComponentFoldouts[selectedTemplate.Name == "collider" ? "Collider/" + type : type] = true;
                buffers.Clear();
                componentCatalogScene = null;
            });
    }
}
