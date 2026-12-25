using Brutal.Numerics;
using BrutalForge.Runtime;
using System.Runtime.InteropServices;
using BrutalForge.Runtime.Documents;
using Brutal.ImGuiApi;
using BrutalForge.Runtime.Player;
using BrutalForge.Runtime.Scenes;
using BrutalForge.Runtime.Text;
using BrutalForge.Editor.Contracts;

namespace BrutalForge.Editor;

// Preserve the editor API while sharing the native bridge with runtime authoring.
public static class SceneGizmo
{
    public static void Initialize() => TransformGizmo.Initialize();
    public static void Begin() => TransformGizmo.Begin();
    public static void bf_gizmo_begin() => TransformGizmo.bf_gizmo_begin();
    public static bool bf_gizmo_using() => TransformGizmo.bf_gizmo_using();
    public static bool bf_gizmo_over() => TransformGizmo.bf_gizmo_over();
    public static bool bf_gizmo_view_using() => TransformGizmo.bf_gizmo_view_using();
    public static void DrawView(ref float4x4 view, float4x4 projection, float distance, float2 origin, float size)
        => TransformGizmo.DrawView(ref view, projection, distance, origin, size);
    public static bool Draw(float2 origin, float2 size, float4x4 view, float4x4 projection, ref float4x4 model, int operation, bool local, bool snap, float snapStep)
        => TransformGizmo.Draw(origin, size, view, projection, ref model, operation, local, snap, snapStep);
    public static bool DrawBounds(float2 origin, float2 size, float4x4 view, float4x4 projection, ref float4x4 model, float3 min, float3 max, bool snap, float3 snapStep, uint color = 0x00AAAAAA)
        => TransformGizmo.DrawBounds(origin, size, view, projection, ref model, min, max, snap, snapStep, color);
}

public sealed partial class EditorApp
{
    private int transformTool = 7;
    private bool localGizmo = true, showGrid = true, moveSnap = true, stopAtCollisions;
    private BrutalForge.Runtime.Rendering.SceneViewMode sceneViewMode;
    private bool collisionIncludesColliders = true;
    private float moveSnapStep = 1;
    private float4x4 groupGizmoPreview;
    private bool showSceneIcons = true;
    private string? hoveredSceneIcon;
    private float4x4 gizmoPreview;
    private (float3 Position, floatQuat Rotation, float3 Scale)? pendingGizmo;
    private bool gizmoDragging;
    private bool viewportDirtyBeforeChange;
    private AssetNode? gizmoTarget;
    private int gizmoOperation;
    private (float3 Min, float3 Max) rectGizmoBounds;
    private AssetNode? rectGizmoNode;
    private int rectGizmoRevision = -1;
    private float3 rectGizmoSnap;
    private void GizmoToolbar()
    {
        foreach (var (title, operation, icon) in new[] { ("View (Q)", 0, "view"), ("Move (W)", 7, "move"), ("Rotate (E)", 120, "rotate"), ("Scale (R)", 896, "scale"), ("Rect (T)", 1024, "rect") })
            if (SceneToolbarIcon(icon, title, transformTool == operation)) transformTool = operation;
        ImGui.BeginDisabled(transformTool == 1024);
        if (SceneToolbarIcon("local", localGizmo ? "Local axes" : "Global axes", localGizmo)) localGizmo = !localGizmo;
        ImGui.EndDisabled();
        if (SceneToolbarIcon("grid", "Show grid", showGrid)) showGrid = !showGrid;
        if (SceneToolbarIcon("snap", "Snap movement and rect dimensions. Hold Shift to bypass.", moveSnap)) moveSnap = !moveSnap;
        ToolbarNext(UiPixels(52));
        ImGui.SetNextItemWidth(UiPixels(52));
        ImGui.DragFloat("##move-snap-step"u8, ref moveSnapStep, .05f, SceneGridSteps.Smallest, 100, "%g"u8, ImGuiSliderFlags.AlwaysClamp);
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("Grid size (snap step), also drawn on brush faces in CSG mode. + / - or ] / [ double and halve it; 1-9 pick TrenchBroom's 1-256 unit grids (1/32 m to 8 m); 0 shows the grid, Alt+0 toggles snapping."u8);
        if (SceneToolbarIcon("collision", "Stop movement at scene geometry (trigger colliders ignored)", stopAtCollisions)) stopAtCollisions = !stopAtCollisions;
        ToolbarNext(UiPixels(160));
        ImGui.SetNextItemWidth(UiPixels(160));
        if (ImGui.BeginCombo("##collision-source"u8, collisionIncludesColliders ? "Renderers + colliders"u8 : "Renderers only"u8))
        {
            if (ImGui.Selectable("Renderers only"u8, !collisionIncludesColliders)) collisionIncludesColliders = false;
            if (ImGui.Selectable("Renderers + colliders"u8, collisionIncludesColliders)) collisionIncludesColliders = true;
            ImGui.EndCombo();
        }
        if (SceneToolbarIcon("icons", "Show scene icons", showSceneIcons)) showSceneIcons = !showSceneIcons;
        ToolbarNext(UiPixels(96));
        ImGui.SetNextItemWidth(UiPixels(96));
        var viewModes = ImGui.BeginCombo("##view-mode"u8, U8.Get(sceneViewMode.ToString()));
        if (!viewModes && ImGui.IsItemHovered())
            ImGui.SetTooltip("View mode: Lit (final render), Unlit (textures and colours without lighting) or Wireframe (triangle edges)."u8);
        if (viewModes)
        {
            foreach (var mode in Enum.GetValues<BrutalForge.Runtime.Rendering.SceneViewMode>())
                if (ImGui.Selectable(U8.Get(mode.ToString()), sceneViewMode == mode)) sceneViewMode = mode;
            ImGui.EndCombo();
        }
        // Scene tools' own toolbar buttons (the CSG mode toggle).
        if (play == null)
            foreach (var tool in sceneTools)
                Try(tool.DrawToolbar);
    }
    private void RestoreSceneToolbar()
    {
        var saved = userPreferences;
        transformTool = saved.TransformTool;
        localGizmo = saved.LocalGizmo;
        moveSnap = saved.MoveSnap;
        moveSnapStep = Math.Max(SceneGridSteps.Smallest, saved.MoveSnapStep);
        stopAtCollisions = saved.StopAtCollisions;
        collisionIncludesColliders = saved.CollisionIncludesColliders;
        showSceneIcons = saved.ShowSceneIcons;
        animateUiPreview = saved.AnimateScene;
    }
    /// <summary>Saves the Scene toolbar (tool, axes, grid, snap, collisions, icons, view mode, Animate) when it changed,
    /// so the next session, in this editor or the in-game Workshop editor, starts the same way.</summary>
    private void SaveSceneToolbarIfChanged()
    {
        if (!persistPreferences && !EmbeddedPersists)
            return;
        var saved = userPreferences;
        var mode = sceneViewMode.ToString();
        var toolsChanged = false;
        foreach (var tool in sceneTools)
            if (tool.ToolbarState() is { } state && (!saved.SceneToolStates.TryGetValue(tool.GetType().FullName ?? tool.GetType().Name, out var previous) || previous != state))
                toolsChanged = true;
        var windows = EmbeddedOpenWindows();
        var windowsChanged = embeddedOptions != null && !saved.EmbeddedWindows.SequenceEqual(windows);
        if (!toolsChanged && !windowsChanged && saved.TransformTool == transformTool && saved.LocalGizmo == localGizmo && saved.ShowGrid == showGrid && saved.MoveSnap == moveSnap
            && saved.MoveSnapStep == moveSnapStep && saved.StopAtCollisions == stopAtCollisions && saved.CollisionIncludesColliders == collisionIncludesColliders
            && saved.ShowSceneIcons == showSceneIcons && saved.SceneViewMode == mode && saved.AnimateScene == animateUiPreview)
            return;
        foreach (var tool in sceneTools)
            if (tool.ToolbarState() is { } state)
                saved.SceneToolStates[tool.GetType().FullName ?? tool.GetType().Name] = state;
        if (embeddedOptions != null)
            saved.EmbeddedWindows = windows;
        // The snap step changes continuously while dragging its field: save once the drag ends.
        if (saved.MoveSnapStep != moveSnapStep && ImGui.IsMouseDown(ImGuiMouseButton.Left))
            return;
        saved.TransformTool = transformTool; saved.LocalGizmo = localGizmo; saved.ShowGrid = showGrid; saved.MoveSnap = moveSnap;
        saved.MoveSnapStep = moveSnapStep; saved.StopAtCollisions = stopAtCollisions; saved.CollisionIncludesColliders = collisionIncludesColliders;
        saved.ShowSceneIcons = showSceneIcons; saved.SceneViewMode = mode; saved.AnimateScene = animateUiPreview;
        Try(saved.Save);
    }
    private bool SceneToolbarIcon(string icon, string tooltip, bool active = false, bool first = false)
    {
        var side = UiPixels(26);
        if (!first) ToolbarNext(side);
        var origin = ImGui.GetCursorScreenPos();
        var clicked = ImGui.Selectable(U8.Get("##scene-" + icon), active, ImGuiSelectableFlags.None, new float2(side, side));
        if (ImGui.IsItemHovered()) ImGui.SetTooltip(U8.Get(tooltip));
        var draw = ImGui.GetWindowDrawList();
        var color = new ImColor8(220, 225, 235, 255);
        var center = origin + new float2(side * .5f);
        var r = side * .28f;
        void Line(float x, float y, float xx, float yy) => draw.AddLine(center + new float2(x,y)*r, center + new float2(xx,yy)*r, color, 1.5f);
        if (icon is "rotate" or "refresh" or "view" or "icons")
        {
            draw.AddCircle(center, r, color, 16, 1.5f);
            if (icon is "view" or "icons") draw.AddCircleFilled(center, r*.3f, color);
            else { Line(1,-1,1,0); Line(1,0,0,0); }
        }
        else if (icon is "move" or "local")
        {
            Line(-1,0,1,0); Line(0,-1,0,1); Line(1,0,.5f,-.5f); Line(0,-1,.5f,-.5f);
        }
        else if (icon == "2d")
        {
            var label = "2D"u8;
            draw.AddText(center - ImGui.CalcTextSize(label) * .5f, color, label);
        }
        else if (icon == "grid")
        {
            for (var i=-1;i<=1;i++) { Line(i,-1,i,1); Line(-1,i,1,i); }
        }
        else if (icon == "snap")
        {
            Line(-1,-1,-1,1); Line(-1,1,1,1); Line(1,1,1,-1); Line(-1,-.4f,-.4f,-.4f); Line(.4f,-.4f,1,-.4f);
        }
        else
        {
            Line(-1,-1,1,-1); Line(1,-1,1,1); Line(1,1,-1,1); Line(-1,1,-1,-1);
            if (icon == "scale") Line(-1,1,1,-1);
            if (icon == "collision") { Line(0,-1,0,1); Line(-.5f,0,.5f,0); }        }
        return clicked;
    }

    private void DrawSceneGizmo(float2 origin, float2 size)
    {
        var node = play == null ? Selected : play.Inspection?.Hierarchy.Descendants("entity").FirstOrDefault(e => (string?)e.Property("id") == runtimeSelected);
        var group = play == null ? SceneTransformTools.Roots(HierarchySelectedNodes()).Where(n=>!IsPrefabRoot(n)).ToArray() : [];
        var grouped = group.Length > 1;
        var converted = (document.Scene.Root.Name == "level" || document.Scene.Root.Name == "prefab" && node?.Child("transform")?.Property("world") != null) && (bool?)node?.Child("transform")?.Property("native") != true && !((string?)node?.Property("id") ?? "").StartsWith("runtime-", StringComparison.Ordinal);
        float4x4 reflect = converted ? float4x4.CreateScale(1, 1, -1) : float4x4.Identity;
        var native = (bool?)node?.Child("transform")?.Property("native") == true;
        var previewNode = play == null && node != null ? BuildAnimationPreviewHierarchy()?.Descendants("entity").FirstOrDefault(e => (string?)e.Property("id") == (string?)node.Property("id")) : null;
        var model = node == null ? float4x4.Identity : reflect * SceneDocument.World(previewNode ?? node) * reflect;
        if (play != null && node?.Property("runtimeWorldPosition") is { } runtimePosition)
        {
            float3 position = SceneDocument.Vector(runtimePosition.Value);
            model.M41 = position.X;
            model.M42 = position.Y;
            model.M43 = position.Z;
        }
        if (play != null && gizmoDragging)
            model = gizmoPreview;
        if (grouped)
        {
            var pivot = float3.Transform(SceneTransformTools.Pivot(group),reflect);
            var rotation = float4x4.Decompose(model,out _,out var orientation,out _) ? orientation : floatQuat.Identity;
            model = float4x4.CreateFromQuaternion(rotation) * float4x4.CreateTranslation(pivot);
            if (gizmoDragging) model = groupGizmoPreview;
        }
        float4x4 view = float4x4.CreateLookAt(camera.Eye, camera.Eye + camera.Forward, camera.Up);
        float4x4 projection = camera.Projection(size.X / Math.Max(1, size.Y));
        projection.M33 = 2 * projection.M33 - projection.M34;
        projection.M43 = 2 * projection.M43 - projection.M44;
        var colliderEditing = !grouped && node != null && DrawColliderGizmo(node, reflect, view, projection, origin, size);
        var navigationEditing = !grouped && node != null && !colliderEditing && DrawNavigationGizmo(node, view, projection, origin, size);
        var probeEditing = !grouped && node != null && !colliderEditing && !navigationEditing && DrawProbeGizmo(node, reflect, view, projection, origin, size);
        var extensionEditing = !grouped && node != null && !colliderEditing && !navigationEditing && !probeEditing && sceneTools.Any(tool => tool.DrawGizmo(node, reflect, view, projection, origin, size));
        var interactableEditing = !grouped && node != null && !colliderEditing && !navigationEditing && !probeEditing && !extensionEditing
            && DrawInteractableTargetGizmo(node, reflect, view, projection, origin, size);
        foreach (var selectedColliderOwner in grouped ? group : node == null ? [] : new[] { node })
            DrawColliderOutlines(selectedColliderOwner,reflect,view,projection,origin,size);
        if (node != null) sceneTools.ForEach(tool => tool.DrawOutline(node, reflect, view, projection, origin, size));
        if (node != null) DrawInteractableTargetOutline(node, reflect, view, projection, origin, size);
        if (node != null) DrawProbeDebug(node, reflect, view, projection, origin, size);
        var operation = colliderEditing || navigationEditing || probeEditing || extensionEditing || interactableEditing || node == null || play == null && IsPrefabRoot(node) && !animationRecording || node.Child("transform")?.Property(transformTool == 120 ? "rotation" : transformTool == 896 ? "scale" : "position") == null ? 0 : transformTool;
        if (operation == 1024 && node!.Child("transform")?.Property("scale") == null)
            operation = 0;
        if (sceneViewGizmoOwnsMouse && !gizmoDragging)
            operation = 0;
        var snap = SceneTransformTools.SnapEnabled(operation is 7 or 1024 ? moveSnap : ImGui.GetIO().KeyCtrl, ImGui.GetIO().KeyShift);
        var beforeBounds = model;
        bool changed;
        if (colliderEditing || navigationEditing || probeEditing || extensionEditing || interactableEditing)
            changed = false;
        else if (operation == 1024)
        {
            if (!gizmoDragging && !SceneGizmo.bf_gizmo_using())
            {
                if (grouped || rectGizmoNode != node || rectGizmoRevision != document.Revision)
                {
                    rectGizmoBounds = grouped ? GroupBounds(group, model, reflect) : viewport is ISceneBoundsSource source && source.TryGetLocalBounds(node!, out float3 min, out float3 max) && SceneRectBounds.Valid(min, max)
                        ? SceneRectBounds.Expand(min, max) : SceneRectBounds.Fallback(node!, reflect);
                    rectGizmoNode = node;
                    rectGizmoRevision = document.Revision;
                }
                rectGizmoSnap = new(moveSnapStep / Math.Max(.0001f, new float3(model.M11, model.M12, model.M13).Length()),
                    moveSnapStep / Math.Max(.0001f, new float3(model.M21, model.M22, model.M23).Length()),
                    moveSnapStep / Math.Max(.0001f, new float3(model.M31, model.M32, model.M33).Length()));
            }
            changed = SceneGizmo.DrawBounds(origin, size, view, projection, ref model, rectGizmoBounds.Min, rectGizmoBounds.Max, snap, rectGizmoSnap);
        }
        else
            changed = SceneGizmo.Draw(origin, size, view, projection, ref model, operation, localGizmo, snap, moveSnapStep);
        if (changed && operation == 1024)
        {
            Span<float> beforeValues = stackalloc float[16], afterValues = stackalloc float[16];
            NumericsInterop.WriteRowMajor(beforeBounds, beforeValues);
            NumericsInterop.WriteRowMajor(model, afterValues);
            var different = false;
            for (var i = 0; i < 16; i++)
            if (Math.Abs(beforeValues[i] - afterValues[i]) > 0.00001f)
            {
                different = true;
                break;
            }
            changed = different;
        }
        if (changed && grouped)
        {
            if (!float4x4.Invert(beforeBounds, out var previousInverse)) return;
            if (operation == 7 && stopAtCollisions)
            {
                var movement = model.Translation - beforeBounds.Translation;
                model.Translation = beforeBounds.Translation + float3.TransformNormal(AllowedGroupTranslation(group, float3.TransformNormal(movement,reflect)), reflect);
            }
            var edits = SceneTransformTools.Transform(group, reflect * (previousInverse * model) * reflect);
            if (edits.Any(edit => !FiniteTransform(edit.Position, edit.Rotation, edit.Scale))) return;
            Change(() => { foreach (var edit in edits) WriteGizmoTransform(edit.Node, edit.Position, edit.Rotation, edit.Scale); }, true);
            foreach (var item in group) PreviewAuthoredTransform(item);
            groupGizmoPreview = model;
            gizmoDragging = true;
        }
        if (changed && node != null && !grouped)
        {
            if (!gizmoDragging)
            {
                gizmoTarget = new AssetNode(node);
                gizmoOperation = operation;
                gizmoDragging = true;
            }
            var displayed = previewNode ?? node;
            var parent = displayed.Parent?.Name == "entity" ? reflect * SceneDocument.World(displayed.Parent) * reflect : float4x4.Identity;
            if (!float4x4.Invert(parent, out float4x4 inverse) || !float4x4.Decompose(reflect * (model * inverse) * reflect, out float3 scale, out floatQuat rotation, out float3 position))
                return;
            if (play == null && operation == 7 && stopAtCollisions)
            {
                var proposed = reflect * model * reflect;
                var current = SceneDocument.World(node);
                var movement = proposed.Translation - current.Translation;
                proposed.Translation = current.Translation + AllowedGroupTranslation([node], movement);
                model = reflect * proposed * reflect;
                if (!float4x4.Decompose(reflect * (model * inverse) * reflect, out scale, out rotation, out position)) return;
            }
            // Moving never changes rotation or scale: decomposing the whole gizmo matrix every frame drifts the rotation
            // of rotated, non-uniformly scaled objects (for example Flat Tree sprites), so keep the stored values.
            if (operation == 7 && node.Child("transform") is { } moved
                && Quaternion((string?)moved.Property("rotation")) is { } storedRotation
                && (string?)moved.Property("scale") is { } storedScale)
            {
                rotation = storedRotation;
                scale = SceneDocument.Vector(storedScale);
            }
            // Degenerate gizmo results (for example a flat bounds box) can decompose to NaN; never write them.
            if (!FiniteTransform(position, rotation, scale))
                return;
            if (play == null)
            {
                // ImGuizmo can report a final changed matrix on the mouse-release frame.
                // Keep that frame in the active drag instead of creating a second undo entry.
                Change(() => WriteGizmoTransform(node, position, rotation, scale), true);
                PreviewAuthoredTransform(node);
            }
            else
            {
                pendingGizmo = (position, rotation, scale);
                gizmoPreview = model;
            }
        }
        if (gizmoDragging && !SceneGizmo.bf_gizmo_using())
        {
            if (play != null && gizmoTarget != null && pendingGizmo is { } result)
                SendGizmoEdit(gizmoTarget, result.Position, result.Rotation, result.Scale);
            gizmoDragging = false;
            // The next drag rebuilds collision geometry from the edited scene.
            dragGeometry = null;
            gizmoTarget = null;
            pendingGizmo = null;
            document.EndGesture();
        }
        var hovered = ImGui.IsWindowHovered() && ImGui.IsMouseHoveringRect(origin, origin + size);
        // Scene-wide tools (painting brush faces) see the view whatever is selected, before a click selects.
        if (play == null)
            foreach (var tool in sceneTools)
                Try(() => tool.DrawScene(view, projection, origin, size));
        if (hovered && !sceneViewGizmoOwnsMouse && !sceneTools.Any(tool => tool.CapturesMouse()) && !SceneGizmo.bf_gizmo_over() && !SceneGizmo.bf_gizmo_using() && !gizmoDragging && ImGui.IsMouseClicked(ImGuiMouseButton.Left))
        {
            var point = (ImGui.GetIO().MousePos - origin) / size;
            var (rayOrigin,direction) = ScenePicking.Ray(camera,point,size);
            var id = hoveredSceneIcon ?? (play == null ? viewport?.Pick(rayOrigin, direction) : null);
            var scene = play?.Inspection?.Hierarchy ?? document.Scene.Root;
            var picked = scene.Descendants("entity").FirstOrDefault(e => (string?)e.Property("id") == id);
            // Viewport pick buffers may still contain an earlier CSG bake. Resolve boolean
            // entities against current surfaces so holes and protected descendants agree with rendering.
            if (picked == null || picked.Children("component").Any(SceneGeometryExtensions.Supports))
                picked = ScenePicking.PickPrimitive(scene, rayOrigin, direction, ScenePrimitiveMaterials());
            if (picked == null && play != null)
            {
                var closest = float.MaxValue;
                var pickTangent = MathF.Tan(camera.Fov * MathF.PI / 360);
                foreach (var candidate in scene.Descendants("entity").Where(e => !ScenePicking.HasPrimitive(e) && e.AncestorsAndSelf("entity").All(a => (bool?)a.Property("active") != false)))
                {
                    var position = (string?)candidate.Property("runtimeWorldPosition") ?? (string?)candidate.Child("transform")?.Property("position");
                    if (position == null)
                        continue;
                    float3 candidatePosition = SceneDocument.Vector(position);
                    float3 offset = candidatePosition - rayOrigin;
                    var distance = float3.Dot(offset, direction);
                    if (distance <= 0)
                        continue;
                    var radius = Math.Max(.5f, distance * pickTangent * 24 / Math.Max(1, size.Y));
                    var miss = (offset - direction * distance).LengthSquared();
                    if (miss <= radius * radius && distance < closest)
                    {
                        closest = distance;
                        picked = candidate;
                    }
                }
            }
            if (picked == null && play != null)
            {
                id = viewport?.Pick(rayOrigin, direction);
                picked = scene.Descendants("entity").FirstOrDefault(e => (string?)e.Property("id") == id);
            }
            if (play == null)
            {
                if (picked == null)
                    Select(null);
                else
                    SelectHierarchyRow(picked, ImGui.GetIO().KeyCtrl || ImGui.GetIO().KeySuper, false);
            }
            else if (picked != null)
            {
                QueueHierarchyAncestors(picked);
                SelectRuntimeObject((string)picked.Property("id")!);
            }
            else
            {
                LeaveContentInspector();
                runtimeSelected = null;
                play.InspectObject("");
            }
        }
        if (hovered && !ImGui.GetIO().WantTextInput && !ImGui.GetIO().MouseDown[1] && !ImGui.GetIO().KeyCtrl)
        {
            if (ImGui.IsKeyPressed(ImGuiKey.Q, false))
                transformTool = 0;
            if (ImGui.IsKeyPressed(ImGuiKey.W, false))
                transformTool = 7;
            if (ImGui.IsKeyPressed(ImGuiKey.E, false))
                transformTool = 120;
            if (ImGui.IsKeyPressed(ImGuiKey.R, false))
                transformTool = 896;
            if (ImGui.IsKeyPressed(ImGuiKey.T, false))
                transformTool = 1024;
            if (node != null && ImGui.IsKeyPressed(ImGuiKey.F, false))
                camera = camera with
                {
                    Eye = new float3(model.M41, model.M42, model.M43) - camera.Forward * 8
                };
            SceneGridShortcuts();
        }
    }
    private (float3 Min,float3 Max) GroupBounds(AssetNode[] nodes,float4x4 model,float4x4 reflect)
    {
        float4x4.Invert(model,out var inverse);
        var min = new float3(float.PositiveInfinity);var max = new float3(float.NegativeInfinity);
        foreach(var item in nodes)
        {
            var bounds=viewport is ISceneBoundsSource source && source.TryGetLocalBounds(item,out var lo,out var hi)
                ? (Min:lo,Max:hi) : SceneRectBounds.Fallback(item,reflect);
            var relative=reflect*SceneDocument.World(item)*reflect*inverse;
            for(var i=0;i<8;i++)
            {
                var point=float3.Transform(new float3((i&1)==0?bounds.Min.X:bounds.Max.X,(i&2)==0?bounds.Min.Y:bounds.Max.Y,(i&4)==0?bounds.Min.Z:bounds.Max.Z),relative);
                min=float3.Min(min,point);max=float3.Max(max,point);
            }
        }
        return SceneRectBounds.Expand(min,max);
    }
    private readonly RendererCollisionProxies rendererCollisionProxies = new();
    /// <summary>The part of <paramref name="delta"/> the objects can move: up to what they hit, then sliding along it.</summary>
    private float3 AllowedGroupTranslation(AssetNode[] moving, float3 delta) => SceneDragCollision.AllowedTranslation(document.Scene.Root, moving, delta,
        node => viewport is ISceneBoundsSource source && source.TryGetLocalBounds(node, out var min, out var max) ? (min,max) : null, collisionIncludesColliders, node => rendererCollisionProxies.Boxes(node, document.Scene.Materials),
        DragGeometry(moving), ProceduralBounds, mesh => rendererCollisionProxies.MeshBoxes(mesh, document.Scene.Materials),
        collider => rendererCollisionProxies.ColliderTriangles(collider, document.Scene.Materials));

    private (string Key, float3[] Triangles)? dragGeometry;
    /// <summary>
    /// Collision triangles of CSG brushes and terrain, without the objects being moved, in the moving objects' document
    /// space. Built once per drag: the rest of the scene does not change while dragging.
    /// </summary>
    private float3[] DragGeometry(AssetNode[] moving)
    {
        if (moving.Length == 0)
            return [];
        var first = moving[0];
        // Procedural geometry is in render space; imported objects' document space is mirrored on Z (as the gizmo's reflect).
        var converted = (document.Scene.Root.Name == "level" || document.Scene.Root.Name == "prefab" && first.Child("transform")?.Property("world") != null)
            && (bool?)first.Child("transform")?.Property("native") != true;
        var key = string.Join(",", moving.Select(node => (string?)node.Property("id"))) + (converted ? "|mirrored" : "");
        if (dragGeometry is { } cached && cached.Key == key)
            return cached.Triangles;
        var copy = new AssetNode(document.Scene.Root);
        var ids = moving.SelectMany(node => node.DescendantsAndSelf("entity")).Select(node => (string?)node.Property("id")).ToHashSet();
        foreach (var entity in copy.Descendants("entity").Where(entity => ids.Contains((string?)entity.Property("id"))).ToArray())
            entity.Remove();
        var reflect = converted ? float4x4.CreateScale(1, 1, -1) : float4x4.Identity;
        var triangles = new List<float3>();
        foreach (var part in SceneGeometryExtensions.GetParts(new SceneDocument(copy) { Materials = document.Scene.Materials }).Where(part => part.Collider))
        foreach (var triangle in part.Solid.Triangulate())
        {
            triangles.Add(float3.Transform(triangle.A, reflect));
            triangles.Add(float3.Transform(triangle.B, reflect));
            triangles.Add(float3.Transform(triangle.C, reflect));
        }
        dragGeometry = (key, triangles.ToArray());
        return dragGeometry.Value.Triangles;
    }
    /// <summary>Local bounds of a CSG brush or terrain on this object, so moving it stops at other geometry.</summary>
    private static (float3 Min, float3 Max)[] ProceduralBounds(AssetNode node) => node.Children("component")
        .Where(component => (bool?)component.Property("enabled") != false)
        .Select(component => SceneGeometryExtensions.Providers.Select(provider => provider.Bounds(component)).FirstOrDefault(bounds => bounds != null))
        .OfType<(float3 Min, float3 Max)>().ToArray();
    private static bool FiniteTransform(float3 position, floatQuat rotation, float3 scale) =>
        float.IsFinite(position.X) && float.IsFinite(position.Y) && float.IsFinite(position.Z)
        && float.IsFinite(rotation.X) && float.IsFinite(rotation.Y) && float.IsFinite(rotation.Z) && float.IsFinite(rotation.W)
        && float.IsFinite(scale.X) && float.IsFinite(scale.Y) && float.IsFinite(scale.Z);
    private static floatQuat? Quaternion(string? text)
    {
        var parts = text?.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts is not { Length: 4 }) return null;
        var values = new float[4];
        for (var i = 0; i < 4; i++)
            if (!float.TryParse(parts[i], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out values[i])) return null;
        return new floatQuat(values[0], values[1], values[2], values[3]);
    }
    private void WriteGizmoTransform(AssetNode node, float3 position, floatQuat rotation, float3 scale)
    {
        var transform = node.Child("transform")!;
        transform.SetProperty("position", SceneDocument.Text(position));
        transform.SetProperty("rotation", FormattableString.Invariant($"{rotation.X:R} {rotation.Y:R} {rotation.Z:R} {rotation.W:R}"));
        transform.SetProperty("scale", SceneDocument.Text(scale));
        Rebuild(node);
    }
    private void PreviewAuthoredTransform(AssetNode node)
    {
        if (node.Property("id") is not { } id)
            return;
        // An accepted preview persists between frames, so a transform-only edit
        // needs no asset/physics reload. Preserve any earlier unrelated changes.
        if (!uiMode && viewport?.PreviewAuthoredTransform(node) == true)
        {
            viewportDirty = viewportDirtyBeforeChange;
            return;
        }
        // Plugin geometry (CSG booleans, terrain) depends on placement: rebuild it from scratch.
        if (node.DescendantsAndSelf("entity").Any(e => e.Children("component").Any(SceneGeometryExtensions.Supports)))
        {
            SceneGeometryExtensions.ClearCache(document.Scene.Root);
            viewportDirty = true;
        }
        viewport?.PreviewTransform(id.Value, SceneDocument.World(node));
    }
    private void SendGizmoEdit(AssetNode node, float3 position, floatQuat rotation, float3 scale)
    {
        var id = (string)node.Property("id")!;
        if (gizmoOperation is 7 or 1024)
            Commit("position", SceneDocument.Text(position));
        if (gizmoOperation == 120)
            Commit("rotation", FormattableString.Invariant($"{rotation.X:R} {rotation.Y:R} {rotation.Z:R} {rotation.W:R}"));
        if (gizmoOperation is 896 or 1024)
            Commit("scale", SceneDocument.Text(scale));
        void Commit(string attribute, string value)
        {
            var edit = new SceneValueEdit(id, "transform[1]/@" + attribute, value);
            var original = (string?)node.Child("transform")?.Property(attribute) ?? value;
            if (original == value)
                return;
            liveUndo.Push((edit, edit with
            {
                Value = original
            }));
            liveRedo.Clear();
            SendLiveEdit(edit);
        }
    }
}
