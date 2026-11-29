using BrutalForge.Runtime.Scenes;
using BrutalForge.Runtime.Spatial;

namespace BrutalForge.Runtime.Navigation;

/// <summary>The collision a navigation bake sees.</summary>
public static class NavigationGeometry
{
    /// <summary>
    /// Every solid, visible collider of <paramref name="scene"/> at its current pose: level collision plus colliders that
    /// scripts own (ground pieces, doors, props), each grouped by its entity. Rigidbody-driven (dynamic) colliders move,
    /// so they are left out.
    /// </summary>
    public static SpatialTriangle[] Collect(SceneGeometry scene)
    {
        var dynamic = scene.DynamicColliders.Select(collider => collider.Owner).ToHashSet(StringComparer.Ordinal);
        var state = scene.RuntimeState;
        var result = new List<SpatialTriangle>(scene.CollisionOrigins.Count);
        if (scene.CollisionOrigins.Count == 0)
        {
            // Geometry built in code has no origins; its static triangles are all there is.
            foreach (var triangle in scene.Collision)
                result.Add(new(triangle.A, triangle.B, triangle.C) { Group = triangle.Entity });
            return result.ToArray();
        }
        foreach (var (entity, owner, triangle) in scene.CollisionOrigins)
        {
            if (owner != null && dynamic.Contains(owner) || state?.Visible(entity) == false)
                continue;
            result.Add(new(triangle.A, triangle.B, triangle.C) { Group = entity });
        }
        return result.ToArray();
    }
}
