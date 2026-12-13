using Brutal.Numerics;
using BrutalForge.Runtime.Documents;
using Microsoft.Extensions.DependencyInjection;
using BrutalForge.Runtime.DependencyInjection;
using BrutalForge.Runtime.Physics;
using BrutalForge.Runtime.Player;
using System.Globalization;
using System.Reflection;
using System.Buffers;

namespace BrutalForge.Runtime.Scenes;

/// <summary>Lifecycle hooks a scene behaviour implements; callbacks dispatch through registered runtime behaviours.</summary>
/// <remarks>Full reference: <seealso href="https://deviousdevs.co.nz/brutalforge/reference/BrutalForge.Runtime.Scenes.ISceneBehaviour.html">Open in Script Reference</seealso>.</remarks>
public interface ISceneBehaviour
{
    /// <summary>Runs once after deserialization, scene attachment, injection and collider binding, before the first Start.</summary>
    void Construct()
    {
    }
    void Start()
    {
    }
    void Update(float deltaTime);
    void Stop()
    {
    }
    void OnTriggerEnter(SceneContact contact)
    {
    }
    void OnTriggerStay(SceneContact contact)
    {
    }
    void OnTriggerExit(SceneContact contact)
    {
    }
    void OnCollisionEnter(SceneContact contact)
    {
    }
    void OnCollisionStay(SceneContact contact)
    {
    }
    void OnCollisionExit(SceneContact contact)
    {
    }
}
/// <summary>One contact between a bound body and another body or external actor, as delivered to behaviour callbacks.</summary>
/// <remarks>Full reference: <seealso href="https://deviousdevs.co.nz/brutalforge/reference/BrutalForge.Runtime.Scenes.struct.html">Open in Script Reference</seealso>.</remarks>
public readonly record struct SceneContact
{
    public PhysicsContactPhase Phase
    {
        get; init;
    }
    public PhysicsBodyId3D SelfBodyId
    {
        get; init;
    }
    public PhysicsBodyId3D OtherBodyId
    {
        get; init;
    }
    public uint SelfBody
    {
        get => checked((uint)SelfBodyId.Value);
        init => SelfBodyId = SelfBodyId with { Value = value };
    }
    public uint OtherBody
    {
        get => checked((uint)OtherBodyId.Value);
        init => OtherBodyId = OtherBodyId with { Value = value };
    }
    public AssetNode? OtherEntity
    {
        get; init;
    }
    public float3 Point
    {
        get; init;
    }
    public float3 Normal
    {
        get; init;
    }
    public float PenetrationDepth
    {
        get; init;
    }

    public SceneContact(PhysicsContactPhase Phase, uint SelfBody, uint OtherBody, AssetNode? OtherEntity, float3 Point, float3 Normal, float PenetrationDepth)
    {
        this.Phase = Phase;
        SelfBodyId = new PhysicsBodyId3D(PhysicsBackend3D.Jolt, SelfBody);
        OtherBodyId = new PhysicsBodyId3D(PhysicsBackend3D.Jolt, OtherBody);
        this.OtherEntity = OtherEntity;
        this.Point = Point;
        this.Normal = Normal;
        this.PenetrationDepth = PenetrationDepth;
    }

    public SceneContact(PhysicsContactPhase Phase, PhysicsBodyId3D SelfBodyId, PhysicsBodyId3D OtherBodyId, AssetNode? OtherEntity, float3 Point, float3 Normal, float PenetrationDepth)
    {
        this.Phase = Phase;
        this.SelfBodyId = SelfBodyId;
        this.OtherBodyId = OtherBodyId;
        this.OtherEntity = OtherEntity;
        this.Point = Point;
        this.Normal = Normal;
        this.PenetrationDepth = PenetrationDepth;
    }

    public void Deconstruct(out PhysicsContactPhase Phase, out uint SelfBody, out uint OtherBody, out AssetNode? OtherEntity,
        out float3 Point, out float3 Normal, out float PenetrationDepth)
    {
        Phase = this.Phase;
        SelfBody = this.SelfBody;
        OtherBody = this.OtherBody;
        OtherEntity = this.OtherEntity;
        Point = this.Point;
        Normal = this.Normal;
        PenetrationDepth = this.PenetrationDepth;
    }
}
/// <summary>A scene module registers the game's script components and scene services; scene loaders create one per game.</summary>
/// <remarks>Full reference: <seealso href="https://deviousdevs.co.nz/brutalforge/reference/BrutalForge.Runtime.Scenes.IGameModule.html">Open in Script Reference</seealso>.</remarks>
public interface IGameModule
{
    /// <summary>Discovers this module's scene components automatically. Override only for custom factories or aliases.</summary>
    void Register(ComponentRegistry components) => components.RegisterModule(GetType());
    void ConfigureServices(IServiceCollection services)
    {
    }
    /// <summary>
    /// Services for a whole player session on top of <see cref="ConfigureServices"/>: the game's per-frame player services
    /// (<c>AddPlayerService</c>), its renderer, world and UI. The engine adds input, audio and plugins itself.
    /// </summary>
    void ConfigureSession(IServiceCollection services)
    {
    }
}

public static class GameModuleExtensions
{
    /// <summary>Exposes default interface registration to callers holding a concrete module type.</summary>
    public static void Register(this IGameModule module, ComponentRegistry components)
    {
        ArgumentNullException.ThrowIfNull(module);
        module.Register(components);
    }
}
/// <summary>
/// Runtime context attached to one scene behaviour: its entity, component, scene and scene services,
/// plus hierarchy and global component queries.
/// </summary>
/// <remarks>Full reference: <seealso href="https://deviousdevs.co.nz/brutalforge/reference/BrutalForge.Runtime.Scenes.SceneBehaviourContext.html">Open in Script Reference</seealso>.</remarks>
public sealed record SceneBehaviourContext(AssetNode Entity, AssetNode Component, SceneDocument Scene, GameServiceScope Services)
{
    private readonly SceneWorld? world;
    internal SceneBehaviourContext(AssetNode entity, AssetNode component, SceneDocument scene, GameServiceScope services, SceneWorld world) : this(entity, component, scene, services) => this.world = world;
    public SceneWorld World => world ?? throw new InvalidOperationException("Scene queries require a context created by a SceneWorld.");
    public T? GetComponent<T>() where T : class, ISceneBehaviour => World.GetComponent<T>(Entity);
    public T[] GetComponents<T>() where T : class, ISceneBehaviour => World.GetComponents<T>(Entity);
    public T? GetComponentInChildren<T>(bool includeInactive = false) where T : class, ISceneBehaviour => World.GetComponentInChildren<T>(Entity, includeInactive);
    public T[] GetComponentsInChildren<T>(bool includeInactive = false) where T : class, ISceneBehaviour => World.GetComponentsInChildren<T>(Entity, includeInactive);
    public T? GetComponentInParent<T>(bool includeInactive = false) where T : class, ISceneBehaviour => World.GetComponentInParent<T>(Entity, includeInactive);
    public T[] GetComponentsInParent<T>(bool includeInactive = false) where T : class, ISceneBehaviour => World.GetComponentsInParent<T>(Entity, includeInactive);
    public T? FindFirstObjectByType<T>(bool includeInactive = false) where T : class, ISceneBehaviour => World.FindFirstObjectByType<T>(includeInactive);
    public T? FindAnyObjectByType<T>(bool includeInactive = false) where T : class, ISceneBehaviour => World.FindAnyObjectByType<T>(includeInactive);
    public T[] FindObjectsByType<T>(bool includeInactive = false) where T : class, ISceneBehaviour => World.FindObjectsByType<T>(includeInactive);
}
/// <summary>Groups the component types scenes can author and instantiate as running behaviours.</summary>
/// <remarks>Full reference: <seealso href="https://deviousdevs.co.nz/brutalforge/reference/BrutalForge.Runtime.Scenes.ComponentRegistry.html">Open in Script Reference</seealso>.</remarks>
public sealed class ComponentRegistry
{
    private readonly Dictionary<string, Func<AssetNode, AssetNode, ISceneBehaviour>> factories = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Func<SceneBehaviourContext, ISceneBehaviour>> injected = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Type> authoredTypes = new(StringComparer.Ordinal);
    private readonly Dictionary<System.Reflection.Assembly, string[]> moduleNamespaces = [];
    private readonly Dictionary<Type, string> namesByType = [];
    private readonly Dictionary<string, string?> aliases = new(StringComparer.Ordinal);
    public ComponentRegistry()
    {
        Register<Physics.Rigidbody>("Engine.Rigidbody");
        Register<Fog>(typeof(Fog).FullName!);
        Register<PixelOutline>(typeof(PixelOutline).FullName!);
        Register<Wind>(typeof(Wind).FullName!);
        Register<Physics.HingeJoint>("Engine.HingeJoint");
    }
    /// <summary>Component type names registered in this registry, in registration order.</summary>
    public IReadOnlyCollection<string> Types => factories.Keys.Concat(injected.Keys).ToArray();
    /// <summary>The CLR type registered for each component type name.</summary>
    public IReadOnlyDictionary<string, Type> AuthoredTypes => authoredTypes;
    internal string? TypeFor(Type behaviour) => namesByType.GetValueOrDefault(behaviour);
    /// <summary>Registers a component type under a custom name using a factory that receives the entity and component nodes.</summary>
    public void Register(string type, Func<AssetNode, AssetNode, ISceneBehaviour> factory)
    {
        if (injected.ContainsKey(type))
            throw new ArgumentException("Component is already registered: " + type);
        factories.Add(type, factory);
    }
    /// <summary>Registers <typeparamref name="T"/> under the given component type name. Names must not collide with an existing registration.</summary>
    public void Register<T>(string type) where T : class, ISceneBehaviour
    {
        if (factories.ContainsKey(type))
            throw new ArgumentException("Component is already registered: " + type);
        var contextual = typeof(T).GetConstructors().Any(c => c.GetParameters().Any(p => p.ParameterType == typeof(SceneBehaviourContext)));
        injected.Add(type, context => context.Services.CreateSceneBehaviour<T>(context, contextual));
        authoredTypes.Add(type, typeof(T));
        namesByType.TryAdd(typeof(T), type);
        AddAlias(typeof(T).Name, type);
        if (typeof(T).FullName is { } fullName && fullName != typeof(T).Name)
            AddAlias(fullName, type);
    }

    private void AddAlias(string alias, string type)
    {
        if (!aliases.TryAdd(alias, type))
            aliases[alias] = null;
    }
    /// <summary>Registers <typeparamref name="T"/> under its class name, the most common registration.</summary>
    public void Register<T>() where T : class, ISceneBehaviour => Register<T>(typeof(T).Name);
    /// <summary>Discovers concrete scene behaviours in a game assembly and registers them through the normal DI creation path.</summary>
    /// <remarks>Abstract, open generic and runtime-only types without generated authoring schemas are excluded.
    /// Existing registrations retain their factories and aliases.
    /// IDs use full C# names; short names remain supported when unambiguous.
    /// A component in another module scope retains its shared base component's ID.
    /// For assemblies containing multiple modules, use RegisterModule to select one scope and its fallbacks.</remarks>
    public void RegisterAssembly(System.Reflection.Assembly assembly)
    {
        ArgumentNullException.ThrowIfNull(assembly);
        System.Runtime.CompilerServices.RuntimeHelpers.RunModuleConstructor(assembly.ManifestModule.ModuleHandle);
        RegisterTypes(assembly.GetTypes());
    }
    private void RegisterTypes(IEnumerable<Type> candidates)
    {
        var types = candidates
            .Where(type => type.IsClass && !type.IsAbstract && !type.ContainsGenericParameters
                && typeof(ISceneBehaviour).IsAssignableFrom(type) && GeneratedComponentSchemas.TryGet(type, out _))
            .OrderBy(type => type.FullName, StringComparer.Ordinal).ToArray();
        var register = typeof(ComponentRegistry).GetMethods()
            .Single(method => method.Name == nameof(Register) && method.IsGenericMethodDefinition && method.GetParameters().Length == 1);
        var existing = Types.ToHashSet(StringComparer.Ordinal);
        var discovered = types.Where(type => !authoredTypes.ContainsValue(type))
            .Select(type => (Type: type, Id: ComponentIdentity(type)))
            .Where(entry => !existing.Contains(entry.Id)).ToArray();
        var duplicate = discovered.GroupBy(entry => entry.Id, StringComparer.Ordinal).FirstOrDefault(group => group.Count() > 1);
        if (duplicate != null)
            throw new InvalidDataException($"Multiple components implement '{duplicate.Key}': {string.Join(", ", duplicate.Select(entry => entry.Type.FullName))}. Choose the implementation explicitly in the module.");
        foreach (var entry in discovered)
        {
            register.MakeGenericMethod(entry.Type).Invoke(this, [entry.Id]);
        }
    }
    /// <summary>Discovers a module's components first, followed by shared module and behaviour base assemblies.</summary>
    /// <remarks>Server overrides take precedence; newly added shared game components need no second registration list.</remarks>
    public void RegisterModule(Type moduleType)
    {
        ArgumentNullException.ThrowIfNull(moduleType);
        if (!typeof(IGameModule).IsAssignableFrom(moduleType)) throw new ArgumentException("Expected a game module type.", nameof(moduleType));
        var pending = new Queue<(System.Reflection.Assembly Assembly, string Scope)>();
        var visited = new HashSet<(System.Reflection.Assembly Assembly, string Scope)>();
        pending.Enqueue((moduleType.Assembly, moduleType.Namespace ?? ""));
        for (var shared = moduleType.BaseType; shared != null && typeof(IGameModule).IsAssignableFrom(shared); shared = shared.BaseType)
            pending.Enqueue((shared.Assembly, shared.Namespace ?? ""));
        while (pending.TryDequeue(out var scope))
        {
            if (scope.Assembly == typeof(IGameModule).Assembly || !visited.Add(scope)) continue;
            System.Runtime.CompilerServices.RuntimeHelpers.RunModuleConstructor(scope.Assembly.ManifestModule.ModuleHandle);
            var types = scope.Assembly.GetTypes().Where(type => ComponentScope(type) == scope.Scope).ToArray();
            RegisterTypes(types);
            foreach (var type in types.Where(type => typeof(ISceneBehaviour).IsAssignableFrom(type)).OrderBy(type => type.FullName, StringComparer.Ordinal))
                for (var shared = type.BaseType; shared != null && typeof(ISceneBehaviour).IsAssignableFrom(shared); shared = shared.BaseType)
                    if (shared.Assembly != typeof(ISceneBehaviour).Assembly)
                        pending.Enqueue((shared.Assembly, ComponentScope(shared)));
        }
    }
    private string ComponentScope(Type type)
    {
        if (!moduleNamespaces.TryGetValue(type.Assembly, out var scopes))
        {
            scopes = type.Assembly.GetTypes().Where(candidate => candidate.IsClass && typeof(IGameModule).IsAssignableFrom(candidate))
                .Select(candidate => candidate.Namespace ?? "").Distinct().OrderByDescending(value => value.Length).ThenBy(value => value, StringComparer.Ordinal).ToArray();
            moduleNamespaces.Add(type.Assembly, scopes);
        }
        var name = type.Namespace ?? "";
        return scopes.FirstOrDefault(scope => scope.Length == 0 || name == scope || name.StartsWith(scope + ".", StringComparison.Ordinal))
            ?? scopes.LastOrDefault() ?? "";
    }
    private string ComponentIdentity(Type type)
    {
        var identity = type;
        while (identity.BaseType is { } shared && (shared.Assembly != identity.Assembly || ComponentScope(shared) != ComponentScope(identity))
            && shared.Assembly != typeof(ISceneBehaviour).Assembly && typeof(ISceneBehaviour).IsAssignableFrom(shared)
            && !shared.IsAbstract)
            identity = shared;
        return identity.FullName ?? identity.Name;
    }
    internal ISceneBehaviour? Create(AssetNode entity, AssetNode component) => factories.TryGetValue((string?)component.Property("type") ?? "", out var factory) ? factory(entity, component) : null;
    internal bool CanCreate(AssetNode component)
    {
        var name = (string?)component.Property("type") ?? "";
        return injected.ContainsKey(name) || aliases.ContainsKey(name) || factories.ContainsKey(name)
            || BuiltinComponents.Normalize(name) == "Engine.AudioSource";
    }

    internal ISceneBehaviour? Create(SceneBehaviourContext context)
    {
        var name = (string?)context.Component.Property("type") ?? "";
        if (injected.TryGetValue(name, out var factory))
            return factory(context);
        if (aliases.TryGetValue(name, out var alias))
        {
            if (alias == null)
                throw new InvalidDataException($"Component name '{name}' is ambiguous; store its full C# name.");
            return injected[alias](context);
        }
        var behaviour = Create(context.Entity, context.Component)
            ?? (BuiltinComponents.Normalize(name) == "Engine.AudioSource" ? new Audio.AudioSourcePlayback(context) : null);
        if (behaviour is SceneBehaviour script)
            script.Attach(context);
        if (behaviour != null)
        {
            if (behaviour is IDisposable disposable)
                context.Services.Own(disposable);
            context.Services.InjectSceneBehaviour(behaviour, context);
        }
        return behaviour;
    }
}
/// <summary>
/// A live scene: instantiates registered behaviours, applies authored component values, dispatches
/// physics contacts and events, advances scheduled calls and owns the scene service scope.
/// </summary>
/// <remarks>Full reference: <seealso href="https://deviousdevs.co.nz/brutalforge/reference/BrutalForge.Runtime.Scenes.SceneWorld.html">Open in Script Reference</seealso>.</remarks>
public sealed class SceneWorld : IDisposable
{
    /// <summary>The scene's cloned working document; authored entities and components live here.</summary>
    public SceneDocument Scene
    {
        get;
    }
    /// <summary>The scene's event dispatcher: UI event targets, timed events and published typed events.</summary>
    public BrutalForge.Runtime.Events.EventDispatcher Events
    {
        get;
    }
    private sealed class Entry(AssetNode entity, AssetNode component, ISceneBehaviour behaviour)
    {
        public AssetNode Entity = entity, Component = component; public ISceneBehaviour Behaviour = behaviour; public bool Running; public bool Registered = true;
    }
    private readonly List<Entry> behaviours = [];
    private readonly Dictionary<ISceneBehaviour, Entry> byBehaviour = new(ReferenceEqualityComparer.Instance);
    private readonly HashSet<AssetNode> attachedComponents = [];
    private int behaviourIterations;
    private bool removedDuringIteration;

    // Lifecycle callbacks may add or remove behaviours. Capture the original range,
    // and keep removed entries in place until the outermost callback loop finishes.
    private readonly struct BehaviourIteration : IDisposable
    {
        private readonly SceneWorld world;
        public int Count { get; }

        public BehaviourIteration(SceneWorld world)
        {
            this.world = world;
            Count = world.behaviours.Count;
            world.behaviourIterations++;
        }

        public void Dispose()
        {
            if (--world.behaviourIterations == 0 && world.removedDuringIteration)
            {
                world.behaviours.RemoveAll(static entry => !entry.Registered);
                world.removedDuringIteration = false;
            }
        }
    }

    private void RemoveEntry(Entry entry)
    {
        entry.Registered = false;
        byBehaviour.Remove(entry.Behaviour);
        attachedComponents.Remove(entry.Component);
        if (behaviourIterations == 0)
            behaviours.Remove(entry);
        else
            removedDuringIteration = true;
    }
    private static readonly HashSet<string> hiddenMethods = [nameof(ISceneBehaviour.Construct), nameof(ISceneBehaviour.Start), nameof(ISceneBehaviour.Update), nameof(ISceneBehaviour.Stop), nameof(ISceneBehaviour.OnTriggerEnter), nameof(ISceneBehaviour.OnTriggerStay), nameof(ISceneBehaviour.OnTriggerExit), nameof(ISceneBehaviour.OnCollisionEnter), nameof(ISceneBehaviour.OnCollisionStay), nameof(ISceneBehaviour.OnCollisionExit)];
    private readonly ComponentRegistry components;
    private readonly Func<string, Type, object?> resolveAuthoringReference;
    private readonly List<ISceneSystem> systems = [];

    /// <summary>Adds callable public methods to component nodes in an inspection selection.</summary>
    public void AddInspectionMethods(AssetNode? selection)
    {
        if (selection == null)
            return;
        var entity = byEntity.Keys.FirstOrDefault(candidate => (string?)candidate.Property("id") == (string?)selection.Property("id"));
        if (entity == null || !byEntity.TryGetValue(entity, out var entries))
            return;
        var components = selection.Children("component").ToArray();
        var sourceComponents = entity.Children("component").ToArray();
        foreach (var entry in entries.Where(Attached))
        {
            var index = Array.IndexOf(sourceComponents, entry.Component);
            if (index < 0 || index >= components.Length)
                continue;
            foreach (var method in CallableMethods(entry.Behaviour.GetType()))
            {
                var methodNode = new AssetNode("method", new AssetProperty("id", MethodId(method)), new AssetProperty("name", method.Name), new AssetProperty("returnType", TypeName(method.ReturnType)));
                foreach (var parameter in method.GetParameters())
                    methodNode.Add(new AssetNode("parameter", new AssetProperty("name", parameter.Name ?? "value"), new AssetProperty("type", TypeName(parameter.ParameterType)), new AssetProperty("optional", parameter.HasDefaultValue), parameter.HasDefaultValue && parameter.DefaultValue != null ? Convert.ToString(parameter.DefaultValue, CultureInfo.InvariantCulture) ?? "" : ""));
                components[index].Add(methodNode);
            }
        }
    }

    /// <summary>Invokes a method advertised by <see cref="AddInspectionMethods"/>.</summary>
    public void Invoke(SceneMethodCall call)
    {
        var entity = byEntity.Keys.FirstOrDefault(candidate => (string?)candidate.Property("id") == call.ObjectId) ?? throw new InvalidOperationException("This object is no longer in the running scene.");
        var component = entity.Children("component").ElementAtOrDefault(call.ComponentIndex) ?? throw new InvalidOperationException("This component is no longer attached.");
        var entry = byEntity[entity].FirstOrDefault(candidate => ReferenceEquals(candidate.Component, component) && Attached(candidate)) ?? throw new InvalidOperationException("This component has no live behaviour.");
        var method = CallableMethods(entry.Behaviour.GetType()).SingleOrDefault(candidate => MethodId(candidate) == call.MethodId) ?? throw new InvalidOperationException("This method is no longer callable.");
        var parameters = method.GetParameters();
        if (parameters.Length != call.Arguments.Length)
            throw new InvalidOperationException("Method argument count changed.");
        var values = parameters.Select((parameter, index) => ParseArgument(call.Arguments[index], parameter.ParameterType)).ToArray();
        try
        {
            method.Invoke(entry.Behaviour, values);
        }
        catch (TargetInvocationException error) { throw new InvalidOperationException(error.InnerException?.Message ?? error.Message, error.InnerException ?? error); }
    }

    private static IEnumerable<MethodInfo> CallableMethods(Type type) => type.GetMethods(BindingFlags.Instance | BindingFlags.Public)
        .Where(method => method.DeclaringType != typeof(object) && method.DeclaringType != typeof(SceneBehaviour) && !method.IsSpecialName && !method.IsGenericMethod && !hiddenMethods.Contains(method.Name) && method.GetParameters().All(parameter => SupportedParameter(parameter.ParameterType)));
    private static bool SupportedParameter(Type type)
    {
        type = Nullable.GetUnderlyingType(type) ?? type;
        return type == typeof(string) || type == typeof(bool) || type.IsEnum || type.IsPrimitive && type != typeof(IntPtr) && type != typeof(UIntPtr) || type == typeof(decimal) || type == typeof(AssetNode) || typeof(ISceneBehaviour).IsAssignableFrom(type);
    }
    private static string MethodId(MethodInfo method) => method.Name + "(" + string.Join(',', method.GetParameters().Select(parameter => parameter.ParameterType.AssemblyQualifiedName)) + ")";
    private static string TypeName(Type type) => Nullable.GetUnderlyingType(type) is { } nullable ? TypeName(nullable) + "?" : type == typeof(string) ? "String" : type == typeof(bool) ? "Boolean" : type == typeof(AssetNode) ? "GameObject" : typeof(ISceneBehaviour).IsAssignableFrom(type) ? type.Name : type.Name;
    private object? ParseArgument(string value, Type type)
    {
        var nullable = Nullable.GetUnderlyingType(type);
        if (nullable != null && value.Length == 0)
            return null;
        type = nullable ?? type;
        if (type == typeof(string))
            return value;
        if (type == typeof(bool))
            return bool.Parse(value);
        if (type.IsEnum)
            return Enum.Parse(type, value, true);
        if (type == typeof(AssetNode))
            return Scene.Entities.FirstOrDefault(entity => (string?)entity.Property("id") == value) ?? throw new InvalidOperationException("Referenced object no longer exists.");
        if (typeof(ISceneBehaviour).IsAssignableFrom(type))
        {
            var entity = Scene.Entities.FirstOrDefault(candidate => (string?)candidate.Property("id") == value) ?? throw new InvalidOperationException("Referenced object no longer exists.");
            return byEntity.GetValueOrDefault(entity)?.Select(entry => entry.Behaviour).FirstOrDefault(type.IsInstanceOfType) ?? throw new InvalidOperationException("Referenced object does not contain " + type.Name + ".");
        }
        return Convert.ChangeType(value, type, CultureInfo.InvariantCulture);
    }
    private readonly List<Collider> colliders = [];
    private readonly List<ScheduledCall> scheduled = [];
    private readonly ISceneActivation? activation;
    private readonly Dictionary<AssetNode, List<Entry>> byEntity = [];
    private readonly Dictionary<PhysicsBodyId3D, AssetNode> physicsEntities = [];
    /// <summary>Returns the local scene object bound to a physics hit, when the body has a scene binding.</summary>
    public AssetNode? EntityForBody(PhysicsBodyId3D body) => physicsEntities.GetValueOrDefault(body);
    private IPhysicsWorld3D? physics;
    private readonly Action<PhysicsWorldContact3D> physicsContactHandler;
    /// <summary>Services scoped to this scene, resolved by behaviour dependencies and behaviour code.</summary>
    public GameServiceScope Services
    {
        get;
    }
    /// <summary>Entity identities captured before any runtime behaviours construct or spawn objects.</summary>
    public IReadOnlyList<string> AuthoredEntityIds { get; }
    private readonly GameServices? ownedServices;
    private object? ResolveAuthoringReference(string id, Type type)
    {
        // Serialized scene links remain valid while their targets are disabled or inactive.
        // Deleted or external prefab targets behave like unassigned scene references.
        if (typeof(ISceneBehaviour).IsAssignableFrom(type) || type == typeof(AssetNode))
        {
            object? value = typeof(ISceneBehaviour).IsAssignableFrom(type)
                ? behaviours.FirstOrDefault(entry => entry.Registered && (string?)entry.Component.Property("id") == id)?.Behaviour
                : Scene.Root.Descendants().FirstOrDefault(node => node.Name is "entity" or "component" && (string?)node.Property("id") == id);
            if (value == null)
            {
                Events.Report(id, $"Scene object reference '{id}' is missing; expected {type.Name}. Using null.");
                return null;
            }
            if (!type.IsInstanceOfType(value))
                throw new InvalidDataException($"Scene object reference '{id}' is {value.GetType().Name}; expected {type.Name}.");
            return value;
        }
        return typeof(Assets.AssetObject).IsAssignableFrom(type)
            ? (Services.Services.GetService<Assets.GameAssetCatalog>() ?? throw new InvalidOperationException("Register the game asset catalog to load typed asset references.")).ResolveAsset(id, type)
            : typeof(ComponentDocument).IsAssignableFrom(type)
                ? ComponentReferenceSerialization.Resolve(Scene.Root, id, type, Services.Services.GetService<Assets.GameAssetCatalog>())
            : Events.ResolveReference(id, type);
    }
    private bool disposed;
    private bool initializing = true;
    private Audio.AudioEngine? acousticsAudio;
    public SceneWorld(SceneDocument source, ComponentRegistry components) : this(source, components, new GameServices(), true) { }
    public SceneWorld(SceneDocument source, ComponentRegistry components, GameServices services) : this(source, components, services, false) { }
    /// <summary>Instantiates a complete hierarchy as a presentation-only replica, without activating gameplay or physics.</summary>
    public AssetNode InstantiatePresentation(AssetNode source, string? name = null)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        var instance = Scene.Instantiate(source, name: name);
        instance.SetProperty("presentationOnly", true);
        foreach (var entity in instance.DescendantsAndSelf("entity"))
        {
            foreach (var collider in entity.Children("collider")) collider.SetProperty("enabled", false);
            foreach (var component in entity.Children("component"))
            {
                var type = (string?)component.Property("type") ?? "";
                var builtin = BuiltinComponents.Normalize(type);
                if (components.AuthoredTypes.Any(pair => pair.Key == type || pair.Value.FullName == type || pair.Value.Name == type)
                    || builtin is "Engine.Camera" or "Engine.AudioSource" or "Engine.AudioListener" || SceneGeometryExtensions.Supports(component))
                    component.SetProperty("enabled", false);
                if (builtin == "Engine.PrimitiveMesh")
                {
                    var solid = component.Children("property").FirstOrDefault(p => (string?)p.Property("name") == "solid");
                    if (solid == null) { solid = new AssetNode("property", new AssetProperty("name", "solid")); component.Add(solid); }
                    solid.Value = "false";
                }
            }
        }
        return instance;
    }
    /// <summary>Creates a scene entity at a local position with an optional local rotation and parent.</summary>
    public AssetNode CreateEntity(string name, float3 position, floatQuat? rotation = null, AssetNode? parent = null)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (!float.IsFinite(position.X) || !float.IsFinite(position.Y) || !float.IsFinite(position.Z))
            throw new ArgumentOutOfRangeException(nameof(position), "Entity position must be finite.");
        if (rotation is { } requestedRotation)
        {
            var length = requestedRotation.X * requestedRotation.X + requestedRotation.Y * requestedRotation.Y
                + requestedRotation.Z * requestedRotation.Z + requestedRotation.W * requestedRotation.W;
            if (!float.IsFinite(length) || length <= 0)
                throw new ArgumentOutOfRangeException(nameof(rotation), "Entity rotation must be finite and nonzero.");
        }
        var entity = Scene.CreateEntityWithId(Guid.NewGuid().ToString("N"), name, parent, runtimePose: true);
        entity.Child("transform")!.SetProperty("native", "true");
        var transform = entity.Transform;
        transform.Position = position;
        if (rotation is { } value)
            transform.Rotation = value;
        return entity;
    }
    /// <summary>Adds and binds a sphere trigger to an entity. The scene world owns its lifetime.</summary>
    public Collider AddSphereTrigger(AssetNode entity, float radius, float3 center = default)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        ValidateEntity(entity);
        if (!float.IsFinite(radius) || radius <= 0)
            throw new ArgumentOutOfRangeException(nameof(radius), "Sphere trigger radius must be positive and finite.");
        if (!float.IsFinite(center.X) || !float.IsFinite(center.Y) || !float.IsFinite(center.Z))
            throw new ArgumentOutOfRangeException(nameof(center), "Sphere trigger center must be finite.");
        var source = Services.Services.GetService<ISceneColliderSource>()
            ?? throw new InvalidOperationException("The scene has no collider source.");
        var definition = new AssetNode("collider",
            new AssetProperty("type", "SphereCollider"),
            new AssetProperty("center", SceneDocument.Text(center)),
            new AssetProperty("radius", FormattableString.Invariant($"{radius:R}")),
            new AssetProperty("trigger", true),
            new AssetProperty("enabled", true));
        if (!source.CanBind(entity, definition))
            throw new InvalidOperationException("The scene collider source cannot bind a sphere trigger to this entity.");
        entity.Add(definition);
        var collider = new Collider(this, entity, definition);
        try
        {
            colliders.Add(collider);
            collider.Bind(source);
            RefreshLifecycle();
            return collider;
        }
        catch
        {
            colliders.Remove(collider);
            try { collider.Dispose(); } catch { }
            definition.Remove();
            throw;
        }
    }
    /// <summary>Creates a runtime from a freshly prepared document, transferring exclusive mutation ownership to the runtime.</summary>
    /// <remarks>The caller must not reuse or mutate the document after this call. Ordinary constructors clone their source.</remarks>
    internal static SceneWorld TakeOwnership(SceneDocument source, ComponentRegistry components, GameServices services)
        => new(source, components, services, false, false);

    private SceneWorld(SceneDocument source, ComponentRegistry components, GameServices services, bool own, bool cloneSource = true)
    {
        this.components = components;
        resolveAuthoringReference = ResolveAuthoringReference;
        physicsContactHandler = DispatchPhysicsContact;
        ownedServices = own ? services : null;
        try
        {
            Scene = cloneSource ? source.Clone() : source;
            AuthoredEntityIds = Array.AsReadOnly(Scene.Entities.Select(entity => (string?)entity.Property("id") ?? "").ToArray());
            Services = services.CreateSceneScope(Scene);
            Events = Services.Resolve<BrutalForge.Runtime.Events.EventDispatcher>();
        }
        catch { ownedServices?.Dispose(); throw; }
        try
        {
            Events.ResolveObject = id => Scene.Root.Descendants().FirstOrDefault(e => e.Name is "entity" or "component" && (string?)e.Property("id") == id);
            if (Services.Services.GetService<Assets.GameAssetCatalog>() is { } eventAssets)
                Events.ResolveAsset ??= id => BrutalForge.Runtime.Events.EventAsset.Load(eventAssets, id);
            activation = Services.Services.GetService<ISceneActivation>();
            if (Services.Services.GetService<Audio.AudioEngine>() is { } sceneAudio &&
                Services.Services.GetService<Assets.GameAssetCatalog>() is { } sceneAssets)
            {
                sceneAudio.ConfigureAcoustics(Scene, sceneAssets.Root);
                acousticsAudio = sceneAudio;
            }
            foreach (var entity in Scene.Entities)
                foreach (var c in entity.Children("component"))
                {
                    if (!components.CanCreate(c))
                        continue;
                    var context = new SceneBehaviourContext(entity, c, Scene, Services, this);
                    if (components.Create(context) is not { } behaviour)
                        continue;
                    if (behaviour is SceneBehaviour script)
                        script.Attach(context);
                    var entry = new Entry(entity, c, behaviour);
                    behaviours.Add(entry);
                    byBehaviour.Add(behaviour, entry);
                    attachedComponents.Add(c);
                    if (!byEntity.TryGetValue(entity, out var entries))
                        byEntity.Add(entity, entries = []);
                    entries.Add(entry);
                    if (c.Property("id") is { Value.Length: > 0 } id)
                        Events.RegisterTarget(id.Value, behaviour, () => Enabled(entry));
                }
            foreach (var b in behaviours)
                ComponentAuthoring.Apply(b.Behaviour, b.Component, resolveAuthoringReference);
            using (var iteration = new BehaviourIteration(this))
                for (var i = 0; i < iteration.Count; i++)
                    if (behaviours[i] is { Registered: true, Behaviour: Physics.Rigidbody rigidbody })
                        rigidbody.PrepareBody();
            if (Services.Services.GetService<ISceneColliderSource>() is { } colliderSource)
                foreach (var entity in Scene.Entities.Where(e => e.AncestorsAndSelf("entity").Any(a => byEntity.TryGetValue(a, out var entries) && entries.Any(b => b.Behaviour is SceneBehaviour))))
                    foreach (var definition in entity.Children("collider").Where(d => colliderSource.CanBind(entity, d)))
                    {
                        var collider = new Collider(this, entity, definition);
                        colliders.Add(collider);
                        collider.Bind(colliderSource);
                    }
            using (var iteration = new BehaviourIteration(this))
                for (var i = 0; i < iteration.Count; i++)
                    if (behaviours[i] is { Registered: true } entry)
                        entry.Behaviour.Construct();
            initializing = false;
            if (activation != null)
                activation.Changed += RefreshLifecycle;
            RefreshLifecycle();
            foreach (var system in Services.Services.GetServices<ISceneSystem>())
            {
                systems.Add(system);
                system.Start(this);
            }
        }
        catch
        {
            Dispose();
            throw;
        }
    }
    /// <summary>Creates and attaches a registered runtime behaviour to an entity.</summary>
    public T AddComponent<T>(AssetNode entity, AssetNode? component = null) where T : class, ISceneBehaviour
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        ValidateEntity(entity);
        var type = components.TypeFor(typeof(T)) ?? throw new ArgumentException($"Behaviour type {typeof(T).Name} is not registered.", nameof(T));
        component ??= new AssetNode("component", new AssetProperty("type", type));
        if ((string?)component.Property("type") is null)
            component.SetProperty("type", type);
        if (component.Parent != null && component.Parent != entity)
            throw new ArgumentException("The component must be detached or belong to the target entity.", nameof(component));
        var addedXml = component.Parent == null;
        if (addedXml)
            entity.Add(component);
        try
        {
            var context = new SceneBehaviourContext(entity, component, Scene, Services, this);
            var behaviour = components.Create(context) as T
                ?? throw new InvalidOperationException($"Component '{(string?)component.Property("type")}' did not create {typeof(T).Name}.");
            return AttachBehaviour(entity, behaviour, component, context);
        }
        catch { if (addedXml) component.Remove(); throw; }
    }
    /// <summary>Attaches an existing runtime behaviour. Its XML component is added to the entity when needed and supplies authoring values and an optional event target ID.</summary>
    public T AttachBehaviour<T>(AssetNode entity, T behaviour, AssetNode? component = null) where T : class, ISceneBehaviour
        => AttachBehaviour(entity, behaviour, component, null);

    private T AttachBehaviour<T>(AssetNode entity, T behaviour, AssetNode? component, SceneBehaviourContext? context) where T : class, ISceneBehaviour
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        ValidateEntity(entity);
        ArgumentNullException.ThrowIfNull(behaviour);
        if (byBehaviour.ContainsKey(behaviour))
            throw new ArgumentException("This behaviour instance is already attached to the scene.", nameof(behaviour));
        var type = components.TypeFor(behaviour.GetType());
        component ??= new AssetNode("component", type == null ? null : new AssetProperty("type", type));
        if ((string?)component.Property("type") is null && type != null)
            component.SetProperty("type", type);
        if (component.Parent != null && component.Parent != entity)
            throw new ArgumentException("The component must be detached or belong to the target entity.", nameof(component));
        if (attachedComponents.Contains(component))
            throw new ArgumentException("This XML component already has an attached behaviour.", nameof(component));
        if (component.Property("id") is { Value.Length: > 0 } componentId)
            foreach (var entry in behaviours)
                if (entry.Registered && (string?)entry.Component.Property("id") == componentId.Value)
                    throw new ArgumentException($"An event target with ID '{componentId.Value}' is already attached to this scene.", nameof(component));
        var addedXml = component.Parent == null;
        if (addedXml)
            entity.Add(component);
        context ??= new SceneBehaviourContext(entity, component, Scene, Services, this);
        var targetRegistered = false;
        List<Collider>? addedColliders = null;
        try
        {
            if (behaviour is SceneBehaviour script)
                script.Attach(context);
            Services.InjectSceneBehaviour(behaviour, context);
            if (behaviour is IDisposable disposable)
                Services.Own(disposable);
            ComponentAuthoring.Apply(behaviour, component, resolveAuthoringReference);
            var entry = new Entry(entity, component, behaviour);
            behaviours.Add(entry);
            byBehaviour.Add(behaviour, entry);
            attachedComponents.Add(component);
            if (!byEntity.TryGetValue(entity, out var entries))
                byEntity.Add(entity, entries = []);
            entries.Add(entry);
            if (component.Property("id") is { Value.Length: > 0 } id)
            {
                Events.RegisterTarget(id.Value, behaviour, () => Enabled(entry));
                targetRegistered = true;
            }
            if (behaviour is Physics.Rigidbody rigidbody)
                rigidbody.PrepareBody();
            if (entity.Child("collider") != null && !HasCollider(entity) && Services.Services.GetService<ISceneColliderSource>() is { } source)
                for (var definition = entity.FirstChild; definition != null; definition = definition.NextSibling)
                {
                    if (definition.Name != "collider" || !source.CanBind(entity, definition))
                        continue;
                    var collider = new Collider(this, entity, definition);
                    colliders.Add(collider);
                    (addedColliders ??= []).Add(collider);
                    collider.Bind(source);
                }
            behaviour.Construct();
            RefreshLifecycle();
            return behaviour;
        }
        catch
        {
            if (byBehaviour.TryGetValue(behaviour, out var failed))
            {
                if (failed.Running)
                {
                    failed.Running = false;
                    try
                    {
                        failed.Behaviour.Stop();
                    }
                    catch { }
                }
                RemoveEntry(failed);
                if (byEntity.TryGetValue(entity, out var entries))
                {
                    entries.Remove(failed);
                    if (entries.Count == 0)
                        byEntity.Remove(entity);
                }
                if (targetRegistered && failed.Component.Property("id") is { Value.Length: > 0 } id)
                    Events.RemoveTarget(id.Value);
            }
            for (var i = (addedColliders?.Count ?? 0) - 1; i >= 0; i--)
            {
                var collider = addedColliders![i];
                colliders.Remove(collider);
                try
                {
                    collider.Dispose();
                }
                catch { }
            }
            if (addedXml)
                component.Remove();
            throw;
        }
    }
    private bool HasCollider(AssetNode entity)
    {
        foreach (var collider in colliders)
            if (collider.Entity == entity)
                return true;
        return false;
    }
    /// <summary>Stops and detaches a runtime behaviour and its event target.</summary>
    public bool RemoveBehaviour(ISceneBehaviour behaviour)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        ArgumentNullException.ThrowIfNull(behaviour);
        if (!byBehaviour.TryGetValue(behaviour, out var entry))
            return false;
        Exception? stopError = null;
        if (entry.Running)
        {
            entry.Running = false;
            try
            {
                entry.Behaviour.Stop();
            }
            catch (Exception error) { stopError = error; }
        }
        RemoveEntry(entry);
        if (byEntity.TryGetValue(entry.Entity, out var entries))
        {
            entries.Remove(entry);
            if (entries.Count == 0)
                byEntity.Remove(entry.Entity);
        }
        if (entry.Component.Property("id") is { Value.Length: > 0 } id)
            Events.RemoveTarget(id.Value);
        entry.Component.Remove();
        for (var i = scheduled.Count - 1; i >= 0; i--)
        {
            var call = scheduled[i];
            if (!ReferenceEquals(call.Owner, behaviour))
                continue;
            call.Dispose();
            scheduled.RemoveAt(i);
        }
        RefreshLifecycle();
        if (stopError != null)
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(stopError).Throw();
        return true;
    }
    /// <summary>Alias of <see cref="RemoveBehaviour"/> for Unity naming parity.</summary>
    public bool RemoveComponent(ISceneBehaviour behaviour) => RemoveBehaviour(behaviour);
    /// <summary>Changes a scene behaviour's authored enabled state and immediately refreshes its lifecycle.</summary>
    public bool SetEnabled(ISceneBehaviour behaviour, bool enabled)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        ArgumentNullException.ThrowIfNull(behaviour);
        if (!byBehaviour.TryGetValue(behaviour, out var entry) || !Attached(entry))
            return false;
        entry.Component.SetProperty("enabled", enabled ? "true" : "false");
        RefreshLifecycle();
        return true;
    }
    /// <summary>Sets local entity activity and refreshes behaviours and colliders. Use this to reuse entities already attached to the scene.</summary>
    /// <remarks>An installed scene activation provider remains authoritative. Runtime entities using document activity should be created and attached before reuse.</remarks>
    public void SetEntityActive(AssetNode entity, bool active)
    {
        ValidateEntity(entity);
        entity.SetProperty("active", active ? "true" : "false");
        RefreshLifecycle();
    }
    /// <summary>Changes the enabled state of a registered authored component by its scene event-target ID.</summary>
    public bool SetComponentEnabled(string componentId, bool enabled)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(componentId);
        var entry = behaviours.FirstOrDefault(e => e.Registered && (string?)e.Component.Property("id") == componentId);
        return entry != null && SetEnabled(entry.Behaviour, enabled);
    }
    private bool Enabled(Entry b) => Attached(b) && (bool?)b.Component.Property("enabled") != false && ActiveInHierarchy(b.Entity);
    /// <summary>Gets the scene collider for an entity, walking up the ancestor chain when the entity itself has no collider.</summary>
    public Collider? GetCollider(AssetNode entity)
    {
        foreach (var collider in colliders)
            if (collider.Entity == entity)
                return collider;
        if (entity.Name == "entity")
            foreach (var collider in colliders)
                for (var parent = collider.Entity?.Parent; parent != null; parent = parent.Parent)
                    if (parent == entity)
                        return collider;
        return null;
    }
    internal T? GetScriptComponent<T>(AssetNode entity) where T : class
    {
        if (typeof(T) == typeof(Collider))
            return GetCollider(entity) as T;
        if (byEntity.TryGetValue(entity, out var entries))
            foreach (var entry in entries)
            if (entry.Behaviour is T found)
                return found;
        return null;
    }
    private Collider? ColliderForContact(PhysicsBodyId3D body, bool enabledOnly = false)
    {
        if (body.Backend == PhysicsBackend3D.Jolt && body.Value <= uint.MaxValue)
            foreach (var collider in colliders)
                if (collider.BodyId == (uint)body.Value && (!enabledOnly || collider.Enabled))
                    return collider;
        return null;
    }
    internal Collider OtherCollider(SceneContact contact) =>
        ColliderForContact(contact.OtherBodyId)
        ?? (contact.OtherEntity != null ? GetCollider(contact.OtherEntity) ?? new Collider(this, contact.OtherEntity, new AssetNode("collider")) : null)
        ?? Collider.External();
    internal void DispatchScriptTrigger(Collider source, Collider other, PhysicsContactPhase phase)
        => DispatchScriptContact(source, other, phase, true);
    internal void DispatchScriptCollision(Collider source, Collider other, PhysicsContactPhase phase)
        => DispatchScriptContact(source, other, phase, false);
    private void DispatchScriptContact(Collider source, Collider other, PhysicsContactPhase phase, bool trigger)
    {
        if (!source.Enabled || source.Entity == null)
            return;
        for (var entity = source.Entity; entity != null; entity = entity.Parent)
        {
            if (entity.Name != "entity" || !byEntity.TryGetValue(entity, out var entries))
                continue;
            SceneBehaviour[]? scripts = null;
            var count = 0;
            try
            {
                foreach (var entry in entries)
                    if (entry.Running && Enabled(entry) && entry.Behaviour is SceneBehaviour script)
                    {
                        scripts ??= ArrayPool<SceneBehaviour>.Shared.Rent(entries.Count);
                        scripts[count++] = script;
                    }
                if (scripts == null)
                    continue;
                for (var i = 0; i < count && source.Enabled; i++)
                {
                    var script = scripts[i];
                    switch (phase)
                    {
                        case PhysicsContactPhase.Enter:
                            if (trigger)
                                script.OnTriggerEnter(other);
                            else
                                script.OnCollisionEnter(other);
                            break;
                        case PhysicsContactPhase.Stay:
                            if (trigger)
                                script.OnTriggerStay(other);
                            else
                                script.OnCollisionStay(other);
                            break;
                        case PhysicsContactPhase.Exit:
                            if (trigger)
                                script.OnTriggerExit(other);
                            else
                                script.OnCollisionExit(other);
                            break;
                    }
                }
            }
            finally
            {
                if (scripts != null)
                {
                    Array.Clear(scripts, 0, count);
                    ArrayPool<SceneBehaviour>.Shared.Return(scripts);
                }
            }
            break;
        }
    }
    internal ScheduledCall InvokeAfter(SceneBehaviour owner, float seconds, Action callback)
    {
        ArgumentNullException.ThrowIfNull(callback);
        if (!float.IsFinite(seconds) || seconds < 0)
            throw new ArgumentOutOfRangeException(nameof(seconds));
        var call = new ScheduledCall(owner, seconds, callback);
        scheduled.Add(call);
        return call;
    }
    private void RefreshLifecycle()
    {
        if (initializing)
            return;
        using var iteration = new BehaviourIteration(this);
        for (var i = 0; i < iteration.Count; i++)
        {
            var b = behaviours[i];
            if (!b.Registered)
                continue;
            var enabled = Enabled(b);
            if (enabled && !b.Running)
            {
                b.Running = true;
                b.Behaviour.Start();
            }
            else if (!enabled && b.Running)
            {
                b.Running = false;
                b.Behaviour.Stop();
            }
        }
        foreach (var collider in colliders)
            collider.SetActive(collider.Entity != null
            && ActiveInHierarchy(collider.Entity) && HasRunningAncestor(collider.Entity));
    }
    private bool HasRunningAncestor(AssetNode entity)
    {
        for (var current = entity; current != null; current = current.Parent)
            if (current.Name == "entity" && byEntity.TryGetValue(current, out var entries))
                foreach (var entry in entries)
                if (entry.Running && Enabled(entry))
                    return true;
        return false;
    }
    private bool InScene(AssetNode entity)
    {
        for (var parent = entity.Parent; parent != null; parent = parent.Parent)
        if (parent == Scene.Root)
            return true;
        return false;
    }
    private bool Attached(Entry entry) => entry.Registered && entry.Component.Parent == entry.Entity && InScene(entry.Entity);
    internal bool IsActive(AssetNode entity, AssetNode component) => !disposed && component.Parent == entity && InScene(entity)
        && (bool?)component.Property("enabled") != false && ActiveInHierarchy(entity);
    // A live activation provider is authoritative; imported XML is a snapshot and
    // can remain inactive after source scene state activates an entity.
    private bool ActiveInHierarchy(AssetNode entity)
    {
        if (activation is { } source)
            return source.IsActive(entity);
        for (var current = entity; current != null; current = current.Parent)
            if (current.Name == "entity" && (bool?)current.Property("active") == false)
                return false;
        return true;
    }
    private void ValidateEntity(AssetNode entity)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        ArgumentNullException.ThrowIfNull(entity);
        if (entity.Name != "entity" || entity.Root != Scene.Root)
            throw new ArgumentException("The entity must belong to this scene world.", nameof(entity));
    }
    /// <summary>Queries return instantiated registered behaviours; use GameComponentData for authored XML component data.</summary>
    public T? GetComponent<T>(AssetNode entity) where T : class, ISceneBehaviour
    {
        ValidateEntity(entity);
        if (byEntity.TryGetValue(entity, out var entries))
            foreach (var entry in entries)
            if (Attached(entry) && entry.Behaviour is T found)
                return found;
        return null;
    }
    /// <summary>Returns every registered component of type <typeparamref name="T"/> attached to the entity.</summary>
    public T[] GetComponents<T>(AssetNode entity) where T : class, ISceneBehaviour
    {
        ValidateEntity(entity);
        return byEntity.TryGetValue(entity, out var entries) ? entries.Where(Attached).Select(e => e.Behaviour).OfType<T>().ToArray() : [];
    }
    /// <summary>Hierarchy lookups include the starting entity. Its own components are included even when inactive; descendants are filtered unless includeInactive is true.</summary>
    public T? GetComponentInChildren<T>(AssetNode entity, bool includeInactive = false) where T : class, ISceneBehaviour
    {
        ValidateEntity(entity);
        foreach (var candidate in entity.DescendantsAndSelf("entity"))
        {
            if (!includeInactive && !ReferenceEquals(candidate, entity) && !ActiveInHierarchy(candidate))
                continue;
            if (byEntity.TryGetValue(candidate, out var entries) && entries.FirstOrDefault(e => Attached(e) && e.Behaviour is T) is { } entry)
                return (T)entry.Behaviour;
        }
        return null;
    }
    /// <summary>Returns every registered component of type <typeparamref name="T"/> in the entity's hierarchy, starting at itself.</summary>
    public T[] GetComponentsInChildren<T>(AssetNode entity, bool includeInactive = false) where T : class, ISceneBehaviour
    {
        ValidateEntity(entity);
        var found = new List<T>();
        foreach (var candidate in entity.DescendantsAndSelf("entity"))
        {
            if (!includeInactive && !ReferenceEquals(candidate, entity) && !ActiveInHierarchy(candidate))
                continue;
            if (byEntity.TryGetValue(candidate, out var entries))
                found.AddRange(entries.Where(Attached).Select(e => e.Behaviour).OfType<T>());
        }
        return found.ToArray();
    }
    /// <summary>Finds the first registered component of type <typeparamref name="T"/> on the entity or its ancestors.</summary>
    public T? GetComponentInParent<T>(AssetNode entity, bool includeInactive = false) where T : class, ISceneBehaviour
    {
        ValidateEntity(entity);
        for (AssetNode? candidate = entity; candidate != null; candidate = candidate.Parent?.Name == "entity" ? candidate.Parent : null)
        {
            if (!includeInactive && !ReferenceEquals(candidate, entity) && !ActiveInHierarchy(candidate))
                continue;
            if (byEntity.TryGetValue(candidate, out var entries) && entries.FirstOrDefault(e => Attached(e) && e.Behaviour is T) is { } entry)
                return (T)entry.Behaviour;
        }
        return null;
    }
    /// <summary>Returns the registered components of type <typeparamref name="T"/> on the entity and its ancestors, from innermost outward.</summary>
    public T[] GetComponentsInParent<T>(AssetNode entity, bool includeInactive = false) where T : class, ISceneBehaviour
    {
        ValidateEntity(entity);
        var found = new List<T>();
        for (AssetNode? candidate = entity; candidate != null; candidate = candidate.Parent?.Name == "entity" ? candidate.Parent : null)
        {
            if (!includeInactive && !ReferenceEquals(candidate, entity) && !ActiveInHierarchy(candidate))
                continue;
            if (byEntity.TryGetValue(candidate, out var entries))
                found.AddRange(entries.Where(Attached).Select(e => e.Behaviour).OfType<T>());
        }
        return found.ToArray();
    }
    /// <summary>Global searches return matches in scene/component order and exclude inactive entities by default.</summary>
    public T? FindFirstObjectByType<T>(bool includeInactive = false) where T : class, ISceneBehaviour
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        foreach (var entry in behaviours)
            if (Attached(entry) && (includeInactive || ActiveInHierarchy(entry.Entity)) && entry.Behaviour is T found)
                return found;
        return null;
    }
    /// <summary>Alias of <see cref="FindFirstObjectByType&lt;T&gt;(bool)"/>; kept for Unity naming parity.</summary>
    public T? FindAnyObjectByType<T>(bool includeInactive = false) where T : class, ISceneBehaviour => FindFirstObjectByType<T>(includeInactive);
    /// <summary>Returns all registered components of type <typeparamref name="T"/> in the scene, in scene order.</summary>
    public T[] FindObjectsByType<T>(bool includeInactive = false) where T : class, ISceneBehaviour
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        return behaviours.Where(e => Attached(e) && (includeInactive || ActiveInHierarchy(e.Entity))).Select(e => e.Behaviour).OfType<T>().ToArray();
    }
    /// <summary>Binds a Jolt body to the entity whose behaviours should receive its contacts. Trigger bodies must be created as Jolt sensors.</summary>
    public void BindPhysicsBody(JoltWorld world, uint bodyId, AssetNode entity, bool isTrigger = false)
        => BindPhysicsBody((IPhysicsWorld3D)world, new PhysicsBodyId3D(PhysicsBackend3D.Jolt, bodyId), entity, isTrigger);
    /// <summary>Binds a backend-neutral 3D body to the entity whose behaviours should receive its contacts.</summary>
    public void BindPhysicsBody(IPhysicsWorld3D world, PhysicsBodyId3D bodyId, AssetNode entity, bool isTrigger = false)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        ValidateEntity(entity);
        ArgumentNullException.ThrowIfNull(world);
        if (bodyId.Backend != world.Backend)
            throw new ArgumentException("The body ID belongs to a different 3D physics backend.", nameof(bodyId));
        if (physics is not null && !ReferenceEquals(physics, world))
            throw new InvalidOperationException("A SceneWorld can only bind bodies from one physics world.");
        if (physicsEntities.ContainsKey(bodyId))
            throw new ArgumentException($"Physics body {bodyId} is already bound to this scene.", nameof(bodyId));
        var attach = physics is null;
        if (attach)
        {
            physics = world;
            world.ContactChanged += physicsContactHandler;
        }
        try
        {
            world.RegisterContactBody(bodyId, isTrigger);
            physicsEntities.Add(bodyId, entity);
        }
        catch { if (attach) { world.ContactChanged -= physicsContactHandler; physics = null; } throw; }
    }
    public void UnbindPhysicsBody(uint bodyId)
        => UnbindPhysicsBody(new PhysicsBodyId3D(PhysicsBackend3D.Jolt, bodyId));
    public void UnbindPhysicsBody(PhysicsBodyId3D bodyId)
    {
        if (!physicsEntities.ContainsKey(bodyId))
            return;
        physics?.UnregisterContactBody(bodyId);
        physicsEntities.Remove(bodyId);
        if (physicsEntities.Count == 0 && physics is not null)
        {
            physics.ContactChanged -= physicsContactHandler;
            physics = null;
        }
    }
    /// <summary>Re-creates every scene collider with the registered collider source, for example after collision geometry was rebuilt.</summary>
    public void RebindColliders()
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (Services.Services.GetService<ISceneColliderSource>() is not { } source)
            return;
        foreach (var collider in colliders)
            collider.Dispose();
        foreach (var collider in colliders)
            collider.Bind(source);
    }
    private void DispatchPhysicsContact(PhysicsWorldContact3D contact)
    {
        physicsEntities.TryGetValue(contact.Body1, out var first);
        physicsEntities.TryGetValue(contact.Body2, out var second);
        if (first is not null)
            DispatchPhysicsContact(first, second, contact.Body1, contact.Body2, contact, contact.Normal);
        if (second is not null)
            DispatchPhysicsContact(second, first, contact.Body2, contact.Body1, contact, -contact.Normal);
    }
    private void DispatchPhysicsContact(AssetNode entity, AssetNode? other, PhysicsBodyId3D selfBody, PhysicsBodyId3D otherBody, PhysicsWorldContact3D contact, float3 normal)
    {
        var sceneContact = new SceneContact(contact.Phase, selfBody, otherBody, other, contact.Point, normal, contact.PenetrationDepth);
        var self = ColliderForContact(selfBody, enabledOnly: true);
        if (self != null)
            DispatchScriptContact(self, OtherCollider(sceneContact), contact.Phase, contact.IsTrigger);
        if (!byEntity.TryGetValue(entity, out var entries))
            return;
        foreach (var entry in entries)
        {
            if (self != null && entry.Behaviour is SceneBehaviour || !Enabled(entry) || !entry.Running)
                continue;
            if (contact.IsTrigger)
            {
                switch (contact.Phase)
                {
                    case PhysicsContactPhase.Enter:
                        entry.Behaviour.OnTriggerEnter(sceneContact);
                        break;
                    case PhysicsContactPhase.Stay:
                        entry.Behaviour.OnTriggerStay(sceneContact);
                        break;
                    case PhysicsContactPhase.Exit:
                        entry.Behaviour.OnTriggerExit(sceneContact);
                        break;
                }
            }
            else
            {
                switch (contact.Phase)
                {
                    case PhysicsContactPhase.Enter:
                        entry.Behaviour.OnCollisionEnter(sceneContact);
                        break;
                    case PhysicsContactPhase.Stay:
                        entry.Behaviour.OnCollisionStay(sceneContact);
                        break;
                    case PhysicsContactPhase.Exit:
                        entry.Behaviour.OnCollisionExit(sceneContact);
                        break;
                }
            }
        }
    }
    /// <summary>Runs optional render-frame callbacks on active behaviours. The host calls this once per rendered frame, including frames without simulation steps.</summary>
    public void UpdateFrame(float dt)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (!float.IsFinite(dt) || dt < 0)
            throw new ArgumentOutOfRangeException(nameof(dt));
        RefreshLifecycle();
        foreach (var system in systems) system.FrameUpdate(dt);
        using var iteration = new BehaviourIteration(this);
        for (var i = 0; i < iteration.Count; i++)
        {
            var b = behaviours[i];
            if (b.Registered && b.Running && Enabled(b) && b.Behaviour is ISceneFrameBehaviour frame
                && CanUpdate(b.Behaviour, frame: true))
                frame.FrameUpdate(dt);
        }
    }
    /// <summary>Runs the optional after-physics callbacks on active behaviours. The host calls this after each physics step.</summary>
    public void AfterPhysics(float dt)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        using var iteration = new BehaviourIteration(this);
        for (var i = 0; i < iteration.Count; i++)
        {
            var b = behaviours[i];
            if (b.Registered && b.Running && b.Behaviour is ISceneAfterPhysics after && Enabled(b)
                && CanUpdate(b.Behaviour))
                after.AfterPhysics(dt);
        }
    }
    /// <summary>Draws active, enabled render behaviours in the current ImGui window in logical pixels.</summary>
    public void Draw(float2 origin, float2 size)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        using (var iteration = new BehaviourIteration(this))
            for (var i = 0; i < iteration.Count; i++)
            {
                var b = behaviours[i];
                if (b.Registered && b.Running && Enabled(b) && b.Behaviour is ISceneRenderBehaviour render)
                    render.Draw(origin, size);
            }
        foreach (var system in systems) system.Draw(origin, size);
    }
    /// <summary>Advances scheduled calls, runs the optional input phase, then runs <see cref="ISceneBehaviour.Update">Update</see> on active behaviours once per simulation step.</summary>
    public void Step(float dt)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (!float.IsFinite(dt) || dt < 0)
            throw new ArgumentOutOfRangeException(nameof(dt));
        RefreshLifecycle();
        foreach (var system in systems) system.Update(dt);
        AdvanceScheduledCalls(dt);
        using var iteration = new BehaviourIteration(this);
        for (var i = 0; i < iteration.Count; i++)
        {
            var b = behaviours[i];
            if (b.Registered && b.Running && Enabled(b) && b.Behaviour is ISceneInputBehaviour input)
                input.UpdateInput(dt);
        }
        for (var i = 0; i < iteration.Count; i++)
        {
            var b = behaviours[i];
            if (b.Registered && b.Running && Enabled(b) && CanUpdate(b.Behaviour))
                b.Behaviour.Update(dt);
        }
    }

    private bool CanUpdate(ISceneBehaviour behaviour, bool frame = false)
    {
        foreach (var system in systems)
            if (!(frame ? system.ShouldFrameUpdate(behaviour) : system.ShouldUpdate(behaviour)))
                return false;
        return true;
    }

    private void AdvanceScheduledCalls(float dt)
    {
        var count = scheduled.Count;
        if (count == 0)
            return;
        var snapshot = ArrayPool<ScheduledCall>.Shared.Rent(count);
        try
        {
            scheduled.CopyTo(snapshot);
            for (var i = 0; i < count; i++)
            {
                var call = snapshot[i];
                if (call.Callback == null || !byBehaviour.TryGetValue(call.Owner, out var owner) || !owner.Running || !Enabled(owner))
                    continue;
                call.Remaining = Math.Max(0, call.Remaining - dt);
                if (call.Remaining > 0)
                    continue;
                var callback = call.Callback;
                call.Dispose();
                callback();
            }
            scheduled.RemoveAll(static c => c.Callback == null);
        }
        finally
        {
            Array.Clear(snapshot, 0, count);
            ArrayPool<ScheduledCall>.Shared.Return(snapshot);
        }
    }
    public void Dispose()
    {
        if (disposed)
            return;
        disposed = true;
        List<Exception>? errors = null;
        foreach (var system in systems.AsEnumerable().Reverse())
            try { system.Stop(); } catch (Exception error) { (errors ??= []).Add(error); }
        systems.Clear();
        acousticsAudio?.ReleaseAcoustics(Scene);
        acousticsAudio = null;
        if (activation != null)
            activation.Changed -= RefreshLifecycle;
        foreach (var call in scheduled)
            call.Dispose();
        scheduled.Clear();
        foreach (var b in behaviours.AsEnumerable().Reverse())
        if (b.Running)
        {
            b.Running = false;
            try
            {
                b.Behaviour.Stop();
            }
            catch (Exception error) { (errors ??= []).Add(error); }
        }
        foreach (var collider in colliders)
            try
            {
                collider.Dispose();
            }
            catch (Exception error)
            {
                (errors ??= []).Add(error);
            }
        colliders.Clear();
        if (physics is not null)
        {
            physics.ContactChanged -= physicsContactHandler;
            foreach (var bodyId in physicsEntities.Keys.ToArray())
                physics.UnregisterContactBody(bodyId);
            physicsEntities.Clear();
            physics = null;
        }
        try
        {
            Services.Dispose();
        }
        catch (Exception error) { (errors ??= []).Add(error); }
        try
        {
            ownedServices?.Dispose();
        }
        catch (Exception error) { (errors ??= []).Add(error); }
        if (errors != null)
            throw new AggregateException("Scene shutdown failed.", errors);
    }
}
