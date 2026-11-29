# Shared ImGuizmo bridge

Build with `tools/Build-EditorGizmo.ps1` (Visual Studio 2022 C++ tools and CMake).
The runtime project builds it automatically when its sources change and copies it into editor and standalone player outputs. The managed `TransformGizmo` wrapper supports runtime authoring without referencing editor assemblies.

This bridge imports BRUTAL's existing `imgui.dll` rather than bundling another ImGui.
Headers match BRUTAL ImGui 2026.10.2's `v1.92.2-docking-brutal` tag from
https://github.com/RocketWerkz/imgui. ImGuizmo is vendored from
https://github.com/CedricGuillemet/ImGuizmo at the commit in `vendor/ImGuizmo/REVISION`.
Both upstream licenses are retained beside their sources. This bridge contains only ImGuizmo and imports the shared ImGui runtime; it contains no editor application code.

The 3D **Rect (T)** tool uses the bridge's `bf_gizmo_bounds` entry point and
ImGuizmo's local-bounds manipulator. Managed code recenters off-pivot geometry
before manipulation, then restores the object pivot when applying the resulting
position and scale. Bounds come from optional `ISceneBoundsSource` implementations
or authored collider/primitive geometry. Dimensions snap using the original
world-axis lengths for the drag. Local ImGuizmo changes register bounds-handle
hovering with the existing mouse-ownership flags and prevent zero-size transforms.

Run `--scene-rect-tool-test` for real hidden-window drags, anchoring, snapping,
imported/mirrored/parented transforms, game mesh bounds, preview, undo and save;
`--scene-view-gizmo-test` covers camera-cube interaction.
