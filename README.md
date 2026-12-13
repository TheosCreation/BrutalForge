<p align="center">
  <img src="Engine/BrutalForge.Runtime/Branding/engine-icon.png" alt="BrutalForge logo" width="128">
</p>

<h1 align="center">BrutalForge</h1>

<p align="center">
  <b>A native C# game engine and editor for .NET 10, built for programmers and AI coding agents.</b><br>
  Plain C# and text files. A built-in MCP server. Tests for every feature.
</p>

<p align="center">
  <a href="https://github.com/TheosCreation/BrutalForge/releases"><img alt="Latest release" src="https://img.shields.io/github/v/release/TheosCreation/BrutalForge?include_prereleases&label=download"></a>
  <a href="https://discord.gg/RXtXguPNsE"><img alt="Discord" src="https://img.shields.io/badge/Discord-join%20the%20community-5865F2?logo=discord&logoColor=white"></a>
  <img alt=".NET 10" src="https://img.shields.io/badge/.NET-10-512BD4?logo=dotnet&logoColor=white">
  <img alt="Platforms" src="https://img.shields.io/badge/games-Windows%20%7C%20Linux-informational">
  <a href="LICENSE"><img alt="License: MIT" src="https://img.shields.io/badge/license-MIT-green"></a>
  <a href="https://github.com/TheosCreation/BrutalForge/stargazers"><img alt="GitHub stars" src="https://img.shields.io/github/stars/TheosCreation/BrutalForge?style=social"></a>
</p>

<p align="center">
  <a href="https://github.com/TheosCreation/BrutalForge/releases"><b>Download</b></a> ·
  <a href="https://discord.gg/RXtXguPNsE"><b>Discord</b></a> ·
  <a href="#getting-started"><b>Getting started</b></a> ·
  <a href="https://deviousdevs.co.nz/brutalforge/docs/api/"><b>Script Reference</b></a> ·
  <a href="https://github.com/TheosCreation/BrutalForgePlugins"><b>Plugins</b></a>
</p>

<!-- Hero media: put a 10-20 second editor GIF or screenshot here, for example
<p align="center"><img src="docs/media/hero.gif" alt="Building a level in the BrutalForge editor" width="900"></p>
-->

## Highlights

- **Plain C# and text.** Code is C#. Scenes, prefabs, materials, input and settings are JSON with
  stable IDs, so you can diff, merge, review and test them like source code.
- **Built for AI coding agents.** The built-in [MCP server](#coding-agent-mcp-server) lets Claude Code,
  Cursor, VS Code and other MCP clients inspect scenes, entities and assets, and make guarded edits.
- **A real editor.** Scene editing, prefabs, an animator preview, play mode and local multiplayer
  testing, with brush-based (CSG) level building from the CSG plugin.
- **Batteries included.** Jolt physics, ground navmesh and air octree navigation, lightmap baking,
  skinned animation, particles, UI, and OpenAL audio.
- **Plugins.** [BrutalForgePlugins](https://github.com/TheosCreation/BrutalForgePlugins) adds Steamworks,
  RakNet networking, a lobby relay, Opus voice, terrain, FMOD, Steam Audio and Box3D.
- **Decoupled by design.** The runtime never references the editor, a plugin or a game, and games
  ship as their own Windows or Linux x64 players.

BrutalForge is early and actively developed; see [Status](#status) and
[why BrutalForge](#why-build-with-brutalforge). Questions, feedback and showcases are welcome on
[Discord](https://discord.gg/RXtXguPNsE).

| | |
| --- | --- |
| **Script Reference** | <https://deviousdevs.co.nz/brutalforge/docs/api/>: every public engine type and member, generated from the XML documentation comments |
| **Engine guide** | [Subsystem documentation](#engine-guide) further down this page: runtime, scenes, input, events, rendering, assets, scripting, plugins and more |
| **Plugins** | <https://github.com/TheosCreation/BrutalForgePlugins>: CSG, terrain, Steamworks, networking, voice, FMOD, Steam Audio, Box3D |
| **Community** | [Discord](https://discord.gg/RXtXguPNsE): help, feedback, devlogs and games made with BrutalForge |

## Getting started

Download the Windows x64 installer or portable editor ZIP from
[GitHub Releases](https://github.com/TheosCreation/BrutalForge/releases). The
[release quickstart](tools/EngineRelease.README.md) covers project creation with the .NET 10 SDK.
Download the separate source ZIP to develop the engine itself.

To prepare a release, run `pwsh -File tools/Build-EngineRelease.ps1 -Version 0.1.0` from a Windows
checkout with the C++ build tools below. Build the installer with
`pwsh -File tools/Build-EditorInstaller.ps1 -Archive .build/EngineRelease/BrutalForge-0.1.0-win-x64.zip`.
Push a version tag such as `v0.1.0` to build the installer, ZIPs, and checksums and publish them as the latest GitHub release
(tags with a suffix such as `v0.2.0-preview.1` publish as prereleases). The same tag publishes the documentation.
Use **Engine release** in GitHub Actions to run it manually for an existing tag; it replaces the assets and publishes a draft.

### 1. Requirements

- Windows 10/11 x64. The editor is Windows-only; games also build for Linux x64.
- [JetBrains Rider](https://www.jetbrains.com/rider/) 2026.3 or later.
- The rest is checked and, with your confirmation, installed by `Setup.bat`:
  the .NET 10 SDK, Git, and the Visual Studio 2022 C++ build tools with CMake (used for the
  editor's small native gizmo library). Installs use `winget`.

### 2. Clone and run Setup.bat

```powershell
git clone https://github.com/TheosCreation/BrutalForge
cd BrutalForge
.\Setup.bat
```

Close Rider before running it. `Setup.bat` (which runs `tools/Setup.ps1`):

1. Checks for the .NET 10 SDK, Git and the C++ build tools, offering to install what is missing.
2. Clones [BrutalForgePlugins](https://github.com/TheosCreation/BrutalForgePlugins) into `Plugins/`.
3. Builds and installs the BrutalForge Rider plugin, which adds **New BrutalForge Game…** and
   **New BrutalForge Plugin…** to the Solution Explorer's right-click menu.
4. Writes `BrutalForge.slnx` with the engine, every plugin and every game.
5. Builds the engine and editor once, restoring all packages.

It is safe to run again; finished steps are skipped. Options: `-Yes` (accept all installs),
`-SkipPlugins`, `-SkipRider`, `-SkipBuild`.

### 3. Open BrutalForge.slnx in Rider

Start Rider and open `BrutalForge.slnx`. Right-click in the Solution Explorer and choose
**New BrutalForge Game…** to create `Games/<Name>` with its Game, Player and Editor projects;
Rider gets run configurations for each. Run the game's **Editor** configuration to open it in
the BrutalForge editor, or **Player** to play it.

From the command line instead:

```powershell
./tools/New-Game.ps1 -Name MyGame
./tools/Update-Workspace.ps1
./tools/Run-Editor.ps1 -Project Games/MyGame/game.project.json
```

### Solutions and repositories

- `BrutalForge.slnx`: **the one to open.** Generated by `tools/Update-Workspace.ps1` and ignored
  by Git: the engine plus every project in `Plugins/` and `Games/`, with a solution folder per
  plugin and per game. Run the script again after cloning into `Plugins/` or `Games/`, or after
  adding projects outside Rider (the Rider actions update the open solution themselves).
- `BrutalForge.Engine.slnx`: the engine only, tracked in Git; the generated solution starts from it.

`Plugins/` and `Games/` are ignored by this repository so each can be its own repository cloned
into place. Keep your games in a repository of their own (it can be private):

```powershell
git clone <your-games-repo> Games
./tools/Update-Workspace.ps1
```

Projects in them reference the engine by relative path, for example
`../../../Engine/BrutalForge.Runtime/BrutalForge.Runtime.csproj` from `Games/MyGame/Game`.

## Repository layout

| Path | Responsibility |
| --- | --- |
| `Engine/BrutalForge.Runtime` | Scenes, asset/model loading, animation/skinning, rendering, lighting/navigation baking, Jolt physics, audio, input, UI and player hosting |
| `Engine/BrutalForge.Editor.Contracts` | Editor and scene-preview extension interfaces for games and plugins |
| `Engine/BrutalForge.Authoring` / `BrutalForge.Editor` | Shared editor library / standalone editor executable |
| `Engine/BrutalForge.Importing` | Reusable model and asset importer |
| `Engine/BrutalForge.Cli` | Creates games and plugins from `Templates/`; asset audit, cook and migration commands |
| `Engine/BrutalForge.Mcp` | MCP server for coding agents ([guide](#coding-agent-mcp-server)) |
| `Templates/` | `EmptyGame` and `Plugin` templates |
| `tools/` | Setup, build, import, workspace and Rider integration scripts |
| `Plugins/` | The [BrutalForgePlugins](https://github.com/TheosCreation/BrutalForgePlugins) repository, one folder per plugin with its projects and tests. Ignored here |
| `Games/` | Your games, usually their own repository. Ignored here |

The runtime has no reference to the editor, any plugin or any game, and the engine builds
without `Plugins/` and `Games/`. The editor loads a project's optional preview extension from
its manifest. Players do not reference editor, file-dialog or Assimp import code. See
[the runtime boundary](#shared-runtime-and-game-adapters). Build outputs and intermediate files
go to the ignored `.build` folder.

## Create a game

The template creates independent Game, Player and Editor projects, a solution, a project
manifest and a native scene with a camera, rotating cube and UI text. The example component
has an editable speed property and uses Space to pause its rotation. A module registers
its own component behaviours through `IGameModule`/`ComponentRegistry`. The generated Editor
launcher uses the shared editor rather than copying its source into the game. Write gameplay
as scene scripts; see [Scene scripts](#scene-scripts) and the
[Script Reference](https://deviousdevs.co.nz/brutalforge/docs/api/).

`Templates/EmptyGame` is also a standard `dotnet new` template. Outside this repository,
pass its `EngineRuntimeProject`/`EngineEditorProject`/`EngineAssetCookingTargets`/`EngineInstalledPluginsTargets` parameters,
or use `New-Game.ps1`, which writes the correct relative engine references.

## Create a plugin

Plugins extend the engine and editor without changing them: new components, scene geometry,
editor tools and menus, audio or physics backends, platform services. They live in the
[BrutalForgePlugins](https://github.com/TheosCreation/BrutalForgePlugins) repository (cloned into
`Plugins/`), one folder per plugin; its README lists the existing ones. That is the place for
new plugins: fork it and open a pull request, or keep your own plugins repository the same way.

Create one with **New BrutalForge Plugin…** in Rider, or:

```powershell
dotnet run --project Engine/BrutalForge.Cli -- new-plugin BrutalForge.Water Plugins
./tools/Build-PluginPackage.ps1 -Plugin Plugins/Water/BrutalForge.Water -InstallProject Games/MyGame
```

This creates `Plugins/Water/BrutalForge.Water` (an `IEnginePlugin` entry point, an example
component and the `plugin.json` manifest) and `Plugins/Water/BrutalForge.Water.Editor` (an
`IEditorPlugin` with a menu item). Put its checks in `Plugins/Water/Tests` and its documentation
in `Plugins/Water/README.md`. `Build-PluginPackage.ps1` builds it, writes the `.bfplugin` archive
and catalog entry, and can install it straight into a game; editor builds package every plugin
automatically. Enable it in the editor under **Project > Package Manager**. Once it is installed, a Debug
build of the game's Editor project (or of `BrutalForge.Editor`, for every game under `Games/`) also builds
the plugin from `Plugins/` and refreshes the installed copy (`Engine/BrutalForge.InstalledPlugins.targets`),
so running the editor picks up plugin changes.

A plugin can be pure C#, or wrap existing libraries:

- **NuGet packages:** add a `PackageReference` to the plugin project and list the package's
  assemblies in `plugin.json` so they ship in the package:
  `"packageFiles": ["Some.Library.dll"]`.
- **C/C++ libraries:** build the native library (or take a prebuilt one), put it in the plugin
  folder, for example `ThirdParty/win-x64/water.dll` and `ThirdParty/linux-x64/libwater.so`, list
  it in `packageFiles`, and call it from C# with `[LibraryImport]`/`[DllImport]`. The CSG
  (Manifold) and Box3D plugins work this way. A library users must supply themselves, such as an
  SDK runtime with its own licence, goes in `runtimeFile`/`runtimeFiles` instead, as FMOD and
  Steamworks do.

To share it, publish the package on GitHub and add it to the community list; everyone then sees it
in their Package Manager. See [Plugins and audio backends](#plugins-and-audio-backends) for the manifest,
package format and registries.

## Contribute to the engine

Engine work (runtime, editor, importer, CLI, templates, tools) happens in this repository:
fork it, make the change on a branch and open a pull request. Keep the
[architecture boundaries](#shared-runtime-and-game-adapters): the runtime must not depend on
the editor, plugins or games, and anything specific to one plugin belongs in that plugin.
Follow the [contribution rules](#contributing) for formatting and documentation comments; they
also feed the [Script Reference](https://deviousdevs.co.nz/brutalforge/docs/api/), which is rebuilt
and published from `master` by `.github/workflows/script-reference.yml`.

## Editor

- **Layout.** Tabs dock anywhere and can be dragged outside the main window, including Game.
  Docking and the last scene are remembered per project.
- **Hierarchy.** Delete, F2 rename, Ctrl+D duplicate and right-click actions, with Undo/Redo.
  Ctrl/Shift-click multi-selects; the Inspector then edits shared fields together. Drag to
  reparent while keeping world transforms. Drop an object into Content to make it a prefab.
- **Scene view.** RMB + WASD/QE flies the camera (Shift for speed); middle-drag pans it. Move, rotate, scale and Rect
  (T) tools work on single objects and groups, with grid snapping (hold Shift to bypass) and an
  optional **Collisions** mode that stops moves at other geometry. The view cube aligns the camera
  and switches perspective/orthographic.
- **UI editing.** Drag rectangles, resize handles and anchors with snapping to anchors, siblings
  and canvas guides; Alt+drag moves the pivot. The Inspector has anchor presets and stretch offsets.
- **Animation.** Double-click a clip to edit keys in a dopesheet or curves view, record transform
  changes, and preview on a selected object.
- **Play.** Builds and runs the game in its own process, shown in the Game tab. Pause, step and
  stop; while playing, the Hierarchy and Inspector show the live scene and edits apply to it. Stop
  restores the authored scene.
- **Saving.** Ctrl+S saves; unsaved scenes prompt before switching or closing.

## Asset storage

`game.project.json` declares content, the player project and ordered scenes. Scenes and prefabs
use flat, sorted JSON with stable entity/component IDs, explicit parent links and preserved
sibling ordering. Unknown properties survive editing and saving. The editor and player use
generated FlatBuffers caches; publishing ships compiled copies of these assets. JSON sources
and schemas belong in Git; `.cache/`, `.build/` and `.bfbin` outputs do not. See
[asset storage](#editable-assets-and-compiled-caches) and [scene semantics](#project-and-scene-data).

## Build players

In the editor, use **File > Build Player...** and choose Windows or Linux and an output folder.
From the command line, publish the game's Player project; asset cooking, plugin staging and the
player layout run as part of any publish:

```powershell
dotnet publish Games/MyGame/Player/MyGame.Player.csproj -c Release -r win-x64 --self-contained -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=false -o artifacts/MyGame-win-x64
dotnet publish Games/MyGame/Player/MyGame.Player.csproj -c Release -r linux-x64 --self-contained -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=false -o artifacts/MyGame-linux-x64
```

Players build for Windows x64 and Linux x64; the editor is Windows-only. Linux builds include
the bundled native runtime libraries but need a working desktop/OpenGL environment.
The optional Steamworks plugin currently supports Windows x64 only.

A player build includes .NET and its content and excludes editor assemblies. Managed
dependencies are bundled into the player executable; native libraries and enabled plugins are
distributed alongside it. Trimming is disabled so reflected game components and assets remain
available. The editor needs a .NET 10 SDK to compile a project's player on Play. A game can add
its own build profiles (for example a demo with fewer levels) that run a script from the game
folder; see the `profile` entries of `game.project.json`.

Builds keep scene dependencies and explicit roots for assets loaded by name; unused exports
and editor/source-only data are omitted. Each build gets a
`<build folder>_DoNotIncludeWhenShipping` folder *beside* it with `asset-usage-report.json`,
the texture and audio cook reports and PDB debugging symbols, so uploads never include it.
To audit a whole project:

```powershell
dotnet run --project Engine/BrutalForge.Cli -c Release -- audit-assets Games/MyGame/game.project.json .build/asset-usage-report.json
```

## Status

BrutalForge is an actively developed engine and editor foundation, not complete Unity
feature parity. Native scene presentation covers meshes, cameras, text and registered game
behaviours; general-purpose authoring, full UI styling/world-space canvases and animation
tooling are still growing.

## Why build with BrutalForge?

BrutalForge is a C# game engine and editor built around a practical idea: the tools
should help you spend more time making your game and less time fighting your workflow.
It is not a claim of complete Unity feature parity. It is an alternative for developers
who value a focused, inspectable engine and control over their project.

### Spend less time sorting through noise

**Ever run the game and find the console buried under messages from systems you are not
working on?** BrutalForge's debug filters let you switch registered debug-log categories
on or off, so you can focus on the output that matters to the issue you are investigating.
The editor console also supports collapsing duplicate messages and clearing on Play.

### Work with more than one prefab

**Ever wanted to inspect or edit two prefabs side by side?** Open a prefab in its own
window and keep it available while you work in another. This makes comparing setups and
moving between related assets less disruptive than repeatedly closing and reopening the
same document.

### Choose when code recompiles

**Ever had a code change interrupt a play session at the wrong time?** Compilation
behavior is configurable. By default, BrutalForge watches C# files in the player project
and its project references, then compiles after you return focus to the editor. You can
instead compile when a watched file changes, even while the editor stays focused, or
turn automatic compilation off and compile manually.

When you compile during Play, the current game process is stopped, rebuilt, and restarted.
That gives you a fresh run with your code changes, but resets gameplay state; it does not
preserve the current playthrough. Manual compilation is also available from the editor.

### Build the game before the visuals

**Want to prove the gameplay before you have finished the art?** Start with the generated
game template and build your rules and behavior in C#. The engine and editor are separate
from the game project, and the player does not need to reference the editor. You can
develop the game foundation first and connect authored scenes, prefabs, models, UI, and
other content as it becomes available.

### Keep the engine, editor, and game decoupled

The shared runtime does not depend on the editor or on any game. The editor
works with game projects through shared runtime contracts and an optional project preview
extension. This separation helps keep game-specific rules in the game and reusable systems
in the engine.

### Make and inspect changes in context

BrutalForge's editor includes a hierarchy, inspector, content browser, scene and UI editing,
and Play controls. During Play, you can inspect the running scene and apply supported
inspector edits; stopping Play discards those runtime edits and restores the authored scene.
Prefab and hierarchy workflows include creating prefabs from scene objects, editing
hierarchy relationships, and Undo/Redo for supported operations.

The editor also includes animation timeline tools for previewing and editing supported
transform tracks, along with scene and UI canvas manipulation tools. These workflows are
part of the project rather than a requirement to launch the game player.

### Start a separate game project

Create a game from the supplied template through the Rider integration or command line.
It creates separate Game, Player, and Editor projects, with a working native scene to build
on. The generated editor uses the shared editor rather than copying its implementation
into each game.

### Test every feature

**Want to know a change did not break something three systems away?** Games, plugins and the
engine are ordinary .NET code with no closed runtime in the way, so you can write automated
checks for anything: component logic, scene and prefab loading, physics, navigation, UI
bindings, serialization, asset cooking and full player builds. A check is a small console
project that references your game or plugin and the engine; it loads project and scene
documents, runs the simulation and asserts on the results, and checks that need rendering open a
hidden window. Scenes, prefabs and assets are text (JSON), so fixtures diff cleanly in Git. The
engine and plugins are developed this way: every plugin keeps its checks in
`Plugins/<Area>/Tests`, and CI can run the same executables.

### Built for AI coding agents

BrutalForge is designed to be easy for AI assistants to work on, not just people:

- **Built-in MCP server.** `BrutalForge.Mcp` lets MCP clients (Claude Code, Cursor, VS Code and
  others) inspect a project directly: project info, asset search, scenes, entities and component
  defaults, plus guarded saved-file edits. See [Coding-agent MCP server](#coding-agent-mcp-server).
- **Everything is text.** Code is C#, and scenes, prefabs, materials, input and project settings are
  JSON with stable IDs, so an agent can read, diff and edit them like source code.
- **Documented APIs.** XML comments on public types feed IDE hover help and the
  [Script Reference](https://deviousdevs.co.nz/brutalforge/docs/api/); this README holds the
  architecture guide, and `AGENTS.md` gives agents the repository's rules.
- **Verifiable changes.** Agents can build from the command line and run the same automated checks
  as you, so their work is tested rather than guessed.

### Know what you are adopting

BrutalForge is an actively developed engine, not a drop-in replacement with every Unity
feature or package. Some general-purpose authoring and runtime features are still in
development, and project-specific behavior may need to be implemented in your game. The
benefit is a focused foundation whose runtime/editor boundary and project code are yours
to understand and extend.

See the [project overview](README.md) for setup, project structure, workflows, and current
limitations.

# Engine guide

How the engine's systems fit together. The [Script Reference](https://deviousdevs.co.nz/brutalforge/docs/api/)
documents every public type and member; this guide covers what the API listing does not.

- [Shared runtime and game adapters](#shared-runtime-and-game-adapters)
- [Scene scripts](#scene-scripts)
- [Dependency injection](#dependency-injection)
- [Project and scene data](#project-and-scene-data)
- [Runtime input and frame phases](#runtime-input-and-frame-phases)
- [Events and button connections](#events-and-button-connections)
- [Environment rendering and document loading](#environment-rendering-and-document-loading)
- [Editable assets and compiled caches](#editable-assets-and-compiled-caches)
- [Navigation: ground navmesh, air octree, and debugging](#navigation-ground-navmesh-air-octree-and-debugging)
- [State machines](#state-machines)
- [Animation and Animator previews](#animation-and-animator-previews)
- [Plugins and audio backends](#plugins-and-audio-backends)
- [Player settings, startup screens, and credits](#player-settings-startup-screens-and-credits)
- [Discord Rich Presence](#discord-rich-presence)
- [Shared authoring host](#shared-authoring-host)
- [Coding-agent MCP server](#coding-agent-mcp-server)
- [Contributing](#contributing)

## Shared runtime and game adapters

A game references `Engine/BrutalForge.Runtime/BrutalForge.Runtime.csproj` (plus the
`BrutalForge.Generators` analyzer) and implements `IGameModule`. The runtime does not depend on
the editor, plugins or any game, and its APIs are public.

| Namespace | Systems |
| --- | --- |
| `BrutalForge.Runtime.Scenes` | Scene documents, components, behaviours, lifecycle, geometry and collision data |
| `BrutalForge.Runtime.Assets` | Asset catalogs and mounts, typed assets (`CodeAsset`), materials, meshes |
| `BrutalForge.Runtime.Rendering` | Scene renderer, render pipelines, GPU buffers, render targets, static lighting |
| `BrutalForge.Runtime.Physics` | Jolt simulation, rigidbodies, colliders, queries; `SceneSimulation` |
| `BrutalForge.Runtime.Animation` | Curves, skeletal rigs, clips, animator controllers |
| `BrutalForge.Runtime.Navigation`, `.Spatial` | Navmesh, octree flight, path following |
| `BrutalForge.Runtime.Audio`, `.Input`, `.UI`, `.Events` | Audio playback, input actions, UI components, event buses |
| `BrutalForge.Runtime.DependencyInjection` | Project containers, scene scopes, `[Inject]` |
| `BrutalForge.Runtime.Plugins` | Plugin manifests, package manager, plugin loading |

**Engine runs the player.** `PlayerApplication` opens the window, adds `EngineServices`
(plugins, input, audio and music) and runs the frame. A game registers services from
`IGameModule.ConfigureSession`; it does not write its own loop. A registered `SceneSimulation`
is loaded and stepped by the engine (`PlayerWorldService`, gated by `IPlayerSimulationGate`) and
drawn by `PlayerRenderService` through the game's `IPlayerView` (by default the first enabled
Camera). Each fixed step runs scripts, physics and transform sync, then `ISceneAfterPhysics`
components. Gravity and the fixed timestep are project settings (**Project Settings > Physics**,
`ProjectSettings/Physics.json`; default -9.81 and 1/60 s).

A game draws its own content with `SceneRenderFeature` classes passed to `new SceneRenderer([...])`.
Game rules, actors and presentation stay in the game; the engine holds the generic systems. Features can
draw views into textures before the camera pass (`RenderViews` with `DrawOffscreenView`: portals, mirrors,
security cameras), bind surfaces whose material uses a registered shader (`DrawsSurface`, `BindSurface`,
`SurfaceDrawn`), add lights that shine through an aperture (`AddLights`, `AddApertureLight`) and finish a
view (`SceneDrawn`). Surfaces can morph with a registered blend shape (`SurfaceMorphs.Register`) weighted by
`SceneRuntimeState.SurfaceMorph`, and a `SceneSimulation` can move bodies right after each physics step
(`AfterPhysicsStep`, `DynamicBodies`).

**Numerics.** Use `Brutal.Numerics` (`float2/3/4`, `floatQuat`, `float4x4`) everywhere. Serialize
values with `AssetReferenceSerialization.Options` or `CodeAsset.JsonOptions`.

**Debugging.** `DebugGizmos.Ray`, `WireSphere` and `SphereCast` draw temporary world-space shapes.
Register log filters once and toggle them in **Window > Debug Filters**; disabled filters skip
message formatting:

```csharp
private static readonly DebugLogFilter PhysicsQueries = DebugLogFilters.Register("Physics/Queries");
DebugConsole.Runtime.Info(PhysicsQueries, $"Ray hit {bodyId}.");
```

## Scene scripts

Scripts derive from `SceneBehaviour`. Public fields and properties appear in the Inspector and
are saved with the scene; `[JsonIgnore]` hides one. Field initializers are the defaults.

```csharp
using BrutalForge.Runtime.Scenes;

public sealed class TimedSwitch : SceneBehaviour
{
    public float ResetSeconds = 2;

    public override void OnTriggerEnter(Collider other)
    {
        if (other.GetComponent<PlayerState>() == null) return;
        Collider!.Enabled = false;
        InvokeAfter(ResetSeconds, () => Collider.Enabled = true);
    }
}
```

Register it in your module, then add it to an object in the editor:

```csharp
public void Register(ComponentRegistry components) => components.Register<TimedSwitch>("MyGame.TimedSwitch");
```

**Lifecycle.** `Construct()` runs once per attachment, after saved values, injected services and
colliders are ready. `Start()`/`Stop()` run on every enable/disable; `Update(deltaTime)` runs each
simulation step. Clean up subscriptions in `Stop()`. Disabled components and objects get no
callbacks.

**Physics callbacks.** Trigger colliders call `OnTriggerEnter/Stay/Exit`; solid colliders call
`OnCollisionEnter/Stay/Exit`. Child colliders report to the nearest ancestor with scripts.

**Queries and helpers.** `GetComponent<T>()`, `GetComponentInChildren<T>()`,
`GetComponentInParent<T>()` and `FindFirstObjectByType<T>()` search the current scene.
`Service<T>()` resolves a registered service. `InvokeAfter(seconds, callback)` returns a
cancellable `ScheduledCall` that pauses while the owner is disabled.

**Optional interfaces.** `ISceneFrameBehaviour` (per rendered frame, also while paused),
`ISceneInputBehaviour` (before ordinary updates), `ISceneAfterPhysics`, `ISceneRenderBehaviour`
(custom 2D drawing) and `ISceneVisual` (submit visuals to the renderer).

**Built-in components** (`Transform`, `Camera`, `Light`, `Renderer`, UI components, `AudioSource`,
`NavigationVolume`, `Rigidbody` and more) are C# classes registered in
`Scenes.BuiltinComponents.All`. Their settings are fields with `[JsonSerialization]`; load with
`ComponentDocument.Load<T>(component)` and call `SyncToDocument()` before saving. Nested settings,
arrays, lists and native numerics serialize inline.

**Asset references.** Reference assets by type; the editor filters pickers and drag/drop from the
member type and saves stable IDs:

```csharp
[AssetReference] public GameObject? ParticlePrefab;   // a prefab; Instantiate() returns a detached copy
[AssetReference] public AudioClip? Sound;
[AssetReference] public Material? Surface;
```

Custom data assets derive from `CodeAsset` (public parameterless constructor) and appear in
**Content > New Asset**. `GameAssetCatalog.Load<T>(id)` loads and caches typed assets; assets can
carry tags (`FindByTag`, `LoadByTag<T>`).

### Hover documentation and the Script Reference site

Public engine APIs carry `///` XML documentation, so Rider shows it on hover, and
`tools/Build-ScriptReference.ps1` turns the same comments into the
[Script Reference](https://deviousdevs.co.nz/brutalforge/docs/api/) (`.build/ScriptReference/index.html`
locally). `.github/workflows/script-reference.yml` publishes it from `master`.

## Dependency injection

The runtime uses `Microsoft.Extensions.DependencyInjection`. Games own their registrations; the
engine owns container and scene lifetimes.

```csharp
public sealed class GameModule : IGameModule
{
    public void ConfigureServices(IServiceCollection services)
    {
        services.AddSingleton<SaveService>();  // lives until the game exits
        services.AddScoped<LevelState>();      // one per scene, disposed on unload
        services.AddTransient<PathRequest>();  // new on every resolution
    }
    public void Register(ComponentRegistry components) => components.Register<Door>("MyGame.Door");
}

public sealed class Door(SceneBehaviourContext context, LevelState level) : ISceneBehaviour
{
    public void Start() { }
    public void Update(float dt) { }
}
```

Prefer constructor injection. Existing objects can use `[Inject]` on fields, properties or
methods, optionally keyed (`[Inject("project")]` with `AddKeyed*`). Injection happens before
`Start()`; missing dependencies fail explicitly. Custom hosts can use `GameServices`,
`CreateScope()`, `Resolve<T>()` and `Create<T>()`.

## Project and scene data

`game.project.json` names the asset root, the player project and the ordered scenes; the first
enabled scene starts the game. Scenes and prefabs are JSON with entity and component maps keyed
by permanent IDs, explicit `parentId` links and sibling order, so renames never break references.

Native 3D scenes are right-handed and Y-up; rotations are quaternions (x, y, z, w). UI uses a
1920x1080 reference canvas with a bottom-left origin. Per axis:

```
size = parentSize * (anchorMax - anchorMin) + sizeDelta
min  = parentMin + parentSize * lerp(anchorMin, anchorMax, pivot) + position - size * pivot
```

The root Canvas sets the reference resolution and screen fit: **Fit Reference** keeps a fixed,
centred canvas; **Expand to Screen** grows the logical canvas so stretched elements reach the edges.

`IGameModule.Register` maps component IDs to classes. `SceneWorld` clones the authored scene,
starts active behaviours and stops them when disabled or removed. An empty scene has no
automatic player or camera; everything comes from authored components.

## Runtime input and frame phases

`InputManager` caches keyboard, mouse and gamepad state once per frame; components read named
actions from it, so every consumer sees the same snapshot.

```csharp
input.Bind("Jump", i => InputActionValue.Button(i.ActionDown("Jump")),
    gameplay: true, category: "Movement", defaultBindings: [[(int)GlfwKey.Space]]);
var jump = input.GetAction("Jump");   // Value, Down, Pressed, Released
```

Bindings normally come from an Input Actions asset named by `input` in `ProjectSettings/Player.json`
(also in Player Settings); `EngineServices` binds it into every `InputManager`. It supports button
paths, `1DAxis`/`2DVector` composites, sticks and mouse delta; maps named `Interface` or `Debug`
ignore gameplay gating. Actions are rebindable at runtime (`BeginRebinding`,
`ApplyActionBindings`, `ResetActionBindings`), and `InputRebindingActionUi` renders a rebinding row.

Use `GetSimulationAction` in fixed-step code: it keeps presses that happen between simulation
steps. `CapturePointer(window, true)` captures the mouse for look; read `MouseDelta`.

Each frame the host polls input once, calls `SceneWorld.UpdateFrame(dt)` (frame-rate work such as
mouse look, also while paused), then `SceneWorld.Step(dt)` for each fixed step (input phase first,
then behaviour updates). Persistent services live in `PlayerSession` and survive scene changes.

## Events and button connections

A Button's **On Click > Connection** chooses how it reaches code:

| Connection | What happens |
| --- | --- |
| Event Asset | Raises a named signal (`EventContext` arguments) that code subscribes to by asset ID |
| Function | Calls a public `void` method on a scene component or registered service |
| Event Bus | Publishes a typed `IEvent` struct with fields edited in the Inspector |
| String Action | Passes a string to the UI's game handler |

**Event assets.** Create one with **Content > New Asset > Event**, assign it to a button, and
subscribe in a script:

```csharp
public sealed class SignalReceiver : SceneBehaviour
{
    public string EventId = "paste-signal-id-here";
    private IDisposable? listener;
    public override void Start() => listener = World.Events.Subscribe(EventId, OnSignal);
    public override void Stop() => listener?.Dispose();
    private void OnSignal(EventContext context) { /* respond */ }
}
```

**Typed event buses.** Synchronous, in subscription order, by exact type. `ApplicationBus` lives
for the application; each scene gets its own `SceneBus`, closed when the scene ends. Add more with
`services.AddEventBus("InventoryBus")` and inject them with `[FromKeyedServices("InventoryBus")]`.

```csharp
public readonly record struct InventoryItemSelected(string ItemId) : IEvent;

bus.Subscribe<InventoryItemSelected>(OnItemSelected);
bus.Publish(new InventoryItemSelected("health-potion"));
```

Payload fields support strings, numbers, enums, nested structs, lists, dictionaries and object
references (saved as stable IDs). The same event and collection controls work on any component
field of type `EventBusBinding`. After adding event types or services, rebuild and use
**Refresh Event Types and Buses**.

**Functions.** Scene components are registered as targets automatically; services opt in with
`[EventTarget("inventory")]` and `dispatcher.RegisterTarget("inventory", instance)`. Animation
markers use the same Event Asset and Function connections; playback owners call
`clip.DispatchEvents(previousElapsed, elapsed, dispatcher, targetId)`.

**Value bindings.** Toggles, dropdowns and sliders bind to a public `bool`, `int` or `float`
property through **Value Binding**; a dropdown can take its labels from a `<Property>Options`
string array on the same target.

## Environment rendering and document loading

**Shaders.** Materials select one of the modes in `MaterialShaderNames.Supported` (lit, unlit,
retro, sprites, particles, parallax and others); `MaterialShaderNames.Normalize` maps older
labels. Games and plugins add their own with `MaterialShaderNames.Register` (surface mode, unlit,
colour property and inspector inputs) and read their inputs with `MaterialShaderNames.RegisterReader`
into `GameMaterial.Extensions`; a render feature binds them in `ApplyMaterial`.

**Renderer shaders.** The engine ships the 3D renderer's shaders (`world`, `post`, `sky`, `bloom`, `outline`,
`reflection-probe`, `particle-simulation`, `hud` and their lighting includes) in `Engine/BrutalForge.Runtime/Shaders`.
A game points `SceneRenderer.ShaderDirectory` at its own folder: a file there replaces the engine's file or include
of the same name. The world shader calls hooks in `surface-effects.glsl` / `surface-effects-vertex.glsl` and the post
shader calls `postEffects` in `post-effects.glsl`; the engine's versions add nothing, so a game adds its own surface
modes and full-screen effects by overriding just those includes. GLSL files can hold every stage in one file with `#stage vertex` / `#stage fragment`
sections and share code with `#include "BrutalForge/3d/lighting.glsl"`; includes resolve relative
to the file, then the engine shader root.

**Render pipelines.** A render pipeline asset chosen in Player Settings sets Forward or Deferred
rendering, the shading model, the real-time light limit (up to 32) and cascaded sun shadows. A
shading model is a GLSL file defining `shadingNormal` and `shadingDirect`; built-ins are Lambert,
Flat, Gouraud, Phong and Blinn-Phong, and a project can add its own.

**Static batching.** Compatible opaque geometry batches automatically by material in spatial
cells. Clear **Static Batching** on an object to keep it and its children separate. Moving or
hiding a batched object falls back to individual meshes.

**Outlines.** A `PixelOutline` component draws pixel-width outlines around opaque geometry,
optionally including the first-person view model.

**Wind and foliage.** Materials using the `Native/Foliage` shader sway in the level's `Wind` component
(direction, strength, gust speed and size, flutter). Each vertex bends by its texture V squared, so V = 0
roots stay planted and V = 1 tips move fully; **Wind Sway** on the material scales it. Foliage is not
outlined. The Terrain plugin's grass blades use it.

**Loading and cooking.** JSON stays the editable source; reads use a `.bfbin` FlatBuffers cache that
is rebuilt automatically when stale. Publishing writes binary-only documents, mipmapped and
BC1/BC3-compressed albedo textures, and Ogg Vorbis audio, keeping any asset whose quality would
drop. Reports go to the build's `_DoNotIncludeWhenShipping` folder. Opt out per project with
`textureCompression="none"` or `audioCompression="none"` on the `build/content` node.

## Editable assets and compiled caches

Project documents (scenes, prefabs, settings, catalogs, data assets) are `brutalforge.asset` JSON:
sorted keys, LF line endings and stable IDs, so they merge and diff cleanly in Git. Track JSON
sources and original binary assets (Git LFS for large ones); ignore `.cache/`, `.build/` and
`.bfbin`. Saves are atomic and a no-change save writes identical bytes.

```powershell
dotnet run --project Engine/BrutalForge.Cli -- migrate-assets Games/MyGame/game.project.json --dry-run
dotnet run --project Engine/BrutalForge.Cli -- cook-assets Games/MyGame/game.project.json [--output .build/cooked]
dotnet run --project Engine/BrutalForge.Cli -- audit-assets Games/MyGame/game.project.json .build/asset-usage-report.json
```

Publishing keeps content as individual files with a `content.json` manifest of sizes and SHA-256
hashes; the catalog (`assets.json`) maps IDs to paths and assets load on demand.

### Content directories and mods

A mod is a folder under `Assets/Game/Mods/<mod-id>/` with a `mod.json`, an `assets.json` and the
files it adds or replaces. It mounts at startup and never runs code. Replacing an existing asset ID
must be listed in `overrides`:

```json
{ "format": "brutalforge.mod", "version": 1, "id": "example.mod", "name": "Example Mod",
  "priority": 10, "overrides": ["asset-id-to-replace"] }
```

Mods apply in priority order. `BrutalForge.Cli package-mod <mod> <Mods folder>` cooks a mod for
binary-only distribution.

### Optional C# mod support

Games can reference `Engine/BrutalForge.Modding/BrutalForge.Modding.csproj` to load trusted local
C# mods. The game chooses when to call `CodeMods.Load` and which local directory it reads.
Keep that directory separate from downloaded content. Each mod folder contains a
`code-mod.json` with `format` set to `brutalforge.code-mod`, `version` set to `1`, the entry DLL
filename in `assembly`, and the full name of an `ICodeMod` implementation in `entryType`.

Forward `RegisterComponents` after the game's component registrations. Call `ConfigureScene`
and `ConfigureSession` when building the corresponding DI containers, and call `SceneStarted`
after the live scene is ready. Game authors can expose their public game types and share
matching compile-time references and the schema generator with modders. Code runs in the
player process with the player's permissions. Restart the process to change loaded code.

## Navigation: ground navmesh, air octree, and debugging

`NavigationWorld` combines a ground navmesh (`.navmesh`, walking agents), an air octree (`.ocv`,
flying agents) and links between them. The engine loads it with the scene; components inject
`NavigationWorld`. `FindPath(start, goal, NavAgentType)` returns one route over both, with each
point's layer, and `NavPathFollower` follows it. `NavAgentType` sets walking/flying, radius, foot
offset and air cost, so hybrid agents prefer to walk.

To bake, select the scene's **Navigation Volume**, size its bounds (Rect tool or **Auto Size**),
set agent radius, height, slope, step height and cell size, and click **Build Navigation**. Both
layers bake in the background from the current scene. Overlays show bounds, octree cells,
walkable/blocked cells, links and the navmesh. Restart Play to use a new bake.

## State machines

Open **Window > State Machine** or double-click a state asset. States and conditions are separate
JSON assets; drag to arrange, connect ports, edit transitions, priorities, cooldowns and
conditions, and preview with timers and test events. **Save All** saves changed assets.

At runtime, create one `StateMachine` per actor and register behaviours and conditions in code:

```csharp
var machine = new StateMachine(initialStateId, ResolveStateOrCondition);
machine.RegisterBehaviour("PatrolState", new PatrolBehaviour());
machine.Context.Conditions["HasAmmoCondition"] = (settings, context) => weapon.Ammo >= settings.Integer("requiredAmmo", 1);
machine.Context.Target = target.Position;
machine.Step(deltaTime);
```

## Animation and Animator previews

Select an object with an `Engine.Animator` and choose **Open Animator** or **Edit Animation**.
The Animation window edits clips in a dopesheet or curves view and records transform edits from the
Inspector or gizmo. The Animation Controller window previews states, transitions and parameters on
a copy of the hierarchy, including skinned meshes; stopping restores the authored pose. Previews
do not run gameplay or animation events. Blend trees and extra layers are not previewed yet.

## Plugins and audio backends

Open **Project > Package Manager** to search every available plugin, filter
installed packages, install/remove packages and enable/disable project plugins. Downloads run in the
background; errors and unreachable registries are reported in the window.

The list combines these registries, most trusted first:

| Registry | Where | Contents |
| --- | --- | --- |
| Built in | `Engine/PackageRegistry/catalog.json` | Packages included with the engine (OpenAL Soft) |
| Local build | `.build/PackageRegistry/catalog.json` | Plugins built from a `Plugins/` checkout (editor builds and `Plugins/tools/Build-PluginPackages.ps1`) |
| BrutalForge Plugins | the latest [BrutalForgePlugins release](https://github.com/TheosCreation/BrutalForgePlugins/releases/latest) | The official plugins |
| Project | `ProjectSettings/plugin-registries.json` | Registries you add under **Registries** |
| Community plugins | [`community.json`](https://github.com/TheosCreation/BrutalForgePlugins/blob/master/community.json) in BrutalForgePlugins | Plugins made by the community, listed by pull request |

The default online registries come from `Engine/PackageRegistry/registries.json`. Community
plugins are marked in the list and are not reviewed: installing one runs its code in the editor
and player. A community entry cannot reuse the id of a plugin from a more trusted registry.

Under **Registries**, add another source: a GitHub repository as `owner/repo` (its latest
release's `catalog.json`), an HTTPS catalog URL, or a local `catalog.json`. A registry is a JSON
document with `version: 1` and a `plugins` array whose entries hold the plugin's `plugin.json`
fields plus `downloadUrl`, the SHA-256 `sha256` of the package and optionally `repository`.
Relative download URLs resolve against the catalog URL. Installs verify the checksum, the
package's own `plugin.json` and every archive path before extracting.

### Writing a plugin

Create one with **New BrutalForge Plugin…** in Rider or
`dotnet run --project Engine/BrutalForge.Cli -- new-plugin <Name> Plugins`. It creates
`Plugins/<Area>/<Name>` (an `IEnginePlugin` entry point, an example component and `plugin.json`)
and `<Name>.Editor` (an `IEditorPlugin`). Package it, optionally installing it into a game:

```powershell
./tools/Build-PluginPackage.ps1 -Plugin Plugins/<Area>/<Name> [-InstallProject Games/MyGame]
```

This writes `.build/PackageRegistry/<id>-<version>.bfplugin` and its entry in the local build
catalog. `IEnginePlugin.Initialize(PluginContext)` can register audio backends, 3D/2D physics
backends, platform services and scene geometry providers; editor plugins add menus, scene tools,
windows and settings sections. To share a plugin, see [Create a plugin](#create-a-plugin).

### Package format

A `.bfplugin` is a ZIP with `plugin.json` at its root: a stable id, version, plugin API version
(1), optional platforms, entry and editor assemblies, entry type and any separately supplied native
runtime (`runtimeFile`/`runtimeFiles`). Installs reject unsafe paths and oversized archives and
update `Packages/packages.lock.json` only after extraction succeeds. Track
`Packages/packages.lock.json` and `ProjectSettings/plugin-registries.json` in Git; downloaded
packages under `Packages/Installed` are ignored. Plugin changes apply on the next Play; published
players include only enabled plugins.

### Audio backends

OpenAL Soft is built in (Windows x64 ships `OpenAL32.dll`; `tools/Fetch-OpenAL.ps1` restores the
pinned files). WAV, Ogg Vorbis and MP3 decode in managed code. Optional backends such as FMOD are
plugins: install **FMOD Audio**, then **Add runtime DLL...** with `fmod.dll` from your own FMOD SDK.
Choose the backend in the editor's **Preferences > Audio** for Play, or in the game's audio options.
`AudioEvents.SpatialPositionResolver` lets a game reroute positional sound (for example through
portals) without engine changes.

## Player settings, startup screens, and credits

**Project > Player Settings** sets the product and company name, window size, render pipeline,
input actions, cursor shapes, Discord presence and the startup splash sequence; settings are saved
to `ProjectSettings/Player.json` and ship with the player. The BRUTAL splash always appears first
for at least three seconds; custom splashes (PNG, JPEG, BMP or TGA) follow, copied into
`ProjectSettings/SplashImages`. **Edit > Preferences** holds per-user editor settings (theme, UI
scale, font, navigation speed, console).

**Help > Credits and Licenses** lists third-party notices; players show credits on F12. Published
builds include `NOTICE.txt` and the `ThirdParty` folder; keep them with distributed builds.

## Discord Rich Presence

Presence talks to the local Discord client over IPC (no SDK, bot or secret). The editor uses its own
application and shows project, scene and play state; turn it off under **Preferences > Discord Rich
Presence**. Games start with presence disabled: enable it in **Player Settings > Discord Rich
Presence** with your game's Application ID. Update it from code:

```csharp
DiscordServices.SetState("Exploring the foundry");
DiscordServices.Current?.SetActivity(new DiscordActivity(Details: "Survival", State: "Wave 12"));
```

## Shared authoring host

`BrutalForge.Authoring` is the editor as a library; `BrutalForge.Editor` is a small launcher. A
player can embed the same tools for in-game level creation: register an `IEmbeddedAuthoring`
bridge, create `EditorApp(projectPath, scenePath, EditorHostOptions)` and call
`Draw(window, deltaTime)` inside the host's UI frame. `EditorHostOptions` restricts writable
content, the visible hierarchy and validation, and plugs in the game's viewport and component
registry. Embedded tools load no arbitrary DLLs; user content is data, not code.

Scene templates (`Assets/SceneTemplates/*.template.json`) appear under **Content > New Scene**; new
scenes copy the template with fresh IDs.

## Coding-agent MCP server

`BrutalForge.Mcp` is a local stdio MCP server that lets AI coding agents inspect a project. It reads
saved files through the engine's document and catalog APIs; it does not see unsaved editor changes
or control Play.

```powershell
dotnet build Engine/BrutalForge.Mcp/BrutalForge.Mcp.csproj -c AttackValidation
```

```json
{
  "mcpServers": {
    "brutalforge": {
      "command": "dotnet",
      "args": [
        "C:/path/to/BrutalForge/.build/bin/BrutalForge.Mcp/AttackValidation/net10.0/BrutalForge.Mcp.dll",
        "--project",
        "C:/path/to/BrutalForge/Games/MyGame/game.project.json"
      ]
    }
  }
}
```

| Tool | Behavior |
| --- | --- |
| `project_info` | Project identity, configured scenes, and capability flags |
| `list_assets` | Paginated catalog search by name, ID, path, or type |
| `inspect_scene` | Paginated entity/component summary and file SHA256 |
| `inspect_entity` | Entity document including saved component values |
| `component_template` | Built-in engine component list or typed defaults |
| `rename_entity` | Saved-file rename, guarded by the file's hash, with a backup |

The server is read-only unless started with `--allow-writes`. Writes require the `Sha256` from
`inspect_scene`, reject stale files and keep a backup under `.build/McpBackups`. Close the document
in the editor first; MCP edits do not enter editor undo history.

## Contributing

Join the [Discord](https://discord.gg/RXtXguPNsE) to discuss ideas, report problems or show what you
are building. Follow the repository `.editorconfig` (four spaces, braces on their own lines). Run
`dotnet format whitespace BrutalForge.Engine.slnx --no-restore` from the repository root; add
`--verify-no-changes` to check without editing.

Document public types and members with XML comments that describe behaviour: units, coordinate
spaces, return values, failure cases, threading and ownership where relevant. Explain why
non-obvious constraints exist. Update this guide when a change alters architecture, ownership,
persistence or host integration.

## License

BrutalForge is released under the [MIT License](LICENSE), Copyright (c) 2026 Devious Devs.

Third-party components keep their own licenses. BrutalForge is built on
[BRUTAL](https://github.com/ahwootech/BRUTAL) by Ahwoo Limited under the
[BRUTAL License v1.0](Engine/BrutalForge.Runtime/ThirdParty/BRUTAL/LICENSE.txt): games built with
BrutalForge must credit BRUTAL, show its logo before gameplay and ship its `NOTICE.txt`. Players do
all three by default. See [`NOTICE.txt`](Engine/BrutalForge.Runtime/NOTICE.txt) for other notices.
