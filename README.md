# BrutalForge

A native C# runtime and separate editor built with BRUTAL. Open **BrutalForge.slnx** in Rider.
You're Here Again is a game project using the engine, rather than the engine's default player.

## Projects

| Project | Responsibility |
| --- | --- |
| Engine/BrutalForge.Runtime | Scenes, asset/model loading, animation/skinning, GPU mesh buffers and render targets, lighting/navigation baking, Jolt physics, audio, input and player connection |
| Engine/BrutalForge.Editor.Contracts | Optional scene-preview extension interface |
| Engine/BrutalForge.Editor | Editor executable: hierarchy, inspector, scene/UI canvas, project browser and play controls |
| Engine/BrutalForge.Cli | Create independent game projects from the template |
| Games/YoureHereAgain/Runtime | Game rules, actors and game-specific world/presentation adapters built on the shared runtime |
| Games/YoureHereAgain/Assets | Game-owned scenes, prefabs, models, UI and audio |
| Games/YoureHereAgain/Player | Standalone You're Here Again executable |
| Games/YoureHereAgain/Editor | Game-specific editor launcher and preview extension; never referenced by the player |
| Tools/BrutalForge.Import | Assimp model conversion and cache/asset tooling; excluded from the player |
| Games/Tests/BrutalForge.Tests | Engine architecture, editor data and game-port regression checks |

The runtime engine has no reference to the editor or a concrete game. The editor has no
reference to You're Here Again. It loads a project's optional preview extension from its
manifest. The game/player do not reference editor, file-dialog or Assimp import code.
Game-specific compatibility rendering still lives with the existing game because it depends
on its actors; it has not been presented as a general-purpose engine subsystem.
Reusable systems expose public APIs from `BrutalForge.Runtime`; another game does not need
to reference or copy the You're Here Again project. See [the runtime boundary](Engine/RUNTIME.md).
Discord Rich Presence is available for the editor and optional for games;
see [Discord setup and game API](Engine/DISCORD.md).
Build outputs and intermediate files live in the ignored `.build` folder, outside the source
projects. The Game project shows linked Assets; the Player includes them for publishing
without displaying a second asset tree. SDK analyzer configuration links are hidden.

## Run

From this folder, with the .NET 10 SDK installed:

```powershell
./Games/YoureHereAgain/Tools/Play-Port.ps1
./tools/Run-Editor.ps1
./Games/YoureHereAgain/Tools/Play-Port.ps1 -UiEditor
```

The last command opens the actual main-menu UI document. Text fields persist into the
running game. F2/F3 no longer open editor windows inside the shipping player.

Editor tabs can be dragged outside the main window and docked back in, including Game.
In the Hierarchy, use Delete, F2 to rename, Ctrl+D to duplicate, or right-click for these
actions and Create Child. Deletion/duplication includes children and supports Undo/Redo.
Drag an object onto another hierarchy row to parent it, or onto the scene header or
empty hierarchy space to unparent it while preserving its world transform. Drop an
object into a Content Browser folder to create a prefab containing its children.
The scene object becomes an instance of that prefab, preserving its placement and references.
Existing prefab files are preserved; repeated drops use unique filenames and IDs.
Delete removes the selected object when the Hierarchy, Scene or object Inspector
has focus. In Content or the asset Inspector, Delete opens the asset deletion
dialog, including checks for scene and prefab references. Text editing keeps its
normal Delete behavior.

Double-click an animation clip in Content to open its Animation timeline. Select a
scene object and click **Use Selected** to preview its transform tracks. Scrub the
ruler, use **Play/Pause** or step a frame, and drag keyframe diamonds to change their
times. Select a key to edit its value and tangents; double-click a track to insert
a key. Property groups can be collapsed, with frame snapping, zoom, and a Curves view.
**Record** captures Inspector or gizmo changes to Position, Rotation, and Scale at
the current frame without changing the saved scene pose. **Add Property** adds
transform channels. Save the clip with **Save** or Ctrl+S; Ctrl+Z/Ctrl+Y undo and
redo timeline edits while the Animation window has focus.

The editor opens the configured scene without instantiating a game player. **Play** builds
and launches the configured player in a separate process and embeds its window in the
Game tab on Windows. Pause, single step, resume and stop use the player connection.
During Play, Hierarchy and Inspector follow the running scene. Search/select objects
to inspect current transforms, player state, spawned enemies/projectiles and component
data. Snapshots refresh five times a second, including while paused. Inspector edits
apply to the running player, with typed fields and Undo/Redo. Menu page activation
tracks the page controller. Stop discards Play-mode edits and restores the authored scene.
Runtime changes happen in an isolated scene copy. Stop closes that player. A native scene
only creates behaviours registered for its explicitly authored components; an empty scene
has no automatic FPS player. Converted game scenes without an enabled PlayerController
also run without the game-player bootstrap.

In the Scene tab, RMB + WASD/QE moves the scene camera; Shift increases speed.
For 3D objects, choose **Rect (T)** and drag a bounds edge or corner to resize.
The opposite edge/corner stays anchored, with scale and position adjusted together.
Handles follow the object's local axes and actual mesh bounds (colliders are the fallback).
**Snap** uses the grid step for dimensions; one undo restores the authored resize.
Multi-selection uses a shared pivot between selected root objects. Move, rotate, scale,
and Rect transform the group in one undoable gesture; selected children follow their
selected parent once. Hold Shift while dragging to bypass snapping and use finer mouse
control. **Collisions** uses temporary oriented geometry bounds, including meshes without
colliders, and sweeps the full move so thin walls cannot be skipped. Sphere, capsule,
and complex mesh shapes use conservative bounds; this tool does not simulate physics.

Click the view cube's top/side faces to align the camera. Use **Persp / Ortho** below
the cube or **Perspective / Orthographic** in the toolbar to change projection.
The mouse wheel zooms an orthographic view while preserving its direction.

In 2D UI mode, wheel zooms around the pointer and middle mouse pans. Drag rectangles,
eight resize handles, or anchor grips. Rectangles align against anchors, other
objects, canvas edges, and quarter/center canvas guides while moving or resizing.
Hold Ctrl for free dragging; Alt+drag the center circle
to adjust the pivot. A normal drag at the center moves the rectangle. Legacy menu bindings can be
deactivated and reactivated; native scene objects can be deleted. The inspector uses bottom-left coordinates,
positive Y upward, smart anchor/pivot adjustment, a 4x4 preset grid and stretch offsets.
**Shift** with a preset sets pivot; **Alt** also sets position. Raw Edit disables compensation.
Ctrl+S saves; Ctrl+Z/Y undo/redo. Unsaved scenes prompt before switching or closing.
Window docking and the last scene are stored per project in Local AppData/BrutalForge.

## Create another game

In Rider, install the workspace integration once with
`./Tools/Build-RiderPlugin.ps1 -Install`, then restart Rider. Right-click the **Games**
solution folder, choose **New BrutalForge Game…**, and enter a name. It creates
`Games/<Name>` and groups Game, Player and Editor under that game's solution folder.
See [the Rider integration](Tools/BrutalForge.Rider/README.md).

The same template can also be used through the command line:

```powershell
./tools/New-Game.ps1 -Name MyGame
./tools/Run-Editor.ps1 -Project Games/MyGame/game.project.json
# Or run the generated Player and Editor projects directly in Rider.
```

The template creates independent Game, Player and Editor projects, a solution, a project
manifest and a native scene with a camera, rotating cube and UI text. The example component has an editable speed
property and uses Space to pause its rotation. It contains no
You're Here Again movement, HUD, weapons or automatic player spawning. A module registers
its own component behaviours through IGameModule/ComponentRegistry. The generated Editor
launcher uses the shared editor, rather than copying its source into the game.

A standard dotnet-new template is also supplied in Templates/EmptyGame. When creating a
project outside this repository, pass its EngineRuntimeProject/EngineEditorProject/EngineAssetCookingTargets template
parameters, or use New-Game.ps1, which writes the correct relative engine references.

## Asset storage and import boundary

`game.project.json` declares content, the player project and ordered scenes. Scenes and prefabs
use flat, sorted JSON with stable entity/component IDs, explicit parent links and preserved
sibling ordering. Unknown properties survive editing and saving. The editor and player use
generated FlatBuffers caches; publishing ships compiled copies of these assets. JSON sources
and schemas belong in Git; `.cache/`, `.build/` and `.bfbin` outputs do not. See
[asset storage](Engine/ASSET-STORAGE.md) and [scene semantics](Engine/SCENES.md).

Native source and converted data use **Engine.** identifiers rather than upstream API type
names. The offline import normalizer runs after every source export. The supplied
UnityReferenceCode checkout and Games/YoureHereAgain/Tools/UnityPort remain upstream reference/import code and
are not compiled or shipped by engine, editor or game projects. They necessarily retain the
upstream API names. Inactive editor source is archived in Porting/legacy-editor-source.zip.

## Build and verify

```powershell
./Build-Game.ps1 -SmokeTest
./Build-Game.ps1 -LevelCount 3 -SmokeTest -Zip
./Build-Game.ps1 -RuntimeIdentifier linux-x64 -SmokeTest
./Build-Editor.ps1 -SmokeTest
./Build-Game.ps1 -Project Games/MyGame/game.project.json -SmokeTest
```

The game player supports standalone Windows x64 and Linux x64 builds; the editor remains
Windows-only. `-SmokeTest` runs the built player and therefore must run on the matching OS
and architecture. Linux builds include the bundled native runtime libraries, but require a
working desktop/OpenGL environment and system graphics drivers. The optional Steamworks
plugin currently supports Windows x64 only, so Steam integration is unavailable in Linux
builds.

These produce fresh standalone folders in artifacts. The player build includes
.NET and its content, and excludes editor assemblies. Managed dependencies are bundled into
the player executable to reduce loose DLLs; native libraries and optional plugins are
distributed alongside it. Trimming is disabled so reflected game components and assets remain
available.
The editor needs a .NET 10 SDK to
compile a project's player on Play. Run tools/Test-Workspace.ps1 for the regression suite.

The editor provides **File > Build Player... > Normal Build...** and **First 3 Levels...**.
Choose an output folder; the three-level option writes a fresh subfolder there.

`-LevelCount 3` creates a separate three-level campaign build, keeping the menu/startup
scenes and shared assets. Later levels are removed from its campaign, scene catalog and
published files; the source project remains unchanged. `-Zip` also creates a shareable ZIP.

Both build types follow the project's referenced-content rules, retaining scene dependencies
and explicit roots for assets loaded by name. Unused exports and editor/source-only data
are omitted from published content. See [the size and asset audit](Porting/ASSET-USAGE.md).
Each build gets a `<build folder>_DoNotIncludeWhenShipping` folder *beside* it with
`asset-usage-report.json` (retained and omitted files; authored assets are preserved), the
texture and audio cook reports and the PDB debugging symbols. Archive it internally; it is
outside the build folder, so uploads never include it.
To audit the full project:

```powershell
dotnet run --project Engine/BrutalForge.Cli -c Release -- audit-assets Games/YoureHereAgain/game.project.json .build/asset-usage-report.json
```

This is an engine/editor foundation, not complete Unity feature parity. Native scene
presentation currently covers basic meshes/cameras/text and registered game behaviours.
General-purpose asset authoring, live runtime-inspector editing, full UI styling/world-space
canvas support, animation tooling and every source-game behaviour remain further work.
The existing game's migration status is tracked separately in [Porting/STATUS.md](Porting/STATUS.md).
Potential, legally gated package interoperability work is tracked in [TODO.md](TODO.md); it
does not imply general Unity package compatibility.
# Audio and plugins

OpenAL Soft is the packaged default audio backend. Open **Project > Package
Manager** for the plugin catalog, optional FMOD adapter and custom registries.
Select a backend in game Audio settings or editor Preferences > Audio.
See [plugins and audio backends](Engine/PLUGINS.md) for packaging and SDK setup.

### Engine packages

State machines are part of `BrutalForge.Runtime`, in the
`BrutalForge.Runtime.StateMachines` namespace. The graph editor is part of
`BrutalForge.Editor`. See [state machines](Engine/STATE_MACHINES.md).

Steamworks is optional: install it in Package Manager, add `steam_api64.dll` from
your SDK, and configure your App ID in `ProjectSettings/steamworks.json`.
See [Steamworks setup and supported services](Plugins/BrutalForge.Steamworks/README.md).

Post processing can be edited through **Project → Post Processing**. The scene view previews chromatic aberration, soft blur, distance blur, exposure and tone mapping (Original, Linear, Reinhard or ACES). Save writes `Assets/Game/Rendering/post-processing.json`, which is included in both build profiles; start Play again to load saved defaults. Motion blur uses camera reprojection and is visible in Play or the standalone game. World effects render before weapons, the grapple, damage feedback and HUD, so those stay sharp.

The in-game **Options → Graphics** page includes Motion Blur and Chromatic Aberration sliders (0 disables each), saved with the other player options. Editor scales multiply these player intensities. Distance blur starts at 500 and reaches a one-pixel radius at 1,000 units, using the original profile's Gaussian distance and radius defaults; Soft Blur adds an optional whole-screen softness.
