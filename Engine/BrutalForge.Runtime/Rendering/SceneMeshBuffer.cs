using System.Runtime.InteropServices;
using Brutal.Numerics;
using BrutalForge.Graphics;
using static BrutalForge.Graphics.Gpu;
namespace BrutalForge.Runtime.Rendering;

/// <summary>Scene Mesh Buffer.</summary>
/// <remarks>Full reference: <seealso href="https://deviousdevs.co.nz/brutalforge/docs/api/BrutalForge.Runtime.Rendering.SceneMeshBuffer.html">Open in Script Reference</seealso>.</remarks>
public class SceneMeshBuffer : IDisposable
{
    public SceneMeshBuffer(SceneVertex[] vertices, bool reorderTriangles = true)
    {

        var indexed = IndexedMesh.Build(vertices, reorderTriangles);
        InputVertexCount = vertices.Length;
        VertexCount = indexed.Vertices.Length;
        count = indexed.Indices.Length;
        vao = GenVertexArray().Bind();
        buffer = GenBuffer().Bind(BufferTarget.Vertex);
        BufferData<SceneVertex>(BufferTarget.Vertex, indexed.Vertices, BufferUsageHint.StaticDraw);
        indexBuffer = GenBuffer().Bind(BufferTarget.Index);
        BufferData<int>(BufferTarget.Index, indexed.Indices, BufferUsageHint.StaticDraw);
        BindAttributes();
    }

    /// <summary>
    /// Uploads a chunked surface as authored (no welding or reordering, so editors can replace vertex ranges in place).
    /// Call <see cref="SelectChunks"/> before each view; <see cref="Draw"/> then issues one draw per visible chunk.
    /// </summary>
    public SceneMeshBuffer(SceneVertex[] vertices, uint[] indices, SurfaceChunk[] chunks)
    {
        Chunked = new ChunkedSurface(chunks, vertices, indices);
        InputVertexCount = VertexCount = vertices.Length;
        count = Chunked.IndexData.Length;
        vao = GenVertexArray().Bind();
        buffer = GenBuffer().Bind(BufferTarget.Vertex);
        BufferData<SceneVertex>(BufferTarget.Vertex, vertices, BufferUsageHint.StaticDraw);
        indexBuffer = GenBuffer().Bind(BufferTarget.Index);
        BufferData<uint>(BufferTarget.Index, Chunked.IndexData, BufferUsageHint.StaticDraw);
        BindAttributes();
        Chunked.Select(ChunkLodView.FullDetail, null, float4x4.Identity, chunkDraws);
    }

    private void BindAttributes()
    {
        var stride = Marshal.SizeOf<SceneVertex>();
        VertexAttribute(new(0, 3, PixelType.Float, AttributeScaling.Float, stride, 0));
        VertexAttribute(new(1, 3, PixelType.Float, AttributeScaling.Float, stride, 12));
        VertexAttribute(new(2, 2, PixelType.Float, AttributeScaling.Float, stride, 24));
        VertexAttribute(new(3, 3, PixelType.Float, AttributeScaling.Float, stride, 32));
        VertexAttribute(new(4, 2, PixelType.Float, AttributeScaling.Float, stride, 44));
        for (uint i = 0; i < 5; i++)
            EnableVertexAttribArray(i);
        // Location 12: SceneVertex.Transparency. Vertex arrays that leave it disabled read 0 (opaque).
        VertexAttribute(new(12, 1, PixelType.Float, AttributeScaling.Float, stride, 52));
        EnableVertexAttribArray(12);
        // Location 13: SceneVertex.Occlusion (baked AO). Disabled arrays read 0 (unoccluded).
        VertexAttribute(new(13, 1, PixelType.Float, AttributeScaling.Float, stride, 56));
        EnableVertexAttribArray(13);
    }

    /// <summary>Chunk culling and level-of-detail state, for buffers built from a chunked surface.</summary>
    public ChunkedSurface? Chunked { get; }
    private readonly List<ChunkDraw> chunkDraws = [];
    /// <summary>Draw calls the next <see cref="Draw"/> issues.</summary>
    public int PendingDraws => Chunked == null ? 1 : chunkDraws.Count;

    /// <summary>Chooses the chunks and detail levels the next <see cref="Draw"/> uses.</summary>
    public void SelectChunks(ChunkLodView view, ViewFrustum? frustum, float4x4 pose) => Chunked?.Select(view, frustum, pose, chunkDraws);

    /// <summary>
    /// Re-uploads indices <paramref name="first"/>..+<paramref name="length"/> of a chunked buffer whose chunks are not grids,
    /// after the caller rewrote them (and their chunks' index counts) in the surface arrays this buffer was built from.
    /// </summary>
    public unsafe void UpdateChunkIndices(int first, int length)
    {
        if (Chunked == null)
            throw new InvalidOperationException("Only chunked buffers update indices in place.");
        var data = Chunked.IndexData;
        first = Math.Clamp(first, 0, data.Length);
        length = Math.Clamp(length, 0, data.Length - first);
        if (length == 0)
            return;
        PoseRevision++;
        vao.Bind();
        indexBuffer.Bind(BufferTarget.Index);
        fixed (uint* indices = &data[first])
            BufferSubData(BufferTarget.Index, (nint)(first * sizeof(uint)), (nint)(length * sizeof(uint)), indices);
    }

    /// <summary>Replaces vertices <paramref name="first"/>..+<paramref name="length"/> of a chunked buffer from the full
    /// <paramref name="vertices"/> array, and refreshes the bounds and detail errors of the chunks they belong to.</summary>
    public unsafe void UpdateChunkVertices(SceneVertex[] vertices, int first, int length)
    {
        if (Chunked == null)
            throw new InvalidOperationException("Only chunked buffers update vertices in place.");
        if (vertices.Length != VertexCount)
            throw new InvalidOperationException("Chunked mesh topology changed.");
        first = Math.Clamp(first, 0, VertexCount);
        length = Math.Clamp(length, 0, VertexCount - first);
        if (length == 0)
            return;
        PoseRevision++;
        buffer.Bind(BufferTarget.Vertex);
        fixed (SceneVertex* data = &vertices[first])
            BufferSubData(BufferTarget.Vertex, (nint)(first * sizeof(SceneVertex)), (nint)(length * sizeof(SceneVertex)), data);
        Chunked.Refresh(vertices, first, length);
    }
    protected GpuVertexArray vao;
    protected GpuBuffer buffer;
    internal GpuBuffer VertexBuffer => buffer;
    internal long PoseRevision
    {
        get; private set;
    }
    protected GpuBuffer indexBuffer;
    protected int count;
    public bool Clockwise;
    private bool animated;
    public int VertexCount
    {
        get;
    }
    public int InputVertexCount
    {
        get;
    }

    public void UpdatePose(SceneVertex[] vertices)
    {
        if (Chunked != null)
            throw new InvalidOperationException("Chunked buffers update through UpdateChunkVertices.");
        PoseRevision++;
        if (vertices.Length != count)
            throw new InvalidOperationException("Mesh pose topology changed.");
        vao.Bind();
        if (outlineSource == OutlineNormalSource.Static)
        {
            // Posed vertices are uploaded in input order; normals built from the rest buffer no longer line up with them.
            DisableVertexAttribArray(OutlineNormalLocation);
            DeleteBuffers([outlineNormals]);
            outlineNormals = default;
            outlineSource = OutlineNormalSource.None;
        }
        if (!animated)
        {
            // Preserve each authored vertex identity: coincident rest vertices may have different skin weights.
            indexBuffer.Bind(BufferTarget.Index);
            BufferData(BufferTarget.Index, Sequence(vertices.Length), BufferUsageHint.StaticDraw);
            animated = true;
        }
        buffer.Bind(BufferTarget.Vertex);
        BufferData<SceneVertex>(BufferTarget.Vertex, vertices, BufferUsageHint.StreamDraw);
    }

    /// <summary>Selects the <see cref="SceneMeshBuffer(SceneVertex[], InputOrder)"/> constructor.</summary>
    internal enum InputOrder { Posed }

    /// <summary>
    /// A buffer laid out as <see cref="UpdatePose"/> leaves one: <paramref name="vertices"/> uploaded in input order and drawn
    /// with sequential indices. For outputs a compute pass rewrites (pose caches): no welding, reordering or second upload.
    /// </summary>
    internal SceneMeshBuffer(SceneVertex[] vertices, InputOrder layout)
    {
        InputVertexCount = VertexCount = count = vertices.Length;
        vao = GenVertexArray().Bind();
        buffer = GenBuffer().Bind(BufferTarget.Vertex);
        BufferData<SceneVertex>(BufferTarget.Vertex, vertices, BufferUsageHint.StreamDraw);
        indexBuffer = GenBuffer().Bind(BufferTarget.Index);
        BufferData(BufferTarget.Index, Sequence(vertices.Length), BufferUsageHint.StaticDraw);
        BindAttributes();
        animated = true;
        PoseRevision = 1;
    }

    // Indices 0, 1, 2, ... shared by every posed buffer. Renderers on other threads may grow it; either array is valid.
    private static int[] sequence = [];
    private const int SharedSequenceLimit = 1 << 18;
    private static ReadOnlySpan<int> Sequence(int length)
    {
        var shared = Volatile.Read(ref sequence);
        if (shared.Length >= length)
            return shared.AsSpan(0, length);
        // Very large posed meshes (terrain sculpting) get their own array rather than pinning megabytes for the session.
        var grown = new int[length > SharedSequenceLimit ? length : Math.Min(SharedSequenceLimit, Math.Max(length, shared.Length * 2))];
        for (var i = 0; i < grown.Length; i++)
            grown[i] = i;
        if (length <= SharedSequenceLimit)
            Volatile.Write(ref sequence, grown);
        return grown.AsSpan(0, length);
    }

    /// <summary>True after <see cref="UpdatePose"/>: the buffer holds input vertices in order, so ranges can be replaced.</summary>
    public bool PosedInInputOrder => animated;

    /// <summary>Replaces input vertices <paramref name="offset"/>.. in place after a full <see cref="UpdatePose"/>,
    /// uploading only that slice (e.g. the part of a terrain under a sculpt brush).</summary>
    public unsafe void UpdatePoseRange(ReadOnlySpan<SceneVertex> vertices, int offset)
    {
        if (!animated)
            throw new InvalidOperationException("Call UpdatePose before updating a vertex range.");
        if (offset < 0 || offset + vertices.Length > count)
            throw new ArgumentOutOfRangeException(nameof(offset), "Vertex range is outside the mesh.");
        if (vertices.IsEmpty)
            return;
        PoseRevision++;
        var stride = sizeof(SceneVertex);
        buffer.Bind(BufferTarget.Vertex);
        fixed (SceneVertex* data = vertices)
            BufferSubData(BufferTarget.Vertex, (nint)(offset * stride), (nint)(vertices.Length * stride), data);
    }

    /// <summary>Vertex attribute holding averaged normals for outline extrusion (unused by the world shader).</summary>
    public const uint OutlineNormalLocation = 14;
    private enum OutlineNormalSource { None, Static, Uploaded, External }
    private OutlineNormalSource outlineSource;
    private GpuBuffer outlineNormals;
    private int[]? outlineGroups;
    private int outlineGroupCount;
    private float3[] outlineScratch = [];

    /// <summary>
    /// Binds normals averaged over coincident vertices at <see cref="OutlineNormalLocation"/>, built on first use from the
    /// uploaded vertices. Hard edges split vertices, so extruding along their own normals opens gaps at corners; the
    /// averaged normals keep an extruded outline hull closed. False for chunked or posed buffers (see
    /// <see cref="UploadOutlineNormals"/> and <see cref="UseOutlineNormals"/> for those).
    /// </summary>
    public unsafe bool BindOutlineNormals()
    {
        if (Chunked != null || animated || VertexCount == 0)
            return false;
        if (outlineSource == OutlineNormalSource.Static)
            return true;
        var vertices = new SceneVertex[VertexCount];
        buffer.Bind(BufferTarget.Vertex);
        fixed (SceneVertex* data = vertices)
            GetBufferSubData(BufferTarget.Vertex, 0, vertices.Length * sizeof(SceneVertex), data);
        var normals = AveragedNormals(vertices);
        vao.Bind();
        if (outlineNormals.Id == 0)
            outlineNormals = GenBuffer();
        outlineNormals.Bind(BufferTarget.Vertex);
        BufferData<float3>(BufferTarget.Vertex, normals, BufferUsageHint.StaticDraw);
        VertexAttribute(new(OutlineNormalLocation, 3, PixelType.Float, AttributeScaling.Float, sizeof(float3), 0));
        EnableVertexAttribArray(OutlineNormalLocation);
        outlineSource = OutlineNormalSource.Static;
        return true;
    }

    /// <summary>
    /// For a posed buffer (after <see cref="UpdatePose"/>), averages <paramref name="posed"/>'s normals over vertices that
    /// share a position and binds them at <see cref="OutlineNormalLocation"/>. Which vertices coincide is found once.
    /// </summary>
    public unsafe bool UploadOutlineNormals(ReadOnlySpan<SceneVertex> posed)
    {
        if (!animated || posed.Length != count || posed.IsEmpty)
            return false;
        if (outlineGroups == null || outlineGroups.Length != posed.Length)
        {
            var positions = new float3[posed.Length];
            for (var i = 0; i < posed.Length; i++)
                positions[i] = posed[i].Position;
            outlineGroups = CoincidentGroups(positions, out outlineGroupCount);
        }
        if (outlineScratch.Length != posed.Length)
            outlineScratch = new float3[posed.Length];
        var normals = outlineScratch;
        for (var i = 0; i < posed.Length; i++)
            normals[i] = posed[i].Normal;
        AverageByGroup(outlineGroups, outlineGroupCount, normals, normals);
        vao.Bind();
        if (outlineNormals.Id == 0)
            outlineNormals = GenBuffer();
        outlineNormals.Bind(BufferTarget.Vertex);
        BufferData<float3>(BufferTarget.Vertex, normals, BufferUsageHint.StreamDraw);
        VertexAttribute(new(OutlineNormalLocation, 3, PixelType.Float, AttributeScaling.Float, sizeof(float3), 0));
        EnableVertexAttribArray(OutlineNormalLocation);
        outlineSource = OutlineNormalSource.Uploaded;
        return true;
    }

    /// <summary>Reads outline normals from another buffer (e.g. GPU-skinned averaged normals), at <paramref name="offset"/>
    /// bytes into each <paramref name="stride"/>-byte vertex.</summary>
    public void UseOutlineNormals(GpuBuffer source, int stride, int offset)
    {
        vao.Bind();
        source.Bind(BufferTarget.Vertex);
        VertexAttribute(new(OutlineNormalLocation, 3, PixelType.Float, AttributeScaling.Float, stride, offset));
        EnableVertexAttribArray(OutlineNormalLocation);
        outlineSource = OutlineNormalSource.External;
    }

    private bool? outlineShell;

    /// <summary>
    /// Whether this mesh is inside out (its faces mostly point towards its centre: rooms, sky boxes, meshes imported with
    /// mirrored winding). Seen from outside, its near side would count as facing away and its outline hull would cover it,
    /// so outlines use its normals reversed. Found once, from <paramref name="posed"/> (input order, three vertices per triangle) when given, else
    /// from the uploaded vertices and indices; unknown (false) for posed buffers until vertices or
    /// <see cref="SetOutlineShell"/> are supplied.
    /// </summary>
    public unsafe bool IsOutlineShell(ReadOnlySpan<SceneVertex> posed = default)
    {
        if (outlineShell is { } known)
            return known;
        if (Chunked != null || VertexCount == 0)
            return (outlineShell = false).Value;
        if (!posed.IsEmpty)
        {
            var (positions, normals) = Split(posed);
            return (outlineShell = IsShell(positions, normals, null)).Value;
        }
        if (animated)
            return false;
        var vertices = new SceneVertex[VertexCount];
        buffer.Bind(BufferTarget.Vertex);
        fixed (SceneVertex* data = vertices)
            GetBufferSubData(BufferTarget.Vertex, 0, vertices.Length * sizeof(SceneVertex), data);
        var indices = new int[count];
        vao.Bind();
        indexBuffer.Bind(BufferTarget.Index);
        fixed (int* data = indices)
            GetBufferSubData(BufferTarget.Index, 0, indices.Length * sizeof(int), data);
        var (p, n) = Split(vertices);
        return (outlineShell = IsShell(p, n, indices)).Value;
    }

    /// <summary>Records <see cref="IsOutlineShell"/> worked out elsewhere (e.g. from a skinned part's rest vertices).</summary>
    public void SetOutlineShell(bool shell) => outlineShell = shell;

    private static (float3[] Positions, float3[] Normals) Split(ReadOnlySpan<SceneVertex> vertices)
    {
        var positions = new float3[vertices.Length];
        var normals = new float3[vertices.Length];
        for (var i = 0; i < vertices.Length; i++)
        {
            positions[i] = vertices[i].Position;
            normals[i] = vertices[i].Normal;
        }
        return (positions, normals);
    }

    /// <summary>
    /// True when more than 60% of the surface area (by triangle) has normals pointing towards the centre of the bounds.
    /// Closed solids point almost all outward, and open tubes about half; rooms and inside-out meshes point inward.
    /// <paramref name="indices"/> null: consecutive vertex triples.
    /// </summary>
    public static bool IsShell(ReadOnlySpan<float3> positions, ReadOnlySpan<float3> normals, ReadOnlySpan<int> indices)
    {
        var triangleCount = (indices.IsEmpty ? positions.Length : indices.Length) / 3;
        if (triangleCount < 4)
            return false;
        float3 min = new(float.PositiveInfinity), max = new(float.NegativeInfinity);
        foreach (var position in positions)
        {
            min = float3.Min(min, position);
            max = float3.Max(max, position);
        }
        var center = (min + max) * .5f;
        double inward = 0, total = 0;
        for (var t = 0; t < triangleCount; t++)
        {
            int a = indices.IsEmpty ? t * 3 : indices[t * 3], b = indices.IsEmpty ? t * 3 + 1 : indices[t * 3 + 1], c = indices.IsEmpty ? t * 3 + 2 : indices[t * 3 + 2];
            if ((uint)a >= positions.Length || (uint)b >= positions.Length || (uint)c >= positions.Length)
                continue;
            var area = float3.Cross(positions[b] - positions[a], positions[c] - positions[a]).Length();
            var normal = normals[a] + normals[b] + normals[c];
            var offset = (positions[a] + positions[b] + positions[c]) / 3 - center;
            if (area <= 0 || normal.LengthSquared() < 1e-12f || offset.LengthSquared() < 1e-12f)
                continue;
            total += area;
            if (float3.Dot(normal, offset) < 0)
                inward += area;
        }
        return total > 0 && inward > total * .6;
    }

    /// <summary>Each vertex's normal averaged with every vertex at the same position (to 0.1 mm).</summary>
    public static float3[] AveragedNormals(ReadOnlySpan<SceneVertex> vertices)
    {
        var positions = new float3[vertices.Length];
        var result = new float3[vertices.Length];
        for (var i = 0; i < vertices.Length; i++)
        {
            positions[i] = vertices[i].Position;
            result[i] = vertices[i].Normal;
        }
        var groups = CoincidentGroups(positions, out var groupCount);
        AverageByGroup(groups, groupCount, result, result);
        return result;
    }

    /// <summary>A group index per vertex; vertices at the same position (to 0.1 mm) share one.</summary>
    public static int[] CoincidentGroups(ReadOnlySpan<float3> positions, out int groupCount)
    {
        static (int, int, int) Key(float3 p) => ((int)MathF.Round(p.X * 1e4f), (int)MathF.Round(p.Y * 1e4f), (int)MathF.Round(p.Z * 1e4f));
        var indices = new Dictionary<(int, int, int), int>(positions.Length);
        var groups = new int[positions.Length];
        for (var i = 0; i < positions.Length; i++)
        {
            var key = Key(positions[i]);
            if (!indices.TryGetValue(key, out var group))
                indices.Add(key, group = indices.Count);
            groups[i] = group;
        }
        groupCount = indices.Count;
        return groups;
    }

    /// <summary>Writes to <paramref name="result"/> each vertex's normal averaged over its group (may alias <paramref name="normals"/>).
    /// Vertices whose group sums to nothing keep their own normal.</summary>
    public static void AverageByGroup(ReadOnlySpan<int> groups, int groupCount, ReadOnlySpan<float3> normals, Span<float3> result)
    {
        var sums = System.Buffers.ArrayPool<float3>.Shared.Rent(groupCount);
        try
        {
            sums.AsSpan(0, groupCount).Clear();
            for (var i = 0; i < groups.Length; i++)
                if (normals[i].LengthSquared() > 1e-12f)
                    sums[groups[i]] += float3.Normalize(normals[i]);
            for (var i = 0; i < groups.Length; i++)
            {
                var sum = sums[groups[i]];
                result[i] = sum.LengthSquared() > 1e-8f ? float3.Normalize(sum) : normals[i];
            }
        }
        finally
        {
            System.Buffers.ArrayPool<float3>.Shared.Return(sums);
        }
    }

    public void Dispose()
    {
        if (outlineNormals.Id != 0)
            DeleteBuffers([outlineNormals]);
        DeleteBuffers([buffer, indexBuffer]);
        DeleteVertexArrays([vao]);
    }
    /// <summary>An indexed buffer uploaded as given (no welding or reordering), drawn by <see cref="MultiDrawIndirect"/>.</summary>
    internal SceneMeshBuffer(SceneVertex[] vertices, uint[] indices)
    {
        InputVertexCount = VertexCount = vertices.Length;
        count = indices.Length;
        vao = GenVertexArray().Bind();
        buffer = GenBuffer().Bind(BufferTarget.Vertex);
        BufferData<SceneVertex>(BufferTarget.Vertex, vertices, BufferUsageHint.StaticDraw);
        indexBuffer = GenBuffer().Bind(BufferTarget.Index);
        BufferData<uint>(BufferTarget.Index, indices, BufferUsageHint.StaticDraw);
        BindAttributes();
    }

    /// <summary>
    /// Draws <paramref name="drawCount"/> indexed commands (DrawElementsIndirectCommand, 20 bytes each) starting at command
    /// <paramref name="firstCommand"/> of <paramref name="commands"/>, which a compute pass filled; culled commands have a
    /// zero count.
    /// </summary>
    internal unsafe void MultiDrawIndirect(GpuBuffer commands, int firstCommand, int drawCount, bool clockwise)
    {
        FrontFace(clockwise ? FrontFaceMode.Clockwise : FrontFaceMode.CounterClockwise);
        vao.Bind();
        BindBuffer(BufferTarget.DrawIndirect, commands);
        SceneRenderer.BeforeWorldDraw();
        MultiDrawIndexedIndirect(Topology.Triangles, IndexType.UInt, firstCommand * 20, drawCount, 20);
        BindBuffer(BufferTarget.DrawIndirect, default);
    }

    /// <summary>
    /// Device diagnostics (see SceneRenderer.Diagnostics): when set, the next draw calls it once with its bound vertex
    /// array, first index byte offset, index count and base vertex, before drawing.
    /// </summary>
    internal static Action<int, int, int>? DiagnosticDrawCapture;

    public virtual void Draw()
    {
        FrontFace(Clockwise ? FrontFaceMode.Clockwise : FrontFaceMode.CounterClockwise);
        vao.Bind();
        if (Chunked == null)
        {
            CaptureDiagnosticDraw(0, count, 0);
            SceneRenderer.BeforeWorldDraw();
            Gpu.DrawIndexed(Topology.Triangles, IndexType.UInt, count, 1, 0, 0, 0);
            return;
        }
        SceneRenderer.BeforeWorldDraw();
        foreach (var draw in chunkDraws)
        {
            CaptureDiagnosticDraw(draw.FirstIndex * sizeof(uint), draw.IndexCount, draw.BaseVertex);
            Gpu.DrawIndexed(Topology.Triangles, IndexType.UInt, draw.IndexCount, 1, draw.FirstIndex * sizeof(uint), draw.BaseVertex, 0);
        }
    }

    private static void CaptureDiagnosticDraw(int firstIndexBytes, int indexCount, int baseVertex)
    {
        if (DiagnosticDrawCapture is not { } capture || indexCount < 3)
            return;
        DiagnosticDrawCapture = null;
        capture(firstIndexBytes, indexCount, baseVertex);
    }
}
