# CSG modeling tool

ProBuilder-style constructive solid geometry for the editor, shipped as a real
`.bfplugin` package. Wall-plus-door boolean cutouts are the primary use case.

## Status

| Layer | State |
| --- | --- |
| Boolean engine | Done (Manifold native + BSP fallback) |
| Brush mesh generation | Done (`Geometry/CsgBrushes.cs`) |
| `CsgBrush` component | Done (`Scenes/CsgBrush.cs`) |
| Editor plugin contract | Done (`Editor.Contracts/IEditorPlugin.cs`, `Editor/EditorPluginLoader.cs`) |
| CSG plugin + menu registration | Done (`Plugins/BrutalForge.Csg`) |
| `GameMesh` writer + CSG bake | Done (`Assets/GameMesh.Save`, `Geometry/CsgMeshBake.cs`) |
| Load-time geometry emission | Done (`Scenes/CsgSceneEmission.cs`, wired into `SceneGeometryLoader`) |
| CSG Apply menu + bake | Done (`Plugins/BrutalForge.Csg` CSG / Apply) |
| Regression checks | Done (`--csg-boolean-test`) |
| Live preview in scene view | Done (shared scene presenter) |
| Brush face handles / dimensions / extension / adjoining brush extrusion | Done (`T`, brush inspector) |
| Multi-object grouping | Later |
| Editable mesh brushes: vertex / edge / face selection, gizmo move/rotate/scale, extrude, inset, subdivide, connect, loop cut, merge, weld | Done (`Geometry/CsgEditableMesh.cs`, `Csg.Editor/CsgMeshEditor.cs`, `--csg-mesh-test`) |
| UV editing, bevel, bridge, open (non-solid) meshes | Later |

## Brush editing

Select a brush and press **T**, or use **Edit Brush Faces (T)** in its inspector.
Drag a face to extend or shrink that side while the opposite side stays fixed.
Scene grid snapping applies in world units; hold **Shift** for fine movement without snapping.
The handles follow rotated, scaled, and mirrored parents. Brush edits update the live boolean preview.

**Dimensions (world)** edits the full width, height and depth. Sphere handles retain a
uniform radius; cylinder handles retain a circular cross-section and independent height.
The component's raw `size` field remains half extents/radius for serialization compatibility.
A local `center` offset lets face edits preserve the entity pivot, transform and children.

Set **Extend distance** and click **-X / +X / -Y / +Y / -Z / +Z** for exact face changes.
Negative distances shrink that face. For additive or subtractive boxes, enable
**Create adjoining brush** to extrude a new child brush with the same material and operation.
Extrusion requires a positive distance. Each handle drag or extrusion is one undo step;
settings survive JSON save/reload. Selected brush bounds stay visible, including cutters:
blue for Add, orange for Subtract, purple for Intersect.

## Mesh editing (ProBuilder / Blender style)

Any brush converts to an editable **Mesh** brush (`shape: Mesh`, polygon data in the `mesh`
string field, relative to `center`). Use **Convert to Editable Mesh** in the inspector, press **Tab**
in the scene view, or create one with **CSG / Editable Mesh**. Conversion keeps placement and makes
clean topology (stairs become one profile face per side, one face per tread and riser).

| Input (scene view, brush selected) | Action |
| --- | --- |
| Tab | Toggle object / element editing |
| 1 / 2 / 3 | Vertex / edge / face mode (selection carries over) |
| Click, Shift+click | Select, toggle |
| Alt+click | Edge loop (vertex/edge mode) or face loop (face mode) |
| Drag empty space | Box select front-facing elements; Shift adds, Ctrl removes |
| A / Alt+A | Select all / clear |
| W / E / R | Move / rotate / scale gizmo on the selection (grid snap, Shift bypasses) |
| Shift+drag move gizmo (faces) | Extrude and move |
| Ctrl+E / Ctrl+I | Extrude / inset selected faces |
| Ctrl+R | Loop cut through the hovered edge |
| Ctrl+J | Connect selected edges |
| Ctrl+M | Merge selection to its center |

The inspector also offers Subdivide Faces/Edges, Weld (merge by distance), and a numeric
selection-center field. Each drag or operation is one undo step. Edits keep the mesh closed, so
mesh brushes work as Add, Subtract or Intersect brushes. Closed meshes use native Manifold;
open or non-manifold meshes fall back to the BSP solver and the inspector warns about them.
Faces may be concave (ear-clipped). T-mode bounds handles and Extend buttons scale mesh vertices.

## Face materials, hidden faces and texture scale

Mesh brushes can give individual faces their own material. A face stores a slot: 0 is the brush **Material**, n is
**Face Materials** entry n, and -1 is **Hidden**. Hidden faces stay solid and collide, but they are never drawn; use them for
sides that sit against other geometry. In face mode, choose a slot and click **Assign to Faces**. Extrude, inset, subdivide,
connect and weld give new faces the slot of the face they came from. Painted meshes enter Manifold with a per-(brush, slot)
vertex property, so the boolean never re-triangulates across a material border. The result is then split into one part per
(material, texture scale). **Texture Scale** is world units per texture repeat for the brush's tri-planar UVs (default 1).

`CsgMeshConversion` turns render triangles into a closed mesh brush without moving any visible surface. It tries the welded
mesh as it is, then caps flat holes (deleted hidden faces) as Hidden faces, then thickens the surface 5 cm inward into a
shell with Hidden back and rim faces. Coplanar neighbouring triangles with one material merge into polygon faces when the
brush's ear clipper reproduces them exactly. `--csg-remake-level <level> <model root> [--write] [--carry <edited level>]
[--output <path>]` applies it to a placed model instance (pieces split per material are rejoined, foliage stays a mesh, the
instance is unlinked), checks every brush against the source surface, round-trips the file, and backs up before writing.
`--level-render-compare <before> <after> <folder> [x,y,z ...]` and `--level-pick` render and inspect two versions of a level.

## Architecture

The editor never references a game or plugin assembly. Runtime holds the
geometry math and the component; the editor discovers them through contracts.
The plugin supplies editor UI through a new editor-plugin contract (shared contracts), mirroring how `ISceneViewport` lets a game extend the scene view.

### Boolean engine (done)

`BrutalForge.Runtime.Geometry`:

- `CsgManifold` — Manifold-backed brush combination using the `ManifoldNET`
  NuGet (`manifoldc.dll` + `tbb12.dll`, win-x64). Brushes build through
  Manifold's native `Cube` / `Cylinder` / `Sphere` and combine with its
  guaranteed-manifold booleans; the result is read back as triangle polygons.
- `CsgSolid` — closed solid as a polygon list. `Union` / `Subtract` /
  `Intersect` / `Inverse` on a BSP tree (ported from evanw/csg.js, MIT). This
  is the managed fallback when the native runtime is absent.
- `CsgPolygon` — convex planar loop; carries `Surface` for material assignment.
- `CsgPlane` / `CsgNode` — BSP split + tree helpers.
- `CsgBrushes.Box` / `.Sphere` / `.Cylinder` — watertight brush solids for the BSP path.
- `CsgSolid.Triangulate()` — flat-shaded triangles for baking/volume.

`CsgBrush.Combine` uses `CsgManifold` when `CsgManifold.Available`, else the BSP.
The native runtime is copied from the package via `BrutalForge.Runtime.csproj`.

Orientation: outward-facing counter-clockwise, matching the renderer's OpenGL
CCW front faces. `CsgTriangle` normals are face normals, so CSG output is
flat-shaded.

### Component (done)

A `CsgBrush` component (`Scenes`) holds shape + dimensions + local center + `Operation`
(Add / Subtract / Intersect) + material + collider flag. A solid is an entity
with one or more `CsgBrush` components combined in declaration order. The
boolean runs at bake time in the editor and at load time in the player.

### Editor plugin contract (done)

`IEditorPlugin` + `EditorPluginContext` live in `Editor.Contracts`. The editor
loads enabled installed plugins whose assembly exposes an `IEditorPlugin`
(`Editor/EditorPluginLoader.cs`), calling `Initialize` with a context that
exposes `Scene`, `Selection`, `Change` (undo), `RegisterMenu` and `Select`.
Editor-only plugins omit `entryType`, and `PluginRuntime.Load` now skips
plugins with an empty `entryType` so the player ignores them. The CSG tool
ships as `Plugins/BrutalForge.Csg` with menu items under **Create Object**.

### Editor workflow

- **Create Object / CSG** menus create box/cylinder/sphere brushes; set operation in the inspector.
- Live boolean preview through the shared `PrimitiveScenePresentation` path.
- **Apply** bakes the boolean to a `.bgm` mesh asset + `Engine.Mesh` entity +
  MeshCollider, then clears the brush components.

### Next: load-time emission (done)

`CsgSceneEmission.Append` reads active `CsgBrush` entities, combines them into one
solid (declaration order), bakes a `GameMesh`, and appends a `MapSurface` plus
`CollisionTriangle`s to the `SceneGeometry`. `SceneGeometryLoader.Load` calls it
before `Finish`, so authored CSG brushes render and collide without a manual bake.
Grouping is one solid per scene for now; a group field arrives with the inspector.

## Verify

```powershell
dotnet build Games/Tests/BrutalForge.Tests/BrutalForge.Tests.csproj -c AttackValidation -v quiet
dotnet .build/bin/BrutalForge.Tests/AttackValidation/net10.0/BrutalForge.Tests.dll --csg-boolean-test
dotnet .build/bin/BrutalForge.Tests/AttackValidation/net10.0/BrutalForge.Tests.dll --csg-editing-test
```
