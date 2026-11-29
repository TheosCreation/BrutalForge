using Brutal.Numerics;
using System.Text;
using BrutalForge.Runtime.Documents;
using Brutal.ImGuiApi;
using BrutalForge.Runtime.Scenes;
using BrutalForge.Runtime.Text;
using BrutalForge.Runtime.UI;

namespace BrutalForge.Editor;

public sealed partial class EditorApp
{
    private AssetNode? headerComponent;
    private Action? requestedComponentPaste;
    private bool ComponentHeaderFor(string type, AssetNode data, Func<bool>? enabled = null, Action<bool>? setEnabled = null)
    {
        headerComponent = data;
        try
        {
            return ComponentHeader(type, enabled, setEnabled);
        }
        finally { headerComponent = null; }
    }
    private ComponentCopy CopyComponent(string type, AssetNode data)
    {
        var node = Selected ?? throw new InvalidOperationException("Select an object to copy its component.");
        var snapshot = new AssetNode(data);
        if (type == "Engine.RectTransform" && node.Child("rect-transform") == null && node.Child("transform") is { } transform)
        {
            var rect = RectTransform.From(snapshot);
            rect.Rotation = SceneObjects.Euler(SceneObjects.ReadRotation(transform));
            rect.Scale = SceneDocument.Vector((string?)transform.Property("scale"), float3.One);
            rect.Write(snapshot);
        }
        var copy = new ComponentCopy(type, snapshot, (string?)node.Property("id"));
        ImGui.SetClipboardText(U8.Get(copy.Encode()));
        return copy;
    }
    private static ComponentCopy? ReadComponentClipboard() => ComponentCopy.Parse(Encoding.UTF8.GetString(ImGui.GetClipboardText()));
    private void ComponentClipboardMenu(string type, AssetNode? data)
    {
        if (data == null || Selected is not { } node || play != null || contentInspectorActive)
            return;
        if (type == "Engine.Renderer" && ImGui.MenuItem("Create Collider"u8))
            Try(() =>
            {
                PrefabRendering.Synchronize(node);
                var meshId = node.Children("render").FirstOrDefault(r => (bool?)r.Property("enabled") != false)?.Property("mesh")?.Value;
                if (string.IsNullOrEmpty(meshId)) throw new InvalidOperationException("Renderer needs a mesh.");
                var mesh = BrutalForge.Runtime.Assets.GameMesh.Load(document.Scene.Materials!.Catalog.PathFor(meshId));
                var colliders = RendererColliderGeneration.Boxes(mesh);
                Change(() => node.Add(colliders));
                preferences.ComponentFoldouts["Collider/BoxCollider"] = true;
                status = $"Created {colliders.Length} fitted box colliders.";
            });
        if (ImGui.MenuItem("Copy Component"u8))
            Try(() => CopyComponent(type, data));
        var copy = ReadComponentClipboard();
        ImGui.BeginDisabled(copy == null || !copy.Matches(type));
        if (ImGui.MenuItem("Paste Component Values"u8) && copy != null)
            requestedComponentPaste = () => PasteComponentValues(node, type, data, copy);
        ImGui.EndDisabled();
    }
    private void PasteComponentValues(AssetNode node, string type, AssetNode data, ComponentCopy copy)
    {
        if (play != null || !node.Ancestors().Contains(document.Scene.Root) || !copy.Matches(type))
            throw new InvalidOperationException("Select a component of the same type to paste its values.");
        var values = copy.Prepare((string)node.Property("id")!, data);
        var rectValues = type == "Engine.RectTransform" ? RectTransform.From(values) : null;
        Change(() =>
        {
            if (type == "Engine.RectTransform")
            {
                var rect = rectValues!;
                WriteRect(node, rect);
                if (node.Child("rect-transform") == null && node.Child("transform") is { } transform)
                {
                    floatQuat rotation = floatQuat.CreateFromYawPitchRoll(rect.Rotation.Y * MathF.PI / 180, rect.Rotation.X * MathF.PI / 180, rect.Rotation.Z * MathF.PI / 180);
                    transform.SetProperty("rotation", FormattableString.Invariant($"{rotation.X:R} {rotation.Y:R} {rotation.Z:R} {rotation.W:R}"));
                    transform.SetProperty("scale", SceneDocument.Text(rect.Scale));
                }
            }
            else
            {
                data.ReplaceProperties(values.Properties());
                data.ReplaceChildren(values.Children());
            }
            PrefabRendering.Synchronize(node);
            Rebuild(node);
        });
        buffers.Clear();
        componentCatalogScene = null;
    }
    private bool CanPasteComponentAsNew(ComponentCopy copy, AssetNode[] nodes) => nodes.Length > 0 && nodes.All(node => node.Name == "entity" && (copy.Type == "Engine.Transform" ? node.Child("transform") == null && SceneObjects.RectData(node) == null : copy.Data.Name == "collider" || !EditorComponents.Has(node, copy.Type)));
    private void PasteComponentAsNew(ComponentCopy copy, AssetNode[] nodes)
    {
        if (play != null || !CanPasteComponentAsNew(copy, nodes) || nodes.Any(n => !n.Ancestors().Contains(document.Scene.Root)))
            throw new InvalidOperationException("The destination already has this component. Use Paste Component Values on its header.");
        var values = nodes.Select(node => copy.Prepare((string)node.Property("id")!)).ToArray();
        var rectValues = copy.Type == "Engine.RectTransform" ? RectTransform.From(copy.Data) : null;
        Change(() =>
        {
            for (var i = 0; i < nodes.Length; i++)
            {
                var node = nodes[i];
                var value = values[i];
                if (copy.Type == "Engine.RectTransform")
                {
                    SceneObjects.SetRectTransform(node, true);
                    rectValues!.Write(node.Child("rect-transform")!);
                }
                else
                    node.Add(value);
                if (copy.Type == "Engine.Canvas")
                    SceneObjects.SetRectTransform(node, true);
                if (copy.Type.StartsWith("Engine.UI.", StringComparison.Ordinal) && SceneObjects.CanvasFor(node) != null)
                    SceneObjects.SetRectTransform(node, true);
                PrefabRendering.Synchronize(node);
                Rebuild(node);
            }
        });
        preferences.ComponentFoldouts[copy.Type] = true;
        buffers.Clear();
        componentCatalogScene = null;
    }
    private void InspectorContextMenu()
    {
        if (!ImGui.BeginPopupContextWindow("##inspector-menu"u8, ImGuiPopupFlags.MouseButtonRight | ImGuiPopupFlags.NoOpenOverItems))
            return;
        InspectorFoldoutMenu();
        if (play == null && !contentInspectorActive)
        {
            ImGui.Separator();
            var copy = ReadComponentClipboard();
            var nodes = HierarchySelectedNodes();
            ImGui.BeginDisabled(copy == null || !CanPasteComponentAsNew(copy, nodes));
            if (ImGui.MenuItem("Paste Component as New"u8) && copy != null)
                requestedComponentPaste = () => PasteComponentAsNew(copy, nodes);
            ImGui.EndDisabled();
            if (copy != null && ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                ImGui.SetTooltip(U8.Get("Paste " + ComponentName(copy.Type) + " onto the selected object(s). Existing components use Paste Component Values instead."));
        }
        ImGui.EndPopup();
    }
}
