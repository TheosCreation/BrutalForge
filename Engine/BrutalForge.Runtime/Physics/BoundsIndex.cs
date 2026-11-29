using Brutal.Numerics;

namespace BrutalForge.Runtime.Physics;

/// <summary>Mutable broadphase index for axis-aligned bounds.</summary>
public sealed class BoundsIndex
{
    private struct Node
    {
        public float3 Min;
        public float3 Max;
        public int Left;
        public int Right;
        public int Item;
    }

    private readonly Node[] nodes;
    private readonly int[] leafNodes;
    private readonly int[] parents;
    private readonly int[] stack;
    private readonly float3[] mins;
    private readonly float3[] maxs;
    private int nodeCount;

    /// <summary>Count of leaf bounds tested by the most recent query.</summary>
    public int CandidatesVisited { get; private set; }

    /// <summary>Builds a balanced median tree. Query results use source indices.</summary>
    public BoundsIndex(IEnumerable<(float3 Min, float3 Max)> bounds)
    {
        ArgumentNullException.ThrowIfNull(bounds);
        var source = bounds.ToArray();
        mins = new float3[source.Length];
        maxs = new float3[source.Length];
        leafNodes = new int[source.Length];
        parents = new int[Math.Max(0, source.Length * 2 - 1)];
        stack = new int[Math.Max(1, source.Length)];
        nodes = new Node[Math.Max(0, source.Length * 2 - 1)];
        for (var i = 0; i < source.Length; i++)
        {
            mins[i] = source[i].Min;
            maxs[i] = source[i].Max;
        }
        if (source.Length > 0)
        {
            var order = Enumerable.Range(0, source.Length).ToArray();
            Build(order, 0, order.Length, -1);
        }
    }

    /// <summary>Returns source indices whose bounds overlap query bounds.</summary>
    public void Query(float3 min, float3 max, List<int> results)
    {
        ArgumentNullException.ThrowIfNull(results);
        results.Clear();
        CandidatesVisited = 0;
        if (nodeCount == 0)
            return;

        var count = 0;
        stack[count++] = 0;
        while (count > 0)
        {
            var node = nodes[stack[--count]];
            if (node.Item >= 0)
            {
                CandidatesVisited++;
                if (Overlaps(node.Min, node.Max, min, max))
                    results.Add(node.Item);
                continue;
            }
            if (!Overlaps(node.Min, node.Max, min, max))
                continue;
            stack[count++] = node.Left;
            stack[count++] = node.Right;
        }
    }

    /// <summary>Returns source indices whose bounds intersect padded ray segment.</summary>
    public void QueryRay(float3 origin, float3 direction, float range, float padding, List<int> results)
    {
        ArgumentNullException.ThrowIfNull(results);
        results.Clear();
        CandidatesVisited = 0;
        if (nodeCount == 0 || range < 0)
            return;

        padding = Math.Max(0, padding);
        var count = 0;
        stack[count++] = 0;
        while (count > 0)
        {
            var nodeIndex = stack[--count];
            var node = nodes[nodeIndex];
            if (node.Item >= 0)
            {
                CandidatesVisited++;
                if (IntersectsRay(node.Min, node.Max, origin, direction, range, padding))
                    results.Add(node.Item);
                continue;
            }
            if (!IntersectsRay(node.Min, node.Max, origin, direction, range, padding))
                continue;
            stack[count++] = node.Left;
            stack[count++] = node.Right;
        }
    }

    /// <summary>Updates one source bound and refits its ancestors.</summary>
    public void Update(int index, float3 min, float3 max)
    {
        if ((uint)index >= (uint)leafNodes.Length)
            throw new ArgumentOutOfRangeException(nameof(index));
        mins[index] = min;
        maxs[index] = max;
        var nodeIndex = leafNodes[index];
        nodes[nodeIndex].Min = min;
        nodes[nodeIndex].Max = max;
        while (parents[nodeIndex] >= 0)
        {
            var parent = parents[nodeIndex];
            var left = nodes[nodes[parent].Left];
            var right = nodes[nodes[parent].Right];
            nodes[parent].Min = float3.Min(left.Min, right.Min);
            nodes[parent].Max = float3.Max(left.Max, right.Max);
            nodeIndex = parent;
        }
    }

    private int Build(int[] order, int start, int length, int parent)
    {
        var index = nodeCount++;
        parents[index] = parent;
        if (length == 1)
        {
            var item = order[start];
            nodes[index] = new() { Min = mins[item], Max = maxs[item], Left = -1, Right = -1, Item = item };
            leafNodes[item] = index;
            return index;
        }

        float3 min = new(float.MaxValue);
        float3 max = new(float.MinValue);
        float3 centerMin = new(float.MaxValue);
        float3 centerMax = new(float.MinValue);
        for (var i = start; i < start + length; i++)
        {
            var item = order[i];
            min = float3.Min(min, mins[item]);
            max = float3.Max(max, maxs[item]);
            var center = (mins[item] + maxs[item]) * .5f;
            centerMin = float3.Min(centerMin, center);
            centerMax = float3.Max(centerMax, center);
        }
        float3 extent = centerMax - centerMin;
        var axis = extent.X > extent.Y ? 0 : 1;
        if (extent.Z > extent[axis])
            axis = 2;
        Sort(order, start, start + length - 1, axis);
        var left = Build(order, start, length / 2, index);
        var right = Build(order, start + length / 2, length - length / 2, index);
        nodes[index] = new()
        {
            Min = float3.Min(nodes[left].Min, nodes[right].Min),
            Max = float3.Max(nodes[left].Max, nodes[right].Max),
            Left = left,
            Right = right,
            Item = -1
        };
        return index;
    }

    private void Sort(int[] order, int low, int high, int axis)
    {
        while (low < high)
        {
            var i = low;
            var j = high;
            var pivot = order[low + (high - low) / 2];
            while (i <= j)
            {
                while (Compare(order[i], pivot, axis) < 0) i++;
                while (Compare(order[j], pivot, axis) > 0) j--;
                if (i <= j)
                {
                    (order[i], order[j]) = (order[j], order[i]);
                    i++;
                    j--;
                }
            }
            if (j - low < high - i)
            {
                if (low < j) Sort(order, low, j, axis);
                low = i;
            }
            else
            {
                if (i < high) Sort(order, i, high, axis);
                high = j;
            }
        }
    }

    private int Compare(int a, int b, int axis)
    {
        var centerA = (mins[a][axis] + maxs[a][axis]) * .5f;
        var centerB = (mins[b][axis] + maxs[b][axis]) * .5f;
        var compare = centerA.CompareTo(centerB);
        return compare != 0 ? compare : a.CompareTo(b);
    }

    private static bool Overlaps(float3 aMin, float3 aMax, float3 bMin, float3 bMax)
        => aMin.X <= bMax.X && aMax.X >= bMin.X
        && aMin.Y <= bMax.Y && aMax.Y >= bMin.Y
        && aMin.Z <= bMax.Z && aMax.Z >= bMin.Z;

    private static bool IntersectsRay(float3 min, float3 max, float3 origin, float3 direction, float range, float padding)
    {
        var near = 0f;
        var far = range;
        for (var axis = 0; axis < 3; axis++)
        {
            var lower = min[axis] - padding;
            var upper = max[axis] + padding;
            if (Math.Abs(direction[axis]) < 1e-8f)
            {
                if (origin[axis] < lower || origin[axis] > upper)
                    return false;
                continue;
            }
            var a = (lower - origin[axis]) / direction[axis];
            var b = (upper - origin[axis]) / direction[axis];
            near = Math.Max(near, Math.Min(a, b));
            far = Math.Min(far, Math.Max(a, b));
            if (near > far)
                return false;
        }
        return true;
    }
}
