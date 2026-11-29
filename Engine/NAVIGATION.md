# Navigation: ground navmesh, air octree, and debugging

Three systems, composed by `NavigationWorld`:

| System | Namespace / type | Role |
| --- | --- | --- |
| Spatial octree | `BrutalForge.Runtime.Spatial`: `SpatialOctree`, `SpatialOctreeBuilder`, `SpatialBounds`, `SpatialTriangle` | Generic octree of a region: free/colliding/outside leaves, face links, `LeafAt`/`IsFree`, `Build`/`Save`/`Load` (.ocv). Nothing navigation-specific; any system can use it. |
| AI octree navigation | `Navigation.AiOctreeNavigation` | Flight over a `SpatialOctree`'s free leaves: clearance, hierarchical A*, portals. |
| NavMesh navigation | `Navigation.NavMeshNavigation`, `NavMeshBuilder` | Walking on baked ground polygons: point location, funnel. |

The engine owns a scene's navigation. `SceneSimulation.LoadMap` loads it into `SceneSimulation.Navigation` (a `NavigationWorld`), and components get it with `[Inject] NavigationWorld`; games do not load nav files themselves. `NavigationWorld` holds:

- **Ground**: a `NavMeshNavigation` of convex polygons joined by portals (`.navmesh`, next to the octree file). Walking agents use it.
- **Air**: the `AiOctreeNavigation` built from the scene's `.ocv` volumes. Flying agents use it.
- **Links**: take-off/landing connections from each navmesh polygon to the first free octree leaf above it (up to `NavigationWorld.MaxLinkHeight`), built on first use.

`NavigationWorld.FindPath(start, goal, NavAgentType)` runs one A* (`NavAStar`) over a combined graph of polygons and leaves. `NavAgentType` sets `CanWalk`/`CanFly`, `Radius`, `BaseOffset` (agent position down to its feet, like Unity's base offset), `AirCostMultiplier` (default 1.5, so hybrids prefer walking) and `TransitionCost`. Costs are measured from the point where the route entered each polygon (as Godot's navmesh query does), then ground runs are string-pulled with a funnel. Pure flyers still use the octree's hierarchical search below. Each `NavPathPoint` carries the `NavLayer` used to travel to it, so a hybrid route reads Ground… Air… Ground. `NavPathFollower` follows a route: it flies to air points (braking into each) and walks to ground points (horizontal velocity, braking only at the end), and its `Layer` tells the motor when to switch gravity off and back on.

Polygons store their clearance (closest distance to a wall or ledge). Agents wider than the baked agent radius only enter polygons with enough clearance, so one bake also serves large agents such as the Forgotten (radius 24).

### Ground baking

Bakes read `NavigationGeometry.Collect(scene)`: level collision plus colliders that scripts own (ground pieces such as `CustomGroundProperties` floors, doors, props), each tagged with its entity as `SpatialTriangle.Group`. Rigidbody-driven colliders and hidden entities are left out. Rasterizing surfaces alone would leave the floor inside a closed collider walkable (a box on the floor has its bottom face on the floor and its top face above head height), so each group that encloses a volume is filled solid between its bottom and top faces. Imported winding varies with mirrored transforms; the sign of each group's enclosed volume decides which faces point up. Open groups (single planes) keep both sides.

`NavMeshBuilder` follows the Recast pipeline that Godot's `navigation_3d` uses: rasterize collision triangles into a span heightfield (`CellSize`, `CellHeight`), mark slopes up to `MaxSlope` walkable, keep `StepHeight` steps, block ceilings lower than `AgentHeight`, erode by `AgentRadius`, drop areas smaller than `MinRegionArea`, then merge cells into planar rectangles (at most `MaxPolygonCells` a side) grouped by clearance band. Closed meshes leave unreachable islands inside them, as in Recast; nothing links to them. `NativeNavigationBaker.Bake` bakes the octree and the navmesh in parallel from one collision snapshot.

## Octree graph

`SpatialOctree.Load` reads the existing `.ocv` data into bounds, nodes, collision flags and face links. `AiOctreeNavigation` connects walkable leaves and groups them into octree regions of at most 64 leaves. Region links come from actual leaf links, not assumed connections between region centers. `FindPath` locates endpoints through the spatial hierarchy and rejects disconnected regions before searching.

For sufficiently distant routes with enough visit budget, A* first chooses a coarse region corridor, then searches the fine graph within that corridor. Region connectivity can overestimate what an agent can traverse: clearance or disconnected interiors can block a chosen corridor. In that case a full fine-graph Dijkstra search uses the reserved remainder of the leaf-visit budget. Small-budget and local requests use the original flat A* directly. Returned waypoints always follow fine links, but a successful corridor route can be longer than the flat route. Radius clearance and cancellation apply to both levels. `Visited` includes refinement and fallback leaf visits; macro queue and edge work is separately bounded.

Search queues, costs and predecessor arrays are reused from a small graph-owned pool. A request exclusively owns its workspace; returned waypoint arrays belong to the caller. Concurrent requests do not share mutable search state. `AddPortal` publishes a new immutable leaf and region topology snapshot so an in-flight query keeps a consistent topology. `SearchCount` counts route requests for diagnostics.

## Editor workflow

Select the level's `AiNavigationVolume` / `NavigationVolume` object in the Hierarchy, then expand **Navigation Volume** in the Inspector. New volume components are available through **Add Component > Navigation / Navigation Volume** (`Engine.NavigationVolume`; scenes storing the old `OctNav.OctVolume` ID still load and save under the new one).

- **Baked Data** assigns an asset-relative `.ocv` path, saved in the scene's `navigation` property. This is the same explicit path consumed by the game loader. Without an explicit path, the editor and game find `Navigation/<scene name>_*.ocv`. For multiple matching files, the editor matches the selected volume's authored bounds to the baked volume.
- **Bake Air (Octree)** / **Bake Ground (NavMesh)** choose the layers to bake; both are on by default. Ground settings: **Agent Radius**, **Agent Height**, **Max Slope**, **Step Height**, **Ground Cell Size** (cell height is half of it).
- **Build Navigation** bakes the current scene, including unsaved edits, in the background. Both layers bake at the same time; the navmesh is written next to the `.ocv` with a `.navmesh` extension. It uses the volume bounds and **Minimum Cell Size** (default 4); smaller cells increase detail and build cost. The octree encloses the bounds in a cube without extra padding and has a 150,000-node limit. It rebuilds the assigned file or existing matching bake; a new scene gets `Navigation/<scene filename>_editor.ocv`. Completion refreshes the debug data and assigns the path. Save the scene to persist that assignment. Stop play mode before building.
- **Bounds**: with the volume's object selected, the Rect tool (T) shows box handles that resize the volume bounds (snap applies; one undo step per drag). **Edit Bounds (T)** picks this volume when an object has several; **Auto Size** fits the bounds to the `LevelObjects` renderers.
- **Show Bounds** draws the authored volume bounds in yellow, with the baked bounds as fallback.
- **Show Octree** draws the subdivision at the chosen depth, including coarser leaves.
- **Walkable Cells**, **Blocked Cells**, and **Connections** expose the baked navigation cells and face links. Green cells are walkable, red cells are blocked, blue boxes are subdivisions, and purple lines are links.
- **NavMesh** draws the ground polygons as a translucent blue fill with light outlines. **Ground/Air Links** draws each take-off link in orange from the polygon centre to its air point.
- **Only When Selected** controls visibility after changing the Hierarchy selection.
- **Octree Depth**, **Cell Limit**, and **Draw Distance** bound visualization work. Defaults are the baked tree's full depth, 1,500 cells and 200 world units. Increase depth to reveal smaller cells; reduce the limit or distance for dense volumes.

The Inspector also shows the actual baked node count, walkable/blocked counts, depth, center and size. Overlays are drawn over the Scene view, including geometry hidden behind level surfaces. They are editor-only and are not added to the shipping player. Toggling visualization is undoable and saved with the scene; it does not rebuild the gameplay viewport.

After changing bounds or collision geometry, click **Build Navigation** to refresh the cells and links. The game preview implements the optional `INavigationBakeSource` contract to import a private scene snapshot into native static collision triangles; the shared editor never references the game. Imported Unity bounds are converted to the engine's Z convention by the inspector overlay. A running game keeps its current navigation graph; restart play to load the rebuilt data.

## Enemy integration

The engine loads the data with the level; `CombatSystem.Navigation` forwards `World.Navigation`. `EnemyNavigation` asks for a `NavAgentType` from its fields: `Flying` (octree only), `Hybrid` (walks, flies where the ground does not connect) or neither (walks; with no baked navmesh it walks straight at its target as before). It follows the route with `NavPathFollower`; `Enemy` moves with `EnemyMotor.StepFlying` while `EnemyNavigation.Airborne`, otherwise with gravity (also while a state waits). `EnemyMotor` supplies native Jolt collision. A scene-scoped `EnemyPathfinding` service drains a FIFO queue of at most two graph searches per simulation tick. A spawn wave therefore spreads searches across ticks while actors keep following their existing route. Removed/disabled components, dead/dormant actors and portal transfers invalidate pending requests. Requests use the actor's current position when processed.

`EnemySimulationBudget` keeps the nearest eligible actors with a bounded heap instead of sorting the entire crowd. Its existing 32-actor cap (12 in the prototype arena) and portal-distance behavior are preserved. Portal distance searches reuse per-budget scratch storage but recalculate routes each update, so portal visibility, opening and movement remain current. Enemies without active dash particles do not allocate effect keys or scan the particle list each tick.

Crowd rendering also reuses consecutive identical model/clip/time poses within one draw pass, including their existing GPU vertex buffers. Different animation times still sample independently. Bosses, crackable surfaces, prompt visibility, eye aiming and spike animation layers take the individual pose path. `--enemy-crowd-render-test` compares optimized output with the reference renderer pixel for pixel, including mixed animation times and independent Clippy prompt visibility.

## Verification

```powershell
dotnet build Games/Tests/BrutalForge.Tests/BrutalForge.Tests.csproj -c NavigationValidation -p:Optimize=true -v quiet
dotnet .build/bin/BrutalForge.Tests/NavigationValidation/net10.0/BrutalForge.Tests.dll --navigation-performance-test
dotnet .build/bin/BrutalForge.Tests/NavigationValidation/net10.0/BrutalForge.Tests.dll --navigation-debug-ui-test
dotnet .build/bin/BrutalForge.Tests/NavigationValidation/net10.0/BrutalForge.Tests.dll --octnav-test
dotnet .build/bin/BrutalForge.Tests/NavigationValidation/net10.0/BrutalForge.Tests.dll --enemy-crowd-render-test
dotnet .build/bin/BrutalForge.Tests/NavigationValidation/net10.0/BrutalForge.Tests.dll --navmesh-test
dotnet .build/bin/BrutalForge.Tests/NavigationValidation/net10.0/BrutalForge.Tests.dll --forgotten-navmesh-test
dotnet .build/bin/BrutalForge.Tests/NavigationValidation/net10.0/BrutalForge.Tests.dll --bake-navmesh 13.The_Forgotten   # rebakes a level's .navmesh beside its .ocv
```

`--navmesh-test` bakes two floors and a wall together, then checks erosion, a funnel route around the wall, that walkers cannot cross the gap, a hybrid route that walks, takes off, flies and lands (and a follower that does it), the gizmo geometry and the file round trip. `--forgotten-navmesh-test` loads level 13 through the engine and checks that the Forgotten walks toward the player on the navmesh without flying.

The performance check compares indexed nearest-cell results with an exhaustive reference, tests disconnected islands and added portals, checks clearance and visit budgets, exercises concurrent/canceled queries and independent results, and verifies fair per-tick enemy scheduling and inactive particle allocations. The UI check uses a hidden graphics window and tests actual bounds controls, scene overlay geometry, creation templates, cell filtering/limits, undo/redo and JSON persistence. The existing octree check covers all original volumes and flight arrival.
