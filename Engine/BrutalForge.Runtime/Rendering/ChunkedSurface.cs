using System.Collections.Concurrent;
using Brutal.Numerics;

namespace BrutalForge.Runtime.Rendering;

/// <summary>Where a chunked surface is seen from. <see cref="PixelScale"/> converts a world-space error at distance 1 into pixels.</summary>
public readonly record struct ChunkLodView(float3 Eye, float PixelScale, bool Perspective, float PixelError)
{
    /// <summary>Draws every chunk at full detail.</summary>
    public static ChunkLodView FullDetail => default;
    public static ChunkLodView From(float3 eye, float4x4 projection, float viewportHeight, float pixelError)
        => new(eye, MathF.Abs(projection.M22) * viewportHeight * .5f, projection.M44 == 0, pixelError);
    public bool Enabled => PixelError > 0 && PixelScale > 0;
}

/// <summary>One indexed draw: <see cref="FirstIndex"/> into <see cref="ChunkedSurface.IndexData"/>, offset by <see cref="BaseVertex"/>.</summary>
public readonly record struct ChunkDraw(int FirstIndex, int IndexCount, int BaseVertex);

/// <summary>
/// CPU side of a chunked surface (see <see cref="SurfaceChunk"/>): per-chunk bounds for culling and, for grid chunks,
/// geomipmapped detail levels. Level L draws every 2^L-th sample. A level is used once its largest deviation from full detail
/// projects below <see cref="ChunkLodView.PixelError"/> pixels. Neighbours differ by at most one level, and the finer side of
/// each such seam folds its odd border vertices onto the coarser grid, so seams never crack.
/// </summary>
public sealed class ChunkedSurface
{
    public const int MaxLevels = 6;
    private readonly SurfaceChunk[] chunks;
    private readonly float3[] min, max;
    private readonly float[] errors;
    private readonly int[] levels, selected, neighbours, patternBase;
    private readonly GridLodPattern?[] patterns;

    /// <summary>Index buffer contents: the shared level patterns for grid chunks, otherwise the surface's own indices.</summary>
    public uint[] IndexData { get; }
    public float3 Min { get; private set; }
    public float3 Max { get; private set; }
    public IReadOnlyList<SurfaceChunk> Chunks => chunks;
    /// <summary>The level each chunk used in the last <see cref="Select"/>.</summary>
    public int Level(int chunk) => selected[chunk];
    public int LevelCount(int chunk) => levels[chunk];

    public ChunkedSurface(SurfaceChunk[] chunks, ReadOnlySpan<SceneVertex> vertices, uint[] indices)
    {
        this.chunks = chunks;
        var count = chunks.Length;
        min = new float3[count];
        max = new float3[count];
        errors = new float[count * MaxLevels];
        levels = new int[count];
        selected = new int[count];
        neighbours = new int[count * 4];
        patternBase = new int[count];
        patterns = new GridLodPattern?[count];
        var byCell = new Dictionary<(int, int), int>();
        for (var i = 0; i < count; i++)
            byCell[(chunks[i].X, chunks[i].Z)] = i;
        var data = new List<uint>();
        var bases = new Dictionary<(int, int), int>();
        for (var i = 0; i < count; i++)
        {
            var chunk = chunks[i];
            neighbours[i * 4] = byCell.GetValueOrDefault((chunk.X - 1, chunk.Z), -1);
            neighbours[i * 4 + 1] = byCell.GetValueOrDefault((chunk.X + 1, chunk.Z), -1);
            neighbours[i * 4 + 2] = byCell.GetValueOrDefault((chunk.X, chunk.Z - 1), -1);
            neighbours[i * 4 + 3] = byCell.GetValueOrDefault((chunk.X, chunk.Z + 1), -1);
            levels[i] = 1;
            if (!chunk.Grid)
                continue;
            if (chunk.VertexCount != (chunk.Columns + 1) * (chunk.Rows + 1))
                throw new ArgumentException($"Grid chunk {chunk.X},{chunk.Z} needs {(chunk.Columns + 1) * (chunk.Rows + 1)} vertices, not {chunk.VertexCount}.");
            var pattern = patterns[i] = GridLodPattern.For(chunk.Columns, chunk.Rows);
            levels[i] = pattern.Levels;
            if (!bases.TryGetValue((chunk.Columns, chunk.Rows), out var at))
            {
                bases.Add((chunk.Columns, chunk.Rows), at = data.Count);
                data.AddRange(pattern.Indices);
            }
            patternBase[i] = at;
        }
        IndexData = data.Count > 0 ? data.ToArray() : indices;
        Refresh(vertices, 0, vertices.Length);
    }

    /// <summary>Recomputes bounds and level errors of the chunks owning vertices <paramref name="firstVertex"/>..+<paramref name="vertexCount"/>.</summary>
    public void Refresh(ReadOnlySpan<SceneVertex> vertices, int firstVertex, int vertexCount)
    {
        var end = firstVertex + vertexCount;
        for (var c = 0; c < chunks.Length; c++)
        {
            var chunk = chunks[c];
            if (chunk.FirstVertex >= end || chunk.FirstVertex + chunk.VertexCount <= firstVertex)
                continue;
            var own = vertices.Slice(chunk.FirstVertex, chunk.VertexCount);
            float3 low = new(float.PositiveInfinity), high = new(float.NegativeInfinity);
            foreach (var vertex in own)
            {
                low = float3.Min(low, vertex.Position);
                high = float3.Max(high, vertex.Position);
            }
            (min[c], max[c]) = (low, high);
            if (chunk.Grid)
                MeasureLevels(c, own);
        }
        float3 allMin = new(float.PositiveInfinity), allMax = new(float.NegativeInfinity);
        for (var c = 0; c < chunks.Length; c++)
        {
            allMin = float3.Min(allMin, min[c]);
            allMax = float3.Max(allMax, max[c]);
        }
        (Min, Max) = (allMin, allMax);
    }

    /// <summary>Largest distance between each full-detail vertex and the coarse triangle drawn over it, per level (monotonic).</summary>
    private void MeasureLevels(int c, ReadOnlySpan<SceneVertex> own)
    {
        var chunk = chunks[c];
        int columns = chunk.Columns, rows = chunk.Rows, stride = columns + 1;
        errors[c * MaxLevels] = 0;
        for (var level = 1; level < levels[c]; level++)
        {
            var step = 1 << level;
            var error = errors[c * MaxLevels + level - 1];
            for (var z = 0; z <= rows; z++)
            for (var x = 0; x <= columns; x++)
            {
                if (x % step == 0 && z % step == 0)
                    continue;
                var cx = Math.Min(x / step, columns / step - 1) * step;
                var cz = Math.Min(z / step, rows / step - 1) * step;
                float tx = (x - cx) / (float)step, tz = (z - cz) / (float)step;
                var p00 = own[cz * stride + cx].Position;
                var p10 = own[cz * stride + cx + step].Position;
                var p01 = own[(cz + step) * stride + cx].Position;
                var p11 = own[(cz + step) * stride + cx + step].Position;
                // Same split as the drawn cells: (x,z+1)-(x+1,z).
                var coarse = tx + tz <= 1
                    ? p00 + (p10 - p00) * tx + (p01 - p00) * tz
                    : p11 + (p01 - p11) * (1 - tx) + (p10 - p11) * (1 - tz);
                error = Math.Max(error, float3.Distance(own[z * stride + x].Position, coarse));
            }
            errors[c * MaxLevels + level] = error;
        }
    }

    /// <summary>Picks each chunk's level for <paramref name="view"/> and lists the draws for chunks inside <paramref name="frustum"/>
    /// (all chunks when null). <paramref name="pose"/> places the surface's vertices in the world.</summary>
    public void Select(ChunkLodView view, ViewFrustum? frustum, float4x4 pose, List<ChunkDraw> draws)
    {
        draws.Clear();
        var eye = view.Eye;
        if (view.Enabled && pose != float4x4.Identity && float4x4.Invert(pose, out var inverse))
            eye = float3.Transform(eye, inverse);
        for (var c = 0; c < chunks.Length; c++)
        {
            selected[c] = 0;
            if (!view.Enabled || !chunks[c].Grid)
                continue;
            var distance = view.Perspective ? float3.Distance(float3.Clamp(eye, min[c], max[c]), eye) : 1;
            for (var level = levels[c] - 1; level > 0; level--)
                if (errors[c * MaxLevels + level] * view.PixelScale <= view.PixelError * distance)
                {
                    selected[c] = level;
                    break;
                }
        }
        // Seams can only be stitched across one level.
        for (var changed = view.Enabled; changed;)
        {
            changed = false;
            for (var c = 0; c < chunks.Length; c++)
            for (var side = 0; side < 4; side++)
                if (neighbours[c * 4 + side] is var n and >= 0 && selected[c] > selected[n] + 1)
                {
                    selected[c] = selected[n] + 1;
                    changed = true;
                }
        }
        for (var c = 0; c < chunks.Length; c++)
        {
            var chunk = chunks[c];
            if (frustum is { } view3 && !view3.Intersects(min[c], max[c], pose))
                continue;
            if (patterns[c] is not { } pattern)
            {
                if (chunk.IndexCount > 0)
                    draws.Add(new(chunk.FirstIndex, chunk.IndexCount, 0));
                continue;
            }
            var mask = 0;
            for (var side = 0; side < 4; side++)
                if (neighbours[c * 4 + side] is var n and >= 0 && selected[n] > selected[c])
                    mask |= 1 << side;
            var (first, count) = pattern.Range(selected[c], mask);
            draws.Add(new(patternBase[c] + first, count, chunk.FirstVertex));
        }
    }
}

/// <summary>Index lists for one grid size: every level, each with the 16 combinations of coarser neighbours.</summary>
internal sealed class GridLodPattern
{
    private static readonly ConcurrentDictionary<(int Columns, int Rows), GridLodPattern> cache = new();
    private readonly (int First, int Count)[] ranges;
    public int Levels { get; }
    public uint[] Indices { get; }
    public (int First, int Count) Range(int level, int mask) => ranges[level * 16 + mask];
    public static GridLodPattern For(int columns, int rows) => cache.GetOrAdd((columns, rows), key => new(key.Columns, key.Rows));

    private GridLodPattern(int columns, int rows)
    {
        var levels = 1;
        while (levels < ChunkedSurface.MaxLevels && columns % (1 << levels) == 0 && rows % (1 << levels) == 0)
            levels++;
        Levels = levels;
        ranges = new (int, int)[levels * 16];
        var indices = new List<uint>();
        for (var level = 0; level < levels; level++)
        {
            var step = 1 << level;
            for (var mask = 0; mask < 16; mask++)
            {
                // A side can only fold onto a grid twice as coarse if its length allows that grid; such a neighbour cannot exist otherwise.
                var valid = mask;
                if (rows % (step * 2) != 0) valid &= ~3;
                if (columns % (step * 2) != 0) valid &= ~12;
                if (valid != mask)
                {
                    ranges[level * 16 + mask] = ranges[level * 16 + valid];
                    continue;
                }
                var first = indices.Count;
                for (var z = 0; z < rows; z += step)
                for (var x = 0; x < columns; x += step)
                {
                    uint a = Vertex(x, z), b = Vertex(x, z + step), c = Vertex(x + step, z), d = Vertex(x + step, z + step);
                    Add(a, b, c);
                    Add(c, b, d);
                }
                ranges[level * 16 + mask] = (first, indices.Count - first);

                uint Vertex(int x, int z)
                {
                    // Odd border samples of a stitched side collapse onto the previous even one.
                    if ((mask & 1) != 0 && x == 0 || (mask & 2) != 0 && x == columns)
                    {
                        if ((z / step & 1) == 1) z -= step;
                    }
                    else if ((mask & 4) != 0 && z == 0 || (mask & 8) != 0 && z == rows)
                    {
                        if ((x / step & 1) == 1) x -= step;
                    }
                    return (uint)(z * (columns + 1) + x);
                }
            }
        }
        Indices = indices.ToArray();

        void Add(uint a, uint b, uint c)
        {
            // Folding repeats vertices in some triangles; drop those. A corner cell stitched on both sides keeps its triangle:
            // flat from above, it is a vertical sliver that closes the T-junction at the cell's inner corner.
            if (a == b || b == c || a == c) return;
            indices.Add(a); indices.Add(b); indices.Add(c);
        }
    }
}
