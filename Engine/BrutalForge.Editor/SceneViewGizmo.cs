using Brutal.Numerics;
using Brutal.ImGuiApi;

namespace BrutalForge.Editor;

public sealed partial class EditorApp
{
    private bool sceneViewGizmoOwnsMouse, sceneViewGizmoActive;
    private float sceneViewOrbitDistance = 10;

    private void ToggleSceneProjection()
    {
        var roots=SceneTransformTools.Roots(HierarchySelectedNodes());
        var depth=roots.Length>0?float3.Dot(SceneTransformTools.Pivot(roots)-camera.Eye,camera.Forward):sceneViewOrbitDistance;
        camera=SceneViewCamera.ToggleProjection(camera,Math.Max(.1f,depth));
    }

    private void PrepareSceneViewGizmo(float2 origin, float2 size)
    {
        var side = Math.Min(128, Math.Min(size.X, size.Y));
        var corner = origin + new float2(size.X - side, 0);
        sceneViewGizmoOwnsMouse = !sceneMouseCaptured && (sceneViewGizmoActive
            || ImGui.IsWindowHovered() && ImGui.IsMouseHoveringRect(corner, corner + new float2(side, Math.Min(size.Y,side+26))));
    }

    private void DrawSceneViewGizmo(float2 origin, float2 size)
    {
        if (sceneMouseCaptured || gizmoDragging)
            return;
        var side = Math.Min(128, Math.Min(size.X, size.Y));
        var corner = origin + new float2(size.X - side, 0);
        if (!sceneViewGizmoActive)
        {
            // Keep the point currently under the viewport center fixed while orbiting.
            var distance = Selected is { } node
                ? float3.Dot(HierarchyObjectWorld(node).Translation - camera.Eye, camera.Forward)
                : camera.Eye.Length();
            sceneViewOrbitDistance = float.IsFinite(distance) && distance > .1f ? Math.Clamp(distance, .1f, 3000) : 10;
        }
        float4x4 view = float4x4.CreateLookAt(camera.Eye, camera.Eye + camera.Forward, camera.Up);
        float4x4 previousView = view;
        // The orientation cube has its own perspective lens, including in orthographic scene views.
        float4x4 projection = (camera with { Orthographic = false }).Projection(size.X / size.Y);
        projection.M33 = 2 * projection.M33 - projection.M34;
        projection.M43 = 2 * projection.M43 - projection.M44;
        SceneGizmo.DrawView(ref view, projection, sceneViewOrbitDistance, corner + new float2(0,22), Math.Max(1,side-22));
        var wasActive=sceneViewGizmoActive;
        sceneViewGizmoActive = SceneGizmo.bf_gizmo_view_using();
        sceneViewGizmoOwnsMouse |= sceneViewGizmoActive;
        if (view != previousView && float4x4.Invert(view, out float4x4 world))
        {
            camera = camera with
            {
                Eye = world.Translation,
                Forward = float3.Normalize(-new float3(world.M31, world.M32, world.M33)),
                Up = float3.Normalize(new float3(world.M21, world.M22, world.M23))
            };
            if(wasActive && !sceneViewGizmoActive) camera=SceneViewCamera.FinishAlignment(camera,sceneViewOrbitDistance);
            yaw = MathF.Atan2(camera.Forward.X, -camera.Forward.Z);
            pitch = MathF.Asin(Math.Clamp(camera.Forward.Y, -1, 1));
        }
        if(size.Y > 24)
        {
            ImGui.SetCursorScreenPos(corner + new float2(0,0));
            ImGui.Selectable(camera.Orthographic ? "Orthographic##cube"u8 : "Perspective##cube"u8, false, ImGuiSelectableFlags.None, new float2(side,22));
            if (ImGui.IsItemClicked()) ToggleSceneProjection();
            if (ImGui.IsItemHovered()) ImGui.SetTooltip("Toggle perspective / orthographic projection"u8);
        }
        if (sceneViewGizmoOwnsMouse && !ImGui.GetIO().MouseDown[0])
            ImGui.SetTooltip("Click a cube face, edge or corner to align the view. Drag to orbit."u8);
    }
}
