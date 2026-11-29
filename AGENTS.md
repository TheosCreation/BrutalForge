# Working in HelloBrutal / BrutalForge

Starting context for coding agents. Trust the source and the user's latest instructions over this file.

## Working with Theo

- Carry clear requests through implementation and verification; don't stop at a plan or ask for confirmation on routine, reversible work.
- Inspect the repo before asking. Ask only when the answer materially changes the result or could lose work.
- Prefer simple, reusable classes and few meaningful settings. Editor workflows must support create, assign, edit, save.
- Final response: what changed, what passed, remaining limitations. Never claim tests you did not run.

## Protect the workspace

- Run `git status --short` first. The workspace holds unrelated staged/unstaged/untracked work; never reset, clean, stash, or overwrite it.
- Focused edits only. Don't reformat catalogs, regenerate unrelated files, or commit unless asked.
- Search with `rg` / `rg --files` (Windows PowerShell quoting, `rg -g` filters).
- Build and scratch output goes in `.build`. Never edit generated `.bfbin` files.
- Don't kill the user's editor/player for file locks; use a separate build configuration.
- No publishing, deploying, messaging, or destructive operations without authorization.

## Project map

Open `BrutalForge.slnx` in Rider (generated and Git-ignored: engine + plugins + games; regenerate with `tools/Update-Workspace.ps1`); `BrutalForge.Engine.slnx` is the tracked engine-only solution. .NET 10. Engine = BrutalForge, game = You're Here Again.

Three git repositories: the root is the public engine repo, which ignores `Plugins/` and `Games/`; `Plugins/` is the public BrutalForgePlugins repo (one folder per plugin: runtime, editor and `Tests/` projects, plus `Plugins/tools` packaging scripts); `Games/` is a private repo (all games, `Games/Tests`, game-only tools in `Games/YoureHereAgain/Tools`). Run `git` in the folder that owns the files you changed. The engine must build without `Plugins/` and `Games/`.

| Location | Responsibility |
| --- | --- |
| `Engine/BrutalForge.Runtime` | Scenes, assets, animation, rendering, physics, navigation, audio, input, UI |
| `Engine/BrutalForge.Authoring` / `BrutalForge.Editor` | Shared editor library / standalone launcher; implementation remains in Editor source files |
| `Engine/BrutalForge.Importing` | Reusable asset importer; tools/BrutalForge.Import is its CLI launcher |
| `Engine/BrutalForge.Editor.Contracts` | Game preview extension contracts |
| `Games/YoureHereAgain/Runtime` | Game rules, components, enemies, weapons, presentation |
| `Games/YoureHereAgain/Assets/Game` | Game assets and `assets.json` catalog |
| `Games/YoureHereAgain/Authoring` / `Editor` / `Player` | Embedded creator profile and shared game viewport / editor launcher / player |
| `Games/Tests/BrutalForge.Tests` | Executable regression checks selected by flags |
| `Plugins/<Area>` | One plugin: `BrutalForge.<Area>`, optional `.Editor` and `Tests/` |
| `tools` | Import, workspace, build and Rider integration utilities |

## Architecture rules

- Runtime must not depend on authoring, editor or game. Generic authoring must not reference a game. Players may opt into shared Authoring/Importing libraries for in-game creator tools; never reference editor/import executable launchers. See README.md, "Shared authoring host".
- Material shaders come only from `MaterialShaderNames.Supported` (normalize legacy via `MaterialShaderNames.Normalize`). See README.md, "Environment rendering and document loading".
- Components use the scene lifecycle (`SceneModule`, `[Inject]`, typed events); clean up in `Stop`. `Construct()` runs once per attachment after deserialization/injection, before Start. See `Games/YoureHereAgain/Runtime/Gameplay/README.md`.
- Input: bindings live in the Input Actions asset named by `ProjectSettings/Player.json` (`input`), bound by the engine (`EngineServices`); gameplay consumes via `PlayerInputController`. See README.md, "Runtime input and frame phases".
- The engine runs the player: `PlayerApplication` opens the host, adds `EngineServices` (plugins, input, `AudioManager`/`MusicManager`) and its frame services (input, inspection, audio, overlays/UI), and drives the game's `AddPlayerService` services from `IGameModule.ConfigureSession`. Games register services, not loops; `Game.cs` stays a launcher. A registered `SceneSimulation` (the game's `GameWorld`) is loaded and stepped by the engine (`PlayerWorldService`) and drawn by it (`PlayerRenderService`, through the game's `IPlayerView`); the game overrides hooks, gates the simulation with `IPlayerSimulationGate`, and puts post-physics work in `ISceneAfterPhysics` components. Gravity and the fixed timestep are Physics settings (`PhysicsSettings`, `ProjectSettings/Physics.json`).
- Native data assets (`MusicTrack`, `FootstepSet`, `ArrowStyle`, `WeaponAsset`) use typed references. `Rendering/post-processing.json` is the live renderer config. No `ScriptableObjects` folder.
- Built-in components: C# fields with initializers + `ComponentDocument.CreateTemplate<T>()`, registered in `Scenes.BuiltinComponents.All`. No `Type` constants, document constructors or `Template()` methods. Storage/legacy conversion lives in `ComponentStorage` / `ComponentLegacySerialization`. See README.md, "Shared runtime and game adapters".
- UI components (`Text`, `Button`, `Toggle`, `Dropdown`, `Slider`, layout groups) are C# typed; bind via `ValueBinding`; draw via `UiComponent.Draw(UiDrawContext)`. Layout spacing is scaled by `UiLayoutSystem`, not game code. See README.md, "Events and button connections".
- Numerics: `Brutal.Numerics` everywhere (`float2/3/4`, `floatQuat`, `float4x4`); `AssimpNumerics` only at the import boundary. Serialize with `AssetReferenceSerialization.Options` or `CodeAsset.JsonOptions`.
- Logging: `DebugConsole.<Category>.Warning($"...")` — pass interpolation directly, never preformat.
- UTF-8: `Brutal.Strings.Utf8` / `U8.Get(span, stackalloc ...)` / `ValueStringBuilder<byte>` for native text; avoid temporary managed strings. `U8.Get(string)` is thread-local and valid only until the next call. Examples: `C:/Users/Theo/Repos/BRUTAL/samples/Hello/`.
- Keep `System` APIs for files/JSON/tasks/reflection. Verify BRUTAL APIs against installed NuGet versions. Remove unused packages at source; never delete copied DLLs.

## Build and verify

```powershell
dotnet build Games/Tests/BrutalForge.Tests/BrutalForge.Tests.csproj -c AttackValidation -v quiet
dotnet .build/bin/BrutalForge.Tests/AttackValidation/net10.0/BrutalForge.Tests.dll --<flag>
dotnet run --project Games/YoureHereAgain/Editor/YoureHereAgain.Editor.csproj
pwsh -NoProfile -File Build-Game.ps1 -LevelCount 3 -SmokeTest   # packaging check (needs PowerShell 7)
```

- Flags live in `Games/Tests/BrutalForge.Tests/Program.cs`; `dotnet test` does not run them. `AttackValidation` avoids Debug assemblies locked by the editor. Outputs: `.build/bin/<Project>/<Configuration>/net10.0`.
- UI/GPU checks open a hidden window and need working graphics. Timing comparisons: `-c PerformanceValidation -p:Optimize=true`.
- Run the checks matching the area you changed (e.g. `--component-serialization-test`, `--builtin-components-test`, `--ui-components-test`, `--event-binding-test`, `--player-input-test`, `--static-batching-test`, `--brutal-text-logging-test`).
- Known pre-existing failures (do not suppress or weaken): `--source-runtime-test` (slam force), `--combat-test` (shotgun projectiles), `--ui-prefab-test` (legacy slider binding fixture), `--model-import-test` (missing `source-models.json`), `--authoring-drag-test`, and several stale fixture checks (`--enemy-death-playback-test`, `--boss-fidelity-test`, `--flexible-scene-test`, `--enemy-controller-ui-test`, `--content-inspector-test`, `--architecture-test`, `--asset-storage-test`). Report them separately if they block you.
- Script Reference: `powershell -ExecutionPolicy Bypass -File tools/Build-ScriptReference.ps1` → `.build/ScriptReference/index.html`. See README.md, "Scene scripts".

## Read deeper when relevant

- `README.md`: the Engine guide sections (runtime, rendering, input, events, scripting, animation)
- Plugin READMEs under `Plugins/<Area>/`; packaging in `Plugins/tools`. Plugins depend on the engine, never the reverse.
- `Games/YoureHereAgain/Runtime/Gameplay/README.md`, `.../Gameplay/Enemies/README.md`, `Games/YoureHereAgain/Assets/Game/Weapons/README.md`

Keep this file short. Record new rules here only when future agents need them; link details instead of duplicating.
