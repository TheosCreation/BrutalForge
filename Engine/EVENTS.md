# Events and button connections

Choose a connection on a Button in **On Click > Connection**:

| Connection | What happens | Receiver setup |
| --- | --- | --- |
| Event Asset | Raises a reusable named signal with `EventContext` arguments. | Code subscribes to the asset ID on the same dispatcher. |
| Function | Calls the selected public `void` method on a runtime component or registered service. | Choose its target and compatible method in the inspector. |
| Event Bus | Publishes a compiled `IEvent` struct and its authored fields. | Code subscribes to the same struct type on the same named bus. |
| String Action | Passes an action string to the UI's game handler. | Game code must handle that action. |

## Create and use an Event asset

1. In the Content Browser, choose **New Asset > Event**. Rename it for the signal's purpose, such as `OpenGate`.
2. Select it to read the setup instructions and copy its **Signal ID**. The ID remains stable when the asset is renamed or moved through the Content Browser.
3. Select a Button, choose **On Click > Connection > Event Asset**, and assign the asset. The picker also offers **New Event Asset**.
4. Add a subscriber to the dispatcher used by that button. The asset itself stores its identity and name; it does not store receiver methods.

A scene script can listen to a signal like this:

```csharp
using System;
using BrutalForge.Runtime.Events;
using BrutalForge.Runtime.Scenes;

public sealed class SignalReceiver : SceneBehaviour
{
    // Paste the Signal ID shown by the asset inspector.
    public string EventId = "paste-signal-id-here";
    private IDisposable? listener;

    public override void Start()
        => listener = World.Events.Subscribe(EventId, OnSignal);

    public override void Stop()
    {
        listener?.Dispose();
        listener = null;
    }

    private void OnSignal(EventContext context)
    {
        // Perform the response here.
        // context.String, Float, Int, Bool and Reference hold authored arguments.
    }
}
```

Register the component with `ComponentRegistry.Register<SignalReceiver>` in your game's component registration (usually `SceneModule.Register`), then add it to an entity. Its public `EventId` string appears in the component inspector. It is currently a plain string setting, so paste the stable ID rather than an asset path.

Code can raise the same signal through `World.Events.Raise(EventId, new EventContext("MyScript"))`. Publishing and subscribing must use the same `EventDispatcher` instance. Scene scripts use `World.Events`; a separately hosted UI can have its own dispatcher. The campaign menu, for example, creates its dispatcher and subscribes its menu functions in [CampaignButtonEvents.cs](../Games/YoureHereAgain/Runtime/Gameplay/UI/CampaignButtonEvents.cs). A scene listener does not automatically receive signals from that separate menu dispatcher.

`EventAsset.Load(catalog, id)` validates an asset's catalog type, document version and ID. The dispatcher uses its asset resolver when raising a signal. A missing asset or a signal with no listeners produces a runtime diagnostic. The asset cannot perform an action until something subscribes.

`SceneWorld` configures this resolver automatically when `GameAssetCatalog` is registered with its `GameServices`. A custom UI host still configures its own dispatcher, for example `dispatcher.ResolveAsset = id => EventAsset.Load(catalog, id)`.

## Typed event buses

```csharp
public readonly record struct InventoryItemSelected(string ItemId) : IEvent;

using var buses = new EventBusRegistry();
IEventBus applicationBus = buses.Get(IEventBus.ApplicationBus);
IEventBus inventoryBus = buses.Create("InventoryBus"); // Any custom bus name.

void OnItemSelected(InventoryItemSelected evt) => inventory.ShowDetails(evt.ItemId);
applicationBus.Subscribe<InventoryItemSelected>(OnItemSelected);
applicationBus.Publish(new InventoryItemSelected("health-potion"));
applicationBus.Unsubscribe<InventoryItemSelected>(OnItemSelected);
```

`new EventBus()` also works independently. A registry owns its buses, including custom `IEventBus` implementations added with `Register(name, implementation)`. The only built-in names are `ApplicationBus` and `SceneBus`. The application bus is shared for the application lifetime. Each scene receives its own scene bus, which closes and releases its listeners when that scene scope ends. No messages cross buses or applications automatically. Missing names fail rather than silently creating disconnected buses.

Delivery is synchronous, in subscription order, on the publisher's thread and by exact generic type. Subscribe on the bus you publish to. Publishing with no subscribers is a normal no-op. Duplicate delegate subscriptions are ignored. Subscriber exceptions are logged and isolated. Subscription lists are synchronized and snapshotted; subscription changes during a publish apply to the next publish. Thread safety of the receiver's own code remains its responsibility.

`UnsubscribeAll(owner)` removes delegates whose target is that owner. Captured lambdas often have a closure as their target; use `EventBus.Listen(handler, owner)` to supply an explicit owner and receive an `IDisposable` subscription. Dispose it when the receiver stops. `Clear()` removes all listeners, and `Dispose()` closes a concrete bus. These APIs do not depend on Unity object lifetime checks.

### Dependency injection

GameServices registers an application-scoped registry with a singleton keyed `ApplicationBus` and a scoped keyed `SceneBus`. Separate GameServices instances have independent buses. To register another bus, use the game module's existing service configuration:

```csharp
public void ConfigureServices(IServiceCollection services)
{
    services.AddEventBus("InventoryBus");
}

public sealed class InventoryPresenter(
    [FromKeyedServices("InventoryBus")] IEventBus inventoryBus)
{
    public void SelectItem(string itemId) =>
        inventoryBus.Publish(new InventoryItemSelected(itemId));
}
```

For hosts outside GameServices, call `services.AddEventBuses()` first. `AddEventBus(name)` includes that setup automatically. Custom buses registered with `AddEventBus(name)` are application-scoped. Resolve `[FromKeyedServices(IEventBus.SceneBus)] IEventBus sceneBus` inside a scene scope for scene-local delivery. Scene teardown closes only that scene bus; application listeners must unsubscribe when their own receiver stops.

### Buttons publishing structs

Set **On Click â†’ Connection â†’ Event Bus**, choose a registered bus from the single **Bus** dropdown and select the event struct. Expand **Event Fields: [struct name]** to edit its payload; the section starts collapsed so its fields remain distinct from the button settings. Events with no members do not show this section. There is no custom-name text field or registry/scope selector. Mark button-selectable events by implementing `IEvent`; unrelated structs never appear. For `InventoryItemSelected`:

```json
{ "ItemId": "{itemId}" }
```

String member values expand UI model bindings; JSON escaping is preserved. Strings, checkboxes, numbers, and enum dropdowns match their member types. Empty events hide the payload section. Nested structs expand into their own fields. Lists/arrays have editable elements and Add/Remove controls; dictionaries have editable keys and values, including nested collections. Dictionary keys support strings, numbers, enums, booleans, and GUIDs. Public readonly struct fields work without a constructor, including the `StringTestEvent` and `StringAndBoolTestEvent` examples; constructor-backed readonly properties are also supported. Changes use normal Inspector undo/save behavior.

Object/class members use the object reference picker. They save a stable ID, not a serialized copy of the object. References also work inside lists, arrays, and dictionary values. For example:

```csharp
public readonly record struct SelectionEvent(
    object Target,
    List<string> Labels,
    Dictionary<string, int> Amounts) : IEvent;
```

Use a concrete component or asset type instead of `object` when the receiver requires one. The dispatcher validates that the resolved live object matches that type. SceneWorld resolves registered component instances by component ID and scene entity/component data by ID. The game menu resolves UI objects and catalog assets. Other hosts can set `dispatcher.ResolveObject` to return their existing runtime objects; missing or incompatible references report the originating button. Class members are references rather than inline class data. Pointer values are unsupported. Programmatic `Publish<T>` can carry ordinary object references and collections directly without any serialization.

`List<string>` shows editable text elements. `List<MyScript>` shows an object picker for each element and passes the resolved live script instances. `Type` and `List<Type>` show a searchable script/type picker; type references save the assembly and full type name and resolve against loaded assemblies when clicked. Rebuild and refresh the event catalog after adding new scripts. A `Type` value describes a script class, while a script object reference points to one specific live component.

On disk, references use `{ "$ref": "stable-id" }` within the payload. This is an implementation detail; the Inspector shows an object picker. Nested data, readonly fields, and reference identity are reconstructed before publishing the typed event.

The event picker reflects marked structs in the compiled runtime assembly and its non-framework dependencies. Bus choices come from the game module's service registrations, including `services.AddEventBus(name)`, rather than scanning source strings. Build and **Refresh Event Types and Buses** after adding event types or registrations. The editor calls `ConfigureServices` to collect descriptors without constructing registered services. Picker choices do not create a separate registry or register live buses.

### Events and collections on other components

The event and collection controls are shared with ordinary component members. A scene behaviour registered with `components.Register<T>("Game.RewardTrigger")` can expose public editable members:

```csharp
public sealed class RewardTrigger(EventDispatcher dispatcher) : ISceneBehaviour
{
    public Dictionary<string, List<int>> Rewards = [];
    public EventBusBinding OnReward;

    public void Update(float deltaTime) { }
    public void Award() => OnReward.Publish(dispatcher, "reward-trigger");
}
```

After rebuilding and refreshing the component picker, **Add Component** creates Inspector fields for these members. `Rewards` gets editable dictionary/list rows; `OnReward` gets the same bus, event struct, and payload controls as a button. Authored values are assigned after scene behaviours are created and before `Start()`. Existing components show **Add New Script Fields** when new public members are added later. Public settable properties work too; private and readonly members are not authored.

Component templates can also declare an event field with `<property name="OnReward" type="event" bus="ApplicationBus" eventType="Assembly:Namespace.RewardEvent">{}</property>` or collections with `type="list" elementType="string"` and `type="dictionary" keyType="string" valueType="List<int>"`. Their collection values are JSON; `ComponentValue.Read<T>(field)` reads them in runtime code. `EventBusBinding.Read(field)` reads a template event and `Publish(dispatcher, source)` sends it. This lets custom component factories use the same controls without registering a reflected C# behaviour.

The UI host must supply its registry through `dispatcher.Buses = buses`. SceneWorld's injected dispatcher automatically receives a scene registry view: its own `SceneBus`, plus the shared `ApplicationBus` and custom application buses. The application registry itself has no scene bus; use keyed scene injection or the scene dispatcher's registry. For manual lifetimes, `applicationRegistry.CreateSceneRegistry()` creates an independently disposable view that owns its scene bus and borrows the application buses. A standalone UI host configures its own dispatcher/registry. Serialized buttons store the bus name, assembly/type identity without a version, and JSON payload; cooked assets retain these values. Normal code calls to `Publish<T>` do not use JSON or reflection.

## Direct functions

```csharp
[EventTarget("inventory")] // Declares this service target for editor discovery.
public sealed class InventoryActions
{
    public void Open() { /* ... */ }
}

dispatcher.RegisterTarget("inventory", actions);
```

The attribute does not construct or register an object. Service owners register their live instances. SceneWorld automatically registers instantiated behaviours by their component IDs in its scene-scoped dispatcher, available through dependency injection or `world.Events`. Disabled or removed scene components reject direct calls. Configure its asset resolver when using asset channels.

The editor reflects compiled public methods, with source discovery for unbuilt compatible methods; **Refresh Functions** updates the picker after code changes. Runtime dispatch validates the actual loaded object, method ID/signature, and ambiguity. Private methods, property accessors, static methods, generic methods, and incompatible signatures are excluded. `[AnimationEvent]` remains supported for existing public compatible functions. Unattributed connections need updating if their method name or parameter type changes; use an optional stable-ID attribute when preserving bindings across those changes matters.

## Animation events

Animation markers now offer **Event Asset** and **Function**, using the same dispatcher, assets, and payload as buttons. Legacy markers without a mode remain function calls. An empty function target means the playback owner's registered target ID.

`GameAnimationClip.Load` loads markers. A playback owner advances events explicitly:

```csharp
clip.DispatchEvents(previousElapsed, elapsed, dispatcher, animatorTargetId);
```

Use unwrapped elapsed time for looping clips. The interval is `(previousElapsed, elapsed]`; start with a negative previous time to include a marker at zero. Advancing across multiple loops dispatches each crossed marker; backwards seeks do not dispatch. Rendering samples and editor scrubbing remain free of gameplay side effects. Existing custom render-only animation players must call this API from their playback update to execute authored markers.

## Game menu

### Console test event

`YoureHereAgain.Events.ConsoleTestEvent` is a payload-free `IEvent` for checking button connections. Build the game, refresh the event picker, then select **Event Bus â†’ ApplicationBus â†’ ConsoleTestEvent** on a button. No payload controls are needed; click the button during Play. The editor's player output should contain exactly:

```text
ConsoleTestEvent was called.
```

The test listener subscribes to `ApplicationBus` and unsubscribes when the game session ends. Menu buttons use the session registry; no existing button is reassigned automatically.

The shipped UI manager uses event assets under `Assets/Game/UI/Events` for fixed buttons, including Resume, Restart, Back, page navigation, and confirmations. `CampaignButtonEvents.cs` subscribes those assets directly to game methods. The same methods are offered under the `campaign-menu` target for Function connections. Toggle, dropdown and slider resets call typed functions on this target; repeated list buttons retain string actions. Invalid string routes report the originating button and action.

### Typed toggle, dropdown and slider values

`BrutalForge.Runtime.UI.Text`, `Button`, `Toggle`, and `Dropdown` are typed views over their UI component documents. Construct one with the component node to read or edit the same data that the UI host renders and the scene/prefab saves; they are document components rather than independently updated scene behaviours.

For toggles, dropdowns and sliders, the Inspector's **Value Binding** selects a runtime target and compatible property. Toggle properties must be public readable/writable `bool`; dropdown properties must be public readable/writable `int`, and slider properties must be public readable/writable `float`. Slider writes reject nonfinite values and clamp to their authored minimum/maximum. The serialized connection stores `valueTarget` and `valueProperty`. The UI host uses `ValueBinding` and its `EventDispatcher` to read current values and apply changes directly. Invalid types, missing targets, and inactive registered components report diagnostics without changing another setting. Existing imported controls can still read their legacy model binding.

Dropdowns can obtain live labels from a public read-only `string[]` property named `<Property>Options` on the same target, or use their authored `options`. For example, the options page connects to `campaign-menu.Resolution` with labels from `ResolutionOptions`; fullscreen uses `FullScreenMode` and `FullScreenModeOptions`. `CampaignButtonEvents.cs` registers this service and forwards properties to `GameOptions`, the renderer, or audio system. `OptionsPage.prefab.json` owns the authored controls shared by both menu managers. After changing service properties, rebuild the game and choose **Refresh Properties** in the Inspector. Editor previews use authored defaults without applying game settings.

The game has not been migrated to typed buses. The bus implementation and button publishing mode are available for developers to opt into.

Event diagnostics go to standard error (captured by the editor's player output); hosts can replace `EventDispatcher.Diagnostic` to route them elsewhere. Repeated identical diagnostics are deduplicated within a dispatcher. Menu dispatchers are scoped to their drawn page model.

UI controller selection: `Engine.EventSystems.EventSystem` exposes `m_FirstSelected` as a scene object reference. Add `Engine.UI.PageSelection` to a page and assign `firstSelected` to override the initial selectable when it opens. Without a visible, enabled target, Canvas selects the first eligible control. `UiPageTree.Show` requests fresh focus on every page opening. ImGui supplies automatic directional navigation; inactive, hidden, disabled and fully clipped controls cannot receive navigation. Transformed buttons preserve native keyboard/gamepad activation.
