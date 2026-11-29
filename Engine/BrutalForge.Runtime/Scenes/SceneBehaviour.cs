using BrutalForge.Runtime.Documents;

namespace BrutalForge.Runtime.Scenes;

/// <summary>
/// Parameterless script with scene-owned lifecycle, queries and services.
/// Attach it to an entity as a component and the scene calls its lifecycle methods.
/// Game scripts derive from <c>GameBehaviour</c> (the game's shared service base); engine scripts derive from this class directly.
/// </summary>
/// <remarks>
/// Public scalar fields and properties appear in the inspector and are applied before <see cref="Start"/>.
/// Game modules discover concrete scene behaviours automatically, including shared component bases.
/// Explicit registration is only needed for custom factories or aliases.
/// Full reference: <seealso href="file:///C:/Users/Theo/RiderProjects/HelloBrutal/.build/ScriptReference/BrutalForge.Runtime.Scenes.SceneBehaviour.html">Open in Script Reference</seealso>.
/// </remarks>
public abstract class SceneBehaviour : ISceneBehaviour
{
    private SceneBehaviourContext? context;
    /// <summary>The scene world this script runs in; use it for physics, queries and extra runtime access.</summary>
    public SceneWorld World => Context.World;
    /// <summary>The scene entity carrying this script's component.</summary>
    public AssetNode Entity => Context.Entity;
    public SceneTransform Transform => Entity.Transform;
    /// <summary>The id of the attached entity. Collision and event targets use it to address this entity.</summary>
    public string Id => (string)Entity.Property("id")!;
    /// <summary>True while the component is enabled and its entity is active in the scene hierarchy.</summary>
    public bool IsActiveAndEnabled => World.IsActive(Entity, Component);
    /// <summary>The authored XML component holding this script's inspector settings.</summary>
    protected AssetNode Component => Context.Component;
    internal string ComponentReferenceId => (string?)Component.Property("id") ?? "";
    /// <summary>The collider attached to this entity, or null. Child colliders dispatch to the nearest ancestor with scene scripts.</summary>
    public Collider? Collider => World.GetCollider(Entity);
    private SceneBehaviourContext Context => context ?? throw new InvalidOperationException("The script has not been attached to a scene.");
    internal void Attach(SceneBehaviourContext value) => context = value;
    /// <summary>Resolves a service registered for the owning scene. Scene services are scoped to their scene, so separate scenes stay isolated.</summary>
    protected T Service<T>() where T : notnull => Context.Services.Resolve<T>();
    /// <summary>Returns the component of type <typeparamref name="T"/> attached to this script's entity, or null.
    /// Requests for <see cref="Collider"/> return the entity's scene collider.</summary>
    public T? GetComponent<T>() where T : class => World.GetScriptComponent<T>(Entity);
    /// <summary>Searches this entity's hierarchy for the first registered component of type <typeparamref name="T"/>. The starting entity is included.</summary>
    public T? GetComponentInChildren<T>() where T : class, ISceneBehaviour => Context.GetComponentInChildren<T>();
    /// <summary>Searches the chain of ancestor entities for the first registered component of type <typeparamref name="T"/>.</summary>
    public T? GetComponentInParent<T>() where T : class, ISceneBehaviour => Context.GetComponentInParent<T>();
    /// <summary>Returns the first registered component of type <typeparamref name="T"/> anywhere in the scene, or null.</summary>
    public T? FindFirstObjectByType<T>() where T : class, ISceneBehaviour => Context.FindFirstObjectByType<T>();
    /// <summary>
    /// Schedules <paramref name="callback"/> to run after <paramref name="seconds"/> of <see cref="Update"/> time.
    /// The returned call pauses while its owner is disabled, resumes when enabled, and is cancelled when the
    /// owner is removed or the scene is disposed. Dispose the call to cancel it early.
    /// </summary>
    protected ScheduledCall InvokeAfter(float seconds, Action callback) => World.InvokeAfter(this, seconds, callback);
    /// <summary>Runs once after authored values, injected services and scene colliders are available, before Start.
    /// Use this for scene-aware initialization in place of a constructor. Enabling the component again does not repeat it.</summary>
    public virtual void Construct()
    {
    }
    /// <summary>Runs when the script becomes active: on scene load, or when the component or an ancestor is enabled.</summary>
    public virtual void Start()
    {
    }
    /// <summary>Runs once per simulation step while the script is active.</summary>
    public virtual void Update(float deltaTime)
    {
    }
    /// <summary>Runs when the script stops: when the component or an ancestor is disabled, on removal, and on scene disposal.
    /// Undo subscriptions and release resources here.</summary>
    public virtual void Stop()
    {
    }
    /// <summary>A trigger collider began overlapping this script's collider. <paramref name="other"/> is the contacted collider.</summary>
    public virtual void OnTriggerEnter(Collider other)
    {
    }
    /// <summary>Each step while a trigger collider keeps overlapping this script's collider.</summary>
    public virtual void OnTriggerStay(Collider other)
    {
    }
    /// <summary>A trigger collider stopped overlapping this script's collider.</summary>
    public virtual void OnTriggerExit(Collider other)
    {
    }
    /// <summary>A solid collider made contact with this script's collider. Contacts arrive from every touching face.</summary>
    public virtual void OnCollisionEnter(Collider other)
    {
    }
    /// <summary>Each step while a solid collider keeps touching this script's collider.</summary>
    public virtual void OnCollisionStay(Collider other)
    {
    }
    /// <summary>A solid collider separated from this script's collider.</summary>
    public virtual void OnCollisionExit(Collider other)
    {
    }
    void ISceneBehaviour.OnTriggerEnter(SceneContact contact) => OnTriggerEnter(World.OtherCollider(contact));
    void ISceneBehaviour.OnTriggerStay(SceneContact contact) => OnTriggerStay(World.OtherCollider(contact));
    void ISceneBehaviour.OnTriggerExit(SceneContact contact) => OnTriggerExit(World.OtherCollider(contact));
    void ISceneBehaviour.OnCollisionEnter(SceneContact contact) => OnCollisionEnter(World.OtherCollider(contact));
    void ISceneBehaviour.OnCollisionStay(SceneContact contact) => OnCollisionStay(World.OtherCollider(contact));
    void ISceneBehaviour.OnCollisionExit(SceneContact contact) => OnCollisionExit(World.OtherCollider(contact));
}

/// <summary>
/// A cancellable scheduled callback returned by <see cref="SceneBehaviour.InvokeAfter(float, Action)"/>.
/// Dispose it to cancel the callback early.
/// </summary>
/// <remarks>Full reference: <seealso href="file:///C:/Users/Theo/RiderProjects/HelloBrutal/.build/ScriptReference/BrutalForge.Runtime.Scenes.ScheduledCall.html">Open in Script Reference</seealso>.</remarks>
public sealed class ScheduledCall : IDisposable
{
    /// <summary>Seconds left until the callback fires. The number pauses while the owner script is disabled.</summary>
    public float Remaining
    {
        get; internal set;
    }
    internal Action? Callback;
    internal SceneBehaviour Owner
    {
        get;
    }
    internal ScheduledCall(SceneBehaviour owner, float seconds, Action callback)
    {
        Owner = owner;
        Remaining = seconds;
        Callback = callback;
    }
    public void Dispose()
    {
        Callback = null;
        Remaining = 0;
    }
}
