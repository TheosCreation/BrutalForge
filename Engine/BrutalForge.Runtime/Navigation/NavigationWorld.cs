using Brutal.Numerics;
using BrutalForge.Runtime.Scenes;
using System.Collections.Concurrent;
using BrutalForge.Runtime.Spatial;

namespace BrutalForge.Runtime.Navigation;

/// <summary>A take-off/landing connection between a navmesh polygon and the octree leaf above it.</summary>
public readonly record struct NavLink(int Polygon, int Leaf, float3 Ground, float3 Air);

/// <summary>
/// The loaded scene's navigation: the ground navmesh, the air octree and the links between them.
/// <see cref="Physics.SceneSimulation"/> loads it with the level; components receive it with <c>[Inject]</c>.
/// One A* searches walking, flying or both, switching layers through <see cref="Links"/>.
/// </summary>
public sealed class NavigationWorld
{
    /// <summary>Highest an air leaf may sit above a polygon and still link to it.</summary>
    public const float MaxLinkHeight = 16;
    private readonly object linkLock = new();
    private readonly ConcurrentBag<NavSearchScratch> scratches = [];
    private LinkSet? links;

    public AiOctreeNavigation? Air { get; private set; }
    public SpatialOctree[] AirVolumes { get; private set; } = [];
    public NavMeshNavigation? Ground { get; private set; }
    public bool HasData => Air != null || Ground != null;
    /// <summary>Files the current data came from (empty for data set in code).</summary>
    public string[] Sources { get; private set; } = [];

    /// <summary>Ground/air connections, built on first use.</summary>
    public IReadOnlyList<NavLink> Links => LinkData().All;

    public void Clear() => Set(null, [], null);

    public void Set(AiOctreeNavigation? air, SpatialOctree[] airVolumes, NavMeshNavigation? ground)
    {
        lock (linkLock)
        {
            Air = air;
            AirVolumes = airVolumes;
            Ground = ground;
            Sources = [];
            links = null;
            scratches.Clear();
        }
    }

    private sealed record PreparedData(AiOctreeNavigation? Air, SpatialOctree[] Volumes, NavMeshNavigation? Ground, string[] Sources);
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<SceneGeometry, PreparedData> prepared = new();

    /// <summary>
    /// Reads and builds a scene's navigation off the main thread, ahead of <see cref="Load"/>, which then only installs it.
    /// Level loading runs this beside its other background preparation, so a large graph does not stall the loading screen.
    /// </summary>
    public static void Prepare(SceneGeometry scene) => prepared.AddOrUpdate(scene, Build(scene));

    private static PreparedData Build(SceneGeometry scene)
    {
        if (scene.GameData is null || scene.GameAssets is not { } assets)
            return new(null, [], null, []);
        var (air, ground) = Files(assets, scene.Name, (string?)scene.GameData.Property("navigation"));
        var volumes = air.Select(file => SpatialOctree.Load(file, reverseZCoordinates: true)).ToArray();
        var meshes = ground.Select(NavMeshNavigation.Load).ToArray();
        var data = new PreparedData(volumes.Length > 0 ? new AiOctreeNavigation(volumes) : null, volumes, Combine(meshes), [.. air, .. ground]);
        WarmSearch(data.Air);
        return data;
    }

    /// <summary>Loads the baked data a scene names (root <c>navigation</c>) or, failing that, <c>Navigation/&lt;scene&gt;_*.ocv/.navmesh</c>.</summary>
    public void Load(SceneGeometry scene)
    {
        Clear();
        if (scene.GameData is null || scene.GameAssets is null)
            return;
        // Data from Prepare is used once; a later reload of the same scene reads the files again.
        var data = prepared.TryGetValue(scene, out var ready) && prepared.Remove(scene) ? ready : Build(scene);
        Set(data.Air, data.Volumes, data.Ground);
        Sources = data.Sources;
        // Keep graph-sized buffers out of the first simulation tick that needs a route.
        if (Ground is { Polygons.Length: > 0 } groundGraph)
            scratches.Add(new(groundGraph.Polygons.Length));
    }

    /// <summary>
    /// Runs one small real search so first-use compilation and graph-sized buffers happen while the level loads.
    /// Internal preparation is not a caller's route request (SearchCount).
    /// </summary>
    private static void WarmSearch(AiOctreeNavigation? air)
    {
        if (air is null)
            return;
        for (var i = 0; i < air.LeafCount; i++)
        {
            if (air.LeafLinks(i) is not [var edge, ..])
                continue;
            AirOnly(air.FindPathCore(air.LeafBounds(i).Center, air.LeafBounds(edge.Node).Center, 0, 32, default, false, out _, out _, out _));
            break;
        }
    }

    /// <summary>The baked files for a scene: the named octree (and its sibling navmesh) or the scene's default files.</summary>
    public static (string[] Air, string[] Ground) Files(Assets.GameAssetCatalog assets, string sceneName, string? named)
    {
        if (!string.IsNullOrWhiteSpace(named))
        {
            var path = assets.Resolve(named);
            var mesh = GroundPathFor(path);
            return (File.Exists(path) ? [path] : [], File.Exists(mesh) ? [mesh] : []);
        }
        var folder = Path.Combine(assets.Root, "Navigation");
        if (!Directory.Exists(folder))
            return ([], []);
        return (Directory.GetFiles(folder, sceneName + "_*.ocv").Order(StringComparer.Ordinal).ToArray(),
            Directory.GetFiles(folder, sceneName + "_*.navmesh").Order(StringComparer.Ordinal).ToArray());
    }

    /// <summary>The navmesh baked beside an octree file.</summary>
    public static string GroundPathFor(string airPath) => Path.ChangeExtension(airPath, ".navmesh");

    private static NavMeshNavigation? Combine(NavMeshNavigation[] meshes)
    {
        if (meshes.Length <= 1)
            return meshes.FirstOrDefault();
        var polygons = new List<NavMeshPolygon>();
        foreach (var mesh in meshes)
        {
            var offset = polygons.Count;
            polygons.AddRange(mesh.Polygons.Select(p => new NavMeshPolygon(p.Vertices, p.Clearance,
                p.Portals.Select(portal => portal with { Polygon = portal.Polygon + offset }).ToArray())));
        }
        return new(meshes[0].Settings, polygons.ToArray());
    }

    // ---- Links ----

    private sealed class LinkSet(NavLink[] all, int[] fromPolygon, int[][] fromLeaf)
    {
        public readonly NavLink[] All = all;
        public readonly int[] FromPolygon = fromPolygon;
        public readonly int[][] FromLeaf = fromLeaf;
    }

    private LinkSet LinkData()
    {
        var current = Volatile.Read(ref links);
        if (current != null)
            return current;
        lock (linkLock)
        {
            if (links != null)
                return links;
            var all = new List<NavLink>();
            var ground = Ground;
            var air = Air;
            var fromPolygon = new int[ground?.Polygons.Length ?? 0];
            Array.Fill(fromPolygon, -1);
            var fromLeaf = new List<int>?[air?.LeafCount ?? 0];
            if (ground != null && air != null)
            {
                var start = Math.Max(.5f, ground.Settings.AgentHeight * .5f);
                for (var polygon = 0; polygon < ground.Polygons.Length; polygon++)
                {
                    float3 foot = ground.Polygons[polygon].Center;
                    for (var height = start; height <= MaxLinkHeight; height += 1)
                    {
                        var leaf = air.LeafAt(foot + float3.UnitY * height);
                        if (leaf < 0)
                            continue;
                        fromPolygon[polygon] = all.Count;
                        (fromLeaf[leaf] ??= []).Add(all.Count);
                        float3 bounds = air.LeafBounds(leaf).Center;
                        all.Add(new(polygon, leaf, foot, new(foot.X, Math.Max(foot.Y + height, bounds.Y), foot.Z)));
                        break;
                    }
                }
            }
            Volatile.Write(ref links, new LinkSet(all.ToArray(), fromPolygon, fromLeaf.Select(list => list?.ToArray() ?? []).ToArray()));
            return links!;
        }
    }

    // ---- Queries ----

    /// <summary>Finds a route for <paramref name="agent"/>, walking and/or flying as it allows.</summary>
    public NavPath FindPath(float3 start, float3 destination, NavAgentType agent, int maxVisits = 50_000, CancellationToken cancellation = default)
    {
        ArgumentNullException.ThrowIfNull(agent);
        var ground = Ground;
        var air = Air;
        if (!float.IsFinite(start.LengthSquared()) || !float.IsFinite(destination.LengthSquared()) || maxVisits <= 0)
            return NavPath.None;
        var walk = agent.CanWalk && ground != null;
        var fly = agent.CanFly && air != null;
        if (!walk && !fly)
            return NavPath.None;
        if (!walk)
            return AirOnly(air!.FindPath(start, destination, agent.Radius, maxVisits, cancellation));
        var groundRadius = GroundRadius(ground!, agent);
        var height = ground!.Settings.AgentHeight;
        float3 feet = start - float3.UnitY * Math.Max(0, agent.BaseOffset);
        var startPolygon = ground.FindPolygon(feet, height + .5f, height, out var startPoint, groundRadius);
        if (startPolygon < 0 && !fly)
            startPolygon = ground.Nearest(feet, 10 + agent.Radius, out startPoint, groundRadius);
        var startLeaf = startPolygon < 0 && fly ? air!.NearestLeaf(start, agent.Radius) : -1;
        var goalPolygon = ground.FindPolygon(destination, fly ? height : 1000, agent.GroundGoalHeight, out var goalPoint, groundRadius);
        if (goalPolygon < 0 && !fly)
            goalPolygon = ground.Nearest(destination, 20 + agent.Radius, out goalPoint, groundRadius);
        var goalLeaf = goalPolygon < 0 && fly ? air!.NearestLeaf(destination, agent.Radius) : -1;
        if (startPolygon < 0 && startLeaf < 0 || goalPolygon < 0 && goalLeaf < 0)
            return NavPath.None;
        if (startPolygon >= 0 && startPolygon == goalPolygon)
            return new([new(startPoint, NavLayer.Ground), new(goalPoint, NavLayer.Ground)], true, 1);
        if (startPolygon < 0 && goalPolygon < 0 && fly)
            return AirOnly(air!.FindPath(start, destination, agent.Radius, maxVisits, cancellation));
        var graph = new HybridGraph(ground, fly ? air : null, fly ? LinkData() : null, agent, groundRadius);
        var startNode = startPolygon >= 0 ? startPolygon : graph.AirNode(startLeaf);
        var goalNode = goalPolygon >= 0 ? goalPolygon : graph.AirNode(goalLeaf);
        if (!scratches.TryTake(out var scratch) || scratch.Count < graph.NodeCount)
            scratch = new(graph.NodeCount);
        try
        {
            var nodes = new List<int>();
            var minimumCost = fly ? Math.Min(1, agent.AirCostMultiplier) : 1;
            float3 from = startPolygon >= 0 ? startPoint : start;
            float3 to = goalPolygon >= 0 ? goalPoint : destination;
            if (!NavAStar.Search(graph, startNode, goalNode, from, to, minimumCost, maxVisits, scratch, nodes, out var visited, cancellation))
                return new([], false, visited);
            return new(BuildPoints(graph, nodes, startPoint, goalPoint, start, destination, agent.Radius), true, visited);
        }
        finally
        {
            if (scratches.Count < 4)
                scratches.Add(scratch);
        }
    }

    private static float GroundRadius(NavMeshNavigation ground, NavAgentType agent) => agent.Radius <= ground.Settings.AgentRadius + 1e-3f ? 0 : agent.Radius;

    private static NavPath AirOnly(AiOctreePath path)
    {
        var points = new NavPathPoint[path.Points.Length];
        for (var i = 0; i < points.Length; i++)
            points[i] = new(path.Points[i], NavLayer.Air);
        return new(points, path.ReachedDestination, path.Visited);
    }

    private NavPathPoint[] BuildPoints(HybridGraph graph, List<int> nodes, float3 startPoint, float3 goalPoint, float3 start, float3 destination, float radius)
    {
        var ground = graph.Ground;
        var points = new List<NavPathPoint>();
        var corridor = new List<int>();
        for (var i = 0; i < nodes.Count;)
        {
            var onGround = graph.IsGround(nodes[i]);
            var j = i;
            while (j + 1 < nodes.Count && graph.IsGround(nodes[j + 1]) == onGround)
                j++;
            if (onGround)
            {
                corridor.Clear();
                for (var k = i; k <= j; k++)
                    corridor.Add(nodes[k]);
                float3 from = i == 0 ? startPoint : ground.Polygons[nodes[i]].Center;
                float3 to = j == nodes.Count - 1 ? goalPoint : ground.Polygons[nodes[j]].Center;
                var pulled = ground.StringPull(from, to, corridor);
                // A ground run after a flight starts at its landing point, reached by flying.
                Add(pulled[0], i == 0 ? NavLayer.Ground : NavLayer.Air);
                for (var k = 1; k < pulled.Count; k++)
                    Add(pulled[k], NavLayer.Ground);
            }
            else
            {
                var air = graph.Air!;
                for (var k = i; k <= j; k++)
                {
                    var leaf = graph.Leaf(nodes[k]);
                    var bounds = air.LeafBounds(leaf);
                    float3 point = k == 0 ? AiOctreeNavigation.InsetPoint(bounds, start, radius)
                        : k == nodes.Count - 1 ? AiOctreeNavigation.InsetPoint(bounds, destination, radius) : bounds.Center;
                    Add(point, NavLayer.Air);
                }
            }
            i = j + 1;
        }
        return points.ToArray();
        void Add(float3 point, NavLayer layer)
        {
            if (points.Count > 0 && float3.DistanceSquared(points[^1].Position, point) < 1e-6f)
            {
                if (layer == NavLayer.Air)
                    points[^1] = points[^1] with { Layer = layer };
                return;
            }
            points.Add(new(point, layer));
        }
    }

    // Ground polygons are nodes [0, P); air leaves follow at [P, P + L).
    private readonly struct HybridGraph(NavMeshNavigation ground, AiOctreeNavigation? air, LinkSet? links, NavAgentType agent, float groundRadius) : INavSearchGraph
    {
        public NavMeshNavigation Ground => ground;
        public AiOctreeNavigation? Air => air;
        private int Polygons => ground.Polygons.Length;
        public int NodeCount => Polygons + (air?.LeafCount ?? 0);
        public bool IsGround(int node) => node < Polygons;
        public int AirNode(int leaf) => Polygons + leaf;
        public int Leaf(int node) => node - Polygons;
        public float3 Position(int node) => node < Polygons ? ground.Polygons[node].Center : air!.LeafBounds(node - Polygons).Center;

        // Costs are measured from the point where the route entered this node, as Godot's
        // navmesh query does: portals are entered at their closest point, so routes hug
        // corners instead of following polygon centres.
        public void Neighbors(int node, float3 entry, List<NavEdge> edges)
        {
            if (node < Polygons)
            {
                var polygon = ground.Polygons[node];
                foreach (var portal in polygon.Portals)
                {
                    if (ground.Polygons[portal.Polygon].Clearance < groundRadius)
                        continue;
                    float3 point = ClosestOnSegment(portal.A, portal.B, entry);
                    edges.Add(new(portal.Polygon, float3.Distance(entry, point), point));
                }
                if (links != null && links.FromPolygon[node] is var link and >= 0)
                {
                    var l = links.All[link];
                    if (air!.LeafClearance(l.Leaf) >= agent.Radius)
                        edges.Add(new(AirNode(l.Leaf), float3.Distance(entry, l.Ground) + agent.TransitionCost
                            + float3.Distance(l.Ground, l.Air) * agent.AirCostMultiplier, l.Air));
                }
                return;
            }
            var leaf = node - Polygons;
            foreach (var edge in air!.LeafLinks(leaf))
                if (air.LeafClearance(edge.Node) >= agent.Radius)
                {
                    float3 center = air.LeafBounds(edge.Node).Center;
                    edges.Add(new(AirNode(edge.Node), float3.Distance(entry, center) * agent.AirCostMultiplier, center));
                }
            if (links != null && agent.CanWalk)
                foreach (var link in links.FromLeaf[leaf])
                {
                    var l = links.All[link];
                    if (ground.Polygons[l.Polygon].Clearance >= groundRadius)
                        edges.Add(new(l.Polygon, agent.TransitionCost + float3.Distance(entry, l.Air) * agent.AirCostMultiplier
                            + float3.Distance(l.Air, l.Ground), l.Ground));
                }
        }

        private static float3 ClosestOnSegment(float3 a, float3 b, float3 p)
        {
            float3 ab = b - a;
            var t = Math.Clamp(float3.Dot(p - a, ab) / Math.Max(1e-8f, ab.LengthSquared()), 0, 1);
            return a + ab * t;
        }
    }
}

/// <summary>One weighted graph edge for <see cref="NavAStar"/>.</summary>
internal readonly record struct NavEdge(int Node, float Cost, float3 Point);

/// <summary>A graph searched by <see cref="NavAStar"/>.</summary>
internal interface INavSearchGraph
{
    int NodeCount { get; }
    float3 Position(int node);
    /// <summary>Edges out of a node, costed from the point where the route entered it.</summary>
    void Neighbors(int node, float3 entry, List<NavEdge> edges);
}

internal sealed class NavSearchScratch(int count)
{
    public readonly int Count = count;
    public readonly float[] Costs = new float[count];
    public readonly int[] Previous = new int[count], Seen = new int[count];
    public readonly float3[] Entry = new float3[count];
    public readonly PriorityQueue<(int Node, float Cost), float> Queue = new();
    public readonly List<NavEdge> Edges = [];
    public int Generation;
}

/// <summary>The A* shared by ground, air and hybrid navigation.</summary>
internal static class NavAStar
{
    /// <param name="heuristicScale">Lowest cost per metre on any layer, keeping the distance estimate admissible.</param>
    public static bool Search<TGraph>(TGraph graph, int start, int goal, float3 from, float3 to, float heuristicScale, int maxVisits, NavSearchScratch scratch,
        List<int> path, out int visited, CancellationToken cancellation = default) where TGraph : INavSearchGraph
    {
        visited = 0;
        path.Clear();
        if (++scratch.Generation == int.MaxValue)
        {
            Array.Clear(scratch.Seen);
            scratch.Generation = 1;
        }
        var generation = scratch.Generation;
        var queue = scratch.Queue;
        queue.Clear();
        float3 target = to;
        scratch.Seen[start] = generation;
        scratch.Costs[start] = 0;
        scratch.Previous[start] = -1;
        scratch.Entry[start] = from;
        queue.Enqueue((start, 0), float3.Distance(from, target) * heuristicScale);
        var reached = false;
        while (visited < maxVisits && queue.TryDequeue(out var item, out _))
        {
            if (item.Cost > scratch.Costs[item.Node])
                continue;
            if ((++visited & 255) == 0)
                cancellation.ThrowIfCancellationRequested();
            if (item.Node == goal)
            {
                reached = true;
                break;
            }
            scratch.Edges.Clear();
            graph.Neighbors(item.Node, scratch.Entry[item.Node], scratch.Edges);
            foreach (var edge in scratch.Edges)
            {
                // Entering the goal also pays the rest of the way to the destination.
                var cost = item.Cost + edge.Cost + (edge.Node == goal ? float3.Distance(edge.Point, to) : 0);
                if (scratch.Seen[edge.Node] == generation && cost >= scratch.Costs[edge.Node])
                    continue;
                scratch.Seen[edge.Node] = generation;
                scratch.Costs[edge.Node] = cost;
                scratch.Previous[edge.Node] = item.Node;
                scratch.Entry[edge.Node] = edge.Point;
                queue.Enqueue((edge.Node, cost), cost + (edge.Node == goal ? 0 : float3.Distance(edge.Point, target) * heuristicScale));
            }
        }
        queue.Clear();
        if (!reached)
            return false;
        for (var node = goal; node >= 0; node = scratch.Previous[node])
            path.Add(node);
        path.Reverse();
        return true;
    }
}
