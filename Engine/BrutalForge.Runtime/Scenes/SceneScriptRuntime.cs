using BrutalForge.Runtime.DependencyInjection;
using BrutalForge.Runtime.Documents;
using BrutalForge.Runtime.Rendering;
using Microsoft.Extensions.DependencyInjection;

namespace BrutalForge.Runtime.Scenes;

/// <summary>
/// The running scripts of a loaded scene: builds its <see cref="SceneWorld"/> and services, steps it once per fixed
/// step, finds runtime entities by ID and gathers what its behaviours draw. A game starts it when a level loads and
/// stops it when the level is cleared.
/// </summary>
public sealed class SceneScriptRuntime : IDisposable
{
    private SceneWorld? scene;
    private GameServices? services;
    private readonly List<SceneBehaviour> visualBehaviours = [];
    private bool stepped;
    private Dictionary<string, AssetNode>? runtimeEntities;
    private readonly Dictionary<AssetNode, (string? Id, AssetNode[] Children)> indexedEntities = [];
    private readonly HashSet<AssetNode> indexedEntityContainers = [];
    private bool creatingRuntimeEntity;
    private AssetNode? indexedRoot;

    /// <summary>Changes whenever the scripts are rebuilt or stopped, so cached lookups refresh.</summary>
    public long Generation { get; private set; }
    public bool Running => scene != null;
    public SceneWorld Scene => scene ?? throw new InvalidOperationException("The scene's scripts have not been started.");

    /// <summary>Replaces the running scripts with <paramref name="data"/>'s, built from <paramref name="components"/> with the services <paramref name="configure"/> adds.</summary>
    public SceneWorld Start(AssetNode data, ComponentRegistry components, Action<IServiceCollection> configure)
    {
        Stop();
        services = new GameServices(configure);
        scene = SceneWorld.TakeOwnership(new SceneDocument(data), components, services);
        foreach (var behaviour in scene.FindObjectsByType<SceneBehaviour>(includeInactive: true))
            if (behaviour is ISceneVisual)
                visualBehaviours.Add(behaviour);
        Generation++;
        return scene;
    }

    public void Stop()
    {
        if (indexedRoot != null) indexedRoot.Changed -= EntityLookupChanged;
        indexedRoot = null;
        runtimeEntities = null;
        indexedEntities.Clear();
        indexedEntityContainers.Clear();
        stepped = false;
        visualBehaviours.Clear();
        if (scene != null)
            Generation++;
        scene?.Dispose();
        scene = null;
        services?.Dispose();
        services = null;
    }

    public void UpdateFrame(float dt) => scene?.UpdateFrame(dt);

    /// <summary>Steps the scripts now (a caller that must run them mid-step); <see cref="CompleteStep"/> then skips its own step.</summary>
    public void Step(float dt)
    {
        scene?.Step(dt);
        stepped = true;
    }

    /// <summary>Ends a fixed step: steps the scripts unless <see cref="Step"/> already did.</summary>
    public void CompleteStep(float dt)
    {
        if (!stepped)
            scene?.Step(dt);
        stepped = false;
    }

    /// <summary>Runs the scripts' <see cref="ISceneAfterPhysics"/> phase.</summary>
    public void AfterPhysics(float dt) => scene?.AfterPhysics(dt);

    public T[] FindScripts<T>(bool includeInactive = true) where T : class, ISceneBehaviour
        => scene?.FindObjectsByType<T>(includeInactive) ?? [];

    public void CollectVisuals(SceneVisualFrame frame)
    {
        var count = visualBehaviours.Count;
        var generation = Generation;
        for (var i = 0; i < count && generation == Generation; i++)
        {
            var behaviour = visualBehaviours[i];
            if (behaviour.IsActiveAndEnabled)
                ((ISceneVisual)behaviour).CollectVisuals(frame);
        }
    }

    /// <summary>Adds a behaviour attached after start that draws (<see cref="ISceneVisual"/>).</summary>
    public void RegisterVisual(SceneBehaviour behaviour)
    {
        if (behaviour is ISceneVisual && !visualBehaviours.Contains(behaviour))
            visualBehaviours.Add(behaviour);
    }

    /// <summary>The running scene's entity with <paramref name="id"/>, created under the root when there is none (runtime-spawned objects).</summary>
    public AssetNode RuntimeEntity(string id)
    {
        var current = Scene.Scene;
        if (!ReferenceEquals(indexedRoot, current.Root))
        {
            if (indexedRoot != null) indexedRoot.Changed -= EntityLookupChanged;
            indexedRoot = current.Root;
            indexedRoot.Changed += EntityLookupChanged;
            runtimeEntities = null;
        }
        if (runtimeEntities == null)
        {
            runtimeEntities = new(StringComparer.Ordinal);
            indexedEntities.Clear();
            indexedEntityContainers.Clear();
            foreach (var candidate in current.Entities)
            {
                var key = (string?)candidate.Property("id");
                if (key != null) runtimeEntities.TryAdd(key, candidate);
                indexedEntities[candidate] = (key, candidate.Descendants("entity").ToArray());
                foreach (var ancestor in candidate.Ancestors())
                    if (ancestor.Name != "entity") indexedEntityContainers.Add(ancestor);
            }
        }
        if (runtimeEntities.TryGetValue(id, out var entity))
            return entity;
        // Only this known append bypasses invalidation; arbitrary external hierarchy edits still rebuild the index.
        creatingRuntimeEntity = true;
        try
        {
            entity = current.CreateEntityWithId(id, id, runtimePose: true);
        }
        catch { runtimeEntities = null; throw; }
        finally { creatingRuntimeEntity = false; }
        runtimeEntities[id] = entity;
        indexedEntities[entity] = (id, []);
        return entity;
    }

    private void EntityLookupChanged(object? sender, EventArgs args)
    {
        if (creatingRuntimeEntity || runtimeEntities == null || sender is not AssetNode node) return;
        if (ReferenceEquals(node, indexedRoot)
            || indexedEntities.TryGetValue(node, out var previous)
                && (node.Name != "entity" || previous.Id != (string?)node.Property("id")
                    || !SameDescendantEntities(node, previous.Children))
            || node.Name == "entity" && !indexedEntities.ContainsKey(node)
            || node.Name != "entity" && (indexedEntityContainers.Contains(node) || !SameDescendantEntities(node, [])))
            runtimeEntities = null;
    }

    private static bool SameDescendantEntities(AssetNode root, AssetNode[] expected)
    {
        var index = 0;
        for (var node = root.FirstChild; node != null; node = node.NextInSubtree(root))
            if (node.Name == "entity" && (index >= expected.Length || node != expected[index++]))
                return false;
        return index == expected.Length;
    }

    public void Dispose() => Stop();
}
