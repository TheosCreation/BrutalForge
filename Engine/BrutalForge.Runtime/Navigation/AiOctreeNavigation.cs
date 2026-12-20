using Brutal.Numerics;
using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using BrutalForge.Runtime.Spatial;

namespace BrutalForge.Runtime.Navigation;

/// <summary>A route through the octree.</summary>
/// <remarks>Full reference: <seealso href="https://deviousdevs.co.nz/brutalforge/docs/api/BrutalForge.Runtime.Navigation.AiOctreePath.html">Open in Script Reference</seealso>.</remarks>
public sealed record AiOctreePath(float3[] Points, bool ReachedDestination, int Visited);

/// <summary>AI flight over a <see cref="BrutalForge.Runtime.Spatial.SpatialOctree"/>: free leaves linked by faces, hierarchical A* with clearance.</summary>
/// <remarks>Full reference: <seealso href="https://deviousdevs.co.nz/brutalforge/docs/api/BrutalForge.Runtime.Navigation.AiOctreeNavigation.html">Open in Script Reference</seealso>.</remarks>
public sealed class AiOctreeNavigation
{
    private readonly SpatialOctreeNode[] nodes;
    private readonly SpatialNode[] roots;
    private readonly float[] clearance;
    private readonly int[] clusterOf;
    private readonly int clusterCount;
    private readonly float3[] clusterCenters;
    private readonly ConcurrentBag<Search> searches = [];
    private readonly object topologyLock = new();
    private Topology topology;
    private long searchCount;
    internal readonly record struct Edge(int Node, float Distance);
    private readonly record struct ClusterEdge(int Node, float Clearance);
    private sealed record Topology(Edge[][] Links, int[] Components, ClusterEdge[][] Clusters);
    private sealed record SpatialNode(float3 Min, float3 Max, int Index, float Clearance, SpatialNode[] Children);
    private sealed class Search(int count, int clusters)
    {
        public readonly float[] Costs = new float[count];
        public readonly int[] Previous = new int[count], Seen = new int[count];
        public readonly PriorityQueue<(int Node, float Cost), float> Queue = new(Math.Min(count, 512));
        public readonly float[] ClusterCosts = new float[clusters];
        public readonly int[] ClusterPrevious = new int[clusters], ClusterSeen = new int[clusters], Corridor = new int[clusters];
        public readonly PriorityQueue<(int Node, float Cost), float> ClusterQueue = new(Math.Min(clusters, 128));
        public readonly List<int> Path = new(Math.Min(count, 32));
        public int Generation;
        public void Begin()
        {
            Queue.Clear();
            ClusterQueue.Clear();
            Path.Clear();
            if (++Generation == int.MaxValue)
            {
                Array.Clear(Seen);
                Array.Clear(ClusterSeen);
                Array.Clear(Corridor);
                Generation = 1;
            }
        }
    }
    public int Count => nodes.Length;
    /// <summary>Total route requests evaluated by this graph, including unsuccessful searches.</summary>
    public long SearchCount => Interlocked.Read(ref searchCount);
    public AiOctreeNavigation(IEnumerable<SpatialOctree> volumes)
    {
        var list = volumes.ToArray();
        nodes = list.SelectMany(v => v.EmptyLeaves).Distinct().ToArray();
        var indices = nodes.Select((node, index) => (node, index)).ToDictionary(p => p.node, p => p.index);
        clearance = nodes.Select(n => Math.Min(n.Bounds.Size.X, Math.Min(n.Bounds.Size.Y, n.Bounds.Size.Z)) * .5f).ToArray();
        var links = nodes.Select(_ => new HashSet<int>()).ToArray();
        foreach (var volume in list)
        foreach (var node in volume.EmptyLeaves)
        foreach (var face in node.Faces)
            if (face != -1 && volume.Nodes.TryGetValue(face, out var neighbor) && indices.TryGetValue(neighbor, out var other))
            {
                var index = indices[node];
                links[index].Add(other);
                links[other].Add(index);
            }
        SpatialNode? BuildSpatial(SpatialOctreeNode node)
        {
            var children = node.Children.Select(BuildSpatial).OfType<SpatialNode>().ToArray();
            var index = indices.GetValueOrDefault(node, -1);
            if (index < 0 && children.Length == 0)
                return null;
            var radius = index >= 0 ? clearance[index] : children.Max(child => child.Clearance);
            return new(node.Bounds.Min, node.Bounds.Max, index, radius, children);
        }
        roots = list.Select(v => BuildSpatial(v.Root)).OfType<SpatialNode>().ToArray();
        clusterOf = new int[nodes.Length];
        Array.Fill(clusterOf, -1);
        var clusterTotal = 0;
        int LeafCount(SpatialNode node) => node.Index >= 0 ? 1 : node.Children.Sum(LeafCount);
        void Assign(SpatialNode node, int cluster)
        {
            if (node.Index >= 0)
            {
                if (clusterOf[node.Index] < 0)
                    clusterOf[node.Index] = cluster;
                return;
            }
            foreach (var child in node.Children)
                Assign(child, cluster);
        }
        void Partition(SpatialNode node)
        {
            if (LeafCount(node) <= 64)
            {
                Assign(node, clusterTotal++);
                return;
            }
            foreach (var child in node.Children)
                Partition(child);
        }
        foreach (var root in roots)
            Partition(root);
        clusterCount = clusterTotal;
        // Centroids are only A* estimates; every macro edge comes from a real leaf link.
        clusterCenters = new float3[clusterCount];
        var clusterSizes = new int[clusterCount];
        for (var i = 0; i < nodes.Length; i++)
        {
            clusterCenters[clusterOf[i]] += nodes[i].Bounds.Center;
            clusterSizes[clusterOf[i]]++;
        }
        for (var i = 0; i < clusterCount; i++)
        if (clusterSizes[i] > 0)
            clusterCenters[i] /= clusterSizes[i];
        topology = BuildTopology(links.Select((neighbors, index) => neighbors.Select(other => new Edge(other, float3.Distance(nodes[index].Bounds.Center, nodes[other].Bounds.Center))).ToArray()).ToArray());
    }
    private Topology BuildTopology(Edge[][] links)
    {
        var components = new int[links.Length];
        Array.Fill(components, -1);
        var pending = new int[links.Length];
        for (var first = 0; first < links.Length; first++)
        {
            if (components[first] >= 0)
                continue;
            var count = 1;
            pending[0] = first;
            components[first] = first;
            while (count > 0)
            foreach (var edge in links[pending[--count]])
            {
                if (components[edge.Node] >= 0)
                    continue;
                components[edge.Node] = first;
                pending[count++] = edge.Node;
            }
        }
        var clusters = Enumerable.Range(0, clusterCount).Select(_ => new Dictionary<int, float>()).ToArray();
        for (var i = 0; i < links.Length; i++)
        foreach (var edge in links[i])
        {
            var from = clusterOf[i];
            var to = clusterOf[edge.Node];
            if (from == to)
                continue;
            var radius = Math.Min(clearance[i], clearance[edge.Node]);
            if (!clusters[from].TryGetValue(to, out var previous) || radius > previous)
                clusters[from][to] = radius;
        }
        return new(links, components, clusters.Select(edges => edges.Select(edge => new ClusterEdge(edge.Key, edge.Value)).ToArray()).ToArray());
    }
    public void AddPortal(float3 entry, float3 exit)
    {
        var a = Nearest(entry, 0);
        var b = Nearest(exit, 0);
        if (a < 0 || b < 0)
            throw new InvalidOperationException("Portal endpoint is outside navigable space.");
        lock (topologyLock)
        {
            var current = topology;
            if (current.Links[a].Any(edge => edge.Node == b))
                return;
            var links = (Edge[][])current.Links.Clone();
            var distance = float3.Distance(nodes[a].Bounds.Center, nodes[b].Bounds.Center);
            links[a] = [.. links[a], new(b, distance)];
            if (a != b)
                links[b] = [.. links[b], new(a, distance)];
            Volatile.Write(ref topology, BuildTopology(links));
        }
    }
    /// <summary>Walkable octree leaves, indexed as in <see cref="LeafBounds"/>.</summary>
    internal int LeafCount => nodes.Length;
    internal SpatialBounds LeafBounds(int leaf) => nodes[leaf].Bounds;
    internal float LeafClearance(int leaf) => clearance[leaf];
    internal Edge[] LeafLinks(int leaf) => Volatile.Read(ref topology).Links[leaf];
    /// <summary>The walkable leaf containing <paramref name="point"/>, or -1.</summary>
    internal int LeafAt(float3 point, float radius = 0)
    {
        var leaf = Nearest(point, radius);
        return leaf >= 0 && nodes[leaf].Bounds.Contains(point) ? leaf : -1;
    }
    internal int NearestLeaf(float3 point, float radius) => Nearest(point, radius);
    internal static float3 InsetPoint(SpatialBounds bounds, float3 p, float radius) => Inset(bounds, p, radius);
    private int Nearest(float3 point, float radius)
    {
        var best = -1;
        var closest = float.PositiveInfinity;
        foreach (var root in roots)
            FindNearest(root, point, radius, ref best, ref closest);
        return best;
    }
    private static void FindNearest(SpatialNode node, float3 point, float radius, ref int best, ref float closest)
    {
        if (node.Clearance < radius)
            return;
        var distance = float3.DistanceSquared(float3.Clamp(point, node.Min, node.Max), point);
        if (distance > closest)
            return;
        if (node.Index >= 0)
        {
            if (distance < closest || distance == closest && (best < 0 || node.Index < best))
            {
                best = node.Index;
                closest = distance;
            }
            return;
        }
        Span<int> order = stackalloc int[node.Children.Length];
        Span<float> distances = stackalloc float[node.Children.Length];
        for (var i = 0; i < order.Length; i++)
        {
            var child = node.Children[i];
            var d = float3.DistanceSquared(float3.Clamp(point, child.Min, child.Max), point);
            var slot = i;
            while (slot > 0 && distances[slot - 1] > d)
            {
                order[slot] = order[slot - 1];
                distances[slot] = distances[slot - 1];
                slot--;
            }
            order[slot] = i;
            distances[slot] = d;
        }
        for (var i = 0; i < order.Length && distances[i] <= closest; i++)
            FindNearest(node.Children[order[i]], point, radius, ref best, ref closest);
    }
    public AiOctreePath FindPath(float3 start, float3 destination, float radius = .35f, int maxVisits = 50_000, CancellationToken cancellation = default)
    {
        Interlocked.Increment(ref searchCount);
        cancellation.ThrowIfCancellationRequested();
        var result = FindPathCore(start, destination, radius, maxVisits, cancellation, true, out var corridorVisited, out _, out _);
        return corridorVisited == 0 ? result : result with
        {
            Visited = result.Visited + corridorVisited
        };
    }
    internal AiOctreePath FindPathCore(float3 start, float3 destination, float radius, int maxVisits, CancellationToken cancellation, bool hierarchical, out int corridorVisited, out int clusterVisited, out int clusterWork, bool dijkstra = false)
    {
        corridorVisited = 0;
        clusterVisited = 0;
        clusterWork = 0;
        if (maxVisits <= 0 || !float.IsFinite(radius) || radius < 0 || !float.IsFinite(start.LengthSquared()) || !float.IsFinite(destination.LengthSquared()))
            return new([], false, 0);
        var first = Nearest(start, radius);
        var goal = Nearest(destination, radius);
        var graph = Volatile.Read(ref topology);
        cancellation.ThrowIfCancellationRequested();
        if (first < 0 || goal < 0 || maxVisits <= 0 || graph.Components[first] != graph.Components[goal])
            return new([], false, 0);
        if (first == goal)
            return new([Inset(nodes[first].Bounds, start, radius), Inset(nodes[goal].Bounds, destination, radius)], true, 1);
        return FindPathSnapshot(start, destination, radius, maxVisits, cancellation, hierarchical, first, goal, graph,
            out corridorVisited, out clusterVisited, out clusterWork, dijkstra);
    }
    private AiOctreePath FindPathSnapshot(float3 start, float3 destination, float radius, int maxVisits, CancellationToken cancellation, bool hierarchical,
        int first, int goal, Topology graph, out int corridorVisited, out int clusterVisited, out int clusterWork, bool dijkstra = false)
    {
        corridorVisited = 0;
        clusterVisited = 0;
        clusterWork = 0;
        cancellation.ThrowIfCancellationRequested();
        if (!searches.TryTake(out var search))
            search = new(nodes.Length, clusterCount);
        try
        {
            search.Begin();
            var generation = search.Generation;
            var startCluster = clusterOf[first];
            var goalCluster = clusterOf[goal];
            var localSize = Math.Max(nodes[first].Bounds.Size.Length(), nodes[goal].Bounds.Size.Length());
            // Dijkstra's nonnegative costs expand each leaf at most once, including
            // with floating-point rounding. Reserve that many visits for fallback.
            var useHierarchy = hierarchical && maxVisits > nodes.Length && startCluster != goalCluster
                && float3.Distance(nodes[first].Bounds.Center, nodes[goal].Bounds.Center) > localSize * 4;
            if (useHierarchy)
            {
                var coarse = search.ClusterQueue;
                search.ClusterSeen[startCluster] = generation;
                search.ClusterCosts[startCluster] = 0;
                search.ClusterPrevious[startCluster] = -1;
                coarse.Enqueue((startCluster, 0), float3.Distance(clusterCenters[startCluster], clusterCenters[goalCluster]));
                var macroBudget = maxVisits - nodes.Length;
                while (clusterWork < macroBudget && coarse.TryDequeue(out var item, out _))
                {
                    clusterWork++;
                    cancellation.ThrowIfCancellationRequested();
                    if (item.Cost > search.ClusterCosts[item.Node])
                        continue;
                    clusterVisited++;
                    if (item.Node == goalCluster)
                    {
                        for (var cluster = goalCluster; cluster >= 0; cluster = search.ClusterPrevious[cluster])
                            search.Corridor[cluster] = generation;
                        break;
                    }
                    foreach (var edge in graph.Clusters[item.Node])
                    {
                        if (clusterWork >= macroBudget)
                            break;
                        clusterWork++;
                        cancellation.ThrowIfCancellationRequested();
                        if (edge.Clearance < radius)
                            continue;
                        var cost = item.Cost + float3.Distance(clusterCenters[item.Node], clusterCenters[edge.Node]);
                        if (search.ClusterSeen[edge.Node] == generation && cost >= search.ClusterCosts[edge.Node])
                            continue;
                        search.ClusterSeen[edge.Node] = generation;
                        search.ClusterCosts[edge.Node] = cost;
                        search.ClusterPrevious[edge.Node] = item.Node;
                        coarse.Enqueue((edge.Node, cost), cost + float3.Distance(clusterCenters[edge.Node], clusterCenters[goalCluster]));
                    }
                }
                if (search.Corridor[goalCluster] != generation)
                    useHierarchy = false;
            }
            var refinementBudget = useHierarchy ? maxVisits - nodes.Length : maxVisits;
            var result = SearchLeaves(refinementBudget, useHierarchy, dijkstra);
            if (result.ReachedDestination || !useHierarchy)
                return result;
            // Disconnected cluster interiors can invalidate the coarse route.
            // Reuse the same graph-sized arrays with a fresh generation for the fallback.
            corridorVisited = result.Visited;
            search.Begin();
            return SearchLeaves(maxVisits - corridorVisited, false, true);
        }
        finally
        {
            search.Queue.Clear();
            search.ClusterQueue.Clear();
            search.Path.Clear();
            if (searches.Count < 4)
                searches.Add(search);
        }

        // Compile the hot loop during preparation rather than switching tiers mid-search.
        [MethodImpl(MethodImplOptions.AggressiveOptimization)]
        AiOctreePath SearchLeaves(int refinementBudget, bool useHierarchy, bool dijkstra)
        {
            var generation = search.Generation;
            var queue = search.Queue;
            search.Seen[first] = generation;
            search.Costs[first] = 0;
            search.Previous[first] = -1;
            queue.Enqueue((first, 0), dijkstra ? 0 : float3.Distance(nodes[first].Bounds.Center, nodes[goal].Bounds.Center));
            var visited = 0;
            var reached = false;
            while (queue.TryDequeue(out var item, out _) && visited < refinementBudget)
            {
                cancellation.ThrowIfCancellationRequested();
                var current = item.Node;
                if (item.Cost > search.Costs[current])
                    continue;
                visited++;
                if (current == goal)
                {
                    reached = true;
                    break;
                }
                foreach (var edge in graph.Links[current])
                {
                    var next = edge.Node;
                    if (clearance[next] < radius)
                        continue;
                    if (useHierarchy && search.Corridor[clusterOf[next]] != generation)
                        continue;
                    var cost = item.Cost + edge.Distance;
                    if (search.Seen[next] == generation && cost >= search.Costs[next])
                        continue;
                    search.Seen[next] = generation;
                    search.Previous[next] = current;
                    search.Costs[next] = cost;
                    queue.Enqueue((next, cost), cost + (dijkstra ? 0 : float3.Distance(nodes[next].Bounds.Center, nodes[goal].Bounds.Center)));
                }
            }
            if (!reached)
                return new([], false, visited);
            for (var node = goal; node >= 0; node = search.Previous[node])
                search.Path.Add(node);
            var points = new float3[search.Path.Count + 1];
            points[0] = Inset(nodes[first].Bounds, start, radius);
            for (var i = 1; i < search.Path.Count; i++)
                points[i] = nodes[search.Path[search.Path.Count - 1 - i]].Bounds.Center;
            points[^1] = Inset(nodes[goal].Bounds, destination, radius);
            return new(points, true, visited);
        }
    }
    private static float3 Inset(SpatialBounds bounds, float3 p, float radius) => float3.Clamp(p, bounds.Min + new float3(radius), bounds.Max - new float3(radius));
}
