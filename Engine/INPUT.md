# Runtime input and frame phases

`InputManager` caches keyboard, mouse and gamepad state once per rendered frame. Register
the same instance in `GameServices` and inject it into consuming components with `[Inject]`.
The host polls devices; components read actions and decide what they mean for their own
behavior. Action names and game bindings belong to the game.

Editor-hosted Play keeps the player window hidden and separate from the editor window.
`PlayerConnection` transports the composed player frame and a `PlayerInputSnapshot` through
shared memory; the editor does not parent the player HWND or attach the two input queues.
Game frames are sampled at up to 60 FPS and Scene-camera previews at 30 FPS; oversized
framebuffers are uniformly downsampled to the transport limit. Play starts from a snapshot of
the editor's currently open scene, including unsaved edits. The editor keeps the Scene preview
refreshed while its tab is hidden. At a breakpoint it re-renders the active runtime scene and
latest transform snapshot through the editor viewport; recent selected-object inspection
snapshots are also cached while the player is not responding.
`GameSessionInput` captures forwarded controls through `InputManager.CaptureFrame`, while
`GameUiHost` forwards mouse, keyboard and focus events to its ImGui context. The editor forwards its controller snapshot (buttons, sticks, triggers and device name)
alongside keyboard and mouse input. Standalone players poll controllers locally. The game polls its selected controller once per frame and feeds
that same snapshot to menu UI after editor focus forwarding, so menus support every controller
slot and release controller input when the Game view loses focus. Relative pointer capture is requested by the game and applied
to the editor cursor only while the Game view is active; a paused or unresponsive player
releases that cursor capture without blocking editor input.
While captured, editor ImGui mouse interactions are disabled so clicks remain exclusive to
the game. Relative mouse deltas are independent of the Game-view downsampling scale, and
GLFW raw motion is enabled when the platform supports it.

```csharp
input.Bind("Jump", i => InputActionValue.Button(i.KeyDown(GlfwKey.Space)));
input.Bind("Move", i => InputActionValue.Axis(i.Gamepad.Move));
```

Use `BindPressed` for one-shot, non-remappable controls and `BindSequence` for ordered
control sequences. Both dispatch from the cached frame snapshot, so consumers never poll
GLFW or maintain their own previous-key state. An optional enabled predicate gates a
binding and resets an inactive partial sequence:

```csharp
input.BindPressed((int)GlfwKey.F2, ToggleDebug, () => debugInputEnabled);
input.BindSequence([(int)GlfwKey.Up, (int)GlfwKey.Down], ToggleDebug, () => debugInputEnabled,
    TimeSpan.FromSeconds(2));
```

`GetAction(name)` returns the frame's `Value`, `Down`, `Pressed` and `Released`. Reads
do not consume edges, so multiple components see the same snapshot. `GetRawAction`
retains focused input while gameplay actions are gated with `SetGameplayEnabled(false)`;
bindings registered with `gameplay: false` remain available for menus. Losing focus
clears action state and pending simulation edges. Re-enabling gameplay does not turn
a held button into a fresh press.

Every `Bind` call is added to `InputManager.Actions`, so UI does not need a separate
per-action list. The original overload places actions in `Gameplay`; use the metadata
overload to add a category, display label and default keyboard/mouse control sets.
Actions that should be remappable must evaluate those controls with `ActionDown` or
`ActionControlDown` instead of reading `KeyDown` directly:

```csharp
input.Bind("Jump",
    manager => InputActionValue.Button(manager.ActionDown("Jump")),
    gameplay: true,
    category: "Movement",
    defaultBindings: [[(int)GlfwKey.Space]]);
```

`GetActionBindings` returns the current alternative control sets.
`BeginRebinding(action, index)` captures a replacement (or appends when `index` equals
the current binding count); Escape cancels. Composite sets, such as the four controls
for `Move`, are captured in order. Mouse-wheel up and down are rebindable controls;
`ActionControlAxis` returns signed wheel values for directional actions. `BindingsChanged` lets the host persist the profile;
`ApplyActionBindings` and `ResetActionBindings` restore saved/default profiles. The
engine does not choose a game-specific settings file.

`InputActionMap.Load(input, path)` registers bindings from an Input Actions asset using the editor's `m_ActionMaps` field format. Button paths, `2DVector` composites, stick/D-pad vectors and a separate mouse-delta Vector2 action are supported. The map name becomes the action category; `Interface` actions bypass gameplay gating. Consumers read the resulting named actions through the usual frame/simulation APIs. `ActionControlAxis` preserves analog stick magnitude after the device dead zone. WalkingSim's `Assets/Input/WalkingSim.inputactions.json` is an asset-backed example.

A project names its asset in `ProjectSettings/Player.json` (`<input actions="ID" rebindableGroups="Keyboard&Mouse">`, also in the editor's Player Settings); `EngineServices` binds it into every `InputManager` it creates. With `InputActionMapOptions`, bindings outside the rebindable groups are fixed: they always work alongside the player's own and saved profiles never replace them. Fixed bindings may use the `Press` interaction (act on the frame the button goes down). `Axis` actions read 1DAxis composites (`positive`/`negative`) or simple bindings such as the wheel into `Value.X`, the player's bindings winning while they move. `2DVector(mode=1)` keeps digital diagonals at full length. Maps named `Interface` or `Debug` bypass gameplay gating.

The built-in `InputRebindingActionUi` renders a registered action and starts capture
when clicked. Set `UiModel.InputManager`, then feed `InputManager.Actions` into the
list used by a `Repeater`; each row supplies its action name and each binding item
supplies `bindingIndex` and `label`. New actions appear automatically as soon as they
are registered, and the category metadata can be used to group or sort them.

```csharp
model.InputManager=input;
model.Lists["bindings"]=input.Actions.Select(action=>{
    var row=new UiModel();
    row.Values["action"]=action.Name;
    row.Lists["keys"]=input.GetActionBindings(action.Name).Select((controls,index)=>new UiModel {
        Values={["bindingIndex"]=index,["label"]=string.Join("/",controls.Select(InputManager.ControlName))}
    }).ToList();
    return row;
}).ToList();
```

`GetSimulationAction(name)` retains press and release edges across frames that execute
no simulation step. The host calls `EndSimulationStep()` after each completed step so
catch-up steps cannot replay the same press. Frame snapshots remain unchanged.

The scene lifecycle has three phases:

1. After UI frame setup, call `input.Poll(window, scroll, focused)` once. Hosts may use
   `CaptureFrame` with a supplied control snapshot for forwarded input or deterministic
   checks without GLFW.
2. Call `SceneWorld.UpdateFrame(dt)` once per rendered frame. It invokes
   `ISceneFrameBehaviour.FrameUpdate` on components implementing that interface.
   Use this phase for mouse look and other frame-rate updates, including paused frames.
3. For each simulation step, call `SceneWorld.Step(dt)`. Its input phase invokes
   `ISceneInputBehaviour.UpdateInput` on components implementing that interface before ordinary
   behavior updates, independent of component ordering. Then call `EndSimulationStep()`.

Disabled or inactive components do not receive these callbacks. Components added during
a simulation step join the following step. `FixedStepClock` bounds catch-up work and
provides interpolation; `FrameStatistics` measures frame and CPU timing independently
of scene logic. `PlayerHost` owns platform/window lifetime and presentation.

`CapturePointer(window, true)` owns relative mouse capture; consume cached `MouseDelta`
in the component handling look. Capture transitions reset mouse history and pending
simulation edges. Release capture before switching windows. Dispose the manager before
its window: registering an existing instance with `AddSingleton(input)` does not transfer
disposal ownership to the service provider.

Player Settings provides a cursor-shape table for the arrow, clickable hand, text-entry
I-beam, resize/move pointers, wait, progress, and unavailable-action cursors. Each shape
can use its own project image, scale, and normalized X/Y hotspot; an unassigned shape uses
the operating-system cursor where GLFW provides a matching shape, and otherwise uses its
default arrow. Images are copied under `ProjectSettings/Cursors`, and large images are
scaled down to GLFW's 256-pixel cursor limit. The player follows ImGui's
hovered-widget cursor shape, so buttons, text fields, and scrollbars select their matching
cursor automatically. Pointer capture continues to hide the cursor and restores the
appropriate shape when released.

Focused checks: `--input-manager-test`, `--builtin-components-test`, `--runtime-frame-test`,
`--scene-input-lifecycle-test`, and `--player-input-test` on the executable regression runner.

Persistent session services live in `PlayerSession`, outside `SceneWorld`. Register them once;
the engine dispatches frame, fixed-step, post-simulation and rendering phases until shutdown.
Scene replacement leaves the same services and their state alive. Disposal runs in reverse
registration order before the window closes. The game composes `CampaignSession`,
`GameSessionInput`, and presentation services in `GameSession`; `Game.cs` only launches it.
Campaign state refreshes through `GameUiHost.SceneLoaded`. Music and presence change only
when their selection changes. Input, simulation and rendering still update at their required
cadence. Use `--session-lifecycle-test` for persistence, ordering and cleanup checks.
