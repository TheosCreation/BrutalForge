# CSG plugin

`BrutalForge.Csg` owns the boolean algorithms, native Manifold dependency, brush component, scene evaluation, mesh baking, picking geometry, and acoustic contribution. `BrutalForge.Csg.Editor` owns menus, inspectors, face handles, outlines, extrusion, and vertex/edge/face mesh editing (see `Engine/CSG.md`). Neither engine assembly references either plugin assembly.

The component keeps its existing `Engine.CsgBrush` storage ID and C# namespace for compatibility. Existing scene and prefab files need no migration. Runtime plugins register components before scene loading. Editor plugins then register tools through `EditorPluginContext.RegisterSceneTool`.

The engine exposes general component registration (`BuiltinComponents.Register<T>`), procedural boundaries (`ISceneGeometryProvider`), and editor tools (`IEditorSceneTool`). Polygon shading and triangle occlusion stay in the engine as shared rendering services. Boolean operations and brush rules belong to the plugin.

## Roads

`Engine.Road` (`Scenes/Road.cs`, **Create Object > CSG > Road**) is a road along a spline: a centripetal Catmull-Rom curve
through its control points (smooth corners that never loop or overshoot), built into a flat deck with side skirts
(**Thickness**, reaching below uneven ground) and end caps, plus static collision, at scene load (`RoadGeometryProvider`).
It needs no assets but a texture (Engine.Texture2D): the texture runs across the **Width** (u 0 to 1, left to right) and
repeats every **Texture Length** along the road (0 = the width, an undistorted square). The surface's material key is the
texture's asset path, with a Retro material registered for it. Bends tighter than half the width pinch the inner edge
instead of folding it. In the editor, the road's curve shows while it is selected; with **Edit Points** on, click a point to select it and move it with the move gizmo, or drag a point
across the ground (Shift: up/down), Ctrl+click to add a point after the last, Alt+click a point to remove it; the
inspector lists the points (insert, remove, reverse) and the texture. `--road-test` covers the mesh, point editing and
New Starting Island's road.

Build the package and update an existing local WalkingSim installation:

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File tools/Build-CsgPackage.ps1 -Configuration Debug -InstallProject Games/WalkingSim
```

The package contains separate runtime and editor assemblies plus Manifold's managed and native libraries. Games that call CSG APIs directly reference the runtime plugin only. Installed projects load the runtime entry point through their enabled plugin lock entry. Restart a running editor after rebuilding engine contracts or updating the package.

Validation:

```powershell
dotnet run --project Tests/CsgPlugin.Checks/CsgPlugin.Checks.csproj -c CsgValidation -p:SkipPluginRegistry=true
dotnet build Games/Tests/BrutalForge.Tests/BrutalForge.Tests.csproj -c CsgValidation -p:SkipPluginRegistry=true
dotnet .build/bin/BrutalForge.Tests/CsgValidation/net10.0/BrutalForge.Tests.dll --csg-boolean-test
dotnet .build/bin/BrutalForge.Tests/CsgValidation/net10.0/BrutalForge.Tests.dll --csg-editing-test
dotnet .build/bin/BrutalForge.Tests/CsgValidation/net10.0/BrutalForge.Tests.dll --csg-mesh-test
```

`WalkingSimGeometry.json` records boundaries and acoustics from the pre-extraction sources for all 26 existing scene/prefab files. Update those expectations only when intentionally changing level geometry. The boundary check starts without CSG references, verifies unknown brush data survives saving, then loads the installed runtime and editor plugins. It also verifies native Manifold loading and every stored geometry/acoustics fingerprint.

## Texture space

Brushes map textures tri-planarly at **Texture Scale** world units per repeat. **Texture Space: World** (the default) fixes the texture in the world, so neighbouring brushes line up. **Object** anchors it to the brush (the brush centre is a texture corner) and it moves, turns and scales with the brush: use it for textures laid out for one brush, such as a facade of window bays.
