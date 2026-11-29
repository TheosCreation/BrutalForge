using Brutal.Numerics;
using BrutalForge.Runtime.Spatial;

namespace BrutalForge.Runtime.Navigation;

/// <summary>
/// Bakes a ground navmesh from collision triangles, following the Recast pipeline that
/// Godot's navigation_3d uses: rasterize into a span heightfield, filter by slope,
/// step and head height, erode by agent radius, then merge walkable cells into convex
/// polygons joined by portals. Polygons here are axis-aligned planar rectangles in
/// plan view, which keeps baking simple and the corridor funnel exact.
/// </summary>
public static class NavMeshBuilder
{
    private struct Span
    {
        public int Min, Max, Next;
        public bool Walkable;
    }

    // Direction order: -X, +Z, +X, -Z.
    private static readonly int[] DirectionX = [-1, 0, 1, 0];
    private static readonly int[] DirectionZ = [0, 1, 0, -1];
    // Cells merge only within a band so wide agents keep wide corridors.
    private static readonly float[] ClearanceBands = [0, 1, 2, 4, 8, 16, 32, 64];

    public static NavMeshNavigation Build(float3 min, float3 max, IEnumerable<SpatialTriangle> triangles, NavMeshBuildSettings settings, CancellationToken cancellation = default)
    {
        ArgumentNullException.ThrowIfNull(triangles);
        ArgumentNullException.ThrowIfNull(settings);
        var cs = settings.CellSize;
        var ch = settings.CellHeight;
        if (!(cs > 0) || !(ch > 0) || !float.IsFinite(cs) || !float.IsFinite(ch))
            throw new ArgumentOutOfRangeException(nameof(settings), "Navmesh cell size and height must be positive.");
        if (!float.IsFinite((max - min).LengthSquared()) || max.X <= min.X || max.Y <= min.Y || max.Z <= min.Z)
            throw new ArgumentException("Navmesh bounds must be finite and have a positive size.");
        var width = (int)MathF.Ceiling((max.X - min.X) / cs);
        var depth = (int)MathF.Ceiling((max.Z - min.Z) / cs);
        if ((long)width * depth > 16_000_000)
            throw new InvalidOperationException("Navmesh bounds are too large for the cell size; increase Ground Cell Size.");
        var heightLimit = (int)MathF.Ceiling((max.Y - min.Y) / ch);
        var climb = (int)MathF.Floor(settings.StepHeight / ch);
        var headroom = (int)MathF.Ceiling(settings.AgentHeight / ch);
        var walkableY = MathF.Cos(Math.Clamp(settings.MaxSlope, 0, 90) * MathF.PI / 180);

        // ---- Orient closed colliders ----
        // Rasterizing surfaces alone leaves the inside of a closed collider open: a box on the floor
        // would keep walkable floor inside it. Each group (collider) whose triangles enclose a volume
        // is filled solid between its bottom and top faces. Winding varies (mirrored transforms), so
        // the sign of each group's enclosed volume says which way its faces point.
        var input = triangles as SpatialTriangle[] ?? triangles.ToArray();
        var groups = new Dictionary<string, int>(StringComparer.Ordinal);
        var groupOf = new int[input.Length];
        var volumes = new List<(double Volume, float3 Min, float3 Max)>();
        for (var i = 0; i < input.Length; i++)
        {
            var t = input[i];
            if (t.Group is not { } key)
            {
                groupOf[i] = -1;
                continue;
            }
            if (!groups.TryGetValue(key, out var group))
            {
                groups.Add(key, group = volumes.Count);
                volumes.Add((0, new float3(float.MaxValue), new float3(float.MinValue)));
            }
            groupOf[i] = group;
            var v = volumes[group];
            volumes[group] = (v.Volume + float3.Dot(t.A, float3.Cross(t.B, t.C)) / 6.0,
                float3.Min(v.Min, float3.Min(t.A, float3.Min(t.B, t.C))), float3.Max(v.Max, float3.Max(t.A, float3.Max(t.B, t.C))));
        }
        var orientation = volumes.Select(v =>
        {
            float3 size = v.Max - v.Min;
            var box = (double)size.X * size.Y * size.Z;
            return box > 1e-6 && Math.Abs(v.Volume) > box * .05 ? Math.Sign(v.Volume) : 0;
        }).ToArray();
        var faces = new List<Face>();

        // ---- Rasterize ----
        var heads = new int[width * depth];
        Array.Fill(heads, -1);
        var spans = new List<Span>(width * depth);
        var polygon = new List<float3>(12);
        var row = new List<float3>(12);
        var cell = new List<float3>(12);
        var rest = new List<float3>(12);
        for (var index = 0; index < input.Length; index++)
        {
            var triangle = input[index];
            if ((index & 1023) == 0)
                cancellation.ThrowIfCancellationRequested();
            float3 normal = float3.Cross(triangle.B - triangle.A, triangle.C - triangle.A);
            var length = normal.Length();
            if (length < 1e-9f || !float.IsFinite(length))
                continue;
            var group = groupOf[index];
            var facing = group >= 0 ? orientation[group] : 0;
            // Closed colliders: only outward-up faces are floors. Open meshes have no reliable side.
            var up = facing == 0 ? Math.Abs(normal.Y / length) : normal.Y / length * facing;
            var walkable = up >= walkableY;
            sbyte kind = facing == 0 || Math.Abs(up) < .01f ? (sbyte)0 : up > 0 ? (sbyte)1 : (sbyte)-1;
            float3 tmin = float3.Min(triangle.A, float3.Min(triangle.B, triangle.C));
            float3 tmax = float3.Max(triangle.A, float3.Max(triangle.B, triangle.C));
            if (tmax.X < min.X || tmax.Z < min.Z || tmax.Y < min.Y || tmin.X > max.X || tmin.Z > max.Z || tmin.Y > max.Y)
                continue;
            var z0 = Math.Clamp((int)((tmin.Z - min.Z) / cs), 0, depth - 1);
            var z1 = Math.Clamp((int)((tmax.Z - min.Z) / cs), 0, depth - 1);
            polygon.Clear();
            polygon.Add(triangle.A);
            polygon.Add(triangle.B);
            polygon.Add(triangle.C);
            for (var z = z0; z <= z1; z++)
            {
                Divide(polygon, row, rest, min.Z + (z + 1) * cs, 2);
                (polygon, rest) = (rest, polygon);
                if (row.Count < 3)
                    continue;
                var rowMin = row.Min(p => p.X);
                var rowMax = row.Max(p => p.X);
                var x0 = Math.Clamp((int)((rowMin - min.X) / cs), 0, width - 1);
                var x1 = Math.Clamp((int)((rowMax - min.X) / cs), 0, width - 1);
                for (var x = x0; x <= x1; x++)
                {
                    Divide(row, cell, rest, min.X + (x + 1) * cs, 0);
                    (row, rest) = (rest, row);
                    if (cell.Count < 3)
                        continue;
                    var low = cell.Min(p => p.Y) - min.Y;
                    var high = cell.Max(p => p.Y) - min.Y;
                    if (high < 0 || low > max.Y - min.Y)
                        continue;
                    var spanMin = Math.Clamp((int)MathF.Floor(low / ch), 0, heightLimit);
                    var spanMax = Math.Clamp((int)MathF.Ceiling(high / ch), spanMin + 1, heightLimit + 1);
                    AddSpan(spans, heads, x + z * width, spanMin, spanMax, walkable, climb);
                    if (kind != 0)
                        faces.Add(new(x + z * width, group, kind > 0 ? spanMax : spanMin, kind, walkable));
                }
            }
        }
        // Fill each closed collider between a bottom face and the top face that closes it.
        faces.Sort();
        for (var i = 0; i < faces.Count;)
        {
            var j = i;
            var depthInside = 0;
            var start = 0;
            for (; j < faces.Count && faces[j].Column == faces[i].Column && faces[j].Group == faces[i].Group; j++)
            {
                var face = faces[j];
                if (face.Kind < 0)
                {
                    if (depthInside++ == 0)
                        start = face.Y;
                }
                else if (depthInside > 0 && --depthInside == 0 && face.Y > start)
                    AddSpan(spans, heads, face.Column, start, face.Y, face.Walkable, climb);
            }
            i = j;
        }
        faces.Clear();

        // ---- Filter: low obstacles become walkable steps; low ceilings block ----
        for (var column = 0; column < heads.Length; column++)
        {
            var previousWalkable = false;
            var previousMax = 0;
            for (var index = heads[column]; index >= 0; index = spans[index].Next)
            {
                var span = spans[index];
                var original = span.Walkable;
                if (!span.Walkable && previousWalkable && span.Max - previousMax <= climb)
                    span.Walkable = true;
                previousWalkable = original;
                previousMax = span.Max;
                var ceiling = span.Next >= 0 ? spans[span.Next].Min : int.MaxValue;
                if (ceiling - span.Max < headroom)
                    span.Walkable = false;
                spans[index] = span;
            }
        }

        // ---- Open spans and their neighbours ----
        var columnStart = new int[heads.Length + 1];
        var open = new List<(int Y, int Ceiling)>();
        for (var column = 0; column < heads.Length; column++)
        {
            columnStart[column] = open.Count;
            for (var index = heads[column]; index >= 0; index = spans[index].Next)
                if (spans[index].Walkable)
                    open.Add((spans[index].Max, spans[index].Next >= 0 ? spans[spans[index].Next].Min : int.MaxValue));
        }
        columnStart[heads.Length] = open.Count;
        spans.Clear();
        var count = open.Count;
        var neighbours = new int[count * 4];
        Array.Fill(neighbours, -1);
        var columnOf = new int[count];
        for (var z = 0; z < depth; z++)
        for (var x = 0; x < width; x++)
        {
            var column = x + z * width;
            for (var i = columnStart[column]; i < columnStart[column + 1]; i++)
            {
                columnOf[i] = column;
                for (var direction = 0; direction < 4; direction++)
                {
                    int nx = x + DirectionX[direction], nz = z + DirectionZ[direction];
                    if (nx < 0 || nz < 0 || nx >= width || nz >= depth)
                        continue;
                    var other = nx + nz * width;
                    var bestStep = int.MaxValue;
                    for (var j = columnStart[other]; j < columnStart[other + 1]; j++)
                    {
                        var bottom = Math.Max(open[i].Y, open[j].Y);
                        var top = Math.Min(open[i].Ceiling, open[j].Ceiling);
                        var step = Math.Abs(open[j].Y - open[i].Y);
                        if (top - bottom >= headroom && step <= climb && step < bestStep)
                        {
                            bestStep = step;
                            neighbours[i * 4 + direction] = j;
                        }
                    }
                }
            }
        }
        cancellation.ThrowIfCancellationRequested();

        // ---- Distance to the nearest border (two-pass chamfer, 2 per cell) and erosion ----
        var distance = new int[count];
        for (var i = 0; i < count; i++)
        {
            var border = false;
            for (var direction = 0; direction < 4; direction++)
                border |= neighbours[i * 4 + direction] < 0;
            distance[i] = border ? 0 : int.MaxValue / 2;
        }
        for (var i = 0; i < count; i++)
        {
            Relax(i, 0, 3);
            Relax(i, 3, 2);
        }
        for (var i = count - 1; i >= 0; i--)
        {
            Relax(i, 2, 1);
            Relax(i, 1, 0);
        }
        void Relax(int span, int direction, int diagonal)
        {
            var a = neighbours[span * 4 + direction];
            if (a < 0)
                return;
            distance[span] = Math.Min(distance[span], distance[a] + 2);
            var b = neighbours[a * 4 + diagonal];
            if (b >= 0)
                distance[span] = Math.Min(distance[span], distance[b] + 3);
        }
        var erosion = (int)MathF.Ceiling(settings.AgentRadius / cs) * 2;
        var alive = new bool[count];
        var band = new int[count];
        for (var i = 0; i < count; i++)
        {
            alive[i] = distance[i] >= erosion;
            var clearance = distance[i] * .5f * cs - settings.AgentRadius;
            var value = 0;
            while (value + 1 < ClearanceBands.Length && clearance >= ClearanceBands[value + 1])
                value++;
            band[i] = value;
        }
        int Next(int span, int direction)
        {
            var other = neighbours[span * 4 + direction];
            return other >= 0 && alive[other] ? other : -1;
        }

        // ---- Drop small disconnected areas (tops of props, insides of closed meshes) ----
        var minimumCells = (int)MathF.Ceiling(Math.Max(0, settings.MinRegionArea) / (cs * cs));
        if (minimumCells > 1)
        {
            var region = new int[count];
            Array.Fill(region, -1);
            var stack = new Stack<int>();
            var members = new List<int>();
            for (var i = 0; i < count; i++)
            {
                if (!alive[i] || region[i] >= 0)
                    continue;
                members.Clear();
                region[i] = i;
                stack.Push(i);
                while (stack.TryPop(out var span))
                {
                    members.Add(span);
                    for (var direction = 0; direction < 4; direction++)
                        if (Next(span, direction) is var other and >= 0 && region[other] < 0)
                        {
                            region[other] = i;
                            stack.Push(other);
                        }
                }
                if (members.Count < minimumCells)
                    foreach (var span in members)
                        alive[span] = false;
            }
        }

        // ---- Merge cells into planar rectangles ----
        var owner = new int[count];
        Array.Fill(owner, -1);
        var rectangles = new List<Rectangle>();
        var tolerance = Math.Max(1, climb / 2);
        var limit = Math.Max(1, settings.MaxPolygonCells);
        var line = new List<int>(limit);
        var current = new List<int>(limit);
        var next = new List<int>(limit);
        for (var z = 0; z < depth; z++)
        for (var x = 0; x < width; x++)
        {
            var column = x + z * width;
            for (var seed = columnStart[column]; seed < columnStart[column + 1]; seed++)
            {
                if (!alive[seed] || owner[seed] >= 0)
                    continue;
                bool Free(int span) => span >= 0 && owner[span] < 0 && band[span] == band[seed];
                // Grow along +X, then fit a slope and trim cells off the line.
                current.Clear();
                current.Add(seed);
                for (var span = seed; current.Count < limit && Next(span, 2) is var right && Free(right); span = right)
                    current.Add(right);
                var slopeX = current.Count > 1 ? (float)(open[current[^1]].Y - open[seed].Y) / (current.Count - 1) : 0;
                while (current.Count > 1 && !Fits(current, slopeX))
                {
                    current.RemoveAt(current.Count - 1);
                    slopeX = current.Count > 1 ? (float)(open[current[^1]].Y - open[seed].Y) / (current.Count - 1) : 0;
                }
                // Grow along +Z from the seed for the second slope.
                line.Clear();
                line.Add(seed);
                for (var span = seed; line.Count < limit && Next(span, 1) is var up && Free(up); span = up)
                    line.Add(up);
                var slopeZ = line.Count > 1 ? (float)(open[line[^1]].Y - open[seed].Y) / (line.Count - 1) : 0;
                while (line.Count > 1 && !Fits(line, slopeZ))
                {
                    line.RemoveAt(line.Count - 1);
                    slopeZ = line.Count > 1 ? (float)(open[line[^1]].Y - open[seed].Y) / (line.Count - 1) : 0;
                }
                if (line.Count == 1)
                    slopeZ = 0;
                foreach (var span in current)
                    owner[span] = rectangles.Count;
                var rows = 1;
                while (rows < limit)
                {
                    next.Clear();
                    for (var k = 0; k < current.Count; k++)
                    {
                        var up = Next(current[k], 1);
                        var expected = open[seed].Y + slopeX * k + slopeZ * rows;
                        if (!Free(up) || Math.Abs(open[up].Y - expected) > tolerance || k > 0 && Next(next[k - 1], 2) != up)
                            break;
                        next.Add(up);
                    }
                    if (next.Count != current.Count)
                        break;
                    foreach (var span in next)
                        owner[span] = rectangles.Count;
                    (current, next) = (next, current);
                    rows++;
                }
                rectangles.Add(new(x, z, x + current.Count - 1, z + rows - 1, open[seed].Y, slopeX, slopeZ, band[seed]));
            }
            if ((z & 63) == 0)
                cancellation.ThrowIfCancellationRequested();
        }
        bool Fits(List<int> cells, float slope)
        {
            var origin = open[cells[0]].Y;
            for (var k = 1; k < cells.Count; k++)
                if (Math.Abs(open[cells[k]].Y - (origin + slope * k)) > tolerance)
                    return false;
            return true;
        }

        // ---- Portals between rectangles ----
        float Height(Rectangle r, float worldX, float worldZ)
        {
            var cx = (worldX - min.X) / cs - (r.X0 + .5f);
            var cz = (worldZ - min.Z) / cs - (r.Z0 + .5f);
            return min.Y + (r.Y + r.SlopeX * cx + r.SlopeZ * cz) * ch;
        }
        var shared = new Dictionary<(int From, int To, int Direction), (int Low, int High)>();
        for (var i = 0; i < count; i++)
        {
            if (!alive[i])
                continue;
            var from = owner[i];
            for (var direction = 0; direction < 4; direction++)
            {
                var other = Next(i, direction);
                if (other < 0 || owner[other] == from || owner[other] < 0)
                    continue;
                var column = columnOf[i];
                var along = DirectionX[direction] != 0 ? column / width : column % width;
                var key = (from, owner[other], direction);
                shared[key] = shared.TryGetValue(key, out var range) ? (Math.Min(range.Low, along), Math.Max(range.High, along)) : (along, along);
            }
        }
        var portals = rectangles.Select(_ => new List<NavMeshPortal>()).ToArray();
        foreach (var ((from, to, direction), (low, high)) in shared)
        {
            var r = rectangles[from];
            var s = rectangles[to];
            float3 a, b;
            if (DirectionX[direction] != 0)
            {
                var x = min.X + (direction == 0 ? r.X0 : r.X1 + 1) * cs;
                float z0 = min.Z + low * cs, z1 = min.Z + (high + 1) * cs;
                a = new(x, (Height(r, x, z0) + Height(s, x, z0)) * .5f, z0);
                b = new(x, (Height(r, x, z1) + Height(s, x, z1)) * .5f, z1);
            }
            else
            {
                var z = min.Z + (direction == 3 ? r.Z0 : r.Z1 + 1) * cs;
                float x0 = min.X + low * cs, x1 = min.X + (high + 1) * cs;
                a = new(x0, (Height(r, x0, z) + Height(s, x0, z)) * .5f, z);
                b = new(x1, (Height(r, x1, z) + Height(s, x1, z)) * .5f, z);
            }
            portals[from].Add(new(to, a, b));
        }
        // Clearance is the closest any of a polygon's cells comes to a wall or ledge.
        var nearest = new int[rectangles.Count];
        Array.Fill(nearest, int.MaxValue);
        for (var i = 0; i < count; i++)
            if (alive[i] && owner[i] >= 0)
                nearest[owner[i]] = Math.Min(nearest[owner[i]], distance[i]);
        var polygons = new NavMeshPolygon[rectangles.Count];
        for (var i = 0; i < rectangles.Count; i++)
        {
            var r = rectangles[i];
            float x0 = min.X + r.X0 * cs, x1 = min.X + (r.X1 + 1) * cs, z0 = min.Z + r.Z0 * cs, z1 = min.Z + (r.Z1 + 1) * cs;
            polygons[i] = new([
                new(x0, Height(r, x0, z0), z0), new(x0, Height(r, x0, z1), z1),
                new(x1, Height(r, x1, z1), z1), new(x1, Height(r, x1, z0), z0)
            ], Math.Max(settings.AgentRadius, nearest[i] * .5f * cs), portals[i].ToArray());
        }
        return new(settings, polygons);
    }

    // A closed collider's bottom (Kind -1) or top (Kind 1) face crossing one column.
    private readonly record struct Face(int Column, int Group, int Y, sbyte Kind, bool Walkable) : IComparable<Face>
    {
        public int CompareTo(Face other)
        {
            var c = Column.CompareTo(other.Column);
            if (c != 0) return c;
            c = Group.CompareTo(other.Group);
            if (c != 0) return c;
            c = Y.CompareTo(other.Y);
            return c != 0 ? c : Kind.CompareTo(other.Kind);
        }
    }

    private readonly record struct Rectangle(int X0, int Z0, int X1, int Z1, int Y, float SlopeX, float SlopeZ, int Band);

    private static void AddSpan(List<Span> spans, int[] heads, int column, int min, int max, bool walkable, int mergeThreshold)
    {
        var previous = -1;
        var current = heads[column];
        // Track which merged tops end near the final top: only those decide walkability.
        var topWalkable = walkable;
        while (current >= 0)
        {
            var span = spans[current];
            if (span.Min > max)
                break;
            if (span.Max < min)
            {
                previous = current;
                current = span.Next;
                continue;
            }
            min = Math.Min(min, span.Min);
            if (span.Max > max + mergeThreshold)
                topWalkable = span.Walkable;
            else if (span.Max >= max - mergeThreshold)
                topWalkable |= span.Walkable;
            max = Math.Max(max, span.Max);
            // Remove the merged span from the column.
            var following = span.Next;
            if (previous < 0)
                heads[column] = following;
            else
            {
                var before = spans[previous];
                before.Next = following;
                spans[previous] = before;
            }
            current = following;
        }
        var index = spans.Count;
        spans.Add(new Span { Min = min, Max = max, Walkable = topWalkable, Next = previous < 0 ? heads[column] : spans[previous].Next });
        if (previous < 0)
            heads[column] = index;
        else
        {
            var before = spans[previous];
            before.Next = index;
            spans[previous] = before;
        }
    }

    // Splits a convex polygon at axis = value into the part below and the part above.
    private static void Divide(List<float3> input, List<float3> below, List<float3> above, float value, int axis)
    {
        below.Clear();
        above.Clear();
        for (int i = 0, j = input.Count - 1; i < input.Count; j = i++)
        {
            float3 a = input[j], b = input[i];
            var da = value - a[axis];
            var db = value - b[axis];
            if (da >= 0 != db >= 0)
            {
                var t = da / (da - db);
                float3 point = a + (b - a) * t;
                below.Add(point);
                above.Add(point);
            }
            if (db >= 0)
                below.Add(b);
            if (db <= 0)
                above.Add(b);
        }
    }
}
