# Environment rendering and document loading

## GLSL source files

The renderer accepts separate stage files (`.vert`, `.frag`, `.comp`) so a material can replace only the fragment stage without copying its vertex stage. Each file may use quoted `#include "lighting.glsl"` directives; paths resolve relative to the file containing the directive, including nested includes. The OpenGL runtime expands includes with the source loader, and ShaderC file compilation uses that same resolver. Includes first resolve relative to the including file, then against the engine shader root. Reusable engine includes use the `BrutalForge/...` namespace, such as `#include "BrutalForge/3d/lighting.glsl"`.

One file can instead declare sections with `#stage vertex`, `#stage fragment`, or another `ShaderStage` name. Only the requested section is compiled, and includes within it are expanded normally. The game stores each pipeline (including compute) in one `.glsl` file; reusable functions shared between stages live in include files rather than being duplicated.

GLSL source can often share ordinary math and lighting functions across APIs, but OpenGL and Vulkan are not interchangeable shader targets: versions, resource bindings, coordinate conventions, and interface declarations can differ. Keep renderer-specific entry points or variants where needed; compiling with ShaderC for Vulkan does not make the current OpenGL renderer a Vulkan backend. Generic 3D helpers live under `Engine/BrutalForge.Runtime/Shaders/BrutalForge/3d`: `lighting.glsl` provides Lambert diffuse, spot-cone and quadratic-distance attenuation; `transforms.glsl` provides inverse-transpose normal transformation. Pass normalized normals and directions to the lighting helpers. The game's `world.glsl` includes those helpers along with `lighting.glsl` for its game-specific world/viewmodel lighting and retro dithering, and `world-noise.glsl` for its Forgotten surface noise.

Material shader names select native renderer modes. `MaterialShaderNames.Supported` is the authoritative list of 15 selectable modes: lit, unlit, retro, face, unlit/additive particles, sprites, parallax, rift edge/opening, static/cracked static and three Forgotten surfaces. The editor uses this fixed list; it does not discover executable shaders from imported shader assets, material labels or Unity shader source files. `MaterialShaderNames.Normalize` maps older labels to supported modes for loading and future imports. Unsupported imported effects use the ordinary lit surface fallback; properties still control texture, emission, transparency and other supported settings. Particle and sprite modes also select transparency, culling and blending defaults in `GameMaterial.Load`.

Imported text and skybox materials retain their atlas/cubemap references and material properties under `Native/Lit`. Their shader labels do not select the UI or sky rendering pipelines: UI text renders through native glyph coverage shaders, and sky rendering uses separate environment settings and cubemap data. There are no selectable TextMeshPro, imported postprocessing or Unity skybox implementations.

The object Inspector exposes **Static Batching** beside **Active**. Compatible environment geometry batches automatically; clear the checkbox to keep an object and its descendants separate. This writes the entity's `static` property and participates in ordinary scene save/undo. It does not change collision, object IDs, picking or gameplay components.

The game renderer combines opaque surfaces with the same material and winding in 64-unit spatial cells. An entity stays in one cell so a mesh split across multiple source surfaces cannot be duplicated by a later edit. World-space vertices, normals, UVs and lightmap UVs are retained. Animated/skinned objects, billboards, moving doors/elevators, portal surfaces, object-space cubemap materials, transparent surfaces and objects under gameplay behaviours keep individual meshes. Passive geometry and collider metadata do not prevent batching.

Batches retain member IDs. Hiding, transforming, changing a member's material or updating editor geometry causes the affected batch to fall back to individual meshes. Those GPU buffers are created on demand, and released with the map. This preserves live interactions without keeping a second copy of every mesh on the GPU. Each camera and portal view culls its own spatial batches. A large object can still produce a large bound; this does not add occlusion culling.

All world-shader uniform writes go through the renderer's typed value cache. Repeated material values skip driver calls; changed values still upload. The cache is cleared at frame start and on shader reload. Texture bindings and GL blend/cull state retain their existing ownership. New world-shader writes must use `WorldUniform`, including effects and overlays, to keep this cache coherent.

Lighting is chosen by a render pipeline asset (`RenderPipelineAsset`, `Engine/BrutalForge.Runtime/Rendering/RenderPipelineAsset.cs`), not an engine or editor setting. The project's Player Settings select one (Rendering > Render Pipeline, saved in `ProjectSettings/Player.json`; currently `Rendering/Pipelines/Default.renderpipeline.json`), and the game and the editor's Scene view both use it (`SceneRenderer.ProjectRenderPipeline`, set by each host); without one they render forward with the built-in Lambert model. A pipeline sets the rendering path (Forward or Deferred), the shading model, the real-time light limit (`MaxLights`, up to 32) and the sun shadows: on/off, distance, cascade count (up to 4) and split, per-cascade resolution, bias, softness and strength (`SceneRenderer.Shadows.cs`). A shading model (`ShadingModelAsset`) names a GLSL file that replaces `shading-model.glsl` when the world shader is built: it defines `shadingNormal(normal, position)` and `shadingDirect(normal, toEye, toLight)` (diffuse and specular), and may `#define SHADING_PER_VERTEX` to be evaluated per vertex. Built-ins live in `Assets/Game/Rendering/Shading` (Lambert, Flat, Gouraud, Phong, Blinn-Phong); a project adds its own by writing a GLSL file and a shading model asset. A model that fails to compile falls back to Lambert with a warning. Enabled, visible point and spot `Engine.Light`s (nearest to the camera first) light both paths through `lights.glsl`; baked surfaces keep their baked sun and add real-time lights. Deferred shading (`Games/YoureHereAgain/Runtime/Gameplay/Presentation/SceneRenderer.Deferred.cs`) writes opaque level geometry to a G-buffer (base colour, shading normal, emission + flags, world position, baked light) through extra `world.glsl` outputs; one full-screen pass of the same program lights it with `shadeWorld` (`lighting.glsl`), the function forward shading also calls, and the depth is blitted back so vertex-opacity overlays, actors, transparency, particles, weather and the viewmodel stay forward. Materials whose colour is not plain lighting (portals, static, cubemap rooms, unlit, Forgotten, faces, fabrication) and per-vertex models are finished in the G-buffer pass and copied through. Portal and probe views stay forward. `--deferred-shading-gpu-test` checks every built-in model compiles, deferred matches forward for each, and point lights light both paths; `--create-render-pipeline-assets` recreates the built-in assets.

Fullscreen shaders that generate geometry from `gl_VertexID` use their own empty vertex array. Sky and post-processing must not borrow the HUD vertex array: its enabled attributes can reference an uninitialized streaming buffer on the first gameplay frame and crash the graphics driver. `--first-frame-post-processing-test` checks the first composite, visible geometry and disposal without any preceding HUD upload.

Editor Play framebuffer capture uses `GpuFrameReadback`: a bounded ring of pixel-pack buffers with GPU fences. Queue copies from the intended read framebuffer, poll an older completed copy with a zero timeout, and keep the last editor image when none is ready. Do not immediately read the buffer just queued, which would restore the current-frame GPU stall. The helper preserves pixel-pack bindings/layout and exact RGBA8 pixels, returns each frame's own dimensions, and drops stale completed copies in favor of the newest. Dispose it on the owning graphics context before destroying the window. Synchronous `DrawView` readback remains available for screenshots and deterministic checks. Run `--gpu-frame-readback-test` for pixel, resize, ordering and state checks.

## Pixel outlines

A `PixelOutline` component (`Engine/BrutalForge.Runtime/Scenes/PixelOutline.cs`) on any object in a level outlines its opaque level geometry, following Doug Valenta's "Pixel-Perfect Outline Shaders for Unity" (Video Poetics, 2018). After the opaque pass (and the deferred resolve), `SceneRenderer.Outline.cs` draws each opaque map mesh again with `outline.glsl`: faces turned towards the camera are discarded ("Cull Front", decided per fragment from the triangle's plane oriented by its normal, because level surfaces are double-sided and their winding is unreliable), and every vertex moves along its clip-space normal by `Width` pixels of the rendered image (`normalize(clipNormal.xy) / screen * width * w * 2`). Meshes are not modified. **Smooth Normals** (default on) extrudes along normals averaged over coincident vertices, built once per mesh from its GPU buffer (`SceneMeshBuffer.BindOutlineNormals`, attribute 14), so hard-edged brushes stay closed; chunked terrain and posed meshes use their own normals. The hull uses the material's vertex snap, the view's fog and clip plane, and a slope-scaled polygon offset so it never covers the visible back faces of double-sided rooms and enclosures. **Viewmodel** (default on) also outlines the first-person weapon and hands (and the third-person body's arms): `SceneRenderer.DrawWeapon` records the opaque parts `DrawSourceVisual` draws and draws their hulls in the weapon's own projection. Their averaged normals follow the pose: GPU-skinned parts run the skinning kernel again on rest vertices with pre-averaged normals (`ComputeSkinning.DispatchOutlineNormals`), CPU-posed parts average the posed normals over coincident vertices each frame. Enemies, health and other pickups and solid scene props are outlined too (`BeginWorldOutlineScope` around their draws, once fabricated). Their parts share meshes re-posed per actor, so each hull is drawn right after its part (`DrawOutlineHull`), and rigid-part instancing falls back to per-part draws while outlined. Inside-out meshes (over 60% of their area facing their centre, `SceneMeshBuffer.IsOutlineShell`: rooms, mirrored imports such as the grapple point orb) are outlined with reversed normals. Billboards, sprites, holograms, cut-out, transparent and rift surfaces are not outlined. Disable the component or its object to turn it off; the renderer reads it every frame. The sandbox (`Levels/SecretLevel`) has one on its `Pixel Outline` object. Checks: `--pixel-outline-gpu-test` (previews in `.build/roof-sky/outline-*.ppm`), `--pixel-outline-viewmodel-gpu-test` (weapon and grapple hand, GPU and CPU skinning), `--pixel-outline-actors-gpu-test` (enemies, health pickup, grapple point; `--pixel-outline-preview <level.json> <entity name|pickup|enemy:Prefab> [width]` saves previews) and `--pixel-outline-editor-test` (the editor Scene view, not playing).

## Terrain chunks and level of detail

Terrain emits one `MapSurface` per component, split into `SurfaceChunk`s of up to 32×32 cells. Each chunk owns a contiguous vertex and index range; border samples repeat in each chunk. Chunked surfaces skip static batching and welding. `SceneMeshBuffer` uploads them as authored, so editor previews can replace vertex ranges in place. Mirrored placements keep counter-clockwise local indices and set `MapSurface.Clockwise`.

`ChunkedSurface` culls each chunk against every camera and portal view. Smooth-shaded chunks are grids that use geomipmapping: level L draws every 2^L-th sample, up to 32 cells per step. For each chunk and level, the selector measures the largest world-space distance between a full-detail vertex and the coarse triangle drawn over it. It chooses the coarsest level whose error projects below `SceneRenderer.TerrainLodPixelError` pixels (default 1.5; 0 draws full detail). Flat ground therefore collapses to one or two triangles per chunk at any distance.

Neighbouring chunks differ by at most one level. The finer chunk folds its odd border samples onto the coarser grid, so seams have no cracks or T-junctions. A cell stitched on two sides keeps a sliver triangle that is flat from above and closes its inner corner. Each grid size has precomputed index patterns for every level and all 16 neighbour combinations. A terrain shares one index buffer and draws each chunk with a base vertex. Flat-shaded terrain is chunked and culled, but always drawn at full detail, because faceted normals need their own vertices per level. Sculpt refreshes recompute the bounds and level errors of the touched chunks only. Hardware tessellation is not used: it would move the camera-relative PS1 vertex snap and per-vertex lighting as detail changed.

Terrain **Layers** are extra materials painted per cell (Paint tab, Materials). Unpainted cells use the component's Material. A terrain with layers emits one chunked surface per slot. Every slot keeps the full mesh's chunk ranges, with that slot's cells packed at the start of each range, so a paint stroke rewrites and uploads only the touched chunks (`PreviewSurfaces`). Layered terrain is culled per chunk but drawn at full detail, because the geomipmap patterns assume every cell of a chunk is drawn. Adding or removing a layer reloads the viewport once.

`--terrain-lod-test` renders 240 random level mixes on grids of several sizes, including non-power-of-two grids. It requires every interior edge to be shared exactly twice, no folded triangles, and exact area coverage. It also checks flat-ground collapse, detail recovery after a sculpt, per-chunk culling and mirrored winding. `--terrain-lod-gpu-test` renders a 256² hilly terrain at full and reduced detail from three cameras. In it, under 1% of pixels may differ by more than 40 per channel; 0.02% did on 2026-11-16. In the CPU sample, a corner camera at 1080p drew 26,520 of 131,072 triangles. Keep `--terrain-test`, `--terrain-level-test` and `--terrain-sculpt-preview-test` passing.

## Portal views

`Presentation/Views.cs` renders `PortalRift` openings as a tree of views. The camera is depth 0. Each open rift it sees gets a view through its pair (or a reflection when `mirror` is set), and those views can see further rifts up to each rift's `maxRecursions` (default 2). Views are collected breadth first with at most 4 children per view and 10 views per frame. They are drawn children first, so every opening samples a finished image. All views share the camera's screen space, so an opening samples its child at `gl_FragCoord`. Openings past the limit show a recent top-level image of the same rift, re-projected with the camera that stored it. If none was stored in the last 30 frames, they show the plain opening material.

Each view is limited to the opening's projected screen rectangle. That rectangle sets the scissor, the cleared area and a narrowed culling frustum. Openings under 4 pixels are skipped. An oblique near plane on the exit makes the GPU clip geometry behind it. Planes within 5 cm of the eye or at grazing angles keep the normal projection, and the shader clip plane applies in every case. Mirror views flip material face culling. Top-level views keep one target per rift; nested views borrow pooled targets that return to the pool once their parent is drawn.

After the camera pass, every opening is redrawn depth-only inside an any-samples query against the finished depth buffer. The next frame reads only finished results. Rifts that drew no pixels skip their view, and the opening shows the re-projected stored image. Unfinished results, and camera moves over 1 m or about 20 degrees, count as visible, so teleports never hide a rift. `SceneRenderer.PortalOcclusionCulling` turns this off. `skyboxOverride` replaces the sky material for everything seen through a rift and its nested views. `appearsInRecursions` off limits a rift to the real camera. Validate with `--portal-math-test`, `--portal-recursion-render-test`, `--plane-rift-render-test` and `--port-render-parity-test`.

## Void parallax

`Void_Parallax` loads its authored `_RoomInterior` cubemap and `_Tiling` through `GameMaterial.Load`; `ApplyGameMaterial` selects the interior-mapping branch of `world.glsl`. This follows the original `Assets/Materials/Parallax/Parallax.shadergraph`: rounded UV tiling, a unit-room ray intersection, and a final `(-1,-1,1)` cubemap-axis flip. The tangent frame is reconstructed from untiled source UVs and must preserve mirrored UV handedness. The original graph's disconnected Fresnel/reflection nodes do not contribute to its output.

Run `--void-shader-gpu-test` for rotated/mirrored faces against a diagnostic cubemap, and `--port-render-parity-test` for existing enclosure, portal, and scene rendering checks. The optional `LevelBoundaryStyle.DarkVoid` abyss is a separate effect.

The level-9 `TheVoid` contributes a camera-distance blackout to post-processing, reaching black at its damage radius and briefly retaining the contact fade across the recovery warp. A final full-screen black overlay follows the weapon and player layers so they cannot cover the consumed view. Its `M_fuzzball` `Native/StaticShader` material alpha-fades noisily toward the sphere silhouette from its authored rim settings; an empty `_NoiseTex` uses procedural normal-space noise. The textureless material still renders through the transparent pass when texture sampling is disabled. Keyhole `FaceMat` and `EmptyFace` use the native face surface mode; their wiggle, darkness, front/side strength and center properties are loaded from the material and applied in the game world shader.

## Binary loading

JSON remains the editable source. `AssetDocument.Save` builds its `.bfbin` cache; a read uses that cache when the source hash and compiler identity match. A missing, stale or corrupt cache is rebuilt from JSON. `AssetPipeline.CookProject` generates compiled documents, and packaging writes binary-only scene/asset files. `ResolvePath` finds a `.bfbin` peer when JSON is absent. No separate user conversion step is needed after saving a scene.

Referenced-content packaging follows IDs and paths inside serialized JSON settings as well as ordinary document properties. Native controller states store their settings in a JSON-valued `state` node; nested `CodeAsset` arrays use JSON-valued `field` nodes. `ReferencedContent` traverses object values and array elements before applying its scalar-reference/path checks, retaining transitive attacks, projectiles, emitters and audio. Property names and text merely mentioning an ID do not root an asset, and exclusions/ignored fields still apply. `--embedded-asset-references-test` verifies this through cooking, filtered catalogs and typed runtime loading; `--packaged-content-test <build>` also resolves the real packaged enemy states and controller attacks.

Failed gameplay initialization stops attached scripts and releases committed map bodies even when `CombatSystem` construction fails before assignment. `--map-load-failure-test` checks cleanup and a subsequent healthy load. `tools/Test-GameBuild.ps1` rejects logged load failures, verifies a menu-to-first-level transition, and renders each included campaign level for 120 frames from outside the build directory.

The cooker shares repeated FlatBuffer strings. The validated binary reader decodes each shared string offset once, then assembles private mutable records without emitting edit notifications during construction. Older binaries with the same schema/compiler identity still load. Document records use compact ordered property arrays and allocate child lists only when needed. Copies preserve independent nodes/properties and live edit notifications while sharing immutable strings. Cold reads hash the bytes already read; cached reads continue hashing the file so edits preserving file length and timestamps are detected. The bounded document cache still returns an independent tree to each caller.

## Albedo textures: draw order, mipmaps and build cooking

- Opaque map meshes draw from `OpaqueDrawOrder()`, a material-sorted copy of `mapMeshes`, so consecutive draws reuse cached uniforms. `mapMeshes` keeps load order because transparent tie-breaks and vertex-opacity blending depend on it. Set `opaqueDrawOrderDirty` whenever `mapMeshes` changes.
- `SceneRenderer.Upload` gives albedo textures a full mip chain with `GL_NEAREST_MIPMAP_NEAREST`. Plain images are mipped by the driver; cooked textures carry their own levels. Lightmaps opt out. Retro materials `texelFetch` level 0, so they are unaffected. `sampleAlbedo` selects the mip from the unsnapped UV (`textureGrad`), so `uTextureResolution` snapping does not pick tiny mips at texel edges. It also shortens the longer UV derivative to at most 4x the shorter (`maxMipAnisotropy`), so surfaces seen at a grazing angle (roads, floors) keep sharp mips further away.
- Referenced-content packaging (`AssetPipeline.PackageReferencedContent`) cooks images that are referenced *only* through a material's `_MainTex`/`_BaseMap`. They become BC1 (opaque) or BC3 (alpha) DDS with mips, deflated into a `BFTZ` container (`TextureImage.CookedMagic`).
  - The cooked file keeps the source path and extension, so catalogs, references and every `TextureImage.Decode` caller work unchanged.
  - Images with any other reference (UI, sprites, `data` documents, cubemaps, include/tag roots) ship unchanged, because their consumers may read RGBA pixels.
  - Images whose level-0 PSNR is below `TextureCooker.MinimumPsnr` (35 dB) also ship unchanged.
  - Results go to `texture-cook-report.json` in the build's diagnostics folder (`<build>_DoNotIncludeWhenShipping`, beside the build).
  - Opt out with `textureCompression="none"` on the project's `build/content` node.
  - Check: `--texture-cook-test`.
- Referenced-content packaging also cooks WAV clips to Ogg Vorbis (`AudioCooker`, quality 0.5, about 160 kbit/s stereo) under the source path and extension; `AudioDecoder.Decode` sniffs the Ogg magic.
  - A cooked clip must decode to exactly the source's frames (loops stay seamless) and within `AudioCooker.MinimumSnr`; clips that fail, or shrink by under 10%, ship unchanged.
  - Output is deterministic, so unchanged clips upload no Steam delta. Results go to `audio-cook-report.json` in the build's diagnostics folder.
  - Opt out with `audioCompression="none"` on the project's `build/content` node.
  - Check: `--audio-cook-test`.

## Enemy spawn preparation

`EnemySpawners` prepares the distinct prefabs referenced by the level's spawn points and preplaced enemies, including inactive waves. Its scene-owned private prefab snapshots are reused when spawning. Controller/animation metadata and native attack definitions are warmed during setup. `EnemyControllerFactory` uses the supplied enemy data to resolve its controller; it reads the prefab only when that data has no controller reference. `CodeStateAuthoring` reuses JSON metadata for the same resolver target/method using weak ownership, while deserialization still creates fresh states for every actor.

`SceneRenderer.SetMap` prepares the same level-specific enemy models, GPU buffers and textures before play. The first enemy draw uses those resources. No actor is created by this rendering preparation, and authored wave delays, intervals, sounds, fabrication timing and checkpoint behavior remain unchanged. This moves deferred asset work to scene loading; a previously unknown prefab introduced dynamically can still need first-use preparation. It does not pool live enemies or share mutable actor/controller state.

Use `--enemy-spawn-performance-test` to measure two 32-enemy groups, enforce a repeated-spawn allocation budget and verify independent entities/controllers/states. `--enemy-spawn-gpu-test` compares lazy/prepared first-draw pixels and verifies that prepared rendering introduces no new enemy visual loads. The first-draw timings include shader/driver/JIT startup and GPU readback; zero new visual loads is the stable regression check. Scratch output is `.build/Performance/enemy-spawning.txt`.

In a 2026-10-28 sample, repeated spawning of 32 Headbut enemies changed from 111 ms / 21.4 MB allocated to 4.7 ms / 1.0 MB allocated. The first group changed from 80.5 ms to 11.8 ms. These measurements isolate spawning from the subsequent simulation update and rendering.

## Checks and measurements

### Particle simulation and instancing

`GraphicsWindow.Create` requests OpenGL 4.3 and falls back to 4.1. The game
renderer uses `GpuParticleSimulation` and `particle-simulation.glsl` for simple
decorative particles and eligible authored additive sprites. Persistent GPU
birth/state buffers are shared directly with the instanced vertex inputs.
Only births and deaths upload; ordinary drawing does not read particle state
back to the CPU. The compute kernel handles position, velocity, rotation,
lifetime and shrinkage. Accumulated simulation time and squared step lengths
preserve semi-implicit integration across variable steps and skipped renders.

The existing particle assets and editor modules remain the authoring source.
Authored compute eligibility requires independent world-space additive sprites
with constant gravity/rotation and no collision, trails, force fields, velocity
module, size/color module or subemitters. Mixed alpha/additive playbacks keep
CPU simulation to preserve depth order. Collision blood, surface decals,
orbiting effects and richer curves retain their CPU behavior and use instanced
rendering. Unsupported hardware or compute compilation failure uses the same
CPU fallback. Switching paths restores the current position/velocity without
GPU readback; scene changes, preview changes, renderer disposal and shader
reload release GPU ownership and buffers.

`SceneRenderer.ParticleBatches` preserves the sorted sprite/trail primitive
sequence. Compatible main/trail material pairs use separate texture slots and
per-instance flags in a single draw. Unmatched materials flush the current run.
Trail segments are instances of a shared quad, with their four corners and UVs
stored in the instance record. Batches flush at 4,096 instances. The same world
shader preserves texture sampling, gradients, clipping and retro vertex snap.

Run `--particle-pipeline-test` on compute-capable graphics hardware. It compares
GPU integration with CPU steps, checks births/deaths and fallback/reload/reset,
and compares legacy and instanced pixel output. In the focused fixtures, 1,000
alpha sprites changed from 1,001 to 2 total draw calls, and 400 collision blood
sprites with trails changed from 801 to 2, with identical pixels. These are draw
call measurements, not a claim about whole-game FPS. Use
`--port-particle-render-test` for authored effects and `--static-batching-test`
for shared world-shader regressions.

Build the executable checks without overwriting the running editor's Debug assemblies:

```powershell
dotnet build Games/Tests/BrutalForge.Tests/BrutalForge.Tests.csproj -c RenderLoadingValidation -p:Optimize=true -v quiet
dotnet .build/bin/BrutalForge.Tests/RenderLoadingValidation/net10.0/BrutalForge.Tests.dll --static-batching-test
dotnet .build/bin/BrutalForge.Tests/RenderLoadingValidation/net10.0/BrutalForge.Tests.dll --scene-loading-test
dotnet .build/bin/BrutalForge.Tests/RenderLoadingValidation/net10.0/BrutalForge.Tests.dll --scene-performance-test
```

`--static-batching-test` compares reference/optimized pixels in a hidden graphics window: synthetic scenery, static opt-outs, animation exclusions, visibility/transform/material changes, editor geometry updates, separate cameras and shader reload. It also compares a Beady Eyes scene render. `--scene-loading-test` checks source-to-binary selection, binary-only packages, corrupt-cache recovery, complete round trips, independent edits, notifications and record growth/removal. Existing `--scene-performance-test` covers content-hash invalidation and measures actual scene import/setup; `--typed-asset-references-test` covers reference and lifecycle compatibility.

Observed on 2026-10-28 with optimized code (single-machine samples, not FPS guarantees):

| Sample | Reference | Optimized |
| --- | ---: | ---: |
| 256 scenery objects, draw calls | 257 | 7 |
| Beady Eyes sampled view, draw calls | 434 | 407 |
| Beady Eyes sampled view, world uniform uploads | 10,789 | 508 |
| 2,000-object document, JSON parsing vs binary decoding | 74.2 ms / 27.0 MB allocated | 6.8 ms / 2.4 MB allocated |
| Beady Eyes document copy, before vs after record changes | 29.5 ms / 19.9 MB allocated | 8.7 ms / 9.3 MB allocated |

Rendered pixel comparisons pass. Render timings printed by this test include GPU readback; they are unsuitable for predicting normal gameplay FPS. Binary-vs-JSON timings compare the two current decode paths, rather than attributing the entire difference to this change. Scratch results stay under `.build`.

## Enemy animation and frame allocation budgets

Enemy visuals use hybrid animation: rigid parts retain rest vertices on the GPU, while sprite swaps and weighted parts can coexist in the same model. Repeated opaque rigid geometry with matching materials and winding uses instanced draws within each visual; Smiley's twenty nails share one draw. Material overrides and transparent parts retain individual submissions.

Consecutive compatible opaque `Native/StaticShader` parts can instead share a rigid-part batch. Each vertex retains its original UVs and geometry and selects its own GPU transform from a palette of up to 32 matrices. This combines Forgotten's eleven distinct static meshes into one draw, while its transparent eye stays separate. Hidden parts are clipped before rasterization; winding or material changes fall back to separate draws. Consecutive single-part immutable hostile projectiles use instancing without changing transparent primitive order. Animated and multipart projectiles retain their original path.

On OpenGL 4.3 or newer, `ComputeSkinning` uploads immutable rest vertices and four-influence weights once, then uploads bone position/normal palettes and writes the existing scene vertex buffer with a compute dispatch. A shader-storage/vertex-fetch barrier precedes drawing. Rendering never reads skinned vertices back. OpenGL 4.1 uses the CPU reference path. Buffers belong to the renderer visual and are disposed with it; enemy submissions are immediate, so independent actor poses cannot overwrite an outstanding CPU-side queue. Exact palette comparisons reuse GPU results across identical actors/views; a CPU pose-buffer revision invalidates reuse after reference rendering or editor updates.

Small non-boss visuals with at most four parts also retain a bounded set of computed GPU poses. Exact palette comparisons verify hashed lookups; pose outputs are independent of actor world transforms. Entries allocate on demand, recycle the least recently used output, and share a maximum 16 MiB output-geometry budget per visual, capped at 128 poses. Parts exceeding 2 MiB individually keep the ordinary compute path. Palette metadata and buffer objects add overhead beyond the geometry budget. This avoids repeated Hoola dispatches for previously computed poses while preserving independent animation times. Destination identity participates in compute reuse, so matching revision numbers on different vertex buffers cannot skip a required dispatch.

Equipped weapons, controller blends, grapple attachments and runtime preview snapshots use the same compute path. Edited scene/prefab skins submit palettes through `MapScene.PreviewSkinParts`; GPU-capable editor playback defers CPU skin geometry and picking BVH rebuilds until a pick/placement query needs them. CPU-only graphics retain immediate reference geometry. `--gpu-skinning-test` compares the edited preview against CPU picking geometry as well as checking unchanged-palette reuse and CPU-upload invalidation.

`--gpu-skinning-test` requests a 4.3 context, compares CPU/GPU positions, inverse-transpose normals, UVs and colors, then checks rendered pixels and zero steady CPU pose uploads. `--smiley-spikes-gpu-test` compares instanced/separate nails and enforces the draw reduction. Retain `--enemy-crowd-render-test`, `--eyeball-aim-test`, `--portal-interactions-test` and `--render-optimization-test` when changing these paths.

`--enemy-combat-performance-test` reports phase allocations and guards warmed physics contact collection at 64 B/step. Contact drain buffers and grouped event lists are reused. Transition selection, component lookups, numeric vector/matrix parsing and portal lookup paths avoid temporary iterators/arrays; UI layout and authored component caches invalidate on document changes. This does not imply a zero-allocation complete game frame: attacks, UI contexts, spawning and editor transport still require measurement.

`--enemy-render-performance-test --enemy-render-compute` measures real GPU rendering in a 4.3 context. Add `--enemy-render-no-culling` to submit all enemies for a separate stress run. Reports include draw-call distributions, render allocations, pose uploads and compute dispatch counts. Its forced GPU completion excludes host/UI/transport and is not a normal frame-pacing or FPS benchmark.

`--enemy-batch-performance-test` renders 32 and 128 copies of every authored enemy prefab, including bosses, at normalized screen coverage with culling disabled. `--enemy-batch-combat-performance-test` measures real non-boss controllers in Basic Combat, retaining native scheduling budgets and recording attacks, state counts and simulating populations. `--enemy-batch-combat-gpu-test` adds real rendering and attack effects, with five seconds of simulation warmup and three measured seconds. Boss behavior still requires its authored encounter; the rendering stress test does not execute encounter logic. Reports stay under `.build/Performance`.

Set `BRUTAL_ENEMY_BATCH_FILTER=Hoola;Forgotten` to restrict batches and write separate `-focused.json` reports. Add `BRUTAL_ENEMY_BATCH_COMPARE=1` for reference/optimized rendering of the same simulation snapshot after the live measurement. Frozen comparisons exclude simulation advancement and expose compute dispatch counts; they are not live-combat FPS measurements. `--hoola-forgotten-rendering-test` compares overlapping transparent projectile pixels, independent Hoola poses and cache eviction, plus all eleven Forgotten animations against separate draws.

`--player-frame-allocation-test` measures main-thread allocations across complete standalone player frame boundaries, including HUD/UI and presentation, after 60 warmup frames. It excludes editor transport and the final smoke readback. Optional `BrutalForge-FrameAllocation` EventSource markers delimit steady samples for `pwsh -NoProfile -File tools/Summarize-FrameAllocationTrace.ps1 -Trace <trace.nettrace>`. UI component/rect caches invalidate on edits; draw contexts are borrowed for one synchronous `Draw` call, and text/sprite parsing caches are bounded.


### Saved primitive vertex lighting

Saving a scene or prefab in the editor completes vertex AO/direct-light baking and writes a content-addressed compressed `.bfao` artifact under `Assets/Rendering/BakedOcclusion`. The key includes static geometry, material occlusion settings, and lights. These artifacts ship with the assets. Camera and imported mesh motion do not invalidate them.

The scene player loads saved vertex lighting on its first frame and never performs an AO bake. A missing/stale artifact produces an unshaded fallback and a runtime warning; save the scene in the editor before building/playing. Static and animated mesh vertex buffers stay separate, so door/handle animation uploads only moving mesh geometry.

Renderer inspector header context menus provide **Create Collider**. This creates a compound of fitted box colliders from a coarse mesh silhouette; the WalkingSim DoorFrame produces three boxes and preserves its opening. Generated colliders remain editable and creation supports undo.
