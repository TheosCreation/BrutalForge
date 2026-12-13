using System.Runtime.InteropServices;
using Brutal.Numerics;
using BrutalForge.Graphics;
using BrutalForge.Runtime.Assets;
using BrutalForge.Runtime.Scenes;
using static BrutalForge.Graphics.Gpu;
namespace BrutalForge.Runtime.Rendering;

/// <summary>
/// GPU-driven static geometry (<see cref="RenderPipelineAsset.GpuDrivenRendering"/>): every static opaque batch is copied
/// into one vertex and index buffer and split into clusters of up to <see cref="StaticGeometryPool.ClusterTriangles"/>
/// triangles, each with bounds and a normal cone. For every pass (the view, each shadow cascade, views into textures) a
/// compute shader culls the clusters against the pass's frustum, back-facing cones and, for the main view, the previous
/// depth (<see cref="RenderPipelineAsset.OcclusionCulling"/>), and writes one indirect draw command per cluster (zero triangles when culled).
/// Each material then draws all its clusters with a single multi-draw, instead of one draw call per batch.
/// A batch whose entities are hidden, moved, re-materialed or fading drops out of the pool for that frame and draws
/// itself as before.
/// </summary>
public sealed partial class SceneRenderer
{
    internal StaticGeometryPool? staticPool;
    internal bool staticPoolDirty = true;
    /// <summary>The <see cref="RenderPipelineAsset.GpuDrivenRendering"/> value the pool was built for.</summary>
    private bool staticPoolBuiltEnabled;
    // One depth pyramid per view slot, so a Scene view beside the Game view does not rebuild the other's at its size.
    private readonly HiZPyramid?[] hiZPyramids = new HiZPyramid?[ViewSlots];
    /// <summary>The framebuffer the current scene draw's opaque geometry goes to: the G-buffer when deferred, else its target.</summary>
    internal uint geometryFramebuffer;
    private ClusterCuller? clusterCuller;
    private bool clusterCullerUnavailable;
    /// <summary>The pool is drawing this scene draw (supported, enabled and built).</summary>
    /// <summary>
    /// BRUTALFORGE_NO_GPU_DRIVEN=1 draws static geometry batch by batch whatever the pipeline asks (A/B checks); =0 keeps
    /// the GPU-driven path on low-tier devices too. Low-tier GPUs (phones) spend more on the cull and depth-pyramid passes
    /// and the render pass breaks they cause than the batches save: 2.3 ms of a 15.5 ms frame on a Mali-G52 in Red Forest.
    /// </summary>
    private static readonly string? GpuDrivenSwitch = Environment.GetEnvironmentVariable("BRUTALFORGE_NO_GPU_DRIVEN");
    private static bool GpuDrivenDisabled => GpuDrivenSwitch == "1" || (GpuDrivenSwitch != "0" && DeviceClass.Tier == DeviceTier.Low);
    internal bool StaticPoolActive => staticPool is { Groups.Length: > 0 } && Pipeline.GpuDrivenRendering && clusterCuller != null && !GpuDrivenDisabled;
    /// <summary>Clusters the last cull pass kept and tested (for statistics and tests).</summary>
    internal int ClustersTested => staticPool?.Clusters ?? 0;

    internal sealed class StaticGeometryPool : IDisposable
    {
        public const int ClusterTriangles = 64;
        /// <summary>Cluster flags: 1 cone culling allowed, 2 casts no shadow, 4 drawn in shadow maps only.</summary>
        public const uint NoShadow = 2, ShadowOnly = 4;
        /// <summary>Cluster record: bounds min (w = source batch), bounds max (w = cone culling allowed), cone (axis, cutoff), draw (first index, index count, batch, flags).</summary>
        [StructLayout(LayoutKind.Sequential)]
        internal struct Cluster
        {
            public float4 Min, Max, Cone;
            public uint FirstIndex, IndexCount, Batch, Flags;
        }
        public required SceneMeshBuffer Buffer { get; init; }
        public required GpuMesh[] Groups { get; init; }
        /// <summary>
        /// The groups as shadow maps draw them: consecutive groups whose depth does not depend on their material (no alpha
        /// test, same vertex snapping, surface mode and game material inputs) merged into one multi-draw.
        /// </summary>
        public GpuMesh[] ShadowGroups = [];
        /// <summary>First cluster and cluster count of each group.</summary>
        public required (int First, int Count)[] GroupRanges { get; init; }
        public required GpuMesh[] Sources { get; init; }
        public required int Clusters { get; init; }
        public GpuBuffer ClusterBuffer, BatchBuffer, CommandBuffer, VisibilityBuffer;
        public uint[] BatchVisible = [];
        public int BatchVisibleStamp = -1;
        public bool BatchesUploaded;
        public void Dispose()
        {
            foreach (var source in Sources)
                source.PoolBatch = -1;
            foreach (var group in Groups)
                group.Dispose();
            foreach (var group in ShadowGroups)
                group.Dispose();
            Buffer.Dispose();
            DeleteBuffers([ClusterBuffer, BatchBuffer, CommandBuffer, VisibilityBuffer]);
        }
    }

    private void DisposeStaticPool()
    {
        staticPool?.Dispose();
        staticPool = null;
    }

    internal void DisposeGpuDriven()
    {
        DisposeStaticPool();
        clusterCuller?.Dispose();
        clusterCuller = null;
        for (var slot = 0; slot < hiZPyramids.Length; slot++)
        {
            hiZPyramids[slot]?.Dispose();
            hiZPyramids[slot] = null;
        }
    }

    /// <summary>
    /// Draws the static opaque level geometry of a pass: the GPU-driven pool, then every batch or mesh it does not hold.
    /// The main view (<paramref name="mainView"/>) culls the pool with two-pass occlusion culling when enabled.
    /// </summary>
    internal void DrawOpaqueMapMeshes(IRenderWorld world, float alpha, float3 cullEye, float3 billboardEye, float3 billboardForward,
        ViewFrustum frustum, float4x4 viewProjection, int2 size, bool cones, bool mainView, bool shadowPass = false)
    {
        var depthTexture = 0u;
        var occlusion = mainView && StaticPoolActive && Pipeline.OcclusionCulling && !WireframeView
            && (depthTexture = HiZPyramid.BoundDepthTexture(geometryFramebuffer, size)) != 0;
        DrawStaticPool(world, frustum, cullEye, cones, occlusion ? new OcclusionTest(1, null, viewProjection) : null, shadowPass);
        // Shadow maps skip renderers that cast no shadow; views skip shadow-only ones.
        var skipped = shadowPass ? RendererShadowCasting.Off : RendererShadowCasting.ShadowsOnly;
        foreach (var mesh in opaqueDrawOrder)
            if (mesh.CastShadows != skipped && !DrawnByStaticPool(mesh))
                DrawOpaqueMapMesh(mesh, world, alpha, billboardEye, billboardForward, frustum);
        if (!occlusion)
            return;
        // Everything drawn so far is a true occluder: the rest is tested against its depth.
        var hiZPyramid = hiZPyramids[viewSlot] ??= new HiZPyramid();
        hiZPyramid.Build(depthTexture, size);
        DrawStaticPool(world, frustum, cullEye, cones, new OcclusionTest(2, hiZPyramid, viewProjection), shadowPass);
    }

    /// <summary>Rebuilds the pool from the map's static opaque batches (after <see cref="mapMeshes"/> changed).</summary>
    private unsafe void BuildStaticPool()
    {
        staticPoolDirty = false;
        staticPoolBuiltEnabled = Pipeline.GpuDrivenRendering;
        DisposeStaticPool();
        if (selectionMap is not { } scene || !Pipeline.GpuDrivenRendering)
            return;
        clusterCuller ??= clusterCullerUnavailable ? null : ClusterCuller.TryCreate();
        if (clusterCuller == null)
        {
            clusterCullerUnavailable = true;
            return;
        }
        var candidates = opaqueDrawOrder.Where(mesh => mesh is { BatchEntities: not null, Unbatched: null, Billboard: null, MorphDeltas: null, Source: null, VertexOpacity: false }
            && CustomShader(gameMaterials.GetValueOrDefault(mesh.Material, defaultMaterial)) == null).ToArray();
        if (candidates.Length == 0)
            return;
        var surfaces = new Dictionary<string, List<MapSurface>>(StringComparer.Ordinal);
        foreach (var surface in scene.Surfaces)
            if (surface.Chunks == null && surface.Entity is { } entity)
            {
                if (!surfaces.TryGetValue(entity, out var list))
                    surfaces.Add(entity, list = []);
                list.Add(surface);
            }
        var vertices = new List<SceneVertex>();
        var indices = new List<uint>();
        var clusters = new List<StaticGeometryPool.Cluster>();
        var sources = new List<GpuMesh>();
        var groups = new List<GpuMesh>();
        var ranges = new List<(int, int)>();
        // Groups whose shadows can merge end up next to each other, so their clusters form one range.
        foreach (var group in candidates.GroupBy(mesh => (mesh.Material, mesh.Clockwise, mesh.DoubleSided, mesh.BakedLighting))
                     .OrderBy(group => ShadowKey(gameMaterials.GetValueOrDefault(group.Key.Material, defaultMaterial)).GetHashCode()))
        {
            var material = gameMaterials.GetValueOrDefault(group.Key.Material, defaultMaterial);
            // Cone culling needs a front face: single-sided materials only, culling back faces.
            var cones = material.CullMode == 2 && !group.Key.DoubleSided;
            var first = clusters.Count;
            foreach (var mesh in group)
            {
                var triangles = Flatten(mesh.BatchEntities!.SelectMany(entity => surfaces.GetValueOrDefault(entity) ?? [])
                    .Where(s => s.Material.Equals(mesh.Material, StringComparison.OrdinalIgnoreCase) && s.Clockwise == mesh.Clockwise && s.DoubleSided == mesh.DoubleSided));
                // The surfaces must be exactly what the batch draws; otherwise it keeps drawing itself.
                if (triangles.Length != mesh.InputVertexCount || triangles.Length % 3 != 0)
                    continue;
                var batch = (uint)sources.Count;
                sources.Add(mesh);
                var shadowFlags = mesh.CastShadows switch
                {
                    RendererShadowCasting.Off => StaticGeometryPool.NoShadow,
                    RendererShadowCasting.ShadowsOnly => StaticGeometryPool.ShadowOnly,
                    _ => 0u
                };
                AddClusters(triangles, batch, cones, shadowFlags, vertices, indices, clusters);
            }
            if (clusters.Count == first)
                continue;
            var proxy = new GpuMesh(this, [], group.Key.Material)
            {
                Clockwise = group.Key.Clockwise,
                DoubleSided = group.Key.DoubleSided,
                BakedLighting = group.Key.BakedLighting
            };
            groups.Add(proxy);
            ranges.Add((first, clusters.Count - first));
        }
        if (groups.Count == 0)
            return;
        var vertexArray = vertices.ToArray();
        var indexArray = indices.ToArray();
        var clusterArray = clusters.ToArray();
        var sourceArray = sources.ToArray();
        // Cluster analysis writes independent records and reads shared, immutable geometry.
        // Keep buffer creation and uploads on the render thread.
        void Analyze(int index)
        {
            ref var cluster = ref clusterArray[index];
            var clockwise = sourceArray[cluster.Batch].Clockwise;
            var coneRequested = (cluster.Flags & 1u) != 0;
            var first = (int)cluster.FirstIndex;
            var end = first + (int)cluster.IndexCount;
            float3 min = new(float.PositiveInfinity), max = new(float.NegativeInfinity), axis = float3.Zero;
            Span<float3> normals = stackalloc float3[StaticGeometryPool.ClusterTriangles];
            var normalCount = 0;
            for (var i = first; i < end; i += 3)
            {
                var a = vertexArray[indexArray[i]].Position;
                var b = vertexArray[indexArray[i + 1]].Position;
                var c = vertexArray[indexArray[i + 2]].Position;
                min = float3.Min(min, float3.Min(a, float3.Min(b, c)));
                max = float3.Max(max, float3.Max(a, float3.Max(b, c)));
                if (!coneRequested)
                    continue;
                var normal = float3.Cross(b - a, c - a);
                if (clockwise)
                    normal = -normal;
                if (normal.LengthSquared() > 1e-12f)
                {
                    normal = float3.Normalize(normal);
                    normals[normalCount++] = normal;
                    axis += normal;
                }
            }
            // Normal cone (https://github.com/zeux/meshoptimizer, meshopt_computeClusterBounds): the cluster faces away from an
            // eye when dot(center - eye, axis) >= cutoff * |center - eye| + radius, with cutoff the sine of the cone's half angle.
            var coneValid = normalCount > 0 && axis.LengthSquared() > 1e-12f;
            var cutoff = 1f;
            if (coneValid)
            {
                axis = float3.Normalize(axis);
                var minDot = 1f;
                foreach (var normal in normals[..normalCount])
                    minDot = MathF.Min(minDot, float3.Dot(normal, axis));
                coneValid = minDot > .1f;
                cutoff = MathF.Sqrt(MathF.Max(0, 1 - minDot * minDot));
            }
            cluster.Min = new(min, 0);
            cluster.Max = new(max, 0);
            cluster.Cone = new(axis, cutoff);
            if (!coneValid)
                cluster.Flags &= ~1u;
        }
        if (clusterArray.Length >= 256 && Environment.ProcessorCount > 1)
            Parallel.For(0, clusterArray.Length, Analyze);
        else
            for (var i = 0; i < clusterArray.Length; i++)
                Analyze(i);

        var pool = new StaticGeometryPool
        {
            Buffer = new SceneMeshBuffer(vertexArray, indexArray),
            Groups = [.. groups],
            GroupRanges = [.. ranges],
            Sources = sourceArray,
            Clusters = clusters.Count,
            BatchVisible = new uint[sources.Count]
        };
        for (var i = 0; i < pool.Groups.Length; i++)
        {
            var (first, count) = pool.GroupRanges[i];
            var clockwise = pool.Groups[i].Clockwise;
            pool.Groups[i].DrawOverride = () => pool.Buffer.MultiDrawIndirect(pool.CommandBuffer, first, count, clockwise);
        }
        for (var i = 0; i < pool.Sources.Length; i++)
            pool.Sources[i].PoolBatch = i;
        var shadowGroups = new List<GpuMesh>();
        for (var i = 0; i < pool.Groups.Length;)
        {
            var key = ShadowKey(gameMaterials.GetValueOrDefault(pool.Groups[i].Material, defaultMaterial));
            var (first, count) = pool.GroupRanges[i];
            var end = i + 1;
            while (end < pool.Groups.Length && key.Texture == null
                && ShadowKey(gameMaterials.GetValueOrDefault(pool.Groups[end].Material, defaultMaterial)) == key)
                count += pool.GroupRanges[end++].Count;
            var merged = new GpuMesh(this, [], pool.Groups[i].Material) { Clockwise = pool.Groups[i].Clockwise, DoubleSided = pool.Groups[i].DoubleSided };
            var (rangeFirst, rangeCount) = (first, count);
            merged.DrawOverride = () => pool.Buffer.MultiDrawIndirect(pool.CommandBuffer, rangeFirst, rangeCount, false);
            shadowGroups.Add(merged);
            i = end;
        }
        pool.ShadowGroups = [.. shadowGroups];
        pool.ClusterBuffer = GenBuffer();
        pool.BatchBuffer = GenBuffer();
        pool.CommandBuffer = GenBuffer();
        pool.VisibilityBuffer = GenBuffer();
        BindBuffer(ClusterCuller.Storage, pool.ClusterBuffer);
        fixed (StaticGeometryPool.Cluster* data = clusterArray)
            BufferData(ClusterCuller.Storage, clusterArray.Length * sizeof(StaticGeometryPool.Cluster), data, (BufferUsageHint)0x88E4);
        BindBuffer(ClusterCuller.Storage, pool.BatchBuffer);
        BufferData(ClusterCuller.Storage, pool.Sources.Length * sizeof(uint), null, (BufferUsageHint)0x88E8);
        BindBuffer(ClusterCuller.Storage, pool.CommandBuffer);
        BufferData(ClusterCuller.Storage, clusterArray.Length * 20, null, (BufferUsageHint)0x88EA);
        // Nothing was visible "last frame": the first frame's second occlusion pass draws everything in view.
        BindBuffer(ClusterCuller.Storage, pool.VisibilityBuffer);
        fixed (uint* zeros = new uint[clusterArray.Length])
            BufferData(ClusterCuller.Storage, clusterArray.Length * sizeof(uint), zeros, (BufferUsageHint)0x88EA);
        BindBuffer(ClusterCuller.Storage, default);
        staticPool = pool;
    }

    /// <summary>
    /// What a material changes in a depth-only shadow draw: its alpha test (texture, cutoff, UV transform; null when it has
    /// none, so the fragment stage discards nothing), vertex snapping, wind sway, surface mode and the game's material inputs.
    /// </summary>
    private static (object? Texture, float VertexResolution, float WindSway, int SurfaceMode, MaterialExtensions Extensions) ShadowKey(GameMaterial material)
        => (material.AlphaCutoff >= 0 && material.Diffuse != null ? (material.Diffuse, material.AlphaCutoff, material.TextureST, material.TextureResolution, material.AffineSharpness) : null,
            material.VertexResolution, material.WindSway, material.ObjectCubemap ? 4 : material.Shader.Contains("Parallax", StringComparison.Ordinal) ? 1 : 0, material.Extensions);

    /// <summary>Welds <paramref name="triangles"/> into the pool and cuts them into clusters, in triangle order.</summary>
    private static void AddClusters(SceneVertex[] triangles, uint batch, bool cones, uint flags, List<SceneVertex> vertices, List<uint> indices,
        List<StaticGeometryPool.Cluster> clusters)
    {
        var weld = new Dictionary<SceneVertex, uint>();
        var triangleCount = triangles.Length / 3;
        for (var start = 0; start < triangleCount; start += StaticGeometryPool.ClusterTriangles)
        {
            var end = Math.Min(triangleCount, start + StaticGeometryPool.ClusterTriangles);
            var firstIndex = (uint)indices.Count;
            for (var i = start * 3; i < end * 3; i++)
            {
                var vertex = triangles[i];
                if (!weld.TryGetValue(vertex, out var index))
                {
                    index = (uint)vertices.Count;
                    vertices.Add(vertex);
                    weld.Add(vertex, index);
                }
                indices.Add(index);
            }
            clusters.Add(new()
            {
                FirstIndex = firstIndex,
                IndexCount = (uint)(indices.Count - firstIndex),
                Batch = batch,
                Flags = (cones ? 1u : 0u) | flags
            });
        }
    }

    /// <summary>
    /// Uploads which pooled batches draw from the pool in this scene draw (unchanged ones); changed batches draw themselves.
    /// </summary>
    private unsafe void UpdateStaticPoolBatches(StaticGeometryPool pool, IRenderWorld world)
    {
        UpdateChangedEntities(world);
        if (pool.BatchVisibleStamp == changedEntitiesVersion && pool.BatchesUploaded)
            return;
        pool.BatchVisibleStamp = changedEntitiesVersion;
        var changed = false;
        for (var i = 0; i < pool.Sources.Length; i++)
        {
            // A batch split for editing (Unbatch) is drawn by its per-entity meshes; drawing the pool's copy too would
            // leave a stale pose in view and in the shadow map.
            var visible = pool.Sources[i].Unbatched == null && BatchUnchanged(pool.Sources[i], world) ? 1u : 0u;
            changed |= pool.BatchVisible[i] != visible;
            pool.BatchVisible[i] = visible;
        }
        if (!changed && pool.BatchesUploaded)
            return;
        pool.BatchesUploaded = true;
        BindBuffer(ClusterCuller.Storage, pool.BatchBuffer);
        fixed (uint* data = pool.BatchVisible)
            BufferSubData(ClusterCuller.Storage, 0, pool.BatchVisible.Length * sizeof(uint), data);
        BindBuffer(ClusterCuller.Storage, default);
    }

    /// <summary>Whether <paramref name="mesh"/> is drawn by the pool in this scene draw.</summary>
    internal bool DrawnByStaticPool(GpuMesh mesh) => mesh.PoolBatch >= 0 && staticPool is { } pool && StaticPoolActive
        && pool.BatchVisible[mesh.PoolBatch] != 0 && mesh.Unbatched == null;

    /// <summary>
    /// Culls the pool's clusters for one pass and draws each material group with one indirect multi-draw.
    /// <paramref name="cones"/>: back-facing clusters may be skipped (false for passes that draw both faces, such as
    /// shadow maps). Leaves the world program in use.
    /// </summary>
    /// <summary>Skips static clusters whose triangles all face away (off to check that culling hides nothing visible).</summary>
    internal bool ConeCulling = true;

    internal void DrawStaticPool(IRenderWorld world, ViewFrustum frustum, float3 eye, bool cones, OcclusionTest? occlusion = null, bool shadowPass = false)
    {
        if (!StaticPoolActive || staticPool is not { } pool)
            return;
        UpdateStaticPoolBatches(pool, world);
        Span<float4> planes = stackalloc float4[6];
        if (FrustumCulling)
            frustum.CopyPlanes(planes);
        else
            planes.Fill(new(0, 0, 0, 1));
        clusterCuller!.Cull(pool, planes, eye, cones && ConeCulling && !mirroredView, occlusion, shadowPass);
        worldProgram.Use();
        Matrix("uModel", float4x4.Identity);
        foreach (var group in shadowPass ? pool.ShadowGroups : pool.Groups)
            DrawSceneMesh(group, textures.GetValueOrDefault(group.Material));
    }
}
