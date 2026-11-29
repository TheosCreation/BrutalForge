using Brutal.Numerics;
using BrutalForge.Runtime.Physics;
using BrutalForge.Runtime.Scenes;

namespace BrutalForge.Runtime.Rendering;

/// <summary>What the <see cref="SceneRenderer"/> draws: the loaded scene, its running state and what lights and fills it. A game's world implements it.</summary>
public interface IRenderWorld
{
    /// <summary>The loaded scene; null while nothing is loaded.</summary>
    SceneGeometry? Scene { get; }
    /// <summary>Changes whenever the scene's scripts are rebuilt, so cached lookups refresh.</summary>
    long ScriptGeneration { get; }
    /// <summary>The scene's running behaviours of a type.</summary>
    T[] FindScripts<T>(bool includeInactive = true) where T : class, ISceneBehaviour;
    /// <summary>Gathers what the scene's behaviours draw this view (<see cref="ISceneVisual"/>).</summary>
    void CollectVisuals(SceneVisualFrame frame);
    /// <summary>The scene's particles; null while nothing is running.</summary>
    internal ISceneParticles? Particles => null;
    /// <summary>Prototype boxes, drawn as they are.</summary>
    internal IReadOnlyList<PhysicsBox> Boxes => [];
    /// <summary>Where a segment meets the scene (blob shadows, particles).</summary>
    bool TraceParticleSurface(float3 from, float3 to, out float3 point, out float3 normal);
    /// <summary>Whoever is looking (the player): their live eye poses the scene's player camera.</summary>
    IRenderViewer? Viewer { get; }
    /// <summary>Game time in seconds, for animated skies.</summary>
    float Time { get; }
    /// <summary>A sky band of clouds drawn over the level, if the level has one.</summary>
    IRoofSky? RoofSky { get; }
    /// <summary>How weather darkens and flashes the sky and world.</summary>
    IWeatherLighting Weather { get; }
    /// <summary>The scene's water, for reflection probes; null without water.</summary>
    IRenderWater? Water { get; }
    bool Raycast(float3 origin, float3 translation, out PhysicsQueryHit3D hit, uint? ignoredBody = null, bool includeSensors = true, bool queryOnlyOnly = false, uint? layerMask = null);
}

public interface IRenderViewer
{
    bool Active { get; }
    float3 EyePosition { get; }
    float3 Forward { get; }
}

public interface IRoofSky
{
    float3 Color { get; }
    float3 BackgroundColor { get; }
    float CloudScale { get; }
    float WorldHeight { get; }
    float DriftSpeed { get; }
    float Brightness { get; }
    float Opacity { get; }
}

public interface IWeatherLighting
{
    bool Active { get; }
    /// <summary>How much light gets through (1: clear).</summary>
    float3 Light { get; }
    /// <summary>Lightning's added light this frame.</summary>
    float3 Flash { get; }
}

public interface IRenderWater
{
    bool HasVolumes { get; }
    /// <summary>Points on every water surface about <paramref name="spacing"/> apart.</summary>
    IEnumerable<float3> SurfacePoints(float spacing);
    bool Contains(float3 point);
}
