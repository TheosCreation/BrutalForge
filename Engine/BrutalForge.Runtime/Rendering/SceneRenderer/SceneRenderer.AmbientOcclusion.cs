using System.Diagnostics;
using System.Runtime.CompilerServices;
using Brutal.GlfwApi;
using Brutal.OpenGlApi;
using Brutal.TextureApi;
using BrutalForge.Runtime.Diagnostics;
using BrutalForge.Runtime.Documents;
using BrutalForge.Runtime.Logging;
using BrutalForge.Runtime.Scenes;
using static Brutal.OpenGlApi.OpenGl;
using BrutalForge.Runtime.Text;
using System.IO.Compression;
using System.Runtime.InteropServices;
using Brutal.Numerics;
using BrutalForge.Runtime.Assets;
using BrutalForge.Runtime.Physics;
using BrutalForge.Runtime.Rendering;

namespace BrutalForge.Runtime.Rendering;

/// <summary>
/// Baked vertex ambient occlusion for Retro materials, like WalkingSim's primitive AO but on imported meshes as they are
/// (no triangles are added, keeping the low-poly look and draw cost): each vertex casts a hemisphere of short rays (the
/// material's Reach) against the level's opaque geometry, and the fraction that hits nearby surfaces becomes
/// <see cref="SceneVertex.Occlusion"/>. Strength, contrast, brightness steps and tint are applied in the world shader, so
/// editing them needs no re-bake.
/// </summary>
/// <remarks>
/// Occlusion lives on vertices, so on a large triangle it would spread from an occluded corner across the whole
/// triangle as a dark wedge; it fades out instead on triangles much longer than the reach (see <see cref="SizeFade"/>). Bakes run
/// on a background task with half the cores at below-normal priority, cancel when superseded, and are cached by the level
/// geometry and AO reach, in memory and under <c>.cache/ambient-occlusion</c>, so material edits and reloads of unchanged
/// geometry reuse them.
/// </remarks>
public sealed partial class SceneRenderer
{
    internal const int OcclusionCacheVersion = 4;
    internal static readonly float3[] OcclusionSamples = HemisphereSamples(16);
    internal long LastOcclusionBakeMilliseconds { get; set; }
    internal int LastOcclusionBakeVertices { get; set; }
    /// <summary>Vertices with baked occlusion for the loaded map's AO surfaces (indices unchanged).</summary>
    internal Dictionary<MapSurface, BakedSurface> bakedSurfaces = new(ReferenceEqualityComparer.Instance);
    internal sealed record BakedSurface(SceneVertex[] Vertices, uint[] Indices);
    internal sealed record OcclusionBakeResult(ulong Signature, MapSurface[] Surfaces, BakedSurface?[] Baked, int Vertices, long Milliseconds);
    internal (ulong Signature, BakedSurface?[] Baked)? lastOcclusionBake;
    internal Task<OcclusionBakeResult?>? occlusionBake;
    internal CancellationTokenSource? occlusionCancel;
    internal SceneGeometry? occlusionBakeScene;
    internal AssetMounts? occlusionBakeAssets;
    /// <summary>True while the loaded map's ambient occlusion is still baking in the background.</summary>
    internal bool AmbientOcclusionPending => occlusionBake != null;
    /// <summary>Bake ambient occlusion and every reflection probe at once instead of in the background (pixel-exact tests).</summary>
    internal static bool SynchronousBakes { get; set; }
    /// <summary>Ambient occlusion and reflection probes; off for one-off renders such as Content browser thumbnails.</summary>
    internal bool EnvironmentBakes { get; set; } = true;

    /// <summary>
    /// Bakes the map's occlusion, or reuses a bake of identical geometry at once. A new request cancels the previous one.
    /// Until <see cref="ApplyFinishedAmbientOcclusion"/> picks the result up, meshes draw with what was baked before.
    /// </summary>
    /// <param name="keepCurrent">Editor updates: keep the current occlusion and wait for edits to settle before baking.</param>
    internal void StartAmbientOcclusionBake(SceneGeometry? scene, AssetMounts? assets, bool keepCurrent = false)
    {
        occlusionCancel?.Cancel();
        occlusionCancel = null;
        occlusionBake = null;
        if (!keepCurrent)
            bakedSurfaces = new(ReferenceEqualityComparer.Instance);
        occlusionBakeScene = scene;
        occlusionBakeAssets = assets;
        if (scene == null || !EnvironmentBakes)
            return;
        var surfaces = scene.Surfaces.ToArray();
        var materials = new Dictionary<string, GameMaterial>(scene.Materials, StringComparer.OrdinalIgnoreCase);
        if (!surfaces.Any(surface => Participates(surface, materials) && OcclusionTarget(surface, materials) != null))
        {
            bakedSurfaces = new(ReferenceEqualityComparer.Instance);
            return;
        }
        var settle = keepCurrent && !SynchronousBakes;
        ulong? signature = settle ? null : OcclusionSignature(surfaces, materials);
        var last = lastOcclusionBake;
        if (last is { } previous && previous.Signature == signature)
        {
            // Same geometry and reach (for example after a material colour edit): reuse it without baking.
            bakedSurfaces = new(ReferenceEqualityComparer.Instance);
            for (var i = 0; i < surfaces.Length; i++)
                if (previous.Baked[i] is { } baked)
                    bakedSurfaces[surfaces[i]] = baked;
            return;
        }
        var cancel = new CancellationTokenSource();
        occlusionCancel = cancel;
        var token = cancel.Token;
        OcclusionBakeResult? Bake()
        {
            token.ThrowIfCancellationRequested();
            var watch = System.Diagnostics.Stopwatch.StartNew();
            var key = signature ?? OcclusionSignature(surfaces, materials, token);
            if (last is { } previous && previous.Signature == key)
                return new(key, surfaces, previous.Baked, previous.Baked.Sum(b => b?.Vertices.Length ?? 0), watch.ElapsedMilliseconds);
            var path = OcclusionCachePath(key);
            if (path != null && ReadOcclusionCache(path, surfaces) is { } cached)
                return new(key, surfaces, cached, cached.Sum(b => b?.Vertices.Length ?? 0), watch.ElapsedMilliseconds);
            var baked = BakeAmbientOcclusion(surfaces, materials, token, out var vertices);
            if (baked == null)
                return null;
            token.ThrowIfCancellationRequested();
            if (path != null)
                try { WriteOcclusionCache(path, baked); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            return new(key, surfaces, baked, vertices, watch.ElapsedMilliseconds);
        }
        occlusionBake = SynchronousBakes ? Task.FromResult(Bake()) : Task.Run(async () =>
        {
            if (settle)
                await Task.Delay(400, token).ConfigureAwait(false);
            return Bake();
        }, token);
    }

    /// <summary>Once the background bake finishes, rebuilds the map's meshes with it. Call between frames.</summary>
    internal void ApplyFinishedAmbientOcclusion()
    {
        if (occlusionBake is not { IsCompleted: true } task)
            return;
        occlusionBake = null;
        occlusionCancel = null;
        if (task.IsCanceled)
            return;
        if (task.IsFaulted)
        {
            BrutalForge.Runtime.Logging.DebugConsole.Renderer.Warning($"Ambient occlusion bake failed: {task.Exception?.InnerException?.Message}");
            return;
        }
        if (task.Result is not { } result || !ReferenceEquals(selectionMap, occlusionBakeScene) || occlusionBakeScene is not { } scene)
            return;
        lastOcclusionBake = (result.Signature, result.Baked);
        bakedSurfaces = new(ReferenceEqualityComparer.Instance);
        for (var i = 0; i < result.Surfaces.Length; i++)
            if (result.Baked[i] is { } baked)
                bakedSurfaces[result.Surfaces[i]] = baked;
        LastOcclusionBakeVertices = result.Vertices;
        LastOcclusionBakeMilliseconds = result.Milliseconds;
        var next = BuildMapMeshes(scene, occlusionBakeAssets);
        foreach (var mesh in mapMeshes)
            mesh.Dispose();
        mapMeshes.Clear();
        mapMeshes.AddRange(next);
        opaqueDrawOrderDirty = true;
        SourceVertexCount = mapMeshes.Sum(m => m.InputVertexCount);
        UploadedVertexCount = mapMeshes.Sum(m => m.VertexCount);
    }

    internal void CancelAmbientOcclusionBake()
    {
        occlusionCancel?.Cancel();
        occlusionCancel = null;
        occlusionBake = null;
    }

    /// <summary>The surfaces' triangle-list vertices, with baked occlusion where there is one.</summary>
    internal SceneVertex[] Flatten(IEnumerable<MapSurface> surfaces)
    {
        var list = surfaces as IReadOnlyCollection<MapSurface> ?? surfaces.ToArray();
        var vertices = new SceneVertex[list.Sum(s => bakedSurfaces.GetValueOrDefault(s)?.Indices.Length ?? s.Indices.Length)];
        var index = 0;
        foreach (var surface in list)
        {
            if (bakedSurfaces.GetValueOrDefault(surface) is { } baked)
                foreach (var i in baked.Indices)
                    vertices[index++] = baked.Vertices[i];
            else
                foreach (var i in surface.Indices)
                    vertices[index++] = surface.Vertices[i];
        }
        return vertices;
    }

    /// <summary>Surfaces that can take baked occlusion: plain opaque triangle lists (not chunked, billboards, morphing
    /// rifts or blended overlays, which build their meshes another way).</summary>
    internal static bool Participates(MapSurface surface, IReadOnlyDictionary<string, GameMaterial> materials)
        => surface.Chunks == null && surface.Billboard == null && surface.RiftMorph == null && !surface.VertexOpacity && surface.Indices.Length >= 3
            && materials.GetValueOrDefault(surface.Material)?.Transparent != true;

    internal static VertexOcclusionSettings? OcclusionTarget(MapSurface surface, IReadOnlyDictionary<string, GameMaterial> materials)
        => materials.GetValueOrDefault(surface.Material) is { } material && OcclusionEnabled(material) ? material.Occlusion : null;

    internal static bool Occludes(MapSurface surface, IReadOnlyDictionary<string, GameMaterial> materials)
        => surface.Billboard == null && !surface.VertexOpacity && materials.GetValueOrDefault(surface.Material)?.Transparent != true;

    /// <summary>Identifies what a bake depends on: every occluding surface's vertices and indices, and each AO surface's reach.</summary>
    internal static ulong OcclusionSignature(MapSurface[] surfaces, IReadOnlyDictionary<string, GameMaterial> materials, CancellationToken token = default)
    {
        var hash = 14695981039346656037UL ^ OcclusionCacheVersion;
        void Add(ulong value) => hash = (hash ^ value) * 1099511628211UL;
        foreach (var surface in surfaces)
        {
            token.ThrowIfCancellationRequested();
            var flags = (Participates(surface, materials) ? 1UL : 0) | (Occludes(surface, materials) ? 2UL : 0);
            Add(flags);
            if (flags == 0)
                continue;
            if (OcclusionTarget(surface, materials) is { } settings)
                Add(BitConverter.SingleToUInt32Bits(settings.Radius));
            foreach (var value in MemoryMarshal.Cast<SceneVertex, uint>(surface.Vertices.AsSpan()))
                Add(value);
            Add((ulong)surface.Vertices.Length);
            foreach (var value in surface.Indices)
                Add(value);
            Add((ulong)surface.Indices.Length);
        }
        return hash;
    }

    /// <summary>Test hook: the occlusion a bake gives each vertex of these surfaces (null for surfaces without AO).</summary>
    internal static float[]?[] BakeVertexOcclusion(MapSurface[] surfaces, IReadOnlyDictionary<string, GameMaterial> materials)
        => BakeAmbientOcclusion(surfaces, materials, CancellationToken.None, out _)!.Select(b => b?.Vertices.Select(v => v.Occlusion).ToArray()).ToArray();

    /// <summary>Bakes the vertices of every AO surface against all occluding surfaces; null when cancelled.</summary>
    internal static BakedSurface?[]? BakeAmbientOcclusion(MapSurface[] surfaces, IReadOnlyDictionary<string, GameMaterial> materials,
        CancellationToken token, out int vertexCount)
    {
        vertexCount = 0;
        var result = new BakedSurface?[surfaces.Length];
        var triangles = new List<CollisionTriangle>();
        foreach (var surface in surfaces)
        {
            token.ThrowIfCancellationRequested();
            if (!Occludes(surface, materials))
                continue;
            for (var i = 0; i + 2 < surface.Indices.Length; i += 3)
                triangles.Add(new(surface.Vertices[surface.Indices[i]].Position, surface.Vertices[surface.Indices[i + 1]].Position, surface.Vertices[surface.Indices[i + 2]].Position));
        }
        if (triangles.Count == 0)
            return result;
        var occluders = new TriangleBvh(triangles);
        // Unindexed (flat-shaded) meshes repeat each corner per triangle; cast once per position, normal and reach.
        var unique = new Dictionary<(float3 Position, float3 Normal, float Radius), int>();
        var work = new List<(float3 Position, float3 Normal, float Radius)>();
        var assignments = new int[surfaces.Length][];
        var fades = new float[surfaces.Length][];
        for (var s = 0; s < surfaces.Length; s++)
        {
            token.ThrowIfCancellationRequested();
            if (!Participates(surfaces[s], materials) || OcclusionTarget(surfaces[s], materials) is not { } settings)
                continue;
            var vertices = surfaces[s].Vertices;
            var indices = surfaces[s].Indices;
            var fade = fades[s] = new float[vertices.Length];
            // Keep the longest incident edge per vertex. Vertices with no visible AO need no rays.
            for (var i = 0; i + 2 < indices.Length; i += 3)
            {
                var (a, b, c) = (indices[i], indices[i + 1], indices[i + 2]);
                var (pa, pb, pc) = (vertices[a].Position, vertices[b].Position, vertices[c].Position);
                var longest = Math.Max(float3.DistanceSquared(pa, pb), Math.Max(float3.DistanceSquared(pb, pc), float3.DistanceSquared(pc, pa)));
                fade[a] = Math.Max(fade[a], longest);
                fade[b] = Math.Max(fade[b], longest);
                fade[c] = Math.Max(fade[c], longest);
            }
            var slots = assignments[s] = new int[vertices.Length];
            for (var v = 0; v < vertices.Length; v++)
            {
                fade[v] = SizeFade(MathF.Sqrt(fade[v]), settings.Radius);
                if (fade[v] == 0)
                {
                    slots[v] = -1;
                    continue;
                }
                var key = (vertices[v].Position, vertices[v].Normal, settings.Radius);
                if (!unique.TryGetValue(key, out var slot))
                {
                    unique.Add(key, slot = work.Count);
                    work.Add(key);
                }
                slots[v] = slot;
            }
        }
        var values = new float[work.Count];
        var options = new ParallelOptions
        {
            CancellationToken = token,
            MaxDegreeOfParallelism = SynchronousBakes ? -1 : Math.Max(1, Environment.ProcessorCount / 2)
        };
        try
        {
            if (SynchronousBakes)
                Parallel.For(0, work.Count, options, i => values[i] = VertexOcclusion(occluders, work[i].Position, work[i].Normal, work[i].Radius));
            else
                // Below-normal priority keeps the editor's or game's frame rate while the bake runs.
                Parallel.For(0, work.Count, options, () =>
                {
                    var previous = Thread.CurrentThread.Priority;
                    Thread.CurrentThread.Priority = ThreadPriority.BelowNormal;
                    return previous;
                }, (i, _, previous) =>
                {
                    values[i] = VertexOcclusion(occluders, work[i].Position, work[i].Normal, work[i].Radius);
                    return previous;
                }, previous => Thread.CurrentThread.Priority = previous);
        }
        catch (OperationCanceledException) { return null; }
        for (var s = 0; s < surfaces.Length; s++)
        {
            token.ThrowIfCancellationRequested();
            if (assignments[s] is not { } slots)
                continue;
            var surface = surfaces[s];
            var fade = fades[s];
            var vertices = new SceneVertex[slots.Length];
            for (var v = 0; v < vertices.Length; v++)
                vertices[v] = surface.Vertices[v] with { Occlusion = slots[v] < 0 ? 0 : values[slots[v]] * fade[v] };
            result[s] = new(vertices, surfaces[s].Indices);
            vertexCount += vertices.Length;
        }
        return result;
    }

    /// <summary>How much of a vertex's occlusion to keep given the longest edge of its triangles: all of it up to 16x the
    /// reach (detailed geometry, where it reads as contact shading), none from 48x (large faces, where interpolation
    /// would smear it into a wedge across the face).</summary>
    internal static float SizeFade(float span, float radius) => Math.Clamp((48 * radius - span) / (32 * radius), 0, 1);

    /// <summary>Weighted fraction of short hemisphere rays from the vertex that hit geometry within <paramref name="radius"/>.</summary>
    internal static float VertexOcclusion(TriangleBvh occluders, float3 position, float3 vertexNormal, float radius)
    {
        if (vertexNormal.LengthSquared() < 1e-8f)
            return 0;
        var normal = float3.Normalize(vertexNormal);
        var helper = MathF.Abs(normal.Y) < .99f ? float3.UnitY : float3.UnitX;
        var tangent = float3.Normalize(float3.Cross(helper, normal));
        var bitangent = float3.Cross(normal, tangent);
        // Lifted off the surface so the vertex's own triangles do not count.
        var origin = position + normal * Math.Min(.01f, radius * .1f);
        var occlusion = 0f;
        foreach (var sample in OcclusionSamples)
        {
            var direction = tangent * sample.X + bitangent * sample.Y + normal * sample.Z;
            var distance = radius;
            if (occluders.CastConcurrent(origin, direction, ref distance))
            {
                var weight = 1 - Math.Clamp(distance / radius, 0, 1);
                occlusion += weight * weight;
            }
        }
        return occlusion / OcclusionSamples.Length;
    }

    internal static string? OcclusionCachePath(ulong signature)
    {
        try
        {
            var project = ProjectRoot();
            return project == null ? null : Path.Combine(EnginePaths.CacheDirectory(project), "ambient-occlusion", $"{signature:X16}.bfvao");
        }
        catch (Exception e) when (e is IOException or ArgumentException) { return null; }
    }

    internal static BakedSurface?[]? ReadOcclusionCache(string path, MapSurface[] surfaces)
    {
        if (!File.Exists(path))
            return null;
        try
        {
            File.SetLastWriteTimeUtc(path, DateTime.UtcNow);
            using var reader = new BinaryReader(new GZipStream(File.OpenRead(path), CompressionMode.Decompress));
            if (reader.ReadInt32() != 0x4F415642 || reader.ReadInt32() != OcclusionCacheVersion || reader.ReadInt32() != surfaces.Length
                || reader.ReadInt32() != Marshal.SizeOf<SceneVertex>())
                return null;
            var result = new BakedSurface?[surfaces.Length];
            for (var entries = reader.ReadInt32(); entries > 0; entries--)
            {
                var index = reader.ReadInt32();
                var vertices = new SceneVertex[reader.ReadInt32()];
                reader.BaseStream.ReadExactly(MemoryMarshal.AsBytes(vertices.AsSpan()));
                var indices = new uint[reader.ReadInt32()];
                reader.BaseStream.ReadExactly(MemoryMarshal.AsBytes(indices.AsSpan()));
                if (index < 0 || index >= result.Length || indices.Any(i => i >= vertices.Length))
                    return null;
                result[index] = new(vertices, indices);
            }
            return result;
        }
        catch (Exception e) when (e is IOException or InvalidDataException or OverflowException or OutOfMemoryException) { return null; }
    }

    internal static void WriteOcclusionCache(string path, BakedSurface?[] baked)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var writer = new BinaryWriter(new GZipStream(File.Create(temporary), CompressionLevel.Fastest)))
            {
                writer.Write(0x4F415642);
                writer.Write(OcclusionCacheVersion);
                writer.Write(baked.Length);
                writer.Write(Marshal.SizeOf<SceneVertex>());
                writer.Write(baked.Count(b => b != null));
                for (var i = 0; i < baked.Length; i++)
                {
                    if (baked[i] is not { } surface)
                        continue;
                    writer.Write(i);
                    writer.Write(surface.Vertices.Length);
                    writer.Write(MemoryMarshal.AsBytes(surface.Vertices.AsSpan()));
                    writer.Write(surface.Indices.Length);
                    writer.Write(MemoryMarshal.AsBytes(surface.Indices.AsSpan()));
                }
            }
            File.Move(temporary, path, true);
            // Keep the few most recent geometry versions (undo, switching levels); older bakes are rebuilt on demand.
            foreach (var old in new DirectoryInfo(Path.GetDirectoryName(path)!).GetFiles("*.bfvao").OrderByDescending(f => f.LastWriteTimeUtc).Skip(6))
                old.Delete();
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }



    /// <summary>Fibonacci points over the hemisphere around +Z, denser towards the normal (cosine weighted).</summary>
    internal static float3[] HemisphereSamples(int count)
    {
        var samples = new float3[count];
        var golden = MathF.PI * (3 - MathF.Sqrt(5));
        for (var i = 0; i < count; i++)
        {
            var r = MathF.Sqrt((i + .5f) / count);
            var angle = i * golden;
            samples[i] = new(r * MathF.Cos(angle), r * MathF.Sin(angle), MathF.Sqrt(Math.Max(0, 1 - r * r)));
        }
        return samples;
    }
}
