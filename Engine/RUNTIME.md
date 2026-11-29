# Shared runtime and game adapters

See [runtime input and frame phases](INPUT.md) for shared action snapshots, component callbacks, pointer capture and host lifetime.

New games reference `BrutalForge.Runtime.csproj`. The runtime has no dependency on
You're Here Again, its editor extension, or the import tools. Shared APIs are public,
so a different game assembly can use them without `InternalsVisibleTo`.

See [dependency injection](DEPENDENCY-INJECTION.md) for service registration and lifetimes.

Scene behaviours may implement `ISceneRenderBehaviour.Draw(origin, size)` to draw
custom 2D content in the ScenePlayer's active ImGui window. `SceneWorld.Draw` invokes
active, enabled behaviours after scene geometry, including paused frames. Bounds
use ImGui logical screen pixels. Keep simulation in `Update`; render callbacks only
present state. This hook is used by TerrariaLikeFactoryGame's cellular sand prototype.

The Content Browser's **New Asset** menu creates Events, Scenes, Materials, Animation Clips, Animator Controllers/Overrides, State Controllers and discovered C# `CodeAsset` implementations. Source-based assets such as images, audio, fonts and meshes are imported from files. Event signals require subscribers; see [events and button connections](EVENTS.md) for creation, button assignment and listener examples.

See [rendering and loading](RENDERING-AND-LOADING.md) for static batching, shader uniform caching, binary scene loading and performance checks.

See [navigation](NAVIGATION.md) for the engine-loaded ground navmesh, air octree and hybrid path queries, concurrent search ownership, volume data and the editor's bounds/cell/connection visualization.

## Native numerics

Engine, game, editor, plugins, templates and regression code use `Brutal.Numerics`: `float2`, `float3`, `float4`, `floatQuat`, `float3x2` and `float4x4`. Assimp's external API still returns framework numeric structs; `BrutalForge.Import.AssimpNumerics` converts them immediately at that boundary. Engine/runtime data does not carry framework vectors or matrices.

Use `AssetReferenceSerialization.Options` / `ValueOptions` or `CodeAsset.JsonOptions` for JSON numeric values. `NativeNumericsSerialization` preserves the existing X/Y/Z/W and M11…M44 coordinate schema and excludes computed swizzle properties. Scene payloads, assets and states share these converters; legacy saved numeric type names resolve to the native types. Imported field metadata uses `float2`, `float3`, `float4`, `floatQuat` and integer `int2`/`int3`/`int4` kinds; readers still accept the old `Vector`, `Vector2/3/4`, `Vector2/3/4Int` and `Quaternion` names.

The ImGuizmo bridge uses explicit row-major stack spans through `NumericsInterop`. Native matrix M11…M44 are properties, so do not take their addresses or assume field storage layout. Rendering and physics consume native matrices directly without framework/native bit casts. These changes do not establish a measured speedup; verify allocation and rendered-output behavior with the regression checks.

## Built-in component classes

`Scenes.BuiltinComponents.All` maps built-in serialized IDs to C# classes and authoring factories. Field-backed components generate defaults from their C# initializers through `ComponentDocument.CreateTemplate<T>()`; they do not need class-owned `Type` constants or `Template()` methods. The catalog keeps existing engine IDs compatible and resolves full C# names and short names. The editor uses this same catalog.

The classes are `Scenes.Transform`, `Camera`, `Light` and `RendererComponent`; `UI.RectTransform`, `Canvas`, `CanvasGroup`, `Text`, `Button`, `Image`, `AnimatedImage`, `Panel`, `Outline`, `Toggle`, `Dropdown`, `Slider`, `ProgressBar`, `Binding`, `Repeater` and `ScrollView`; `Audio.AudioSource` and `AudioListener`; and `Navigation.NavigationVolume`.

All 23 registered built-in component definitions now hold their authored settings in annotated C# fields. None declares a `Type` constant, `Template()` method, document constructor, or manual property read/write wrapper. Load with `ComponentDocument.Load<T>(component)` after initializers run, edit the fields, then call `SyncToDocument()` before saving the owning scene/prefab. Accessing `Document` also flushes current fields. Assigning a field does not update document strings immediately; calling `SyncFromDocument()` explicitly reloads external document edits. Parameterless construction creates independent defaults. `Text` is an example with no authored constructor, type constant or template factory.

`[JsonSerialization]` opts fields/properties into `ComponentDocument` persistence. For generated access, authored members must be public or internal; private authored members are not currently supported. Missing values preserve C# initializers. Nested settings and arrays/lists serialize inline; `[Serializable]` nested classes and value types also support public mutable fields. Asset-typed members automatically store stable catalog IDs. Use `[JsonSerialization(false)]` to embed an independent asset snapshot in its owner, or `[JsonSerialization(true)]` on a `ComponentDocument` member such as `Text` to make it assignable by stable scene-component ID. An ordinary `Text` field remains inline, which is why `Button.Label` needs no override. The same rules apply to arrays and scene-behaviour authoring. Native vector, quaternion and matrix fields are supported. `OnAfterDeserialize()` runs after each explicit load. Avoid requesting `Document` in per-frame logic: use the C# fields, then serialize at an authoring/save boundary.

The runtime, game, and validation projects use the `BrutalForge.Generators` incremental source generator to emit typed member accessors, factories, and metadata for components, CodeAssets, scene behaviours, and nested settings types. Scene authoring, CodeAsset settings, generated JSON metadata, and the serialized-collection inspector use those schemas without reflecting over authored members; the game and audio runtime also use generated member-injection plans for `[Inject]` members without requiring partial classes. Component classes remain declarative and keep the same document format. Projects that define CodeAssets or authored components must reference the generator. Reflection remains in compatibility paths for ungenerated types and in other systems not yet migrated, including event payloads, native numeric coordinate serialization, and some editor catalogs; unregistered `[Inject]` types still use the legacy plan builder.

`Button.Label` is an inline `Text`, independent of scene attachment, shown under the inspector's Text foldout and consumed by the UI host. Set its content and style directly through `Label.Content`, `Label.FontSize`, etc. Typed `HoverSound` and `ClickSound` references can override the UI model's default clips; hover audio fires once on pointer entry, while clicks fire on activation. Click settings live in the reusable `ClickBindingSettings` object; `[JsonSerialization(Flatten=true)]` preserves the existing flat click records through the generic serializer. Legacy flat button settings still load; nested label settings are written on save. The editor creates the nested record only when a field is edited. Existing content is not bulk rewritten.

Vertical and horizontal layout-group spacing is authored in the canvas reference-resolution space. `UiLayoutSystem` scales vertical spacing by the resolved canvas Y ratio and horizontal spacing by its X ratio, so anchored boxes remain proportional on expanded screens. The game UI host already routes every prefab through this shared layout calculation; game code supplies values and actions without duplicating screen-scale math.

`ComponentStorage` handles the existing native geometry/import layouts at the shared load/save boundary: `ComponentDocument.Load<Transform>(entity)` binds its native transform node, `RectTransform.From`/`Write` delegate persistence to the same serializer, imported light modes remain numeric, navigation bounds remain six numbers, and renderer arrays retain their `.Array.size`/`.Array.data[i]` fields. `RendererComponent` settings are fields too; editor/import operations live in its separate authoring partial and generate missing values from those fields. These adapters contain storage-shape rules, not a second set of defaults. These data classes do not acquire scene update callbacks. Script behaviours use `SceneBehaviour` and `ComponentRegistry`; public editable fields and explicit private `[JsonSerialization]` members support inline settings in the scene authoring pipeline too.

`SceneBehaviour.Construct()` / `ISceneBehaviour.Construct()` runs once per attachment after authored values, injected services, scene queries and collider binding are available, before the first `Start()`. Initially inactive components also construct; disabling/re-enabling repeats `Start`/`Stop`, not `Construct`. Data-only nested settings use normal field initializers and `OnAfterDeserialize`, since they have no scene attachment. Component registry loading accepts full or unambiguous short CLR names alongside custom registered IDs.

`Engine.Rigidbody` is a registered engine `SceneBehaviour`, not untyped importer data. `ComponentRegistry` includes it automatically. The scene applies its authored mass, damping, gravity, kinematic and constraint fields before asking the registered `IRigidbodySource` for a backend body. `Construct`, `Start` and `Stop` then own its normal component lifecycle; disabling the component disables its body. The scene prepares this body before collider binding so the collider adapter binds the dynamic body instead of creating a duplicate static body.

Image, animation, background/cross and audio references are typed `Sprite?`, `Sprite[]`, `MeshAsset?` and `AudioClip?` fields resolved by the catalog passed to `Load<T>`. Use `image.Sprite`, `animation.Frames` and `audioSource.Clip` directly; documents retain asset IDs. Legacy space-separated frames, pipe-separated dropdown options and audio clip aliases load/save through shared compatibility adapters. The owning host controls playback, rendering and navigation baking. Run `--component-serialization-test`, `--builtin-components-test`, `--ui-components-test` and relevant UI/scene checks after serialization changes.

Asset settings can use C# objects directly, on public fields or properties:

```csharp
using BrutalForge.Runtime.Assets;
using BrutalForge.Runtime.Scenes;

[AssetReference] public GameObject? particlePrefab;
[AssetReference] public AudioClip? sound;
```

`GameObject` represents a prefab asset; `particlePrefab.Instantiate()` returns an independent,
detached `SceneDocument` for that prefab. It does not attach an object to a running world.
`AudioClip` supplies its playback path and duration, `Sprite` supplies its authored sprite data,
`Material` supplies resolved `GameMaterial` settings through its `Settings` property,
and `StateController.ApplyTo(controller)` creates fresh controller states for each actor.
Custom asset classes inherit `CodeAsset`
and provide public parameterless constructors. References may use an abstract asset family
or a concrete implementation, including arrays/lists and members in nested settings.
For example, `[AssetReference] public AttackEmitter[] Emitters {get;set;}=[];` uses the
game's `AttackEmitter` family and loads the concrete authored emitter instances.

The editor infers catalog filters from these types and uses the same filters for pickers
and drag/drop. `CodeAsset.AssetType` supplies a custom family's catalog name, so existing
names such as `Weapon` remain valid for the `WeaponAsset` class. Each named content asset
is an instance of its C# class; it does not need a separate class per asset.
Serialization stores stable IDs, including nested references, rather than copying referenced
asset settings. Runtime observations marked `[JsonIgnore]` are omitted.

`GameAssetCatalog.Load<T>(id)` loads a typed asset and caches its identity within that catalog. Catalog assets can carry comma-separated `tags`. Edit them in the Content Inspector or with `SetTags(id, tags)`. `FindByTag(tag)` queries records and `LoadByTag<T>(tag)` resolves typed assets through the same cache; matching is case insensitive. Tagged assets and their transitive dependencies survive referenced packaging unless explicitly excluded. Tags are preserved in compiled catalogs; editing tags requires source JSON. `ReloadImports()` refreshes catalog records and tags.
Use `CodeAsset.ReadResolved<T>(document,catalog)` when reading an unsaved data document
that contains references. Register the catalog with `services.AddSingleton(catalog)` for
scene behaviours; `SceneWorld` resolves their references before `Start`. The game registers
its map's catalog when initializing scripts. `[AssetReference]` requires an asset class;
explicit string type names and string members are no longer supported in C# authoring.
Existing saved reference IDs remain compatible. Controller state documents use
`CodeStateAuthoring.ApplyResolved(controller,document,catalog.ResolveAsset)` to load typed
state settings, including attack assignments and audio arrays.

| Namespace | Shared systems |
| --- | --- |
| `BrutalForge.Runtime.Assets` | Asset catalogs and mounts, materials, mesh decoding, baked first-person model formats |
| `BrutalForge.Runtime.Animation` | Curve sampling, object animation tracks, skeletal rigs, pose blending and baked animation clips |
| `BrutalForge.Runtime.Rendering` | Hierarchical/skinned models, billboards, scene surfaces, GPU mesh buffers and render targets, static lighting bakes |
| `BrutalForge.Runtime.Physics` | Jolt simulation ownership, character query resources, collision triangles, bounds and BVH queries |
| `BrutalForge.Runtime.Diagnostics` | Short-lived world-space ray, wire-sphere and sphere-cast debug gizmos |
| `BrutalForge.Runtime.Logging` | Runtime log categories and typed diagnostic filters |
| `BrutalForge.Runtime.Scenes` | Scene documents, component lifecycle, geometry/material/collision data and coordinate conversion |
| `BrutalForge.Runtime.DependencyInjection` | Project containers, scene scopes, constructor and optional member injection |
| `BrutalForge.Runtime.Navigation` | Navigation volumes, graphs and geometry baking |
| `BrutalForge.Runtime.Audio`, `.Input`, `.UI` | Audio playback/events, input devices and shared UI infrastructure |

For example, a game can create `JoltWorld` with its own gravity and call
`StepSimulation(deltaTime)`, and build collision from triangles with `CreateStaticGeometry`.
It owns the bodies and behaviours it adds and disposes
them before disposing the world. `SceneGeometry` contains shared render and collision
data; a game may derive its own scene class with game-specific spawn and interaction data.
`SceneMeshBuffer` and `RenderTarget` require a current OpenGL context.

`SceneGeometryLoader` is the shared scene/level import boundary. It loads either version-1 `scene` or `level` documents, refreshes linked prefabs, resolves meshes and materials, builds render surfaces and collider geometry, partitions dynamic Rigidbody geometry, calculates bounds and loads baked lighting. Games subclass it only for game policy such as player spawn selection, actor-owned rendering, source activation and extra authored objects. Do not duplicate mesh, material, collider or Rigidbody import logic in a game level importer.

`JoltWorld.CreateQueryBox` creates a sensor on `QueryLayer`, isolated from static and moving simulation bodies. `QueryLayers` filters native raycasts and broad-phase overlaps to these bodies; `QueryRaySettings` is world-owned. `TriggerLayer` can detect static, moving and query bodies, with `TriggerLayers`/`TriggerBroadPhase` available for continuous queries; trigger bodies do not collide with one another. Games create sensor bodies, bind them to scene components for trigger callbacks, maintain their transforms and remove/destroy them when actors stop. The world reserves capacity for 16,384 bodies, including simulation geometry and query bodies.

Use `DebugGizmos.Ray`, `WireSphere`, and `SphereCast` for temporary world-space query visualization. Gizmos are queued only while `DebugGizmos.Enabled` is true; the game renderer draws them with depth testing. For optional diagnostic logs, register a typed `DebugLogFilter` once and pass it to the existing `LogCategory` methods. Filters start disabled; interpolation is skipped internally while a filter is disabled. The editor discovers their IDs and controls emission and Console visibility in **Window > Debug Filters**. Editor Play forwards the gizmo and category settings to the player process.

```csharp
private static readonly DebugLogFilter PhysicsQueries=DebugLogFilters.Register("Physics/Queries");
DebugConsole.Runtime.Info(PhysicsQueries,$"Ray hit {bodyId}.");
```

You're Here Again's `Gameplay/World` adds enemies, pickups, doors, elevators, portals,
checkpoint rules and its imported-level interpretation. `Gameplay/Presentation`
composes the shared rendering APIs with those actors, weapons and particles.
`Gameplay/Audio` maps the game's sound cues and authored clips to shared audio playback.
These adapters stay in the game because their policies are specific to it; there is
no remaining `YoureHereAgain.Engine` namespace or engine source folder in the game.

## Positional audio routing

`AudioEvents.SpatialPositionResolver` optionally maps a listener/source pair to an apparent source position before distance culling and playback. It is scene-owned configuration and survives `AudioEvents.Clear`; clearing still invalidates queued sounds, voices, and loops through the event revision. Games can implement portal or other spatial routing through this hook without adding game dependencies to the engine. `SetPositionalLoop` adds a world position and maximum range while retaining `SetLoop`'s keyed ownership and stop semantics.

`AudioEngine` retains the original positions of active positional sounds and re-evaluates the resolver each update. Backends may implement `IAudioSpatialVoice.SetPosition` to move playing voices without restarting them. OpenAL implements it, updates positional loops, and silences sources beyond their authored maximum range. Music, previews, and non-positional UI sounds retain their original routing. Validate generic playback with `--audio-test` and `--audio-backend-test`; the game's `--portal-interactions-test` checks scene routing, moving voices, closure/reopening, and cleanup.

`SceneGeometryLoader.LoadDocument(path, document)` builds geometry from an in-memory authoring document. It does not save the document or start a scene runtime. `PrefabPreviewAssets` stores build-generated prefab thumbnails as ordinary catalog textures; `Find` exposes their asset references and `Load` decodes their pixels for reusable UI. A game-specific render hook bakes them after asset cooking; the generated texture catalog remains independent of editor assemblies.

`Runtime.Authoring.EmbeddedAuthoring` is an optional factory boundary for in-game creator tools. The player launcher registers a trusted implementation; Runtime does not reference authoring libraries. The original editor implementation lives in `BrutalForge.Authoring`, with a game-specific host profile in `YoureHereAgain.Authoring`. Both standalone and embedded hosts use the same tools. See [Shared authoring host](BrutalForge.Authoring/README.md).

Automatic component discovery through `ComponentRegistry.RegisterAssembly` and `RegisterModule` requires a generated authoring schema. Module initializers run before discovery so those schemas are available even for dynamically loaded assemblies. Private runtime adapters may implement `ISceneBehaviour` for contact dispatch without becoming addable components or editor templates. Explicit factory registrations remain supported. `--component-discovery-test` checks both discovery paths and builds an isolated editor component catalog while loading Rift Hopper.

## Scene simulation and physics settings

Project settings > **Physics** holds 3D gravity, 2D gravity and the fixed timestep above the layer matrix; `PhysicsSettings.Current` reads them. A world takes its gravity when it is created (`PhysicsWorld.Gravity`), so restart Play after changing it. Projects without saved values use -9.81 and 1/60 s.

`SceneSimulation` (Physics) owns a running level: static collision, `EntityBodies` (rigidbodies, hinges, moving colliders), `SceneColliders` and the scripts. Each fixed step runs scripts, `BeforePhysics`, physics, portal transfers and transform sync, the scripts' `ISceneAfterPhysics` phase, then `AfterPhysics`. A player that registers a `SceneSimulation` gets `PlayerWorldService` (stepping; simulation runs only when every `IPlayerSimulationGate` agrees). With a `SceneRenderer` it also gets `PlayerRenderService`, which draws through `IPlayerView` (by default the scene's first enabled Camera) and captures the editor's Scene view.

A game draws its own content (actors, weather, first-person weapon) with `SceneRenderFeature` classes passed to `new SceneRenderer([...])`; You're Here Again lists its own in `Presentation/GameRendering.cs`. Game content and its components stay in the game: the engine holds only generic passes and submission (particles, trails, projectile instancing, ribbons, shadows).
