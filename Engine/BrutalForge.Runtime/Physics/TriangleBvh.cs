using Brutal.Numerics;

namespace BrutalForge.Runtime.Physics;

/// <summary>struct.</summary>
/// <remarks>Full reference: <seealso href="file:///C:/Users/Theo/RiderProjects/HelloBrutal/.build/ScriptReference/BrutalForge.Runtime.Physics.struct.html">Open in Script Reference</seealso>.</remarks>
public readonly record struct CollisionTriangle(float3 A, float3 B, float3 C)
{
    public string? Entity { get; init; }
    /// <summary>Physics layer of the collider that produced this triangle.</summary>
    public int Layer { get; init; }
}

/// <summary>Triangle Bvh.</summary>
/// <remarks>Full reference: <seealso href="file:///C:/Users/Theo/RiderProjects/HelloBrutal/.build/ScriptReference/BrutalForge.Runtime.Physics.TriangleBvh.html">Open in Script Reference</seealso>.</remarks>
public sealed class TriangleBvh
{
    private readonly CollisionTriangle[] triangles;
    private readonly List<Node> nodes = [];
    private float3 hitNormal;
    private string? hitEntity;
    // Layers the current cast accepts; ordinary casts skip PhysicsLayerSettings.QueryIgnored (such as StairSlope).
    private uint castMask = uint.MaxValue;
    public bool SurfaceHit(float3 origin, float3 direction, float range, out float3 point, out float3 normal, out string? entity, uint? layerMask = null)
    {
        hitEntity = null;
        var hit = SurfaceHit(origin, direction, range, out point, out normal, layerMask);
        entity = hit ? hitEntity : null;
        return hit;
    }
    public void CastSurface(float3 origin, float3 direction, ref float distance, ref float3 normal)
    {
        if (Cast(origin, direction, ref distance))
            normal = hitNormal;
    }
    public float3 SurfaceNormal(float3 origin, float3 direction, float range)
    {
        hitNormal = float3.Zero;
        return Cast(origin, direction, ref range) ? hitNormal : float3.Zero;
    }
    public bool SurfaceHit(float3 origin, float3 direction, float range, out float3 point, out float3 normal, uint? layerMask = null)
    {
        hitNormal = float3.Zero;
        if (!Cast(origin, direction, ref range, layerMask))
        {
            point = normal = float3.Zero;
            return false;
        }
        point = origin + direction * range;
        normal = hitNormal;
        return true;
    }
    private readonly record struct Node(float3 Min, float3 Max, int Start, int Count, int Left, int Right);
    public TriangleBvh(IEnumerable<CollisionTriangle> source)
    {
        var input = source.ToArray();
        if (input.Length == 0)
        {
            triangles = input;
            return;
        }
        // Build over an index order with each triangle's bounds and centroid computed once; nodes split at the median
        // centroid (a selection, not a full sort per level), then the triangles are laid out in that order.
        var order = new int[input.Length];
        var centroids = new float3[input.Length];
        var lows = new float3[input.Length];
        var highs = new float3[input.Length];
        for (var i = 0; i < input.Length; i++)
        {
            var t = input[i];
            order[i] = i;
            centroids[i] = t.A + t.B + t.C;
            lows[i] = float3.Min(t.A, float3.Min(t.B, t.C));
            highs[i] = float3.Max(t.A, float3.Max(t.B, t.C));
        }
        nodes.Capacity = Math.Max(16, input.Length / 4);
        Build(order, centroids, lows, highs, 0, input.Length);
        triangles = new CollisionTriangle[input.Length];
        for (var i = 0; i < order.Length; i++)
            triangles[i] = input[order[i]];
    }
    private int Build(int[] order, float3[] centroids, float3[] lows, float3[] highs, int start, int count)
    {
        float3 min = new float3(float.MaxValue);
        float3 max = new float3(float.MinValue);
        for (var i = start; i < start + count; i++)
        {
            min = float3.Min(min, lows[order[i]]);
            max = float3.Max(max, highs[order[i]]);
        }
        var index = nodes.Count;
        nodes.Add(default);
        if (count <= 8)
            nodes[index] = new(min, max, start, count, -1, -1);
        else
        {
            float3 extent = max - min;
            var axis = extent.X > extent.Y ? 0 : 1;
            if (extent.Z > extent[axis])
                axis = 2;
            SelectMedian(order, centroids, axis, start, start + count - 1, start + count / 2);
            var left = Build(order, centroids, lows, highs, start, count / 2);
            var right = Build(order, centroids, lows, highs, start + count / 2, count - count / 2);
            nodes[index] = new(min, max, 0, 0, left, right);
        }
        return index;
    }
    /// <summary>Reorders <paramref name="order"/>[lo..hi] so the entry at <paramref name="nth"/> has the centroid it would
    /// have sorted, with smaller centroids before it and larger after (quickselect).</summary>
    private static void SelectMedian(int[] order, float3[] centroids, int axis, int lo, int hi, int nth)
    {
        while (hi > lo)
        {
            var mid = lo + (hi - lo) / 2;
            // Median of three as the pivot keeps sorted input (common in imported meshes) linear.
            if (centroids[order[mid]][axis] < centroids[order[lo]][axis]) (order[mid], order[lo]) = (order[lo], order[mid]);
            if (centroids[order[hi]][axis] < centroids[order[lo]][axis]) (order[hi], order[lo]) = (order[lo], order[hi]);
            if (centroids[order[hi]][axis] < centroids[order[mid]][axis]) (order[hi], order[mid]) = (order[mid], order[hi]);
            var pivot = centroids[order[mid]][axis];
            int i = lo, j = hi;
            while (i <= j)
            {
                while (centroids[order[i]][axis] < pivot) i++;
                while (centroids[order[j]][axis] > pivot) j--;
                if (i <= j)
                {
                    (order[i], order[j]) = (order[j], order[i]);
                    i++;
                    j--;
                }
            }
            if (nth <= j) hi = j;
            else if (nth >= i) lo = i;
            else return;
        }
    }
    public bool Cast(float3 origin, float3 direction, ref float distance, uint? layerMask = null)
    {
        if (nodes.Count == 0)
            return false;
        castMask = layerMask ?? PhysicsLayerSettings.Current.DefaultQueryMask;
        return Visit(0, origin, direction, ref distance);
    }
    /// <summary>
    /// Nearest hit of every triangle (all layers), shortening <paramref name="distance"/> to it. Unlike
    /// <see cref="Cast(float3, float3, ref float, uint?)"/> it keeps no per-cast state, so many threads can call it at once
    /// (bakes such as ambient occlusion).
    /// </summary>
    public bool CastConcurrent(float3 origin, float3 direction, ref float distance)
        => CastConcurrent(origin, direction, ref distance, uint.MaxValue, anyHit: false);

    internal bool Occludes(float3 origin, float3 direction, float distance, uint layerMask)
        => CastConcurrent(origin, direction, ref distance, layerMask, anyHit: true);

    private bool CastConcurrent(float3 origin, float3 direction, ref float distance, uint layerMask, bool anyHit)
    {
        if (nodes.Count == 0)
            return false;
        var all = System.Runtime.InteropServices.CollectionsMarshal.AsSpan(nodes);
        Span<int> stack = stackalloc int[64];
        var top = 0;
        stack[top++] = 0;
        var hit = false;
        while (top > 0)
        {
            ref readonly var node = ref all[stack[--top]];
            var near = 0f;
            var far = distance;
            var missed = false;
            for (var axis = 0; axis < 3 && !missed; axis++)
            {
                if (Math.Abs(direction[axis]) < 1e-8f)
                    missed = origin[axis] < node.Min[axis] || origin[axis] > node.Max[axis];
                else
                {
                    var a = (node.Min[axis] - origin[axis]) / direction[axis];
                    var b = (node.Max[axis] - origin[axis]) / direction[axis];
                    near = Math.Max(near, Math.Min(a, b));
                    far = Math.Min(far, Math.Max(a, b));
                    missed = near > far;
                }
            }
            if (missed)
                continue;
            if (node.Count == 0)
            {
                if (top + 2 > stack.Length)
                    continue;
                stack[top++] = node.Left;
                stack[top++] = node.Right;
                continue;
            }
            for (var i = node.Start; i < node.Start + node.Count; i++)
            {
                var t = triangles[i];
                if (layerMask != uint.MaxValue && (layerMask & PhysicsLayerSettings.Bit(t.Layer)) == 0)
                    continue;
                float3 edge1 = t.B - t.A;
                float3 edge2 = t.C - t.A;
                float3 p = float3.Cross(direction, edge2);
                var determinant = float3.Dot(edge1, p);
                if (Math.Abs(determinant) < 1e-8f)
                    continue;
                float3 offset = origin - t.A;
                var u = float3.Dot(offset, p) / determinant;
                if (u < 0 || u > 1)
                    continue;
                float3 q = float3.Cross(offset, edge1);
                var v = float3.Dot(direction, q) / determinant;
                if (v < 0 || u + v > 1)
                    continue;
                var d = float3.Dot(edge2, q) / determinant;
                if (d >= 0 && d < distance)
                {
                    if (anyHit)
                        return true;
                    distance = d;
                    hit = true;
                }
            }
        }
        return hit;
    }
    public bool Cast(float3 origin, float3 direction, ref float distance, out string? entity)
    {
        hitEntity = null;
        var found = Cast(origin, direction, ref distance);
        entity = found ? hitEntity : null;
        return found;
    }
    private bool Visit(int index, float3 origin, float3 direction, ref float distance)
    {
        var node = nodes[index];
        var near = 0f;
        var far = distance;
        for (var axis = 0; axis < 3; axis++)
        {
            if (Math.Abs(direction[axis]) < 1e-8f)
            {
                if (origin[axis] < node.Min[axis] || origin[axis] > node.Max[axis])
                    return false;
            }
            else
            {
                var a = (node.Min[axis] - origin[axis]) / direction[axis];
                var b = (node.Max[axis] - origin[axis]) / direction[axis];
                near = Math.Max(near, Math.Min(a, b));
                far = Math.Min(far, Math.Max(a, b));
                if (near > far)
                    return false;
            }
        }
        if (node.Count == 0)
        {
            var left = Visit(node.Left, origin, direction, ref distance);
            return Visit(node.Right, origin, direction, ref distance) || left;
        }
        var hit = false;
        for (var i = node.Start; i < node.Start + node.Count; i++)
        {
            var t = triangles[i];
            if ((castMask & PhysicsLayerSettings.Bit(t.Layer)) == 0)
                continue;
            float3 edge1 = t.B - t.A;
            float3 edge2 = t.C - t.A;
            float3 p = float3.Cross(direction, edge2);
            var determinant = float3.Dot(edge1, p);
            if (Math.Abs(determinant) < 1e-8f)
                continue;
            float3 offset = origin - t.A;
            var u = float3.Dot(offset, p) / determinant;
            if (u < 0 || u > 1)
                continue;
            float3 q = float3.Cross(offset, edge1);
            var v = float3.Dot(direction, q) / determinant;
            if (v < 0 || u + v > 1)
                continue;
            var d = float3.Dot(edge2, q) / determinant;
            if (d >= 0 && d < distance)
            {
                distance = d;
                hit = true;
                hitEntity = t.Entity;
                float3 normal = float3.Cross(edge1, edge2);
                hitNormal = normal.LengthSquared() > 1e-12f ? float3.Normalize(normal) : float3.Zero;
                if (float3.Dot(hitNormal, direction) > 0)
                    hitNormal = -hitNormal;
            }
        }
        return hit;
    }
}
