using BrutalForge.Runtime.Documents;
using Brutal.Numerics;
using BrutalForge.Runtime.Physics;

namespace BrutalForge.Runtime.Scenes;

/// <summary>Adapter the scene uses to create and own physics bodies for script colliders.</summary>
/// <remarks>Full reference: <seealso href="file:///C:/Users/Theo/RiderProjects/HelloBrutal/.build/ScriptReference/BrutalForge.Runtime.Scenes.ISceneColliderSource.html">Open in Script Reference</seealso>.</remarks>
public interface ISceneColliderSource
{
    /// <summary>True when this source can serve the entity's collider definition (for example, when the game creates sphere, box and capsule bodies itself).</summary>
    bool CanBind(AssetNode entity, AssetNode definition) => true;
    /// <summary>Creates the physics body behind <paramref name="collider"/>.</summary>
    ISceneColliderBody CreateCollider(Collider collider);
}
/// <summary>A physical body behind a scene collider, owned by its physics adapter.</summary>
/// <remarks>Full reference: <seealso href="file:///C:/Users/Theo/RiderProjects/HelloBrutal/.build/ScriptReference/BrutalForge.Runtime.Scenes.ISceneColliderBody.html">Open in Script Reference</seealso>.</remarks>
public interface ISceneColliderBody : IDisposable
{
    /// <summary>The physics body id reported by contacts and trigger callbacks.</summary>
    uint BodyId
    {
        get;
    }
    float3 Position => float3.Zero;
    /// <summary>Enables or disables the body in physics; the scene calls this as colliders and scripts activate.</summary>
    void SetEnabled(bool enabled);
}
/// <summary>
/// Position and knockback surface exposed by a virtual character, such as the player's character controller.
/// Callbacks receive it through <see cref="Collider.GetComponent&lt;T&gt;"/>. Position is not authoritative;
/// use collisions or <see cref="ICharacterMotion.Launch"/> rather than direct teleporting.
/// </summary>
/// <remarks>Full reference: <seealso href="file:///C:/Users/Theo/RiderProjects/HelloBrutal/.build/ScriptReference/BrutalForge.Runtime.Scenes.ICharacterMotion.html">Open in Script Reference</seealso>.</remarks>
public interface ICharacterMotion
{
    float3 Position
    {
        get;
    }
    void Launch(float3 velocity);
}
/// <summary>Authoritative activity source for scene entities; editors and runtime systems provide implementations.</summary>
/// <remarks>Full reference: <seealso href="file:///C:/Users/Theo/RiderProjects/HelloBrutal/.build/ScriptReference/BrutalForge.Runtime.Scenes.ISceneActivation.html">Open in Script Reference</seealso>.</remarks>
public interface ISceneActivation
{
    /// <summary>Reports whether an entity should run its scripts and colliders.</summary>
    bool IsActive(AssetNode entity);
    event Action? Changed;
}

/// <summary>
/// A scene collider or an external actor, such as a virtual character. Trigger colliders deliver
/// OnTriggerEnter/Stay/Exit to a script's <see cref="Collider.Entity"/>; solid colliders deliver collision callbacks.
/// </summary>
/// <remarks>
/// Read the contacted actor's script components through <see cref="Collider.GetComponent&lt;T&gt;">GetComponent&lt;T&gt;</see>;
/// virtual player colliders expose their `PlayerState` and <see cref="ICharacterMotion"/> there.
/// Full reference: <seealso href="file:///C:/Users/Theo/RiderProjects/HelloBrutal/.build/ScriptReference/BrutalForge.Runtime.Scenes.Collider.html">Open in Script Reference</seealso>.
/// </remarks>
public sealed class Collider : IDisposable
{
    private readonly object[] externalComponents;
    private readonly SceneWorld? world;
    private ISceneColliderBody? body;
    private ISceneColliderSource? source;
    private bool enabled = true, active;
    /// <summary>The scene entity owning this collider, or null for external actors.</summary>
    public AssetNode? Entity
    {
        get;
    }
    /// <summary>The scene world this collider belongs to, or null for external actors.</summary>
    public SceneWorld? World => world;
    /// <summary>The authored collider definition node, or null for external actors.</summary>
    public AssetNode? Definition
    {
        get;
    }
    /// <summary>The physics body id reported by contacts, or 0 when no body is bound.</summary>
    public uint BodyId => body?.BodyId ?? 0;
    /// <summary>True when the authored definition is a trigger volume.</summary>
    public bool IsTrigger => (bool?)Definition?.Property("trigger") == true;
    /// <summary>The body's current world position, or float3.Zero while unbound or external.</summary>
    public float3 Position => body?.Position ?? float3.Zero;
    /// <summary>Enables or disables the collider in physics and suppresses its script callbacks while disabled.</summary>
    public bool Enabled
    {
        get => enabled; set
        {
            if (enabled == value)
                return;
            var previous = enabled;
            enabled = value;
            try
            {
                EnsureBody();
                body?.SetEnabled(enabled && active);
            }
            catch { enabled = previous; throw; }
        }
    }
    internal Collider(SceneWorld scene, AssetNode entity, AssetNode definition)
    {
        world = scene;
        Entity = entity;
        Definition = definition;
        externalComponents = [];
        enabled = (bool?)definition.Property("enabled") != false;
    }
    private Collider(object[] components) => externalComponents = components;
    /// <summary>Creates a collider outside the scene that carries script components only; used by virtual characters.</summary>
    public static Collider External(params object[] components) => new(components);
    /// <summary>
    /// Reads a script component from the contacted actor. Virtual player colliders expose their
    /// game components and an <see cref="ICharacterMotion"/> for position and knockback.
    /// </summary>
    public T? GetComponent<T>() where T : class
    {
        foreach (var component in externalComponents)
        if (component is T found)
            return found;
        return Entity != null ? world?.GetScriptComponent<T>(Entity) : null;
    }
    internal void Bind(ISceneColliderSource source)
    {
        this.source = source;
        EnsureBody();
        body?.SetEnabled(enabled && active);
    }
    private void EnsureBody()
    {
        // Disabled authored colliders remain queryable by scripts without materializing
        // geometry that is deliberately absent from the imported physics scene.
        if (enabled && body == null && source != null)
            body = source.CreateCollider(this);
    }
    internal void SetActive(bool value)
    {
        if (active == value)
            return;
        active = value;
        body?.SetEnabled(enabled && active);
    }
    /// <summary>Dispatches a contact phase for a trigger body to the scene's scripts.</summary>
    public void Trigger(Collider other, PhysicsContactPhase phase) => world?.DispatchScriptTrigger(this, other, phase);
    /// <summary>Dispatches a contact phase for a solid body to the scene's scripts.</summary>
    public void Collision(Collider other, PhysicsContactPhase phase) => world?.DispatchScriptCollision(this, other, phase);
    /// <summary>Releases the bound physics body. The scene disposes colliders automatically.</summary>
    public void Dispose()
    {
        body?.Dispose();
        body = null;
        source = null;
    }
}
