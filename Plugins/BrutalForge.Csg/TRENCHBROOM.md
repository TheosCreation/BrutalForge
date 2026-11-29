# TrenchBroom parity

Goal: a mapper who knows TrenchBroom can build levels in the BrutalForge editor and in the in-game Workshop editor without
relearning the basics. Brush editing lives in the CSG plugin (`BrutalForge.Csg`, `BrutalForge.Csg.Editor`). Both editors are
the same `EditorApp` and load the plugin. The inspector, prefabs and the content browser stay for game objects: TrenchBroom's
point entities are our prefabs.

Sources: the TrenchBroom manual (https://trenchbroom.github.io/manual/latest/), its generated shortcut list
(`manual/latest/shortcuts.js`), the face and grid shaders (`app/TrenchBroom/resources/shader/Face.fragsh`, `Grid.fragsh`,
`GridCommon.fragsh` in https://github.com/TrenchBroom/TrenchBroom), the Bloodthief mapping guide
(https://blargis.github.io/bloodthief_docs/ and its source repository), and the dumptruck_ds "TrenchBroom 2 Tutorials"
playlist. The video pages expose only titles, so they add nothing beyond the manual.

## Units and grid

TrenchBroom maps use Quake units: a player is 56 units tall, about 32 units per metre. Our world is in metres. Grid sizes
keep TrenchBroom's powers of two and its 1-9 presets, converted at 32 units per metre:

| Key | TrenchBroom | Here |
| --- | --- | --- |
| 1 | 1 | 1/32 m |
| 2 | 2 | 1/16 m |
| 3 | 4 | 1/8 m |
| 4 | 8 | 1/4 m |
| 5 | 16 (default) | 1/2 m |
| 6 | 32 | 1 m |
| 7 | 64 | 2 m |
| 8 | 128 | 4 m |
| 9 | 256 | 8 m |

`+` / `-` (also `]` / `[`) double and halve the grid, from 1/64 m to 64 m. `0` shows and hides the grid; `Alt+0` toggles
snapping. The grid size is the editor's snap step: moves, face drags and brush handles snap to it.

The 3D view draws the grid on brush faces, as TrenchBroom's face shader does: the plane comes from the face normal's largest
axis, lines are anti-aliased with screen-space derivatives, a major line falls every 2 m (64 units; every line when the grid is
coarser), minor lines fade out where cells get smaller than a few pixels, and the grid fades with distance.

## Keys

Our scene view keeps its Unity-style transform keys (Q view, W move, E rotate, R scale, T rect) and its right-mouse fly
camera (WASD, Q/E). TrenchBroom keys that do not collide with them are used as-is; colliding ones are listed with ours.

| Action | TrenchBroom | Here |
| --- | --- | --- |
| Grid larger / smaller | `+` / `-` | `+` / `-`, `]` / `[` |
| Grid size presets | `1`-`9` | `1`-`9` (in mesh element mode `1`-`3` pick vertex/edge/face) |
| Show grid / snap | `0` / `Alt+0` | same |
| Duplicate | `Ctrl+D` | same (editor) |
| Delete | `Del` | same (editor) |
| Move objects by grid | arrows, `PgUp`/`PgDown` | planned |
| Duplicate and move | `Ctrl`+arrows | planned |
| Brush (shape) tool | `B` | planned |
| Clip tool, toggle side, apply | `C`, `Ctrl+Return`, `Return` | planned |
| Vertex / edge / face tool | `V` / `E` / `F` | Tab then `1`/`2`/`3` (editable mesh) |
| Rotate / scale / shear tool | `R` / `T` / `G` | `E` / `R` gizmos; shear planned |
| Flip horizontal / vertical | `Ctrl+F` / `Ctrl+Alt+F` | planned |
| UV lock | `U` | planned |
| Hide / isolate / show all | `Ctrl+Alt+I` / `Ctrl+I` / `Ctrl+Shift+I` | planned |
| Group / ungroup | `Ctrl+G` / `Ctrl+Shift+G` | planned |
| Select touching / inside | `Ctrl+T` / `Ctrl+E` | planned |
| Convex merge / subtract / hollow / intersect | `Ctrl+J` / `Ctrl+K` / `Ctrl+Shift+K` / `Ctrl+L` | planned (brush operations exist as Add/Subtract/Intersect brushes) |
| Focus selection | `Ctrl+U` | `F` |
| Cycle 2D/3D view | `Space` | planned |
| Reset texture alignment | `Shift+R` | planned |
| Nudge / rotate texture | arrows / `PgUp` `PgDown` with face selected | planned |

## Material browser

TrenchBroom's texture browser is a material browser here, and it can create materials. **CSG > Material Browser** opens it
in both editors.

- Tiles show every `Engine.Material` with its thumbnail. Search matches all space-separated words. **Used** shows only
  materials on brushes in the scene. A yellow border marks materials in use, a red border the current material.
- Clicking a material makes it current and applies it, as in TrenchBroom: to the selected faces of an editable mesh brush
  (face mode), otherwise to every face of the selected brush.
- **Paint** (or `P` with the scene view hovered): click a brush face in the 3D view to give that face the current material.
  Primitive brushes become editable meshes so a single face can differ. `Alt`+click picks the face's material instead.
- New brushes from the CSG menu use the current material.
- **New** creates a material in the project's (or draft's) `Materials` folder from a name and an optional texture, makes it
  current, and opens it in the inspector for its shader and settings.

## Parity matrix

| Area | TrenchBroom | Status |
| --- | --- | --- |
| Grid on brush faces | face shader grid, major lines, fade | done |
| Grid size keys and presets | `+`/`-`, `1`-`9`, `0`, `Alt+0` | done |
| Material browser | browse, filter, used/current marks, apply to faces/brushes | done |
| Material creation | (not in TrenchBroom) | done |
| Paint faces by clicking | Alt-click attribute transfer | done (Paint mode, Alt-click picks) |
| Drag to create brushes | Simple Shape tool, height = grid size, Shift for height | next |
| Shapes | cuboid, stairs, arch, cylinder, cone, spheroid | box, sphere, cylinder, stairs exist; arch, cone next |
| Face selection | modifier-click faces across brushes | face mode on one mesh brush; multi-brush next |
| Face drag (extrude/resize) | face handles, split with modifier | done (T handles, Shift-drag extrude in mesh mode) |
| Clip tool | 3 points on faces, front/back/both | next |
| Vertex, edge, face tools | handles, lasso, snapping, fusing | done for mesh brushes (ProBuilder-style) |
| CSG convex merge, subtract, hollow, intersect | destructive brush operations | live Add/Subtract/Intersect brushes; destructive commands next |
| Per-face UV: offset, scale, rotation, flip, align, justify, fit | face attribute editor and UV editor | next: needs per-face UV data (below) |
| UV lock | keep UVs fixed while editing | after per-face UV |
| Move/duplicate by grid with keys | arrows, PgUp/PgDown, Ctrl variants | next |
| 2D orthographic views (XY, XZ, YZ) | 1-4 pane layouts | later |
| Groups, linked groups, layers, hide/isolate | full | later (hierarchy covers part) |
| Entity browser, links | FGD entities, target lines | prefabs + content browser; link lines exist for game relations |

## Data model changes still needed

- Per-face texture attributes on mesh brushes: offset (u, v), scale (u, v), rotation, and projection (paraxial like Quake, or
  face-aligned like Valve 220). Today a brush has one tri-planar Texture Scale and Texture Space. The face attributes must be
  stored per face beside the material slot, survive extrude/inset/subdivide/weld like slots do, and drive `CsgMeshBake` UVs.
- Destructive CSG (convex merge, subtract, hollow, clip) produces new convex mesh brushes; new faces take the material and
  attributes of a matching input face, otherwise the current material.
