using System.Text.RegularExpressions;
using BrutalForge.Runtime.Documents;
using Brutal.ImGuiApi;
using Brutal.Numerics;
using BrutalForge.Runtime.Text;

namespace BrutalForge.Editor;

public sealed partial class EditorApp
{
    internal static string FieldName(string name)
    {
        name = Regex.Replace(name, "^m_|^_", "");
        name = Regex.Replace(name, @"\.Array\.data\[(\d+)\]", " [$1]").Replace(".Array.size", " Size");
        name = Regex.Replace(name, @"([a-z0-9])([A-Z])", "$1 $2").Replace('_', ' ');
        return name.Length == 0 ? "Value" : char.ToUpperInvariant(name[0]) + name[1..];
    }
    private static string ComponentName(string type) => FieldName(type.Split('.').Last());
    private static bool InternalField(string name) => name is "m_Enabled" or "m_ObjectHideFlags" or "m_CorrespondingSourceObject" or "m_PrefabInstance" or "m_PrefabAsset" or "m_GameObject" or "m_Script" or "m_EditorClassIdentifier" or "m_EditorHideFlags";
    private bool inspectorFoldoutsChanged;
    private void InspectorFoldoutMenu()
    {
        if (ImGui.MenuItem("Expand All"u8))
        {
            SetInspectorFoldouts(true);
            inspectorFoldoutsChanged = true;
        }
        if (ImGui.MenuItem("Collapse All"u8))
        {
            SetInspectorFoldouts(false);
            inspectorFoldoutsChanged = true;
        }
    }
    private void SetInspectorFoldouts(bool open)
    {
        foreach (var key in preferences.ComponentFoldouts.Keys.ToArray())
            preferences.ComponentFoldouts[key] = open;
        var scene = contentInspectorActive && contentDocument != null ? contentDocument.Root : play?.Inspection?.Hierarchy ?? document.Scene.Root;
        foreach (var component in scene.Descendants("component"))
        if (component.Property("type") is { } type)
            preferences.ComponentFoldouts[type.Value] = open;
        foreach (var collider in scene.Descendants("collider"))
            preferences.ComponentFoldouts["Collider/" + ((string?)collider.Property("type") ?? "Collider")] = open;
        preferences.ComponentFoldouts["Engine.Transform"] = open;
        preferences.ComponentFoldouts["Engine.RectTransform"] = open;
        preferences.ComponentFoldouts["Engine.UI.Text"] = open;
    }
    private void FieldLabel(string name, AssetNode? clipboardField = null, Action? edited = null, Action<InspectorFieldCopy>? paste = null)
    {
        var origin = ImGui.GetCursorScreenPos();
        var available = Math.Max(1, ImGui.GetContentRegionAvail().X);
        var width = Math.Min(available * .42f, UiPixels(175));
        var label = L(FieldName(drawingContentInspector && materialBatch!=null ? BatchMaterialField(name) : name));
        var draw = ImGui.GetWindowDrawList();
        var bottom = origin + new float2(Math.Max(1, width - UiPixels(7)), ImGui.GetFrameHeight());
        draw.PushClipRect(origin, bottom, true);
        draw.AddText(origin + new float2(0, ImGui.GetStyle().FramePadding.Y), (userPreferences.Theme == "Light" ? new ImColor8(45, 48, 55) : new ImColor8(205, 208, 215)), U8.Get(label)[..^1]);
        draw.PopClipRect();
        if (clipboardField != null && InspectorFieldCopy.TypeOf(clipboardField) != null)
        {
            ImGui.SetCursorScreenPos(origin);
            ImGui.PushID(U8.Get("field-label/" + name));
            ImGui.InvisibleButton("##field-label-context"u8, new float2(Math.Max(1, width - UiPixels(7)), ImGui.GetFrameHeight()));
            InspectorFieldContextMenu(clipboardField, edited, paste);
            ImGui.PopID();
        }
        ImGui.SetCursorScreenPos(origin + new float2(width, 0));
        ImGui.SetNextItemWidth(Math.Max(1, available - width));
    }
    private bool ComponentHeader(string type, Func<bool>? enabled = null, Action<bool>? setEnabled = null)
    {
        var origin = ImGui.GetCursorScreenPos();
        var width = ImGui.GetContentRegionAvail().X;
        ImGui.SetNextItemOpen(preferences.ComponentFoldouts.GetValueOrDefault(type, true), ImGuiCond.Always);
        var open = ImGui.CollapsingHeader(U8.Get("##header-" + type), ImGuiTreeNodeFlags.AllowOverlap);
        if (ImGui.BeginPopupContextItem("##component-menu"u8, ImGuiPopupFlags.MouseButtonRight))
        {
            ComponentMenu(type);
            ImGui.EndPopup();
        }
        if (!inspectorFoldoutsChanged)
            preferences.ComponentFoldouts[type] = open;
        var end = ImGui.GetCursorScreenPos();
        var textX = origin.X + UiPixels(24);
        if (enabled != null && setEnabled != null)
        {
            ImGui.SetCursorScreenPos(origin + new float2(UiPixels(23), UiPixels(1)));
            var value = enabled();
            if (ImGui.Checkbox("##component-enabled"u8, ref value))
                setEnabled(value);
            textX += ImGui.GetFrameHeight() + UiPixels(5);
        }
        var draw = ImGui.GetWindowDrawList();
        draw.PushClipRect(origin, origin + new float2(Math.Max(1, width - ImGui.GetFrameHeight() - UiPixels(4)), ImGui.GetFrameHeight()), true);
        draw.AddText(new float2(textX, origin.Y + ImGui.GetStyle().FramePadding.Y), (userPreferences.Theme == "Light" ? new ImColor8(30, 33, 38) : new ImColor8(230, 232, 237)), U8.Get(ComponentName(type))[..^1]);
        draw.PopClipRect();
        ImGui.SetCursorScreenPos(origin + new float2(Math.Max(0, width - ImGui.GetFrameHeight() - UiPixels(2)), 0));
        if (ImGui.SmallButton("..."u8))
            ImGui.OpenPopup("##component-options"u8);
        if (ImGui.BeginPopup("##component-options"u8))
        {
            ComponentMenu(type);
            ImGui.EndPopup();
        }
        ImGui.SetCursorScreenPos(end);
        ImGui.Dummy(new float2(0, 0));
        if (open && type.StartsWith("Imported.", StringComparison.Ordinal))
            ImGui.TextDisabled("Preserved import metadata; no native component executes these settings."u8);
        return open;
    }
    private void ComponentMenu(string type)
    {
        ComponentSourceMenu(type);
        ImGui.Separator();
        RuntimeComponentFunctions();
        ComponentClipboardMenu(type, headerComponent);
        if (headerComponent != null)
        {
            if (play == null && Selected != null)
                ImGui.Separator();
            var key = ComponentValueGizmos.Key(type, headerComponent);
            if (ImGui.MenuItem("Show Values in Scene"u8, selected: visibleComponentValues.Contains(key)))
            {
                if (!visibleComponentValues.Add(key))
                    visibleComponentValues.Remove(key);
            }
            ImGui.Separator();
        }
        InspectorFoldoutMenu();
        ImGui.Separator();
        if (play == null)
        {
            if (type == "Engine.RectTransform" && ImGui.MenuItem("Convert to Transform"u8))
                requestedRectTransform = false;
            else if (type == "Engine.Transform" && ImGui.MenuItem("Convert to Rect Transform"u8))
                requestedRectTransform = true;
            else if (type is not ("Engine.Transform" or "Engine.RectTransform") && ImGui.MenuItem("Remove Component"u8))
                requestedRemoveComponent = headerComponent ?? Selected?.Children("component").FirstOrDefault(c => (string?)c.Property("type") == type);
        }
    }
    private string ReferenceName(string reference)
    {
        if (string.IsNullOrEmpty(reference))
            return "None (Object)";
        var scene = contentInspectorActive && contentDocument != null ? contentDocument.Root : play?.Inspection?.Hierarchy ?? document.Scene.Root;
        var revision = contentInspectorActive && contentDocument != null ? contentDocument.Revision : play == null ? document.Revision : -1;
        PrepareReferenceNames(scene, revision);
        if (objectReferenceNames.TryGetValue(reference, out var label))
            return label;
        if (contentIndexReady && FindContentReference(reference) is { } asset)
            return asset.Name + " (" + ComponentName(asset.Type) + ")";
        if (embeddedOptions != null && embeddedAssets?.Assets.TryGetValue(reference, out var gameAsset) == true)
            return gameAsset.Name + " (" + ComponentName(gameAsset.Type) + ")";
        var target = scene.Descendants().FirstOrDefault(e => (string?)e.Property("id") == reference);
        if (target == null)
            return "Missing (Object)";
        var owner = target.Name == "entity" ? target : target.Ancestors("entity").FirstOrDefault();
        return objectReferenceNames[reference] = ((string?)owner?.Property("name") ?? (string?)target.Property("name") ?? "Object") + " (" + (target.Name == "component" ? ComponentName((string?)target.Property("type") ?? "Component") : "GameObject") + ")";
    }
    private AssetNode? referenceScene;
    private int referenceSceneRevision = -1;
    private readonly Dictionary<string, string> objectReferenceNames = [];
    private readonly Dictionary<string, string> referenceNames = [];
    private bool referenceNamesLoaded;
    private readonly ImInputString referenceSearch = new(512);
    private void PrepareReferenceNames(AssetNode scene, int revision)
    {
        if (ReferenceEquals(scene, referenceScene) && revision == referenceSceneRevision)
            return;
        referenceScene = scene;
        referenceSceneRevision = revision;
        objectReferenceNames.Clear();
    }
    private void EnsureObjectReferenceNames(AssetNode scene, int revision)
    {
        PrepareReferenceNames(scene, revision);
        foreach (var node in scene.Descendants().Where(e => e.Property("id") != null))
        {
            var owner = node.Name == "entity" ? node : node.Ancestors("entity").FirstOrDefault();
            objectReferenceNames[(string)node.Property("id")!] = ((string?)owner?.Property("name") ?? (string?)node.Property("name") ?? "Object") + " (" + (node.Name == "component" ? ComponentName((string?)node.Property("type") ?? "Component") : "GameObject") + ")";
        }
    }
    private void EnsureObjectReferenceNames()
    {
        var scene = contentInspectorActive && contentDocument != null ? contentDocument.Root : play?.Inspection?.Hierarchy ?? document.Scene.Root;
        var revision = contentInspectorActive && contentDocument != null ? contentDocument.Revision : play == null ? document.Revision : -1;
        EnsureObjectReferenceNames(scene, revision);
    }
    private AssetNode? ReferenceTarget(string reference)
    {
        var scene = contentInspectorActive && contentDocument != null ? contentDocument.Root : play?.Inspection?.Hierarchy ?? document.Scene.Root;
        var node = scene.Descendants().FirstOrDefault(e => (string?)e.Property("id") == reference);
        return node?.Name == "entity" ? node : node?.Ancestors("entity").FirstOrDefault();
    }
    private void PingReference(string reference)
    {
        if (ReferenceTarget(reference) is { } target && play == null && !contentInspectorActive)
        {
            QueueHierarchyAncestors(target);
            hierarchyFilter.Clear();
            hierarchyScrollTo = (string?)target.Property("id");
            return;
        }
        RevealContentReference(EffectiveMaterialReference(reference));
    }
    private (DateTime Stamp, long Length, BrutalForge.Runtime.Assets.GameAssetCatalog Catalog)? materialRemapCatalog;
    /// <summary>Follows the project's model material remaps, so Ping reveals the material that actually renders.</summary>
    private string EffectiveMaterialReference(string reference)
    {
        try
        {
            var info = new FileInfo(BrutalForge.Runtime.Assets.GameAssetCatalog.CatalogFilePath(project.AssetRoot));
            if (materialRemapCatalog is not { } cached || cached.Stamp != info.LastWriteTimeUtc || cached.Length != (info.Exists ? info.Length : -1))
                materialRemapCatalog = cached = (info.LastWriteTimeUtc, info.Exists ? info.Length : -1, BrutalForge.Runtime.Assets.GameAssetCatalog.ForProject(project));
            return cached.Catalog.Assets.TryGetValue(reference, out var asset) && asset.Type == "Engine.Material"
                ? cached.Catalog.MaterialReference(reference) : reference;
        }
        catch (Exception exception) when (exception is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            return reference;
        }
    }
    private void EnsureAssetNames()
    {
        if (referenceNamesLoaded)
            return;
        EnsureContentIndex();
        if (!contentIndexReady)
            return;
        foreach (var asset in contentEntries)
        if (asset.Id is { } id)
            referenceNames[id] = asset.Name + " (" + ComponentName(asset.Type) + ")";
        referenceNamesLoaded = true;
    }
    internal static bool ReferenceTypeMatches(string actual, string? expected) => expected == null
        || expected == "Engine.GameObject" && actual.Length == 0
        || expected.Split('|').Contains(actual == "Texture" ? "Engine.Texture2D" : actual, StringComparer.Ordinal);
    internal static string? ReferenceAssetType(AssetNode field)
    {
        if (field.Property("assetType") is { } typed)
            return typed.Value;
        var name = (string?)field.Property("name") ?? "";
        if (name.StartsWith("m_Materials.Array.data[", StringComparison.Ordinal) || name.Equals("material", StringComparison.OrdinalIgnoreCase))
            return "Engine.Material";
        return name switch
        {
            "m_Sprite" or "sprite" => "Engine.Sprite",
            "m_Mesh" or "mesh" => "Engine.Mesh",
            "m_Texture" or "texture" => "Engine.Texture2D",
            "m_AudioClip" => "Engine.AudioClip",
            _ => null
        };
    }
    /// <summary>
    /// Workshop: the game's own assets (materials, textures, sounds...) are hidden from the content browser but stay
    /// assignable, so the object picker lists those the browser does not show.
    /// </summary>
    private IEnumerable<(string Id, string Label)> HiddenGameAssets(string? assetType)
    {
        if (embeddedOptions == null || embeddedAssets == null || assetType == null)
            return [];
        var shown = contentEntries.Select(entry => entry.Id).OfType<string>().ToHashSet(StringComparer.Ordinal);
        return embeddedAssets.Assets.Values.Where(asset => !shown.Contains(asset.Id) && ReferenceTypeMatches(asset.Type, assetType))
            .Select(asset => (asset.Id, asset.Name + " (" + ComponentName(asset.Type) + ")"));
    }
    private void ReferenceControl(string value, Action<string> write, string? assetType = null)
    {
        var name = value.Length == 0 && assetType != null ? "None (" + ComponentName(assetType.Split('|')[0]) + ")" : ReferenceName(value);
        var available = Math.Max(1, ImGui.GetContentRegionAvail().X);
        var pingWidth = UiButtonWidth("Ping", 44);
        var inline = available >= pingWidth + ImGui.GetStyle().ItemSpacing.X + UiPixels(40);
        if (ImGui.Button(U8.Get(name + "##reference"), new float2(inline ? available - pingWidth - ImGui.GetStyle().ItemSpacing.X : available, 0)))
        {
            referenceSearch.SetValue(ReadOnlySpan<char>.Empty);
            ImGui.OpenPopup("Object picker"u8);
        }
        var buttonMin = ImGui.GetItemRectMin();
        var buttonMax = ImGui.GetItemRectMax();
        if (assetType is { Length: > 0 })
        {
            var clipboardField = new AssetNode("field", new AssetProperty("kind", "ObjectReference"), new AssetProperty("assetType", assetType), new AssetProperty("ref", value));
            InspectorFieldContextMenu(clipboardField, paste: copy => write(copy.Data.Property("ref")?.Value ?? ""));
        }
        referenceDropTargets.Add(new(write, assetType, buttonMin, buttonMax));
        ApplyCrossWindowReferenceDrop(assetType, write);
        var accepted = AcceptDraggedReference(write, assetType);
        var exists = value.Length > 0 && (FindContentReference(value) != null || ReferenceTarget(value) != null);
        if (inline)
            ImGui.SameLine();
        ImGui.BeginDisabled(!exists);
        if (ImGui.Button("Ping"u8, new float2(Math.Min(available, pingWidth), 0)))
            PingReference(value);
        ImGui.EndDisabled();
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Highlight this object or asset. Drop one here to assign it."u8);
        if (ImGui.BeginPopup("Object picker"u8))
        {
            EnsureAssetNames();
            if (ImGui.IsWindowAppearing())
                ImGui.SetKeyboardFocusHere();
            ImGui.SetNextItemWidth(FitEditorWindow(new float2(340, 300)).X);
            ImGui.InputTextWithHint("##filter"u8, "Search objects and assets..."u8, referenceSearch);
            if (ImGui.Selectable("None"u8, value.Length == 0))
            {
                write("");
                ImGui.CloseCurrentPopup();
            }
            var filter = referenceSearch.ToString();
            var scene = contentInspectorActive && contentDocument != null ? contentDocument.Root : play?.Inspection?.Hierarchy ?? document.Scene.Root;
            var revision = contentInspectorActive && contentDocument != null ? contentDocument.Revision : play == null ? document.Revision : -1;
            EnsureObjectReferenceNames(scene, revision);
            var candidates = scene.Descendants().Where(e => e.Name == "entity" || e.Name == "component").Where(e => e.Property("id") != null && ReferenceTypeMatches((string?)e.Property("type") ?? "", assetType)).Select(e => ((string)e.Property("id")!, ReferenceName((string)e.Property("id")!)))
                .Concat(contentEntries.Where(asset => (asset.Id != null || asset.Type == "Texture") && ReferenceTypeMatches(asset.Type, assetType)).Select(asset => (asset.Id ?? asset.Path, asset.Name + " (" + ComponentName(asset.Type) + ")")))
                .Concat(HiddenGameAssets(assetType));
            foreach (var (id, label) in candidates.Where(p => p.Item2.Contains(filter, StringComparison.OrdinalIgnoreCase)).Take(100))
            {
                ImGui.PushID(U8.Get(id));
                if (ImGui.Selectable(U8.Get(label), value == id))
                {
                    write(FindContentReference(id) is { } entry ? EnsureTextureReference(entry) : id);
                    ImGui.CloseCurrentPopup();
                }
                ImGui.PopID();
            }
            ImGui.EndPopup();
        }
    }
}
