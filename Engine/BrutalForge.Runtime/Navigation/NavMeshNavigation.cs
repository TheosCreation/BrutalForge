using Brutal.Numerics;
using BrutalForge.Runtime.Spatial;

namespace BrutalForge.Runtime.Navigation;

/// <summary>How an agent travels to a path point: walking on the navmesh or flying through the octree.</summary>
public enum NavLayer : byte
{
    Ground,
    Air
}

/// <summary>One path corner and the layer the agent uses to travel to it.</summary>
public readonly record struct NavPathPoint(float3 Position, NavLayer Layer);

/// <summary>A route from <see cref="NavigationWorld.FindPath"/>. Consecutive points on different layers are take-off or landing points.</summary>
public sealed record NavPath(NavPathPoint[] Points, bool ReachedDestination, int Visited)
{
    public static NavPath None { get; } = new([], false, 0);
}

/// <summary>What an agent can traverse and how it weighs flying against walking.</summary>
public sealed record NavAgentType
{
    public bool CanWalk { get; init; } = true;
    public bool CanFly { get; init; }
    public float Radius { get; init; } = .5f;
    /// <summary>Cost per metre flown relative to walking; above 1 an agent that can do both prefers the ground.</summary>
    public float AirCostMultiplier { get; init; } = 1.5f;
    /// <summary>Extra cost, in metres, of each take-off or landing.</summary>
    public float TransitionCost { get; init; } = 6;
    /// <summary>Distance from the agent's position down to its feet (a capsule centre's half height), like Unity's base offset.</summary>
    public float BaseOffset { get; init; }
    /// <summary>A goal this far above the navmesh still counts as on the ground (a jumping target).</summary>
    public float GroundGoalHeight { get; init; } = 3;

    public static NavAgentType Walker(float radius, float baseOffset = 0) => new() { Radius = radius, BaseOffset = baseOffset };
    public static NavAgentType Flyer(float radius) => new() { CanWalk = false, CanFly = true, Radius = radius };
    public static NavAgentType Hybrid(float radius, float baseOffset = 0) => new() { CanFly = true, Radius = radius, BaseOffset = baseOffset };
}

/// <summary>Agent and voxel settings a ground navmesh is baked with.</summary>
public sealed record NavMeshBuildSettings
{
    public float AgentRadius { get; init; } = .5f;
    public float AgentHeight { get; init; } = 2;
    /// <summary>Steepest walkable slope, in degrees.</summary>
    public float MaxSlope { get; init; } = 45;
    /// <summary>Tallest ledge an agent steps up.</summary>
    public float StepHeight { get; init; } = .4f;
    public float CellSize { get; init; } = .3f;
    public float CellHeight { get; init; } = .2f;
    /// <summary>Largest polygon side, in cells.</summary>
    public int MaxPolygonCells { get; init; } = 128;
    /// <summary>Connected walkable areas smaller than this (square metres) are dropped, like Recast's minimum region area.</summary>
    public float MinRegionArea { get; init; } = 2;
}

/// <summary>A shared edge segment between two navmesh polygons.</summary>
public readonly record struct NavMeshPortal(int Polygon, float3 A, float3 B);

/// <summary>A convex walkable polygon.</summary>
public sealed class NavMeshPolygon(float3[] vertices, float clearance, NavMeshPortal[] portals)
{
    public float3[] Vertices { get; } = vertices;
    /// <summary>Distance from the polygon to the nearest wall or ledge; agents wider than this cannot enter.</summary>
    public float Clearance { get; } = clearance;
    public NavMeshPortal[] Portals { get; internal set; } = portals;
    public float3 Center { get; } = vertices.Aggregate(float3.Zero, (sum, v) => sum + v) / Math.Max(1, vertices.Length);
    public float3 Min { get; } = vertices.Aggregate(new float3(float.MaxValue), float3.Min);
    public float3 Max { get; } = vertices.Aggregate(new float3(float.MinValue), float3.Max);
}

/// <summary>Ground navigation: convex polygons joined by portals, baked by <see cref="NavMeshBuilder"/>.</summary>
public sealed class NavMeshNavigation
{
    private const int Magic = 0x4D4E4642; // "BFNM"
    private const int Version = 1;
    private const float BucketSize = 8;
    private readonly int[][] buckets;
    private readonly float2 origin;
    private readonly int columns, rows;

    public NavMeshBuildSettings Settings { get; }
    public NavMeshPolygon[] Polygons { get; }
    public SpatialBounds Bounds { get; }

    public NavMeshNavigation(NavMeshBuildSettings settings, NavMeshPolygon[] polygons)
    {
        Settings = settings;
        Polygons = polygons;
        float3 min = polygons.Length == 0 ? float3.Zero : polygons.Aggregate(new float3(float.MaxValue), (m, p) => float3.Min(m, p.Min));
        float3 max = polygons.Length == 0 ? float3.Zero : polygons.Aggregate(new float3(float.MinValue), (m, p) => float3.Max(m, p.Max));
        Bounds = new((min + max) * .5f, max - min);
        origin = new(min.X, min.Z);
        columns = Math.Max(1, (int)MathF.Ceiling((max.X - min.X) / BucketSize) + 1);
        rows = Math.Max(1, (int)MathF.Ceiling((max.Z - min.Z) / BucketSize) + 1);
        var lists = new List<int>?[columns * rows];
        for (var i = 0; i < polygons.Length; i++)
        {
            var (x0, z0) = Bucket(polygons[i].Min);
            var (x1, z1) = Bucket(polygons[i].Max);
            for (var z = z0; z <= z1; z++)
            for (var x = x0; x <= x1; x++)
                (lists[x + z * columns] ??= []).Add(i);
        }
        buckets = lists.Select(list => list?.ToArray() ?? []).ToArray();
    }

    private (int X, int Z) Bucket(float3 p) => (Math.Clamp((int)((p.X - origin.X) / BucketSize), 0, columns - 1),
        Math.Clamp((int)((p.Z - origin.Y) / BucketSize), 0, rows - 1));

    /// <summary>The polygon under (or slightly over) <paramref name="point"/>, preferring the closest height; -1 when none.</summary>
    public int FindPolygon(float3 point, float below, float above, out float3 onMesh, float radius = 0)
    {
        onMesh = point;
        var best = -1;
        var closest = float.PositiveInfinity;
        if (!float.IsFinite(point.LengthSquared()))
            return -1;
        var (x, z) = Bucket(point);
        if (point.X < origin.X - BucketSize || point.Z < origin.Y - BucketSize
            || point.X > origin.X + columns * BucketSize || point.Z > origin.Y + rows * BucketSize)
            return -1;
        foreach (var index in buckets[x + z * columns])
        {
            var polygon = Polygons[index];
            if (polygon.Clearance < radius || !Contains(polygon, point))
                continue;
            var height = HeightAt(polygon, point);
            var offset = point.Y - height;
            if (offset < -below || offset > above)
                continue;
            if (Math.Abs(offset) < closest)
            {
                closest = Math.Abs(offset);
                best = index;
                onMesh = new(point.X, height, point.Z);
            }
        }
        return best;
    }

    /// <summary>The nearest polygon within <paramref name="maxDistance"/>, measured in 3D to its closest point.</summary>
    public int Nearest(float3 point, float maxDistance, out float3 onMesh, float radius = 0)
    {
        var found = FindPolygon(point, Settings.AgentHeight, Settings.AgentHeight, out onMesh, radius);
        if (found >= 0)
            return found;
        var best = -1;
        var closest = maxDistance * maxDistance;
        var (x0, z0) = Bucket(point - new float3(maxDistance));
        var (x1, z1) = Bucket(point + new float3(maxDistance));
        var seen = new HashSet<int>();
        for (var z = z0; z <= z1; z++)
        for (var x = x0; x <= x1; x++)
        foreach (var index in buckets[x + z * columns])
        {
            if (!seen.Add(index) || Polygons[index].Clearance < radius)
                continue;
            var candidate = ClosestPoint(index, point);
            var distance = float3.DistanceSquared(candidate, point);
            if (distance < closest)
            {
                closest = distance;
                best = index;
                onMesh = candidate;
            }
        }
        return best;
    }

    /// <summary>The point of polygon <paramref name="index"/> closest to <paramref name="point"/> in plan view, at the surface height.</summary>
    public float3 ClosestPoint(int index, float3 point)
    {
        var polygon = Polygons[index];
        if (Contains(polygon, point))
            return new(point.X, HeightAt(polygon, point), point.Z);
        var best = polygon.Vertices[0];
        var closest = float.PositiveInfinity;
        var vertices = polygon.Vertices;
        for (int i = 0, j = vertices.Length - 1; i < vertices.Length; j = i++)
        {
            float2 a = new(vertices[j].X, vertices[j].Z), b = new(vertices[i].X, vertices[i].Z), p = new(point.X, point.Z);
            float2 edge = b - a;
            var t = Math.Clamp(float2.Dot(p - a, edge) / Math.Max(1e-8f, edge.LengthSquared()), 0, 1);
            var distance = float2.DistanceSquared(a + edge * t, p);
            if (distance < closest)
            {
                closest = distance;
                best = float3.Lerp(vertices[j], vertices[i], t);
            }
        }
        return best;
    }

    private static bool Contains(NavMeshPolygon polygon, float3 point)
    {
        if (point.X < polygon.Min.X - 1e-4f || point.X > polygon.Max.X + 1e-4f || point.Z < polygon.Min.Z - 1e-4f || point.Z > polygon.Max.Z + 1e-4f)
            return false;
        var vertices = polygon.Vertices;
        var sign = 0;
        for (int i = 0, j = vertices.Length - 1; i < vertices.Length; j = i++)
        {
            var cross = Cross(vertices[j], vertices[i], point);
            if (Math.Abs(cross) < 1e-6f)
                continue;
            var side = cross > 0 ? 1 : -1;
            if (sign == 0)
                sign = side;
            else if (side != sign)
                return false;
        }
        return true;
    }

    private static float Cross(float3 a, float3 b, float3 p) => (b.X - a.X) * (p.Z - a.Z) - (b.Z - a.Z) * (p.X - a.X);

    /// <summary>Surface height of a polygon at a plan position, from its triangle fan.</summary>
    public static float HeightAt(NavMeshPolygon polygon, float3 point)
    {
        var v = polygon.Vertices;
        for (var i = 1; i + 1 < v.Length; i++)
        {
            float3 a = v[0], b = v[i], c = v[i + 1];
            var denominator = (b.Z - c.Z) * (a.X - c.X) + (c.X - b.X) * (a.Z - c.Z);
            if (Math.Abs(denominator) < 1e-8f)
                continue;
            var u = ((b.Z - c.Z) * (point.X - c.X) + (c.X - b.X) * (point.Z - c.Z)) / denominator;
            var w = ((c.Z - a.Z) * (point.X - c.X) + (a.X - c.X) * (point.Z - c.Z)) / denominator;
            if (u >= -1e-4f && w >= -1e-4f && u + w <= 1 + 1e-4f || i + 2 == v.Length)
                return u * a.Y + w * b.Y + (1 - u - w) * c.Y;
        }
        return polygon.Center.Y;
    }

    /// <summary>Shortest corner path through a corridor of adjacent polygons (simple stupid funnel, in plan view).</summary>
    public List<float3> StringPull(float3 start, float3 end, IReadOnlyList<int> corridor)
    {
        var result = new List<float3> { start };
        if (corridor.Count <= 1)
        {
            result.Add(end);
            return result;
        }
        var left = new List<float3>(corridor.Count + 1) { start };
        var right = new List<float3>(corridor.Count + 1) { start };
        for (var i = 0; i + 1 < corridor.Count; i++)
        {
            var from = Polygons[corridor[i]];
            var portal = from.Portals.FirstOrDefault(p => p.Polygon == corridor[i + 1]);
            float3 a = portal.A, b = portal.B;
            // Orient the portal so the funnel test below narrows inward:
            // seen from the polygon being left, the left point lies inward of the right one.
            if (Area(from.Center, b, a) > 0)
                (a, b) = (b, a);
            left.Add(a);
            right.Add(b);
        }
        left.Add(end);
        right.Add(end);
        float3 apex = start, funnelLeft = start, funnelRight = start;
        int apexIndex = 0, leftIndex = 0, rightIndex = 0;
        for (var i = 1; i < left.Count; i++)
        {
            float3 l = left[i], r = right[i];
            if (Area(apex, funnelRight, r) <= 0)
            {
                if (Same(apex, funnelRight) || Area(apex, funnelLeft, r) > 0)
                {
                    funnelRight = r;
                    rightIndex = i;
                }
                else
                {
                    apex = funnelLeft;
                    apexIndex = leftIndex;
                    AddCorner(apex);
                    funnelLeft = funnelRight = apex;
                    leftIndex = rightIndex = apexIndex;
                    i = apexIndex;
                    continue;
                }
            }
            if (Area(apex, funnelLeft, l) >= 0)
            {
                if (Same(apex, funnelLeft) || Area(apex, funnelRight, l) < 0)
                {
                    funnelLeft = l;
                    leftIndex = i;
                }
                else
                {
                    apex = funnelRight;
                    apexIndex = rightIndex;
                    AddCorner(apex);
                    funnelLeft = funnelRight = apex;
                    leftIndex = rightIndex = apexIndex;
                    i = apexIndex;
                }
            }
        }
        AddCorner(end);
        return result;
        void AddCorner(float3 point)
        {
            if (!Same(result[^1], point))
                result.Add(point);
        }
        static bool Same(float3 a, float3 b) => float3.DistanceSquared(a, b) < 1e-6f;
        // Positive when c is right of a->b in plan view (x right, z forward).
        static float Area(float3 a, float3 b, float3 c) => (c.X - a.X) * (b.Z - a.Z) - (b.X - a.X) * (c.Z - a.Z);
    }

    public void Save(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        using (var writer = new BinaryWriter(File.Create(path + ".pending")))
        {
            writer.Write(Magic);
            writer.Write(Version);
            writer.Write(Settings.AgentRadius);
            writer.Write(Settings.AgentHeight);
            writer.Write(Settings.MaxSlope);
            writer.Write(Settings.StepHeight);
            writer.Write(Settings.CellSize);
            writer.Write(Settings.CellHeight);
            writer.Write(Settings.MaxPolygonCells);
            writer.Write(Settings.MinRegionArea);
            writer.Write(Polygons.Length);
            foreach (var polygon in Polygons)
            {
                writer.Write(polygon.Clearance);
                writer.Write(polygon.Vertices.Length);
                foreach (var vertex in polygon.Vertices)
                    Vector(vertex);
                writer.Write(polygon.Portals.Length);
                foreach (var portal in polygon.Portals)
                {
                    writer.Write(portal.Polygon);
                    Vector(portal.A);
                    Vector(portal.B);
                }
            }
            void Vector(float3 v)
            {
                writer.Write(v.X);
                writer.Write(v.Y);
                writer.Write(v.Z);
            }
        }
        File.Move(path + ".pending", path, true);
    }

    public static NavMeshNavigation Load(string path)
    {
        using var reader = new BinaryReader(File.OpenRead(path));
        if (reader.ReadInt32() != Magic || reader.ReadInt32() != Version)
            throw new InvalidDataException("Unsupported navmesh file.");
        var settings = new NavMeshBuildSettings
        {
            AgentRadius = reader.ReadSingle(),
            AgentHeight = reader.ReadSingle(),
            MaxSlope = reader.ReadSingle(),
            StepHeight = reader.ReadSingle(),
            CellSize = reader.ReadSingle(),
            CellHeight = reader.ReadSingle(),
            MaxPolygonCells = reader.ReadInt32(),
            MinRegionArea = reader.ReadSingle()
        };
        var count = reader.ReadInt32();
        if (count < 0 || count > 4_000_000)
            throw new InvalidDataException("Invalid navmesh polygon count.");
        var polygons = new NavMeshPolygon[count];
        for (var i = 0; i < count; i++)
        {
            var clearance = reader.ReadSingle();
            var vertices = new float3[Checked(reader.ReadInt32(), 3, 64)];
            for (var v = 0; v < vertices.Length; v++)
                vertices[v] = Vector();
            var portals = new NavMeshPortal[Checked(reader.ReadInt32(), 0, 4096)];
            for (var p = 0; p < portals.Length; p++)
                portals[p] = new(Checked(reader.ReadInt32(), 0, count - 1), Vector(), Vector());
            polygons[i] = new(vertices, clearance, portals);
        }
        if (reader.BaseStream.Position != reader.BaseStream.Length)
            throw new InvalidDataException("Unexpected navmesh trailing data.");
        return new(settings, polygons);
        float3 Vector()
        {
            float3 v = new(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());
            return float.IsFinite(v.LengthSquared()) ? v : throw new InvalidDataException("Invalid navmesh vertex.");
        }
        static int Checked(int value, int min, int max) => value >= min && value <= max ? value : throw new InvalidDataException("Invalid navmesh data.");
    }
}
