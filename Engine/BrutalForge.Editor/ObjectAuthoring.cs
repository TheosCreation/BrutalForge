using BrutalForge.Runtime.Documents;
using Brutal.ImGuiApi;
using Brutal.Numerics;
using BrutalForge.Runtime.Scenes;
using BrutalForge.Runtime.Text;

namespace BrutalForge.Editor;

public sealed partial class EditorApp
{
    private bool? requestedRectTransform;
    private AssetNode? requestedRemoveComponent;
    private void ObjectParentInspector(AssetNode node)
    {
        if (IsPrefabRoot(node))
        {
            FieldLabel("Parent");
            ImGui.TextDisabled("Prefab Root"u8);
            return;
        }
        var parent = node.Parent?.Name == "entity" ? node.Parent : null;
        FieldLabel("Parent", InspectorFieldCopy.ReferenceField("parent", "SceneParent", (string?)parent?.Property("id")),
            paste: copy => Try(() =>
            {
                var parentId = (string?)copy.Data.Property("ref");
                var target = parentId == null ? null : document.Scene.Entities.FirstOrDefault(e => (string?)e.Property("id") == parentId)
                    ?? throw new InvalidDataException("The copied parent does not exist in this scene.");
                if (target == node || target != null && target.Ancestors().Contains(node))
                    throw new InvalidOperationException("The copied parent would create a hierarchy cycle.");
                ReparentHierarchySelection(target);
            }));
        if (ImGui.BeginCombo("##parent"u8, U8.Get(parent == null ? "None (Scene Root)" : HierarchyName(parent))))
        {
            AssetNode? next = null;
            var changed = false;
            if (!prefabMode && ImGui.Selectable("None (Scene Root)"u8, parent == null))
                changed = true;
            foreach (var candidate in document.Scene.Entities.Where(e => e != node && !e.Ancestors().Contains(node)))
            {
                ImGui.PushID(U8.Get((string)candidate.Property("id")!));
                if (ImGui.Selectable(U8.Get(HierarchyName(candidate)), candidate == parent))
                {
                    changed = true;
                    next = candidate;
                }
                ImGui.PopID();
            }
            if (changed)
                ReparentHierarchySelection(next);
            ImGui.EndCombo();
        }
    }
    private void ApplyComponentActions(AssetNode node)
    {
        if (requestedComponentPaste is { } paste)
        {
            requestedComponentPaste = null;
            Try(paste);
        }
        if (requestedRectTransform is { } rect)
        {
            requestedRectTransform = null;
            Change(() => SceneObjects.SetRectTransform(node, rect));
            buffers.Clear();
        }
        if (requestedRemoveComponent is { } component)
        {
            requestedRemoveComponent = null;
            Change(() => component.Remove());
            buffers.Clear();
            componentCatalogScene = null;
        }
    }
    private void CreateSceneObject(string kind, AssetNode? parent = null)
    {
        parent ??= EditableSceneRoot;
        if (prefabMode && parent == null)
            parent = document.Scene.Root.Child("entity");
        Change(() =>
        {
            if (kind == "Text" && (parent == null || SceneObjects.CanvasFor(parent) == null))
            {
                parent = document.Scene.Entities.FirstOrDefault(SceneObjects.Canvas);
                if (parent == null || SceneObjects.CanvasFor(parent) == null)
                {
                    parent = document.Scene.CreateEntity("Canvas", prefabMode ? document.Scene.Root.Child("entity") : null);
                    EditorComponents.Add(parent, EditorComponents.Builtins().Single(c => (string?)c.Property("type") == "Engine.Canvas"));
                }
            }
            var node = document.Scene.CreateEntity(kind == "Empty" ? "GameObject" : kind, parent);
            if (kind == "Canvas")
                EditorComponents.Add(node, EditorComponents.Builtins().Single(c => (string?)c.Property("type") == "Engine.Canvas"));
            if (kind is "Cube" or "Sphere" or "Cylinder" or "Capsule" or "Stairs" or "Plane" or "Quad")
            {
                SceneObjects.SetRectTransform(node, false);
                AddPrimitiveGeometry(kind, document.Scene, node);
            }
            if (kind == "Sprite")
            {
                SceneObjects.SetRectTransform(node, false);
                EditorComponents.Add(node, BuiltinComponents.Create(new RendererComponent { RendererType = RendererKind.Sprite }));
            }
            if (kind == "Camera")
            {
                SceneObjects.SetRectTransform(node, false);
                EditorComponents.Add(node, EditorComponents.Builtins().Single(c => (string?)c.Property("type") == "Engine.Camera"));
            }
            if (kind is "Point Light" or "Directional Light" or "Spot Light")
            {
                SceneObjects.SetRectTransform(node, false);
                node.Add(BuiltinComponents.Create(new Light { Kind=kind=="Directional Light" ? LightKind.Directional : kind=="Spot Light" ? LightKind.Spot : LightKind.Point }));
            }
            if (kind is "Audio Source" or "Audio Listener")
            {
                SceneObjects.SetRectTransform(node, false);
                EditorComponents.Add(node, EditorComponents.Builtins().Single(c => (string?)c.Property("type") == "Engine." + kind.Replace(" ", "")));
            }
            if (kind == "Text")
                EditorComponents.Add(node, EditorComponents.Builtins().Single(c => (string?)c.Property("type") == "Engine.UI.Text"));
            Select(node);
        });
    }
    private void CreateObjectMenu(AssetNode? parent)
    {
        foreach (var (label, kind) in new[] { ("Create Empty", "Empty"), ("3D Object / Cube", "Cube"), ("3D Object / Sphere", "Sphere"), ("3D Object / Cylinder", "Cylinder"), ("3D Object / Capsule", "Capsule"), ("3D Object / Stairs", "Stairs"), ("3D Object / Plane", "Plane"), ("3D Object / Quad", "Quad"), ("2D Object / Sprite", "Sprite"), ("Camera", "Camera"), ("Light / Point", "Point Light"), ("Light / Directional", "Directional Light"), ("Light / Spot", "Spot Light"), ("Audio / Source", "Audio Source"), ("Audio / Listener", "Audio Listener"), ("UI / Canvas", "Canvas"), ("UI / Text", "Text") })
        if (ImGui.MenuItem(U8.Get(label)))
            Try(() => CreateSceneObject(kind, parent));
        foreach (var (label, action) in pluginMenus)
        if (ImGui.MenuItem(U8.Get(label)))
            action();
    }
}
