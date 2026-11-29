using Brutal.Numerics;
using BrutalForge.Runtime.Scenes;
using BrutalForge.Runtime.Spatial;

namespace BrutalForge.Runtime.Navigation;

/// <summary>Native Navigation Baker.</summary>
/// <remarks>Full reference: <seealso href="file:///C:/Users/Theo/RiderProjects/HelloBrutal/.build/ScriptReference/BrutalForge.Runtime.Navigation.NativeNavigationBaker.html">Open in Script Reference</seealso>.</remarks>
public static class NativeNavigationBaker
{
    /// <summary>Bakes the air octree at <paramref name="path"/> and, with <paramref name="ground"/>, the ground navmesh beside it, in parallel.</summary>
    public static void Bake(SceneGeometry scene, string path, float minimumCell = 4, int maximumNodes = 150_000, NavMeshBuildSettings? ground = null)
        => Bake(scene.Min, scene.Max, NavigationGeometry.Collect(scene),
            path, minimumCell, maximumNodes, ground, boundsPadding: 8);

    /// <summary>Bakes the air octree and ground navmesh for the same bounds at the same time.</summary>
    public static void Bake(float3 min, float3 max, SpatialTriangle[] triangles, string path, float minimumCell = 4, int maximumNodes = 150_000,
        NavMeshBuildSettings? ground = null, bool air = true, float boundsPadding = 0, CancellationToken cancellation = default)
    {
        var octree = air ? Task.Run(() => SpatialOctreeBuilder.Bake(min, max, triangles, path, minimumCell, maximumNodes, reverseZCoordinates: true, boundsPadding), cancellation) : Task.CompletedTask;
        var navmesh = ground != null ? Task.Run(() => NavMeshBuilder.Build(min, max, triangles, ground, cancellation).Save(NavigationWorld.GroundPathFor(path)), cancellation) : Task.CompletedTask;
        Task.WhenAll(octree, navmesh).GetAwaiter().GetResult();
    }
}
