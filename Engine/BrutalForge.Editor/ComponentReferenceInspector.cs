using Brutal.ImGuiApi;
using Brutal.Numerics;
using Brutal.Strings;
using BrutalForge.Runtime.Documents;
using BrutalForge.Runtime.Scenes;
using BrutalForge.Runtime.Text;
using System.Text.Json.Nodes;

namespace BrutalForge.Editor;

public sealed partial class EditorApp
{
    private bool DrawComponentReference(AssetNode field, string key, Action? edited = null)
    {
        if (field.Property("componentType") is not { } metadata)
            return false;
        var componentType = metadata.Value;
        var value = (string?)field.Property("ref") ?? "";
        if (field.Property("ref") == null && (string?)field.Property("authoring") == "json" && field.Value.Length > 0)
            try
            {
                value = JsonNode.Parse(field.Value) is JsonObject map ? (string?)map["$ref"] ?? "" : "";
            }
            catch (System.Text.Json.JsonException) { value = ""; }
        FieldLabel((string?)field.Property("name") ?? "Component", field, edited);
        void Store(string id)
        {
            field.Property("null")?.Remove();
            if ((string?)field.Property("authoring") == "json" && field.Property("ref") == null)
                field.Value = id.Length == 0 ? "null" : new JsonObject { ["$ref"] = id }.ToJsonString();
            else
                field.SetProperty("ref", id);
            edited?.Invoke();
        }
        ImGui.PushID(U8.Get(key));
        var scene = contentInspectorActive && contentDocument != null ? contentDocument.Root : play?.Inspection?.Hierarchy ?? document.Scene.Root;
        var candidates = ComponentReferenceAuthoring.Candidates(scene, componentType).ToArray();
        var current = candidates.FirstOrDefault(component => (string?)component.Property("id") == value);
        var label = value.Length == 0 ? "None (" + ComponentName(componentType) + ")" : current == null ? "Missing (" + ComponentName(componentType) + ")" : ComponentReferenceAuthoring.Label(current);
        var available = ImGui.GetContentRegionAvail().X;
        if (ImGui.Button(U8.Get(label + "##component-reference"), new float2(Math.Max(20, available - 48), 0)))
        {
            referenceSearch.SetValue(ReadOnlySpan<char>.Empty);
            ImGui.OpenPopup("Component picker"u8);
        }
        AcceptComponentReferenceDrop(componentType, Store);
        ImGui.SameLine();
        ImGui.BeginDisabled(current == null);
        if (ImGui.Button("Ping"u8, new float2(44, 0)))
            PingReference(value);
        ImGui.EndDisabled();
        if (ImGui.BeginPopup("Component picker"u8))
        {
            ImGui.SetNextItemWidth(340);
            ImGui.InputTextWithHint("##filter"u8, "Search matching components..."u8, referenceSearch);
            if (ImGui.Selectable("None"u8, value.Length == 0))
            {
                Change(() => Store(""));
                ImGui.CloseCurrentPopup();
            }
            var search = referenceSearch.ToString();
            for (var i = 0; i < candidates.Length; i++)
            {
                var candidate = candidates[i];
                var name = ComponentReferenceAuthoring.Label(candidate);
                if (!name.Contains(search, StringComparison.OrdinalIgnoreCase))
                    continue;
                ImGui.PushID(i);
                if (ImGui.Selectable(U8.Get(name), ReferenceEquals(current, candidate)))
                {
                    Change(() => Store(ComponentReferenceAuthoring.EnsureId(candidate)));
                    ImGui.CloseCurrentPopup();
                }
                ImGui.PopID();
            }
            ImGui.EndPopup();
        }
        ImGui.PopID();
        return true;
    }
    private unsafe void AcceptComponentReferenceDrop(string componentType, Action<string> write)
    {
        if (play != null || contentInspectorActive || !ImGui.BeginDragDropTarget())
            return;
        try
        {
            var payload = ImGui.AcceptDragDropPayload(HierarchyPayload, ImGuiDragDropFlags.None);
            if (payload.IsNull() || !payload.Delivery)
                return;
            if (payload.Data == IntPtr.Zero || payload.DataSize <= 0)
            {
                status = "The dropped object payload was empty.";
                return;
            }
            var parts = Utf8.GetString((Brutal.Pointers.Ptr<byte>)payload.Data, payload.DataSize).Split('\n');
            if (parts.Length != 2)
            {
                status = "Drop one scene object to assign a component reference.";
                return;
            }
            if (!parts[0].Equals(document.Path, StringComparison.OrdinalIgnoreCase))
            {
                status = "Components can only be assigned from the open scene.";
                return;
            }
            var entity = document.Scene.Entities.FirstOrDefault(node => (string?)node.Property("id") == parts[1]);
            var matches = entity?.Children("component").Where(component => ComponentReferenceAuthoring.Matches(component, componentType)).ToArray() ?? [];
            if (matches.Length != 1)
            {
                status = matches.Length == 0 ? "The dropped object has no " + ComponentName(componentType) + " component." : "This object has several matching components; choose one in the component picker.";
                return;
            }
            Change(() => write(ComponentReferenceAuthoring.EnsureId(matches[0])));
        }
        finally { ImGui.EndDragDropTarget(); }
    }
}

internal static class ComponentReferenceAuthoring
{
    internal static bool Matches(AssetNode component, string componentType)
    {
        if (component.Name != "component")
            return false;
        var actual = (string?)component.Property("type") ?? "";
        if (BuiltinComponents.Normalize(actual) == BuiltinComponents.Normalize(componentType))
            return true;
        var expected = Resolve(componentType);
        var implementation = Resolve(actual);
        return expected != null && implementation != null && expected.IsAssignableFrom(implementation);
    }
    private static Type? Resolve(string name) => BuiltinComponents.Resolve(name)?.Class ?? EditorComponents.ResolveBehaviourType(name) ?? Type.GetType(name, false)
        ?? AppDomain.CurrentDomain.GetAssemblies().OrderBy(assembly => assembly.IsCollectible).Select(assembly => assembly.GetType(name, false)).FirstOrDefault(type => type != null);
    internal static IEnumerable<AssetNode> Candidates(AssetNode scene, string componentType) => scene.DescendantsAndSelf("component").Where(component => Matches(component, componentType));
    internal static string Label(AssetNode component) => ((string?)component.Ancestors("entity").FirstOrDefault()?.Property("name") ?? "Object") + " (" + BuiltinComponents.Normalize((string?)component.Property("type") ?? "Component").Split('.').Last() + ")";
    internal static string EnsureId(AssetNode component)
    {
        if (component.Property("id") is { Value.Length: > 0 } id)
            return id.Value;
        var generated = Guid.NewGuid().ToString("N");
        component.SetProperty("id", generated);
        return generated;
    }
}
