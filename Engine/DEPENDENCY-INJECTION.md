# Dependency injection

The runtime uses `Microsoft.Extensions.DependencyInjection` 10.0.12. Games own their
registrations; the engine owns container and scene lifetimes.

```csharp
using BrutalForge.Runtime.Scenes;
using Microsoft.Extensions.DependencyInjection;

public sealed class GameModule : IGameModule
{
    public void ConfigureServices(IServiceCollection services)
    {
        services.AddSingleton<SaveService>();
        services.AddScoped<LevelState>();
        services.AddTransient<PathRequest>();
    }
    public void Register(ComponentRegistry components)
        => components.Register<Door>("MyGame.Door");
}

public sealed class Door(SceneBehaviourContext context, LevelState level) : ISceneBehaviour
{
    public void Start() { /* Dependencies are ready. */ }
    public void Update(float dt) { /* Use context.Entity and level. */ }
}
```

`ScenePlayer` calls `ConfigureServices` once per launch. Singletons live until the
game exits. Every `SceneWorld` creates a separate scope: scoped services are shared
within a scene and disposed on unload. Transients are created on each resolution.
Injecting `SceneDocument` provides the isolated runtime document.

The `SceneBehaviourContext` parameter is optional. Existing factory registrations
also work. Only explicitly registered components instantiate behaviours; service
registration does not spawn objects.

Prefer constructor injection for new code. Existing objects can use the engine's
`BrutalForge.Runtime.DependencyInjection.InjectAttribute`:

```csharp
[Inject] private LevelState level = null!;
[Inject] public SaveService Saves { get; private set; } = null!;
[Inject] private void Initialize(LevelState state) { }
[Inject("project")] private IEventBus events = null!;
```

Keyed members use `AddKeyedSingleton`, `AddKeyedScoped` or `AddKeyedTransient`.
Members are injected base class first, before `Start()`. Static, readonly, indexed,
generic-method and by-reference targets are rejected. Missing dependencies fail
explicitly. Scoped resolution from the project root is rejected.

Custom loops can use `new GameServices(ConfigureServices)`, `CreateScope()`,
`scope.Resolve<T>()` and `scope.Create<T>(runtimeArguments)`. Create constructs an
unregistered object, injects members and owns its disposal. `Inject(existing)`
does not take ownership. Do not separately dispose container-owned objects.
Behaviour `Stop()` runs before service disposal; failed startup also cleans up.

You're Here Again registers services in `Runtime/GameServiceRegistration.cs`.
Its compatibility campaign loop uses a session scope for persistent rendering,
physics, player, audio, UI and input. Existing level/combat ownership stays in the
game's physics world. Native scenes use SceneWorld scopes. The empty-game template
demonstrates constructor injection.
