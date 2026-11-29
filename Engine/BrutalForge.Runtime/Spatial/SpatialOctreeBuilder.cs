using Brutal.Numerics;

namespace BrutalForge.Runtime.Spatial;

// Native octree authoring uses triangle/box SAT intersection, so sloped triangles
// do not incorrectly fill their entire axis-aligned bounding boxes with obstacles.
/// <summary>Builds a <see cref="SpatialOctree"/> from triangles (triangle/box SAT, so slopes do not fill their bounding boxes).</summary>
/// <remarks>Full reference: <seealso href="file:///C:/Users/Theo/RiderProjects/HelloBrutal/.build/ScriptReference/BrutalForge.Runtime.Spatial.SpatialOctreeBuilder.html">Open in Script Reference</seealso>.</remarks>
public static class SpatialOctreeBuilder
{
    /// <summary>Builds and saves an octree (the .ocv format), optionally storing Z reversed.</summary>
    public static void Bake(float3 min, float3 max, IEnumerable<SpatialTriangle> collisionTriangles, string path,
        float minimumCell = 4, int maximumNodes = 150_000, bool reverseZCoordinates = false, float boundsPadding = 8)
        => Build(min, max, collisionTriangles, minimumCell, maximumNodes, boundsPadding).Save(path, reverseZCoordinates);

    /// <summary>Subdivides the bounds (padded, as a cube) wherever triangles intersect, down to <paramref name="minimumCell"/>, and links free leaves.</summary>
    public static SpatialOctree Build(float3 min, float3 max, IEnumerable<SpatialTriangle> collisionTriangles,
        float minimumCell = 4, int maximumNodes = 150_000, float boundsPadding = 8)
    {
        if (minimumCell <= 0 || !float.IsFinite(minimumCell))
            throw new ArgumentOutOfRangeException(nameof(minimumCell));
        if (!float.IsFinite(min.X) || !float.IsFinite(min.Y) || !float.IsFinite(min.Z)
            || !float.IsFinite(max.X) || !float.IsFinite(max.Y) || !float.IsFinite(max.Z)
            || max.X < min.X || max.Y < min.Y || max.Z < min.Z)
            throw new ArgumentException("Octree bounds must be finite and ordered.");
        ArgumentNullException.ThrowIfNull(collisionTriangles);
        if (!float.IsFinite(boundsPadding) || boundsPadding < 0)
            throw new ArgumentOutOfRangeException(nameof(boundsPadding));
        var triangles = collisionTriangles.ToArray();
        min -= new float3(boundsPadding);
        max += new float3(boundsPadding);
        float3 size = max - min;
        var extent = Math.Max(minimumCell, Math.Max(size.X, Math.Max(size.Y, size.Z)));
        var bounds = new SpatialBounds((min + max) * .5f, new(extent));
        var nodes = new List<SpatialOctreeNode>();
        SpatialOctreeNode Build(SpatialBounds box, SpatialTriangle[] candidates, int depth)
        {
            if (nodes.Count >= maximumNodes)
                throw new InvalidOperationException("The octree exceeds the node budget; increase minimum cell size.");
            var hits = candidates.Where(t => Intersects(t, box)).ToArray();
            var split = hits.Length > 0 && box.Size.X > minimumCell * 2 && depth < 14;
            var node = new SpatialOctreeNode(nodes.Count, box, !split, hits.Length > 0, false, depth);
            nodes.Add(node);
            Array.Fill(node.Faces, -1);
            if (split)
            for (var child = 0; child < 8; child++)
            {
                float3 quarter = box.Size * .25f;
                float3 offset = new float3((child & 1) == 0 ? -quarter.X : quarter.X, (child & 2) == 0 ? -quarter.Y : quarter.Y, (child & 4) == 0 ? -quarter.Z : quarter.Z);
                node.Children.Add(Build(new(box.Center + offset, box.Size * .5f), hits, depth + 1));
            }
            return node;
        }
        var root = Build(bounds, triangles, 0);
        SpatialOctreeNode? Find(SpatialOctreeNode node, float3 p)
        {
            if (!node.Bounds.Contains(p))
                return null;
            if (node.Leaf)
                return node;
            foreach (var child in node.Children)
            {
                var result = Find(child, p);
                if (result != null)
                    return result;
            }
            return null;
        }
        foreach (var leaf in nodes.Where(n => n.Walkable))
        for (var axis = 0; axis < 3; axis++)
        for (var side = 0; side < 2; side++)
        {
            var point = leaf.Bounds.Center;
            point[axis] += (side == 0 ? 1 : -1) * (leaf.Bounds.Size[axis] * .5f + .001f);
            var neighbor = Find(root, point);
            if (neighbor?.Walkable == true)
                leaf.Faces[axis * 2 + side] = neighbor.Id;
        }
        return new SpatialOctree(bounds, root, nodes.ToDictionary(node => node.Id));
    }
    private static bool Intersects(SpatialTriangle triangle, SpatialBounds box)
    {
        float3 a = triangle.A - box.Center;
        float3 b = triangle.B - box.Center;
        float3 c = triangle.C - box.Center;
        float3 half = box.Size * .5f;
        bool Separated(float3 axis)
        {
            if (axis.LengthSquared() < 1e-12f)
                return false;
            var p = float3.Dot(a, axis);
            var q = float3.Dot(b, axis);
            var r = float3.Dot(c, axis);
            var radius = float3.Dot(half, float3.Abs(axis));
            return Math.Min(p, Math.Min(q, r)) > radius || Math.Max(p, Math.Max(q, r)) < -radius;
        }
        foreach (float3 axis in new[] { float3.UnitX, float3.UnitY, float3.UnitZ })
        {
            if (Separated(axis))
                return false;
            foreach (float3 edge in new[] { b - a, c - b, a - c })
            if (Separated(float3.Cross(edge, axis)))
                return false;
        }
        return !Separated(float3.Cross(b - a, c - a));
    }
}

/// <summary>An input triangle. <see cref="Group"/> names the collider it came from, so builders can treat closed colliders as solid.</summary>
public readonly record struct SpatialTriangle(float3 A, float3 B, float3 C)
{
    public string? Group { get; init; }
}
