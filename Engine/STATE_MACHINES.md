# State machines

Open **Window → State Machine**, double-click a state asset in Content, or use **Open
State Machine** on an enemy component with an `initialState` reference. The graph follows
the original game's linked state assets, including transitions and context-selector
choices. Each state and condition remains a separate, readable JSON source asset with
a stable catalog ID; the normal asset pipeline produces the binary cache.

Drag nodes to arrange them; middle-drag pans. Click an output port and then a target
node to connect them. The right panel edits event IDs, targets, cooldowns, line-of-sight
requirements, conditions, and state settings. **Priority Up/Down** changes which passing
transition wins. **New State** creates an independent asset using the chosen behaviour's
settings with no outgoing transitions or context choices. **New Condition** creates a
condition asset that can be shared between links. New assets live under `AI/States` or
`AI/Conditions`. Deleting an asset uses the Content Browser's reference-aware deletion.

**Save All** or Ctrl+S saves the graph's changed assets. Undo/redo follows edits across
state and condition assets. Saving checks for external file changes and rejects missing
targets or condition references. Node positions are stored as `editorX` and `editorY`
metadata on the corresponding state asset. Selecting an asset's file in the ordinary
Inspector also exposes its underlying data.

**Preview Transitions** runs timers and highlights the current state. Set the event ID
and press **Send Event** to test an event. Stage, target distance/height, line of sight,
and integer memory are editable preview inputs. Context selectors expose weighted
choices, their conditions, and avoid-repeat behavior. This preview does not spawn actors,
play sounds, or execute gameplay attack handlers.

## Runtime integration

`BrutalForge.Runtime.StateMachines.StateMachine` owns one actor's current state, timers,
transition cooldowns and context. Asset data can be cached and shared; create a separate
machine instance for each actor.

```csharp
var machine = new StateMachine(initialStateAssetId, ResolveStateOrCondition);
machine.RegisterBehaviour("PatrolStateSO", new PatrolBehaviour());
machine.Context.Position = actor.Position;
machine.Context.Target = target.Position;
machine.Context.HasLineOfSight = () => HasSight(actor, target);
machine.Context.Stage = bossPhase;
machine.Context.Integers["Health"] = actor.Health;
machine.Step(deltaTime);
machine.Publish((int)EnemyEvent.TargetDetected);
```

The resolver returns `GameComponentData` for a stable asset ID, or null for a missing
asset. An `IStateBehaviour` supplies `Enter`, `Update`, and `Exit`. Developers can register
new behaviour types and condition evaluators without changing the graph runtime:

```csharp
machine.Context.Conditions["HasAmmoConditionSO"] =
    (settings, context) => weapon.Ammo >= settings.Integer("requiredAmmo", 1);
```

State types in the editor end in `StateSO` or `State`; condition types end in
`ConditionSO`. Create a template asset with that type and its authored fields to make
it available in the creation menu. Adding a node does not supply a new type's gameplay
implementation: register its behaviour in code.

The built-in conditions read stage, distance along selected axes, or named integer
memory. Comparison values are 0 `<`, 1 `<=`, 2 `>`, 3 `>=`, 4 `==`, and 5 `!=`.
Missing memory, unknown condition types, and missing condition assets fail the condition
and report through the optional `Context.Diagnostic` callback. A transition requires
all its conditions, and transition order is priority. Minimum state duration and
per-transition cooldowns are enforced before a link can fire. A weighted selector
ignores failing or zero-weight choices and remembers its last choice per actor.

The game's `EnemyBrain` uses this runtime for its imported state transitions and context
selectors while keeping its existing movement, animation, audio and attack handlers.
It supplies position, target, visibility and Health/MaxHealth memory. Boss controllers
must supply their own stage and gameplay memory (for example recallable-rock counts).
Specialized boss attacks and effects still need their corresponding gameplay handlers;
graph editing does not replace that code. Saved edits are loaded when a new enemy brain
is created; an existing running brain retains its loaded asset data.
