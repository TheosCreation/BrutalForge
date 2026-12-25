using BrutalForge.Runtime.Text;
using BrutalForge.Runtime;
using Brutal.Numerics;
using System.Diagnostics;
using System.Globalization;
using BrutalForge.Runtime.Documents;
using Brutal.ImGuiApi;
using BrutalForge.Runtime.UI;
using BrutalForge.Runtime.Scenes;

namespace BrutalForge.Editor;

public sealed partial class EditorApp
{
    private readonly ImInputString componentType = new(256);
    private void Input(string key, string label, string value, Action<string> write, bool multiline = false, AssetNode? clipboardField = null, Action? edited = null, Action<InspectorFieldCopy>? paste = null)
    {
        if (!buffers.TryGetValue(key, out var buffer))
        {
            buffer = new(Math.Max(65536, value.Length * 4 + 256));
            buffer.SetValue(value.AsSpan());
            buffers[key] = buffer;
        }
        ImGui.PushID(U8.Get(key));
        FieldLabel(label, clipboardField, edited, paste);
        var size = new float2(ImGui.CalcItemWidth(), 95);
        var changed = multiline ? ImGui.InputTextMultiline("##value"u8, buffer, size) : ImGui.InputText("##value"u8, buffer);
        if (changed)
            Change(() => write(buffer.ToString()), ImGui.IsItemActive());
        ImGui.PopID();
    }
    private void Inspector()
    {
        var global = CaptureInspectorContext();
        foreach (var inspector in inspectorWindows.ToArray())
        {
            RestoreInspectorContext(global);
            if (inspector.Locked)
                ApplyInspectorTarget(inspector);
            else if (inspector.LastSelectionRevision != selectionRevision)
            {
                inspector.Buffers.Clear();
                inspector.LastSelectionRevision = selectionRevision;
            }
            var wasLocked = inspector.Locked;
            buffers = inspector.Buffers;
            var lockedContent = inspector.Locked ? LockedContentState(inspector) : null;
            var globalContent = lockedContent != null ? CaptureContentInspectorState() : null;
            if (lockedContent != null)
            {
                RestoreContentInspectorState(lockedContent);
                lockedContentView = true;
            }
            try
            {
                var readOnly = embeddedOptions != null && (contentInspectorActive && inspectedContent != null
                    ? !Writable(ContentFullPath(inspectedContent)) : Selected != null && !Editable(Selected));
                ImGui.BeginDisabled(readOnly);
                DrawInspector(inspector);
                ImGui.EndDisabled();
            }
            finally
            {
                if (globalContent != null)
                {
                    lockedContentView = false;
                    lockedContentInspectors[inspector.Id] = CaptureContentInspectorState();
                    RestoreContentInspectorState(globalContent);
                }
            }
            inspector.Buffers = buffers;
            var closing = inspector.Id != 1 && !inspector.Open;
            if (wasLocked && (!inspector.Locked || closing))
            {
                ReleaseLockedContent(inspector.Id);
                inspector.TargetContent = null;
            }
            if (!inspector.Locked && !wasLocked)
                global = CaptureInspectorContext();
            RestoreInspectorContext(global);
            if (closing)
                inspectorWindows.Remove(inspector);
        }
        RestoreInspectorContext(global);
    }
    private void DrawInspector(InspectorWindowState inspector)
    {
        inspectorFoldoutsChanged = false;
        if (inspector.DockId != 0)
            ImGui.SetNextWindowDockID(inspector.DockId, ImGuiCond.FirstUseEver);
        var flags = inspector.Id == 1 ? ImGuiWindowFlags.None : ImGuiWindowFlags.NoFocusOnAppearing | ImGuiWindowFlags.NoBringToFrontOnFocus;
        var visible = inspector.Id == 1 ? ImGui.Begin("Inspector"u8, flags) : ImGui.Begin(U8.Get(inspector.WindowLabel), ref inspector.Open, flags);
        inspector.DockId = ImGui.GetWindowDockID();
        if (!visible)
        {
            ImGui.End();
            return;
        }
        var wasLocked = inspector.Locked;
        ImGui.Checkbox("Lock"u8, ref inspector.Locked);
        if (!wasLocked && inspector.Locked)
        {
            if (contentInspectorActive)
                CaptureInspectorContent(inspector);
            else
                CaptureInspectorTarget(inspector);
        }
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip(contentInspectorActive ? "Keep this Inspector on this asset while the selection changes."u8 : "Keep this Inspector on its captured object while the global selection changes."u8);
        ImGui.SameLine();
        if (ImGui.Button("Duplicate and Lock Inspector"u8))
            DuplicateAndLockInspector(inspector);
        ImGui.Separator();
        if (!inspector.Locked && !contentInspectorActive)
            CaptureInspectorTarget(inspector);
        DeleteSelectionShortcut(contentInspectorActive);
        InspectorContextMenu();
        if (contentInspectorActive)
        {
            ContentInspector();
            ImGui.End();
            return;
        }
        if (play != null)
        {
            ImGui.BeginChild("Inspector fields"u8, new float2(0, -ImGui.GetFrameHeight() - 18));
            RuntimeInspector();
            ImGui.EndChild();
            ImGui.Separator();
            ImGui.BeginDisabled();
            ImGui.Button("Add Component"u8, new float2(-1, ImGui.GetFrameHeight() + 6));
            ImGui.EndDisabled();
            if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                ImGui.SetTooltip("Stop Play to add components to the saved scene."u8);
            ImGui.End();
            return;
        }
        if (hierarchySelection.Count > 1)
        {
            ImGui.BeginChild("Inspector fields"u8, new float2(0, -ImGui.GetFrameHeight() - 18));
            MultiObjectInspector();
            ImGui.EndChild();
            AddComponentPicker(HierarchySelectedNodes());
            if (Selected is { } primary)
                ApplyComponentActions(primary);
            ImGui.End();
            return;
        }
        if (Selected is not { } node)
        {
            ImGui.Text("Select an object in the Hierarchy or Scene."u8);
            ImGui.End();
            return;
        }
        ImGui.BeginChild("Inspector fields"u8, new float2(0, -ImGui.GetFrameHeight() - 18));
        if (node.Name == "entity")
        {
            var prefabProfileStart = profileUiSelection ? Stopwatch.GetTimestamp() : 0;
            DrawPrefabInstanceInspector(node);
            if (profileUiSelection)
                inspectorPrefabProfileTicks = Stopwatch.GetTimestamp() - prefabProfileStart;
            if (IsPrefabRoot(node))
                PrefabRootNameInspector(node);
            else
            {
                var name = (string?)node.Property("name") ?? "";
                Input("name", "Name", name, s => node.SetProperty("name", s), clipboardField: InspectorFieldCopy.ValueField("name", "string", name),
                    paste: copy => { Change(() => node.SetProperty("name", copy.Data.Value)); buffers.Remove("name"); });
            }
            ObjectParentInspector(node);
            var active = (bool?)node.Property("active") ?? true;
            FieldLabel("Active", InspectorFieldCopy.ValueField("active", "bool", active ? "true" : "false"),
                paste: copy => Try(() => Change(() => { node.SetProperty("active", bool.Parse(copy.Data.Value)); Rebuild(node); })));
            if (ImGui.Checkbox("##active"u8, ref active))
                Change(() => { node.SetProperty("active", active); Rebuild(node); });
            var staticBatching = (bool?)node.Property("static") ?? true;
            FieldLabel("Static Batching", InspectorFieldCopy.ValueField("static", "bool", staticBatching ? "true" : "false"),
                paste: copy => Try(() => Change(() => node.SetProperty("static", bool.Parse(copy.Data.Value)))));
            if (ImGui.Checkbox("##static-batching"u8, ref staticBatching))
                Change(() => node.SetProperty("static", staticBatching));
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("Combine compatible environment meshes. Moving, animated and transparent objects stay separate. Disable to keep this object and its children separate."u8);
            if (RectData(node) == null && node.Child("transform") is { } t && ComponentHeaderFor("Engine.Transform", t))
            {
                ImGui.BeginDisabled(IsPrefabRoot(node) && !animationRecording);
                TransformVector(t, "position", float3.Zero);
                Rotation(t, node);
                TransformVector(t, "scale", float3.One);
                ImGui.EndDisabled();
            }
        }
        if (node.Name == "rect")
        {
            var name = (string?)node.Property("name") ?? HierarchyName(node);
            Input("name", "Name", name, s => node.SetProperty("name", s), clipboardField: InspectorFieldCopy.ValueField("name", "string", name),
                paste: copy => { Change(() => node.SetProperty("name", copy.Data.Value)); buffers.Remove("name"); });
        }
        var rectProfileStart = profileUiSelection ? Stopwatch.GetTimestamp() : 0;
        embeddedOptions?.Inspector?.Invoke(AuthoringContext());
        if (RectData(node) is { } rect)
            RectInspector(node, rect);
        if (profileUiSelection)
            inspectorRectProfileTicks = Stopwatch.GetTimestamp() - rectProfileStart;
        if (node.Name == "rect")
        {
            var active = (bool?)node.Property("active") ?? true;
            FieldLabel("Active", InspectorFieldCopy.ValueField("active", "bool", active ? "true" : "false"),
                paste: copy => Try(() => Change(() => node.SetProperty("active", bool.Parse(copy.Data.Value)))));
            if (ImGui.Checkbox("##active"u8, ref active))
                Change(() => node.SetProperty("active", active));
        }
        if (node.Name == "rect" && (string?)node.Property("kind") != "container")
        {
            if (ComponentHeader("Engine.UI.Text"))
            {
                Input("text", "Text", (string?)node.Property("text") ?? "", s => node.SetProperty("text", s), true);
                var autoSize = (bool?)node.Property("autoSize") ?? false;
                FieldLabel("Auto Size");
                if (ImGui.Checkbox("##auto-size"u8, ref autoSize))
                    Change(() => node.SetProperty("autoSize", autoSize));
                if (autoSize)
                {
                    var maxSize = (float?)node.Property("maxSize") ?? (float?)node.Property("fontSize") ?? 30;
                    FieldLabel("Max Size");
                    if (ImGui.DragFloat("##max-size"u8, ref maxSize, .1f))
                        Change(() => node.SetProperty("maxSize", maxSize));
                    var minSize = (float?)node.Property("minSize") ?? 1;
                    FieldLabel("Min Size");
                    if (ImGui.DragFloat("##min-size"u8, ref minSize, .1f))
                        Change(() => node.SetProperty("minSize", minSize));
                }
                else
                {
                    var font = (float?)node.Property("fontSize") ?? 30;
                    FieldLabel("Font Size");
                    if (ImGui.DragFloat("##font-size"u8, ref font, 1, 8, 300))
                        Change(() => node.SetProperty("fontSize", font));
                }
                var richText = (bool?)node.Property("richText") ?? false;
                FieldLabel("Rich Text");
                if (ImGui.Checkbox("##rich-text"u8, ref richText))
                    Change(() => node.SetProperty("richText", richText));
            }
        }
        var ci = 0;
        // Renderer synchronization can upgrade legacy render records into components.
        // Inspect a stable frame snapshot so that upgrade does not invalidate this enumeration.
        foreach (var component in node.Children("component").ToArray())
        {
            ImGui.PushID(ci++);
            var type = (string?)component.Property("type") ?? "Component";
            if (type is "Engine.Transform" or "Engine.RectTransform")
            {
                ImGui.PopID();
                continue;
            }
            var enabledField = component.Children().FirstOrDefault(f => (string?)f.Property("name") == "m_Enabled");
            bool Enabled() => bool.TryParse(enabledField?.Value, out var value) ? value : (bool?)component.Property("enabled") ?? true;
            void SetEnabled(bool value) => Change(() => { component.SetProperty("enabled", value); if (enabledField != null) enabledField.Value = value.ToString().ToLowerInvariant(); });
            if (ComponentHeaderFor(type, component, Enabled, SetEnabled))
            {
                SynchronizeAuthoredFields(component);
                if (NavigationDebug.IsVolume(component))
                    NavigationVolumeInspector(component);
                if (type == "Engine.Renderer")
                    RendererTypeInspector(component);
                var fi = 0;
                var audioIs3D = type != "Engine.AudioSource" || (string?)component.Children().FirstOrDefault(n => (string?)n.Property("name") == "is3D")?.Value is not "false";
                foreach (var field in component.Children().Where(e => (e.Name == "field" || e.Name == "property") && !InternalField((string?)e.Property("name") ?? "")
                    && !(type == "Engine.AudioSource" && (string?)e.Property("name") == "falloff" && !audioIs3D)
                    && (type != "Engine.Renderer" || (string?)e.Property("name") != RendererComponent.KindField && RendererComponent.VisibleField(component, (string?)e.Property("name") ?? ""))
                    && !(type is "Engine.Canvas" or "Engine.UI.Canvas" && ((string?)e.Property("name")) is "referenceResolution" or "screenFit")
                    && !(type == "Engine.UI.Button" && ((string?)e.Property("name")) is ("background" or "buttonColor" or "hoverColor" or "pressedColor" or "disabledColor"))
                    && !(type == "Engine.UI.Button" && e.Name == "property" && (((string?)e.Property("name")) is ("label" or "content" or "text" or "fontSize" or "color" or "autoSize" or "maxSize" or "minSize" or "richText" or "alignment" or "chromatic") || BrutalForge.Runtime.Events.ClickBinding.Fields.Contains((string?)e.Property("name"))))
                    && !(type == "Engine.UI.Toggle" && (string?)e.Property("name") == "color")
                    && !(type == "Engine.UI.Text" && e.Name == "property" && ((string?)e.Property("name")) is ("fontSize" or "autoSize" or "maxSize" or "minSize"))
                    && !(type is "Engine.UI.Toggle" or "Engine.UI.Dropdown" or "Engine.UI.Slider" && (string?)e.Property("name") is "valueTarget" or "valueProperty")
                    && !((type == "Engine.UI.Image" || type == "Engine.UI.AnimatedImage") && (string?)e.Property("name") == "preserveAspect")
                    && !(type == "Engine.UI.Image" && (string?)e.Property("name") == "m_PreserveAspect")
                    && !(NavigationDebug.IsVolume(component) && NavigationDebug.Fields.Contains((string?)e.Property("name") ?? ""))
                    && InspectorShowIf.Visible(component, type, (string?)e.Property("name") ?? "")
                    && !sceneTools.Any(tool => tool.Supports(component) && tool.HidesField(component, (string?)e.Property("name") ?? ""))).ToArray())
                {
                    var name = (string?)field.Property("name") ?? "Value";
                    ImGui.PushID(fi++);
                    var key = ci + "/" + name;
                    var reference = field.Property("ref");
                    var kind = (string?)field.Property("kind") ?? (string?)field.Property("type") ?? "string";
                    if (kind.Equals("event", StringComparison.OrdinalIgnoreCase))
                        DrawComponentEvent(field, ci);
                    else if (DrawEmbeddedAsset(field, key))
                    {
                    }
                    else if (DrawComponentReference(field, key))
                    {
                    }
                    else if (DrawAuthoredMember(field, key))
                    {
                    }
                    else if (DrawComponentCollection(field, key))
                    {
                    }
                    else if (kind == "curve")
                    {
                        CurveEditor(field, key, name);
                    }
                    else if (reference != null)
                    {
                        var materialSlot = type == "Engine.Renderer" && name.StartsWith("m_Materials.Array.data[", StringComparison.Ordinal);
                        FieldLabel(materialSlot ? "Material " + name[(name.LastIndexOf('[') + 1)..].TrimEnd(']') : name, field);
                        ReferenceControl(reference.Value, s => Change(() => { reference.Value = s; if (type == "Engine.Renderer") PrefabRendering.Synchronize(node); }),
                            ReferenceAssetType(field) ?? (materialSlot ? "Engine.Material" : null));
                        if ((string?)field.Property("assetType") == BrutalForge.Runtime.StateMachines.CodeStateControllerAsset.AssetType && reference.Value.Length > 0
                            && ImGui.SmallButton("Edit Controller"u8))
                            Try(() => SelectAsset(reference.Value));
                    }
                    else if (field.HasChildren)
                    {
                        FieldLabel(name, field);
                        if (ImGui.TreeNode(U8.Get(FieldName(name))))
                        {
                            DrawXmlFields(field, key);
                            ImGui.TreePop();
                        }
                    }
                    else if (EnumField(field, name, field))
                    {
                    }
                    else if (kind.Equals("Boolean", StringComparison.OrdinalIgnoreCase) || kind == "bool")
                    {
                        FieldLabel(name, field);
                        var value = bool.TryParse(field.Value, out var b) && b;
                        if (ImGui.Checkbox("##value"u8, ref value))
                            Change(() => field.Value = value.ToString().ToLowerInvariant());
                    }
                    else if (type == "Engine.AudioSource" && name == "m_Volume" && float.TryParse(field.Value, CultureInfo.InvariantCulture, out var audioVolume))
                    {
                        FieldLabel(name, field);
                        audioVolume = Math.Clamp(float.IsFinite(audioVolume) ? audioVolume : 1, 0, 2);
                        if (ImGui.SliderFloat("##value"u8, ref audioVolume, 0, 2, "%.2fx"u8))
                            Change(() => field.Value = audioVolume.ToString("R", CultureInfo.InvariantCulture));
                    }
                    else if ((kind is "Float" or "float") && float.TryParse(field.Value, CultureInfo.InvariantCulture, out var value))
                    {
                        FieldLabel(name, field);
                        if (ImGui.DragFloat("##value"u8, ref value, .1f))
                            Change(() => field.Value = value.ToString("R", CultureInfo.InvariantCulture));
                    }
                    else if (kind is "Integer" or "int" && IsPhysicsLayerField(name))
                    {
                        FieldLabel(name, field);
                        var layer = int.TryParse(field.Value, out var parsedLayer) ? parsedLayer : 0;
                        if (PhysicsLayerCombo("##layer", ref layer, type == "Engine.Rigidbody"))
                            Change(() => field.Value = layer.ToString(CultureInfo.InvariantCulture));
                    }
                    else if (kind is "Integer" or "int")
                    {
                        FieldLabel(name, field);
                        var integer = int.TryParse(field.Value, out var n) ? n : 0;
                        if (ImGui.InputInt("##value"u8, ref integer))
                            Change(() => field.Value = integer.ToString(CultureInfo.InvariantCulture));
                    }
                    else if (NativeNumericsSerialization.IntegerVectorDimension(kind) > 0)
                        XmlIntegerVector(field, name);
                    else if (kind.ToLowerInvariant() == "color" || NativeNumericsSerialization.VectorDimension(kind) > 0)
                        XmlVector(field, name);
                    else if (type == "Engine.UI.Repeater" && name == "source")
                    {
                        Input(key, "Items list key", reference?.Value ?? field.Value, s => { if (reference != null) reference.Value = s; else field.Value = s; }, clipboardField: field);
                        if (ImGui.IsItemHovered())
                            ImGui.SetTooltip("The name of the runtime list this repeater expands. Each list item becomes one instance of this entity's child template."u8);
                    }
                    else if (type == "Engine.UI.Repeater" && name == "items")
                    {
                        Input(key, "Items list key", reference?.Value ?? field.Value, s => { if (reference != null) reference.Value = s; else field.Value = s; }, clipboardField: field);
                        if (ImGui.IsItemHovered())
                            ImGui.SetTooltip("The name of the runtime list this repeater expands. Each list item becomes one instance of this entity's child template."u8);
                    }
                    else
                        Input(key, name, reference?.Value ?? field.Value, s => { if (reference != null) reference.Value = s; else field.Value = s; }, name is "m_text" or "m_Text" or "content" or "text", field);
                    ImGui.PopID();
                }
                foreach (var tool in sceneTools.Where(tool => tool.Supports(component)))
                    tool.Inspector(component);
                if (InteractableTargetGizmos.Supported(component))
                    InteractableTargetInspector(component);
                if (type == "Engine.AcousticWorld")
                    AcousticWorldInspector(component);
                if (type == "Engine.Light")
                    LightingBakeInspector();
                if (type == "Engine.AcousticProbeVolume")
                    ProbeVolumeInspector(component);
                if (type == "Engine.Renderer")
                    PrefabRendering.Synchronize(node);
                if (type is "Engine.UI.Toggle" or "Engine.UI.Dropdown" or "Engine.UI.Slider")
                    ValueBindingInspector(component);
                if (type == "Engine.UI.Toggle")
                    ToggleColorsInspector(component);
                if (type == "Engine.UI.Button")
                {
                    ButtonStateColorsInspector(component);
                    ButtonEventsInspector(component, ci);
                    ButtonTextInspector(component, ci, node.Children("component").FirstOrDefault(c => (string?)c.Property("type") == "Engine.UI.Text"));
                }
                if (type is "Engine.Canvas" or "Engine.UI.Canvas")
                    CanvasInspector(node, component);
                if (type == "Engine.Animator")
                {
                    if (ImGui.SmallButton("Open Animator"u8))
                        Try(() => { OpenSelectedController(); BindSelectedAnimator(); });
                    ImGui.SameLine();
                    if (ImGui.SmallButton("Edit Animation"u8))
                        Try(() => { OpenSelectedAnimation(); BindSelectedAnimation(); });
                }
                if (type == "Engine.ParticleSystem" && node.Property("id") is { } particleEntityId)
                {
                    var playing = particlePreviewPlaying && particlePreviewId == particleEntityId.Value;
                    if (ImGui.SmallButton(playing ? "Stop Preview"u8 : "Play Preview"u8))
                        ToggleParticlePreview(particleEntityId.Value);
                }
                if (type == "Engine.UI.Text")
                {
                    TextSizeInspector(component);
                    OptionalComponentBoolean(component, "richText", "Rich Text");
                }
                if (type is "Engine.UI.Image" or "Engine.UI.AnimatedImage")
                    KeepAspectRatioInspector(component);
                DrawCodeStates(component);
                if (component.Children("field").FirstOrDefault(field => (string?)field.Property("name") == "initialState")?.Property("ref") is { Value.Length: > 0 } initialState
                    && ImGui.Button("Open State Machine"u8))
                    Try(() => OpenStateMachine(initialState.Value));
            }
            ImGui.PopID();
        }
        if (node.Name == "entity")
        {
            var colliderIndex = 0;
            foreach (var collider in node.Children("collider").ToArray())
            {
                ImGui.PushID(colliderIndex++);
                if (ColliderHeader(collider))
                    ColliderFields(collider);
                ImGui.PopID();
            }
        }
        InspectorContextMenu();
        ImGui.EndChild();
        ApplyComponentActions(node);
        AddComponentPicker(node);
        ImGui.End();
    }
    private void KeepAspectRatioInspector(AssetNode component)
    {
        var setting = component.Children().FirstOrDefault(field => (string?)field.Property("name") is "preserveAspect" or "m_PreserveAspect");
        var keep = bool.TryParse(setting?.Value, out var enabled) && enabled;
        FieldLabel("Keep Aspect Ratio");
        if (ImGui.Checkbox("##keep-aspect-ratio"u8, ref keep))
            Change(() =>
            {
                if (setting != null)
                    setting.Value = keep.ToString().ToLowerInvariant();
                else
                    component.Add(new AssetNode("property", new AssetProperty("name", "preserveAspect"), new AssetProperty("type", "bool"), keep.ToString().ToLowerInvariant()));
            });
    }
    private void CanvasInspector(AssetNode node, AssetNode component)
    {
        if (node.Ancestors("entity").Any(SceneObjects.Canvas))
        {
            ImGui.TextWrapped("Canvas size and screen fit are inherited from the root Canvas."u8);
            return;
        }
        AssetNode? Property(string name) => component.Children("property").FirstOrDefault(field => (string?)field.Property("name") == name);
        void Write(string name, string type, string value) => Change(() =>
        {
            var field = Property(name);
            if (field == null)
            {
                field = new AssetNode("property", new AssetProperty("name", name), new AssetProperty("type", type));
                component.Add(field);
            }
            field.Value = value;
        });
        float2 reference = RectTransform.Read(Property("referenceResolution")?.Value, new float2(1920, 1080));
        var size = new float2(reference.X, reference.Y);
        FieldLabel("Reference Resolution");
        if (ImGui.DragFloat2("##canvas-resolution"u8, ref size, 1))
            Write("referenceResolution", "vector2", RectTransform.Text(new(Math.Max(1, size.X), Math.Max(1, size.Y))));
        var fit = Property("screenFit")?.Value == "Expand" ? "Expand" : "Fit";
        FieldLabel("Screen Fit");
        if (ImGui.BeginCombo("##canvas-screen-fit"u8, U8.Get(fit == "Expand" ? "Expand to Screen" : "Fit Reference")))
        {
            if (ImGui.Selectable("Fit Reference"u8, fit == "Fit"))
                Write("screenFit", "enum", "Fit");
            if (ImGui.Selectable("Expand to Screen"u8, fit == "Expand"))
                Write("screenFit", "enum", "Expand");
            ImGui.EndCombo();
        }
        if (fit == "Expand")
            ImGui.TextWrapped("Keeps UI scale uniform and gives stretch anchors the full screen area."u8);
    }
    private void OptionalComponentBoolean(AssetNode component, string name, string label)
    {
        if (component.Children("property").Any(p => (string?)p.Property("name") == name))
            return;
        var value = false;
        FieldLabel(label);
        if (ImGui.Checkbox(U8.Get("##" + name), ref value))
            Change(() => component.Add(new AssetNode("property", new AssetProperty("name", name), new AssetProperty("type", "bool"), value.ToString().ToLowerInvariant())));
    }
    private void TextSizeInspector(AssetNode component)
    {
        AssetNode? Property(string name) => component.Children("property").FirstOrDefault(p => (string?)p.Property("name") == name);
        void Write(string name, string type, string value) => Change(() =>
        {
            var property = Property(name);
            if (property == null)
            {
                property = new AssetNode("property", new AssetProperty("name", name), new AssetProperty("type", type));
                component.Add(property);
            }
            property.Property("null")?.Remove();
            property.Value = value;
        });
        var autoSize = bool.TryParse(Property("autoSize")?.Value, out var enabled) && enabled;
        FieldLabel("Auto Size");
        if (ImGui.Checkbox("##text-auto-size"u8, ref autoSize))
            Write("autoSize", "bool", autoSize.ToString().ToLowerInvariant());
        if (autoSize)
        {
            var font = float.TryParse(Property("fontSize")?.Value, CultureInfo.InvariantCulture, out var parsedFont) && float.IsFinite(parsedFont) ? parsedFont : 40;
            var maxSizeProp = Property("maxSize");
            var hasMaxSize = maxSizeProp != null && (string?)maxSizeProp.Property("null") != "true";
            FieldLabel("Max Size");
            if (ImGui.Checkbox("##text-maxsize-use"u8, ref hasMaxSize))
                Change(() =>
                {
                    if (!hasMaxSize)
                    {
                        if (maxSizeProp == null)
                        {
                            maxSizeProp = new AssetNode("property", new AssetProperty("name", "maxSize"), new AssetProperty("type", "float"), new AssetProperty("nullable", "true"));
                            component.Add(maxSizeProp);
                        }
                        maxSizeProp.SetProperty("nullable", "true");
                        maxSizeProp.SetProperty("null", "true");
                        maxSizeProp.Value = "";
                    }
                    else
                    {
                        if (maxSizeProp == null)
                        {
                            maxSizeProp = new AssetNode("property", new AssetProperty("name", "maxSize"), new AssetProperty("type", "float"), new AssetProperty("nullable", "true"));
                            component.Add(maxSizeProp);
                        }
                        maxSizeProp.Property("null")?.Remove();
                        maxSizeProp.SetProperty("nullable", "true");
                        if (!float.TryParse(maxSizeProp.Value, CultureInfo.InvariantCulture, out var existing) || !float.IsFinite(existing))
                            maxSizeProp.Value = font.ToString("R", CultureInfo.InvariantCulture);
                    }
                });
            if (hasMaxSize && maxSizeProp != null)
            {
                var maxSize = float.TryParse(maxSizeProp.Value, CultureInfo.InvariantCulture, out var parsedMax) && float.IsFinite(parsedMax) ? parsedMax : font;
                if (ImGui.DragFloat("##text-max-size"u8, ref maxSize, .1f))
                    Change(() => { maxSizeProp.Value = maxSize.ToString("R", CultureInfo.InvariantCulture); });
            }
            var minSizeProp = Property("minSize");
            var minSize = float.TryParse(minSizeProp?.Value, CultureInfo.InvariantCulture, out var parsedMin) && float.IsFinite(parsedMin) ? parsedMin : 1;
            FieldLabel("Min Size");
            if (ImGui.DragFloat("##text-min-size"u8, ref minSize, .1f))
                Write("minSize", "float", minSize.ToString("R", CultureInfo.InvariantCulture));
        }
        else
        {
            var font = float.TryParse(Property("fontSize")?.Value, CultureInfo.InvariantCulture, out var parsedFont) && float.IsFinite(parsedFont) ? parsedFont : 40;
            FieldLabel("Font Size");
            if (ImGui.DragFloat("##text-font-size"u8, ref font, .1f))
                Write("fontSize", "float", font.ToString("R", CultureInfo.InvariantCulture));
        }
    }
    private void ButtonTextInspector(AssetNode component, int componentIndex, AssetNode? textComponent)
    {
        if (!ImGui.TreeNode("Text"u8))
            return;
        var label = component.Children().FirstOrDefault(field => (string?)field.Property("name") == "label");
        if (label != null)
            DrawXmlFields(label, componentIndex + "/label", excludedField: "color");
        else
        {
            var button = (Button)ComponentDocument.Load(typeof(Button), new AssetNode(component), allowMissingAssetReferences: true);
            var copy = button.Document;
            if (textComponent != null && !component.Children().Any(field => (string?)field.Property("name") is "text" or "content"))
                button.Label = ComponentDocument.Load<Text>(textComponent);
            button.SyncToDocument();
            var authored = new AssetNode(copy.Children().First(field => (string?)field.Property("name") == "label"));
            var attached = false;
            DrawXmlFields(authored, componentIndex + "/label", () =>
            {
                if (!attached)
                {
                    component.Add(authored);
                    attached = true;
                }
            }, excludedField: "color");
        }
        ImGui.TreePop();
    }
    private void ButtonStateColorsInspector(AssetNode component)
    {
        ButtonBackgroundInspector(component);
        Draw("Color", "buttonColor", BrutalForge.Runtime.Color.White);
        Draw("Hover Color", "hoverColor", BrutalForge.Runtime.Color.White);
        Draw("Pressed Color", "pressedColor", BrutalForge.Runtime.Color.Gray80);
        Draw("Disabled Color", "disabledColor", BrutalForge.Runtime.Color.Gray50);

        void Draw(string label, string name, BrutalForge.Runtime.Color fallback)
        {
            var current = ReadButtonColor(component, name, fallback);
            var value = new float4(current.R, current.G, current.B, current.A);
            FieldLabel(label);
            if (!ImGui.ColorEdit4(U8.Get("##button-" + name), ref value, ImGuiColorEditFlags.AlphaBar | ImGuiColorEditFlags.AlphaPreviewHalf))
                return;
            Change(() => WriteButtonColor(component, name, new BrutalForge.Runtime.Color(value.X, value.Y, value.Z, value.W)));
        }
    }
    private void ToggleColorsInspector(AssetNode component)
    {
        var current = ReadToggleColor(component);
        var value = new float4(current.R, current.G, current.B, current.A);
        FieldLabel("Color");
        if (ImGui.ColorEdit4("##toggle-color"u8, ref value, ImGuiColorEditFlags.AlphaBar | ImGuiColorEditFlags.AlphaPreviewHalf))
            Change(() => WriteToggleColor(component, new BrutalForge.Runtime.Color(value.X, value.Y, value.Z, value.W)));
    }
    private static BrutalForge.Runtime.Color ReadToggleColor(AssetNode component)
        => component.Children().FirstOrDefault(field => (string?)field.Property("name") == "color") is { } field
            ? BrutalForge.Runtime.Color.Parse(field.Value) : BrutalForge.Runtime.Color.White;
    private static void WriteToggleColor(AssetNode component, BrutalForge.Runtime.Color color)
    {
        const string name = "color";
        var field = component.Children().FirstOrDefault(candidate => (string?)candidate.Property("name") == name);
        if (field == null)
        {
            component.Add(new AssetNode("property", new AssetProperty("name", name), new AssetProperty("type", "color"), color.ToString()));
            return;
        }
        field.SetProperty(field.Name == "field" ? "kind" : "type", field.Name == "field" ? "Color" : "color");
        field.Value = color.ToString();
    }
    private void ButtonBackgroundInspector(AssetNode component)
    {
        var field = component.Children().FirstOrDefault(candidate => (string?)candidate.Property("name") == "background");
        var reference = (string?)field?.Property("ref") ?? field?.Value ?? "";
        FieldLabel("Background");
        ReferenceControl(reference, value => Change(() => WriteButtonBackground(component, value)), "Engine.Sprite");
    }
    private static BrutalForge.Runtime.Color ReadButtonColor(AssetNode component, string name, BrutalForge.Runtime.Color fallback)
        => component.Children().FirstOrDefault(field => (string?)field.Property("name") == name) is { } field
            ? BrutalForge.Runtime.Color.Parse(field.Value) : fallback;
    private static void WriteButtonColor(AssetNode component, string name, BrutalForge.Runtime.Color color)
    {
        var field = component.Children().FirstOrDefault(candidate => (string?)candidate.Property("name") == name);
        if (field == null)
        {
            component.Add(new AssetNode("property", new AssetProperty("name", name), new AssetProperty("type", "color"), color.ToString()));
            return;
        }
        field.SetProperty(field.Name == "field" ? "kind" : "type", field.Name == "field" ? "Color" : "color");
        field.Value = color.ToString();
    }
    private static string ReadButtonBackground(AssetNode component)
        => component.Children().FirstOrDefault(field => (string?)field.Property("name") == "background") is { } field
            ? (string?)field.Property("ref") ?? field.Value : "";
    private static void WriteButtonBackground(AssetNode component, string id)
    {
        var field = component.Children().FirstOrDefault(candidate => (string?)candidate.Property("name") == "background");
        if (field == null)
        {
            field = new AssetNode("property", new AssetProperty("name", "background"));
            component.Add(field);
        }
        field.Value = "";
        field.SetProperty("type", "ObjectReference");
        field.SetProperty("assetType", "Engine.Sprite");
        field.SetProperty("ref", id);
    }
    private bool ColliderHeader(AssetNode collider)
    {
        var type = (string?)collider.Property("type") ?? "Collider";
        var key = "Collider/" + type;
        var origin = ImGui.GetCursorScreenPos();
        var width = ImGui.GetContentRegionAvail().X;
        ImGui.SetNextItemOpen(preferences.ComponentFoldouts.GetValueOrDefault(key, true), ImGuiCond.Always);
        var open = ImGui.CollapsingHeader(U8.Get("##collider-header-" + type), ImGuiTreeNodeFlags.AllowOverlap);
        var removed = false;
        if (ImGui.BeginPopupContextItem("##collider-menu"u8, ImGuiPopupFlags.MouseButtonRight))
        {
            ComponentClipboardMenu(key, collider);
            InspectorFoldoutMenu();
            ImGui.Separator();
            if (ImGui.MenuItem("Remove Collider"u8))
            {
                ChangeCollider(collider, () => collider.Remove());
                removed = true;
            }
            ImGui.EndPopup();
        }
        if (!inspectorFoldoutsChanged)
            preferences.ComponentFoldouts[key] = open;
        var end = ImGui.GetCursorScreenPos();
        ImGui.SetCursorScreenPos(origin + new float2(UiPixels(23), UiPixels(1)));
        var enabled = (bool?)collider.Property("enabled") ?? true;
        if (ImGui.Checkbox("##collider-enabled"u8, ref enabled))
            ChangeCollider(collider, () => collider.SetProperty("enabled", enabled));
        var draw = ImGui.GetWindowDrawList();
        draw.PushClipRect(origin, origin + new float2(width, ImGui.GetFrameHeight()), true);
        draw.AddText(origin + new float2(UiPixels(28) + ImGui.GetFrameHeight(), ImGui.GetStyle().FramePadding.Y), userPreferences.Theme == "Light" ? new ImColor8(30, 33, 38) : new ImColor8(230, 232, 237), U8.Get(ComponentName("Engine." + type))[..^1]);
        draw.PopClipRect();
        ImGui.SetCursorScreenPos(end);
        ImGui.Dummy(new float2(0, 0));
        return open && !removed;
    }
    private void ColliderFields(AssetNode collider)
    {
        var type = (string?)collider.Property("type") ?? "";
        if (ColliderGizmos.Supported(collider))
        {
            var active = ActiveColliderGizmo(collider.AncestorsAndSelf("entity").FirstOrDefault()) == collider;
            if (ImGui.Button(active ? "Editing Collider"u8 : "Edit Collider"u8))
                ActivateColliderGizmo(collider);
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("Show collider center and size handles in the Scene view. Uses the Rect tool (T). Hold Shift for fine control."u8);
        }
        if (ColliderGizmos.Supported(collider) || type == "MeshCollider")
        {
            if (ImGui.Button("Fit to Renderer"u8))
                Try(() =>
                {
                    var success = false;
                    ChangeCollider(collider, () =>
                    {
                        success = ColliderRendererFit.Fit(collider, id => BrutalForge.Runtime.Assets.GameMesh.Load(document.Scene.Materials!.Catalog.PathFor(id)));
                    });
                    if (!success) throw new InvalidOperationException("No compatible renderer found. Select a collider on the mesh or a parent of its renderers.");
                });
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("Fit to this object's renderers and child renderers. Mesh colliders use a renderer on the same object."u8);
        }
        if (type is "BoxCollider" or "SphereCollider" or "CapsuleCollider")
            ColliderVector(collider, "center", float3.Zero);
        if (type == "BoxCollider")
            ColliderVector(collider, "size", float3.One);
        if (type is "SphereCollider" or "CapsuleCollider")
        {
            ColliderFloat(collider, "radius", .5f);
            if (type == "CapsuleCollider")
            {
                ColliderFloat(collider, "height", 2);
                FieldLabel("Direction");
                var axis = (int?)collider.Property("axis") ?? 1;
                var names = new[] { "X", "Y", "Z" };
                if (ImGui.BeginCombo("##collider-axis"u8, U8.Get(axis is >= 0 and <= 2 ? names[axis] : "Y")))
                {
                    for (var i = 0; i < names.Length; i++)
                    if (ImGui.Selectable(U8.Get(names[i]), axis == i))
                        ChangeCollider(collider, () => collider.SetProperty("axis", i));
                    ImGui.EndCombo();
                }
            }
        }
        if (type == "MeshCollider")
        {
            FieldLabel("Mesh");
            ReferenceControl((string?)collider.Property("mesh") ?? "", value => ChangeCollider(collider, () => collider.SetProperty("mesh", value)), "Engine.Mesh");
            var shape = BrutalForge.Runtime.Physics.CollisionHulls.ShapeOf((string?)collider.Property("shape"), (bool?)collider.Property("convex"));
            FieldLabel("Shape");
            if (ImGui.BeginCombo("##collider-shape"u8, U8.Get(shape.ToString())))
            {
                foreach (var option in Enum.GetValues<BrutalForge.Runtime.Physics.MeshColliderShape>())
                    if (ImGui.Selectable(U8.Get(option.ToString()), option == shape))
                        ChangeCollider(collider, () =>
                        {
                            collider.SetProperty("shape", option.ToString());
                            collider.SetProperty("convex", option == BrutalForge.Runtime.Physics.MeshColliderShape.Convex);
                        });
                ImGui.EndCombo();
            }
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("Mesh: exact triangles. Convex: one hull (MIConvexHull). Concave: several hulls that follow the shape (CoACD)."u8);
            if (shape == BrutalForge.Runtime.Physics.MeshColliderShape.Concave)
            {
                var concavity = (float?)collider.Property("concavity") ?? .05f;
                FieldLabel("Concavity");
                if (ImGui.SliderFloat("##collider-concavity"u8, ref concavity, .01f, 1, flags: ImGuiSliderFlags.AlwaysClamp))
                    ChangeCollider(collider, () => collider.SetProperty("concavity", concavity.ToString("R", CultureInfo.InvariantCulture)));
                if (ImGui.IsItemHovered())
                    ImGui.SetTooltip("Lower follows dents closely with more hulls; higher merges into fewer, looser hulls."u8);
            }
        }
        {
            // Per-collider physics layer; colliders without one inherit their object's (Unity) layer.
            var layer = (int?)collider.Property("layer") ?? (int?)collider.Parent?.Property("layer") ?? 0;
            FieldLabel("Layer");
            if (PhysicsLayerCombo("##collider-layer", ref layer))
                ChangeCollider(collider, () => collider.SetProperty("layer", layer));
        }
        var trigger = (bool?)collider.Property("trigger") ?? false;
        FieldLabel("Is Trigger");
        if (ImGui.Checkbox("##collider-trigger"u8, ref trigger))
            ChangeCollider(collider, () => collider.SetProperty("trigger", trigger));
    }
    private void ColliderVector(AssetNode collider, string name, float3 fallback)
    {
        float3 value = SceneDocument.Vector((string?)collider.Property(name), fallback);
        var edit = new float3(value.X, value.Y, value.Z);
        FieldLabel(FieldName(name));
        if (ImGui.DragFloat3(U8.Get("##collider-" + name), ref edit, .05f))
            ChangeCollider(collider, () => collider.SetProperty(name, SceneDocument.Text(name == "size" ? new(Math.Max(0, edit.X), Math.Max(0, edit.Y), Math.Max(0, edit.Z)) : new(edit.X, edit.Y, edit.Z))));
    }
    private void ColliderFloat(AssetNode collider, string name, float fallback)
    {
        var value = (float?)collider.Property(name) ?? fallback;
        FieldLabel(FieldName(name));
        if (ImGui.DragFloat(U8.Get("##collider-" + name), ref value, .05f, 0, float.MaxValue, flags: ImGuiSliderFlags.AlwaysClamp))
            ChangeCollider(collider, () => collider.SetProperty(name, value.ToString("R", CultureInfo.InvariantCulture)));
    }
    private static bool IsVisibleRendererField(string name) => name is "m_CastShadows" or "m_ReceiveShadows" || name.StartsWith("m_Materials.Array.data[", StringComparison.Ordinal);
    private void DrawXmlFields(AssetNode parent, string key, Action? edited = null, string? excludedField = null)
    {
        var index = 0;
        foreach (var child in parent.Children())
        {
            var name = (string?)child.Property("name") ?? child.Name;
            if (InternalField(name) || name == excludedField)
                continue;
            ImGui.PushID(index++);
            if ((string?)child.Property("nullable") == "true")
            {
                FieldLabel(name, child, edited);
                var hasValue = (string?)child.Property("null") != "true";
                if (ImGui.Checkbox("Use Value##nullable"u8, ref hasValue))
                    Change(() =>
                    {
                        child.SetProperty("null", hasValue ? null : "true");
                        if (hasValue && child.Value.Length == 0)
                            child.Value = "0";
                        edited?.Invoke();
                    });
                if (!hasValue)
                {
                    ImGui.PopID();
                    continue;
                }
            }
            if (DrawEmbeddedAsset(child, key + "/" + index, edited))
            {
            }
            else if (DrawComponentReference(child, key + "/" + index, edited))
            {
            }
            else if (DrawSerializedCollection(child, key + "/" + index, edited))
            {
            }
            else if (((string?)child.Property("kind") ?? (string?)child.Property("type")) == "curve")
            {
                CurveEditor(child, key + "/" + index, name);
            }
            else if (child.Property("ref") is { } reference)
            {
                FieldLabel(name, child, edited);
                ReferenceControl(reference.Value, s => Change(() => { reference.Value = s; edited?.Invoke(); }), ReferenceAssetType(child));
            }
            else if (child.HasChildren)
            {
                FieldLabel(name, child, edited);
                if (ImGui.TreeNode(U8.Get(FieldName(name))))
                {
                    DrawXmlFields(child, key + "/" + index, edited);
                    ImGui.TreePop();
                }
            }
            else if (InspectorEnums.IsEnum(child))
            {
                FieldLabel(name, child, edited);
                if (DrawEnumCombo(child, child.Value, out var value))
                    Change(() => { child.Value = value; edited?.Invoke(); });
            }
            else if (((string?)child.Property("kind") ?? (string?)child.Property("type")) is { } childKind && NativeNumericsSerialization.IntegerVectorDimension(childKind) > 0)
                XmlIntegerVector(child, name, edited);
            else if (((string?)child.Property("kind") ?? (string?)child.Property("type")) is { } floatKind && (floatKind.Equals("color", StringComparison.OrdinalIgnoreCase) || NativeNumericsSerialization.VectorDimension(floatKind) > 0))
                XmlVector(child, name, edited);
            else if (((string?)child.Property("kind") ?? (string?)child.Property("type")) is "bool" or "Boolean")
            {
                FieldLabel(name, child, edited);
                var value = bool.TryParse(child.Value, out var parsed) && parsed;
                if (ImGui.Checkbox("##value"u8, ref value))
                    Change(() => { child.Value = value ? "true" : "false"; edited?.Invoke(); });
            }
            else if (((string?)child.Property("kind") ?? (string?)child.Property("type")) is "float" or "Float")
            {
                FieldLabel(name, child, edited);
                var value = float.TryParse(child.Value, CultureInfo.InvariantCulture, out var parsed) ? parsed : 0;
                if (ImGui.DragFloat("##value"u8, ref value, .1f))
                    Change(() => { child.Value = value.ToString("R", CultureInfo.InvariantCulture); edited?.Invoke(); });
            }
            else
                Input(key + "/" + index, name, child.Value, s => { child.Value = s; edited?.Invoke(); }, name is "content" or "text", child);
            ImGui.PopID();
        }
        foreach (var attribute in parent.Properties().Where(a => a.Name is not ("name" or "kind" or "type" or "id" or "ref" or "options" or "memberType" or "authoring" or "null" or "nullable" or "assetType" or "componentType" or "embeddedType" or "embeddedAssetType")))
            Input(key + "/@" + attribute.Name, attribute.Name, attribute.Value, s => attribute.Value = s);
    }
    private void XmlVector(AssetNode field, string name, Action? edited = null)
    {
        var parts = field.Value.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length is < 2 or > 4 || parts.Any(p => !float.TryParse(p, CultureInfo.InvariantCulture, out _)))
        {
            Input("vector/" + name, name, field.Value, s => field.Value = s);
            return;
        }
        var numbers = parts.Select(p => float.Parse(p, CultureInfo.InvariantCulture)).ToArray();
        FieldLabel(name, field, edited);
        string? text = null;
        var color = ((string?)field.Property("kind") ?? (string?)field.Property("type"))?.Equals("color", StringComparison.OrdinalIgnoreCase) == true
            || name.Contains("color", StringComparison.OrdinalIgnoreCase);
        if (color && numbers.Length == 4)
        {
            var value = new float4(numbers[0], numbers[1], numbers[2], numbers[3]);
            if (ImGui.ColorEdit4("##value"u8, ref value, ImGuiColorEditFlags.AlphaBar | ImGuiColorEditFlags.AlphaPreviewHalf))
                text = FormattableString.Invariant($"{value.X:R} {value.Y:R} {value.Z:R} {value.W:R}");
        }
        else if (color && numbers.Length == 3)
        {
            var value = new float3(numbers[0], numbers[1], numbers[2]);
            if (ImGui.ColorEdit3("##value"u8, ref value))
                text = FormattableString.Invariant($"{value.X:R} {value.Y:R} {value.Z:R}");
        }
        else if (numbers.Length == 2)
        {
            var value = new float2(numbers[0], numbers[1]);
            if (ImGui.DragFloat2("##value"u8, ref value, .05f))
                text = FormattableString.Invariant($"{value.X:R} {value.Y:R}");
        }
        else if (numbers.Length == 3)
        {
            var value = new float3(numbers[0], numbers[1], numbers[2]);
            if (ImGui.DragFloat3("##value"u8, ref value, .05f))
                text = FormattableString.Invariant($"{value.X:R} {value.Y:R} {value.Z:R}");
        }
        else
        {
            var value = new float4(numbers[0], numbers[1], numbers[2], numbers[3]);
            if (ImGui.DragFloat4("##value"u8, ref value, .05f))
                text = FormattableString.Invariant($"{value.X:R} {value.Y:R} {value.Z:R} {value.W:R}");
        }
        if (text != null)
            Change(() => { field.Value = text; edited?.Invoke(); });
    }
    private void XmlIntegerVector(AssetNode field, string name, Action? edited = null)
    {
        var dimensions = NativeNumericsSerialization.IntegerVectorDimension((string?)field.Property("kind") ?? (string?)field.Property("type") ?? "");
        var parts = field.Value.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (dimensions == 0 || parts.Length != dimensions || parts.Any(part => !int.TryParse(part, NumberStyles.Integer, CultureInfo.InvariantCulture, out _)))
        {
            Input("vector/" + name, name, field.Value, s => field.Value = s);
            return;
        }
        var numbers = parts.Select(part => int.Parse(part, CultureInfo.InvariantCulture)).ToArray();
        FieldLabel(name, field, edited);
        string? text = null;
        if (dimensions == 2)
        {
            var value = new int2(numbers[0], numbers[1]);
            if (ImGui.InputInt2("##value"u8, ref value))
                text = FormattableString.Invariant($"{value.X} {value.Y}");
        }
        else if (dimensions == 3)
        {
            var value = new int3(numbers[0], numbers[1], numbers[2]);
            if (ImGui.InputInt3("##value"u8, ref value))
                text = FormattableString.Invariant($"{value.X} {value.Y} {value.Z}");
        }
        else
        {
            var value = new int4(numbers[0], numbers[1], numbers[2], numbers[3]);
            if (ImGui.InputInt4("##value"u8, ref value))
                text = FormattableString.Invariant($"{value.X} {value.Y} {value.Z} {value.W}");
        }
        if (text != null)
            Change(() => { field.Value = text; edited?.Invoke(); });
    }
    private readonly Dictionary<string, (string Serialized, float3 Euler)> rotations = [];
    private void Rotation(AssetNode transform, AssetNode entity)
    {
        var id = (string)entity.Property("id")!;
        var serialized = (string?)AnimationInspectorTransform(transform).Property("rotation") ?? "0 0 0 1";
        if (!rotations.TryGetValue(id, out var state) || state.Serialized != serialized)
        {
            var v = serialized.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(s => float.Parse(s, CultureInfo.InvariantCulture)).ToArray();
            floatQuat q = floatQuat.Normalize(new(v[0], v[1], v[2], v[3]));
            var pitch = MathF.Asin(Math.Clamp(2 * (q.W * q.X - q.Y * q.Z), -1, 1));
            var yaw = MathF.Atan2(2 * (q.W * q.Y + q.X * q.Z), 1 - 2 * (q.X * q.X + q.Y * q.Y));
            var roll = MathF.Atan2(2 * (q.W * q.Z + q.X * q.Y), 1 - 2 * (q.X * q.X + q.Z * q.Z));
            state = (serialized, new float3(pitch, yaw, roll) * 180 / MathF.PI);
            rotations[id] = state;
        }
        var value = new float3(state.Euler.X, state.Euler.Y, state.Euler.Z);
        var clipboardField = InspectorFieldCopy.ValueField("rotation", "float3", InspectorFieldCopy.Format(state.Euler));
        void WriteRotation(float3 euler)
        {
            Change(() =>
            {
                floatQuat q = floatQuat.CreateFromYawPitchRoll(euler.Y * MathF.PI / 180, euler.X * MathF.PI / 180, euler.Z * MathF.PI / 180);
                var text = FormattableString.Invariant($"{q.X:R} {q.Y:R} {q.Z:R} {q.W:R}");
                transform.SetProperty("rotation", text);
                rotations[id] = (text, euler);
                Rebuild(entity);
            });
            PreviewAuthoredTransform(entity);
        }
        FieldLabel("Rotation", clipboardField, paste: copy => Try(() => WriteRotation(InspectorFieldCopy.ReadVector3(copy.Data.Value))));
        if (ImGui.DragFloat3("##rotation"u8, ref value, .5f))
            WriteRotation(value);
    }
    private void TransformVector(AssetNode t, string name, float3 fallback)
    {
        float3 v = SceneDocument.Vector((string?)AnimationInspectorTransform(t).Property(name), fallback);
        var value = new float3(v.X, v.Y, v.Z);
        void Write(float3 vector)
        {
            Change(() => { t.SetProperty(name, SceneDocument.Text(vector)); Rebuild(t.Parent!); });
            PreviewAuthoredTransform(t.Parent!);
        }
        FieldLabel(name, InspectorFieldCopy.ValueField(name, "float3", InspectorFieldCopy.Format(v)),
            paste: copy => Try(() => Write(InspectorFieldCopy.ReadVector3(copy.Data.Value))));
        if (ImGui.DragFloat3(U8.Get("##" + name), ref value, .05f))
            Write(new(value.X, value.Y, value.Z));
    }
    private static void Rebuild(AssetNode entity)
    {
        // Gather before writing: every XML change invalidates the world cache.
        // Baked "world" attributes are source space (mirrored on Z), as SceneRuntimeState.NativeWorld and the scene loaders
        // read them; a native transform's locals are render space, so mirror its world before baking it. Baking it
        // unmirrored put a moved native object's colliders on the far side of Z = 0 from its visuals.
        var reflection = float4x4.CreateScale(1, 1, -1);
        var transforms = entity.DescendantsAndSelf("entity").Select(node => (Node: node,
            World: (bool?)node.Child("transform")?.Property("native") == true ? reflection * SceneDocument.World(node) * reflection : SceneDocument.World(node),
            Active: node.AncestorsAndSelf("entity").All(e => (bool?)e.Property("active") != false))).ToArray();
        foreach (var (node, matrix, active) in transforms)
        {
            var t = node.Child("transform");
            var values = new[] { matrix.M11, matrix.M12, matrix.M13, matrix.M14, matrix.M21, matrix.M22, matrix.M23, matrix.M24, matrix.M31, matrix.M32, matrix.M33, matrix.M34, matrix.M41, matrix.M42, matrix.M43, matrix.M44 };
            var text = string.Join(' ', values.Select(v => v.ToString("R", CultureInfo.InvariantCulture)));
            if (t?.Property("world") != null)
                t.SetProperty("world", text);
            foreach (var geometry in node.Children().Where(e => e.Name is var n && (n == "render" || n == "collider" || n == "spriteRender")))
                geometry.SetProperty("world", text);
            node.SetProperty("activeInHierarchy", active);
        }
    }
    private static readonly (string Attribute, string Field)[] rectFields = [("anchorMin", "m_AnchorMin"), ("anchorMax", "m_AnchorMax"), ("pivot", "m_Pivot"), ("position", "m_AnchoredPosition"), ("sizeDelta", "m_SizeDelta")];
    private AssetNode? RectData(AssetNode node)
    {
        if (node.Name == "rect")
            return node;
        if (node.Child("rect-transform") is { } native)
            return native;
        var component = node.Children("component").FirstOrDefault(c => (string?)c.Property("type") == "Engine.RectTransform");
        if (component == null)
            return null;
        var proxy = new AssetNode("rect-transform");
        foreach (var (attribute, field) in rectFields)
            proxy.SetProperty(attribute, component.Children("field").FirstOrDefault(f => (string?)f.Property("name") == field)?.Value ?? (attribute == "pivot" ? ".5 .5" : "0 0"));
        return proxy;
    }
    private bool TopLeft => false;
    private Rect ParentRect(AssetNode node)
    {
        var parentId = (string?)node.Property("parent");
        var parent = node.Name == "rect" && !string.IsNullOrEmpty(parentId) ? document.Scene.Root.Children("rect").FirstOrDefault(e => (string?)e.Property("id") == parentId) : node.Ancestors("entity").FirstOrDefault(e => RectData(e) != null);
        if (parent == null || RectData(parent) == null)
            return new(float2.Zero, new(1920, 1080));
        return node.Name == "rect" ? RectTransform.From(RectData(parent)!, TopLeft).Resolve(ParentRect(parent)) : SceneObjects.ResolveRect(parent);
    }
    private void WriteRect(AssetNode node, RectTransform rect)
    {
        if (node.Name == "rect")
        {
            rect.Write(node, TopLeft);
            return;
        }
        if (node.Child("rect-transform") is { } native)
        {
            rect.Write(native);
            return;
        }
        var component = node.Children("component").First(c => (string?)c.Property("type") == "Engine.RectTransform");
        var proxy = new AssetNode("rect-transform");
        rect.Write(proxy);
        foreach (var (attribute, field) in rectFields)
        {
            var target = component.Children("field").FirstOrDefault(f => (string?)f.Property("name") == field);
            if (target != null)
                target.Value = (string)proxy.Property(attribute)!;
        }
    }
    private void RectInspector(AssetNode node, AssetNode data)
    {
        if (!ComponentHeaderFor("Engine.RectTransform", data))
            return;
        var rect = RectTransform.From(data, TopLeft);
        var parent = ParentRect(node);
        var resolved = node.Name == "rect" ? rect.Resolve(parent) : SceneObjects.ResolveRect(node);
        var widthControlled = UiLayoutSystem.ControlsChildAxis(node, true);
        var heightControlled = UiLayoutSystem.ControlsChildAxis(node, false);
        if (ImGui.Button("Anchor Presets"u8))
            ImGui.OpenPopup("Anchor Presets"u8);
        ImGui.SameLine();
        ImGui.BeginDisabled(parent.Size.X <= 0 || parent.Size.Y <= 0 || resolved.Size.X < 0 || resolved.Size.Y < 0);
        if (ImGui.Button("Anchors to Rect"u8))
            Try(() => Change(() => { rect.FitAnchorsToRect(parent); WriteRect(node, rect); }));
        ImGui.EndDisabled();
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            ImGui.SetTooltip("Fit anchors to the rect's current borders, preserving its position and size."u8);
        if (ImGui.BeginPopup("Anchor Presets"u8))
        {
            ImGui.Text("Shift: set pivot   Alt: set position"u8);
            var axes = new[] { (0f, 0f), (.5f, .5f), (1f, 1f), (0f, 1f) };
            for (var row = 0; row < 4; row++)
            {
                for (var col = 0; col < 4; col++)
                {
                    var (x0, x1) = axes[col];
                    var (y0, y1) = row == 3 ? axes[3] : axes[2 - row];
                    ImGui.PushID(row * 4 + col);
                    var start = ImGui.GetCursorScreenPos();
                    var clicked = ImGui.Button("##preset"u8, new float2(46, 46));
                    var draw = ImGui.GetWindowDrawList();
                    float2 presetMin = new float2(x0, y0);
                    float2 presetMax = new float2(x1, y1);
                    var selected = presetMin == rect.AnchorMin && presetMax == rect.AnchorMax;
                    draw.AddRect(start + new float2(8), start + new float2(38), new ImColor8(150, 155, 165));
                    var anchorColor = selected ? new ImColor8(255, 220, 130) : new ImColor8(255, 190, 70);
                    var left = start.X + 8 + 30 * x0;
                    var right = start.X + 8 + 30 * x1;
                    var top = start.Y + 8 + 30 * (1 - y1);
                    var bottom = start.Y + 8 + 30 * (1 - y0);
                    if (x0 == x1 && y0 == y1)
                        draw.AddCircleFilled(new float2(left, top), 3, anchorColor);
                    else if (x0 == x1 || y0 == y1)
                    {
                        var a = new float2(left, top);
                        var b = new float2(right, bottom);
                        draw.AddLine(a, b, anchorColor, 3);
                        draw.AddCircleFilled(a, 3, anchorColor);
                        draw.AddCircleFilled(b, 3, anchorColor);
                    }
                    else
                    {
                        draw.AddRect(new float2(left, top), new float2(right, bottom), anchorColor, 0, ImDrawFlags.None, 2);
                        draw.AddCircleFilled(new float2(left, top), 3, anchorColor);
                        draw.AddCircleFilled(new float2(right, bottom), 3, anchorColor);
                    }
                    if (clicked)
                    {
                        Change(() => { rect.Preset(presetMin, presetMax, parent, ImGui.GetIO().KeyShift, ImGui.GetIO().KeyAlt); WriteRect(node, rect); });
                        ImGui.CloseCurrentPopup();
                    }
                    ImGui.PopID();
                    if (col < 3)
                        ImGui.SameLine();
                }
            }
            ImGui.EndPopup();
        }
        ImGui.Checkbox("Raw Edit"u8, ref rawEdit);
        void SetAnchorMin(float2 value) => Change(() => { value = float2.Clamp(value, float2.Zero, rect.AnchorMax); rect.SetAnchors(value, rect.AnchorMax, parent, !rawEdit); WriteRect(node, rect); });
        void SetAnchorMax(float2 value) => Change(() => { value = float2.Clamp(value, rect.AnchorMin, float2.One); rect.SetAnchors(rect.AnchorMin, value, parent, !rawEdit); WriteRect(node, rect); });
        void SetPivot(float2 value) => Change(() => { rect.SetPivot(value, parent, !rawEdit); WriteRect(node, rect); });
        bool Pair(string label, float2 value, out float2 result, Action<float2> write, float speed = .01f)
        {
            FieldLabel(label, InspectorFieldCopy.ValueField(label, "float2", InspectorFieldCopy.Format(value)),
                paste: copy => Try(() => write(InspectorFieldCopy.ReadVector2(copy.Data.Value))));
            var v = new float2(value.X, value.Y);
            ImGui.PushID(U8.Get(label));
            var changed = ImGui.DragFloat2("##value"u8, ref v, speed);
            ImGui.PopID();
            result = new(v.X, v.Y);
            return changed;
        }
        if (Pair("Anchor Min", rect.AnchorMin, out float2 min, SetAnchorMin))
            Try(() => SetAnchorMin(min));
        if (Pair("Anchor Max", rect.AnchorMax, out float2 max, SetAnchorMax))
            Try(() => SetAnchorMax(max));
        if (Pair("Pivot", rect.Pivot, out float2 pivot, SetPivot))
            SetPivot(pivot);
        if (rect.AnchorMin.X == rect.AnchorMax.X)
        {
            Float("Pos X", rect.Position.X, v => rect.Position.X = v);
            LayoutFloat("Width", rect.SizeDelta.X, v => rect.SizeDelta.X = v, widthControlled);
        }
        else
        {
            LayoutFloat("Left", rect.OffsetMin.X, v => rect.OffsetMin = new(v, rect.OffsetMin.Y), widthControlled);
            LayoutFloat("Right", -rect.OffsetMax.X, v => rect.OffsetMax = new(-v, rect.OffsetMax.Y), widthControlled);
        }
        if (rect.AnchorMin.Y == rect.AnchorMax.Y)
        {
            Float("Pos Y", rect.Position.Y, v => rect.Position.Y = v);
            LayoutFloat("Height", rect.SizeDelta.Y, v => rect.SizeDelta.Y = v, heightControlled);
        }
        else
        {
            LayoutFloat("Top", -rect.OffsetMax.Y, v => rect.OffsetMax = new(rect.OffsetMax.X, -v), heightControlled);
            LayoutFloat("Bottom", rect.OffsetMin.Y, v => rect.OffsetMin = new(rect.OffsetMin.X, v), heightControlled);
        }
        ImGui.Text(U8.Get($"Resolved {resolved.Size.X:0.#} x {resolved.Size.Y:0.#}"));
        if (node.Child("rect-transform") == null && node.Child("transform") is { } transform)
        {
            Rotation(transform, node);
            TransformVector(transform, "scale", float3.One);
        }
        else
        {
            Vector("Rotation", rect.Rotation, v => rect.Rotation = v, .5f);
            Vector("Scale", rect.Scale, v => rect.Scale = v, .01f);
        }
        void Vector(string label, float3 value, Action<float3> write, float speed)
        {
            FieldLabel(label, InspectorFieldCopy.ValueField(label, "float3", InspectorFieldCopy.Format(value)),
                paste: copy => Try(() =>
                {
                    var pasted = InspectorFieldCopy.ReadVector3(copy.Data.Value);
                    Change(() => { write(pasted); WriteRect(node, rect); });
                }));
            ImGui.PushID(U8.Get(label));
            var v = new float3(value.X, value.Y, value.Z);
            if (ImGui.DragFloat3("##value"u8, ref v, speed))
                Change(() => { write(new(v.X, v.Y, v.Z)); WriteRect(node, rect); });
            ImGui.PopID();
        }
        void Float(string label, float value, Action<float> write, bool clipboardEnabled = true)
        {
            var clipboardField = clipboardEnabled ? InspectorFieldCopy.ValueField(label, "float", InspectorFieldCopy.Format(value)) : null;
            Action<InspectorFieldCopy>? paste = clipboardField == null ? null : copy => Try(() =>
            {
                var pasted = InspectorFieldCopy.ReadFloat(copy.Data.Value);
                Change(() => { write(pasted); WriteRect(node, rect); });
            });
            FieldLabel(label, clipboardField, paste: paste);
            ImGui.PushID(U8.Get(label));
            if (ImGui.DragFloat("##value"u8, ref value, 1))
                Change(() => { write(value); WriteRect(node, rect); });
            ImGui.PopID();
        }
        void LayoutFloat(string label, float value, Action<float> write, bool controlled)
        {
            if (controlled)
                ImGui.BeginDisabled();
            Float(label, value, write, !controlled);
            if (controlled)
            {
                if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                    ImGui.SetTooltip("Controlled by the parent layout group."u8);
                ImGui.EndDisabled();
            }
        }
    }
}
