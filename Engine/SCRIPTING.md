# Scene scripts

Derive game scripts from `GameBehaviour` (or engine scripts from `SceneBehaviour`).
Scripts use a parameterless constructor, public editable fields/properties and optional
`Start`, `Update`, `Stop`, trigger and collision overrides. The scene supplies their
entity, component queries and services. Constructors and manual physics registration
are unnecessary.

Public mutable instance fields and public get/set properties automatically appear in
the inspector. `[JsonIgnore]` excludes a member. New scalar settings use the script's
field/property initializers as their editor defaults. The editor saves edited values
with the component, and the runtime applies them before `Start`. Assigning a field
during gameplay changes the live component; it does not automatically save the scene.

```csharp
public sealed class TimedSwitch : GameBehaviour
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

Register the script in the game's `SceneModule.Register`:

```csharp
components.Register<TimedSwitch>("TimedSwitch");
```

Attach the component and a collider to an entity in the editor. The game physics
adapter creates authored sphere, box and capsule bodies automatically. Trigger
colliders deliver `OnTriggerEnter/Stay/Exit`; solid colliders deliver
`OnCollisionEnter/Stay/Exit`. Imported solid and mesh colliders reuse the level's
existing compound geometry rather than creating overlapping obstacles.
Child colliders dispatch to the nearest ancestor with scene scripts. Disabling a
collider suppresses callbacks; disabling the entity stops its scripts and bodies.
The existing explicit `BindPhysicsBody` API remains available for other body types.

`GetComponent<T>()`, `GetComponentInChildren<T>()`, `GetComponentInParent<T>()` and
`FindFirstObjectByType<T>()` resolve within the current scene. A callback's `other`
collider identifies the contacted actor; virtual player colliders expose its
`PlayerState` through `other.GetComponent<PlayerState>()`. Other actors do not
resolve to the player just because a player service exists.
Virtual player colliders also expose `ICharacterMotion` for position and knockback.
Character callbacks are queued until after native movement; multiple subshapes are
combined into body-level enter/stay/exit events.

`GameBehaviour.Audio` and `GameBehaviour.Player` resolve the current scene's game
services. Engine scripts can use `Service<T>()` for registered services. These are
scoped to the scene rather than static globals, so separate scenes remain isolated.

`InvokeAfter(seconds, callback)` returns a cancellable `ScheduledCall` with a
`Remaining` value. Calls pause while their owner is disabled, resume when enabled,
and are cancelled on scene disposal. An owner does not need an `Update` override.
`Start`/`Stop` currently run on each enable/disable transition, matching the engine's
existing lifecycle; they serve the role of Unity's enable/disable callbacks.

`Pickup` adds shared pickup cooldown and rendering state on top of `GameBehaviour`.
`HealthPickup` contains only healing settings, its kind, and its trigger response.
`VisualPrefab` and `RegenerationSeconds` are normal editable inherited settings.
The renderer reads the component's live settings and scene identity directly;
scripts do not assemble a `PickupSpawn` or read raw component XML. `PickupSpawn`
remains available for legacy proximity pickups.
The scene handles colliders, delayed regeneration and cleanup.

`DamageBlock` is a parameterless `GameBehaviour` with reflected damage, cooldown
and knockback settings. Solid contacts use `OnCollisionEnter` and `OnCollisionStay`
from every face, including the underside. Trigger volumes use trigger enter/stay;
the imported `CanDamagePlayer` option continues to gate trigger damage. Cooldown
is owned by the block and uses a delayed call, without a polling `Update` method.
Collision geometry rebuilt by the runtime inspector is rebound to scene scripts.

Game components that own an appearance can implement `ISceneVisual.CollectVisuals`
and submit prefab or ribbon descriptions through `SceneVisualFrame`. Health pickups
own their fabrication progress and pull pose; face key holders own their key materials,
billboarding and tethers. The renderer consumes these descriptions without looking up
gameplay types or changing shared model materials. Scene visual providers are cached
when scripts initialize, filtered by `IsActiveAndEnabled`, and released on scene disposal.
GPU buffers, textures, visibility culling and drawing remain renderer responsibilities.

Legacy `ISceneBehaviour` components and constructor/member injection remain supported.

`Engine.Renderer` is the renderer authoring component. Its Type dropdown selects
Mesh, Skinned Mesh, Sprite, Line, Trail or Particle. The inspector shows that mode's
mesh/sprite references, materials and relevant settings. Skinned Mesh includes bone
references; Line includes editable points; Trail includes lifetime and width settings.
Particle rendering settings remain separate from the `Engine.ParticleSystem` simulation.
Changing Type retains the other modes' settings for switching back.

Scene and prefab loading combines legacy mesh filters/renderers and converts the
other renderer components automatically. Saving persists the unified components.
Stable renderer identities, material references, skin bindings and prefab override
baselines are retained. Portable `render`/`spriteRender` records are generated from
the component for runtime backends; they are not additional inspector components.

`PlayerLook` is a parameterless `GameBehaviour` with reflected camera-reaction
settings. Its scene-owned `CameraShake` service combines additive impulses and
advances once per simulation step. Rendering only samples the interpolated offset;
aiming and physics keep using the player's original position and direction. Player
damage, weapon attacks and movement reactions request effects at their owners.
## Hover documentation and the Script Reference site

Scripting APIs carry `///` XML documentation comments, so Rider and other IDEs show the
reference on hover and in quick-documentation popups, the same way Unity shows its
ScriptReference on hover. The comments live in the source files (engine scripting classes
such as `SceneBehaviour`, `Collider`, `SpriteController`, `AudioEvents`, plus the game's
`GameBehaviour` and `SceneModule`).

For a browsable website like Unity's ScriptReference, generate one from the same comments:

```powershell
powershell -ExecutionPolicy Bypass -File tools/Build-ScriptReference.ps1
```

The script builds the engine and game runtime in the dedicated `ScriptDocs` configuration
with `GenerateDocumentationFile` enabled, then runs `tools/ScriptReference/ScriptReference.csproj`
to emit `.build/ScriptReference/index.html` plus one page per public type. Open that file in a
browser (or the IDE's file preview) to browse the reference. Regenerate after changing
documentation comments; the output is generated and stays under `.build`.

`.github/workflows/script-reference.yml` runs the same script on each push to `master` that
touches `Engine/**` or the generator, and deploys the output to GitHub Pages (repository
Settings > Pages > Source: GitHub Actions). It can also be run manually from the Actions tab.
