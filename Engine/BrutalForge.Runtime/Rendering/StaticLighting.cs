using Brutal.Numerics;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using BrutalForge.Runtime.Assets;
using BrutalForge.Runtime.Documents;
using BrutalForge.Runtime.Physics;
using BrutalForge.Runtime.Scenes;

namespace BrutalForge.Runtime.Rendering;

/// <summary>
/// The level lighting bake: lightmaps for static level geometry, holding the light of every Mixed and Baked
/// <see cref="Light"/> (the sun included) with their shadows, traced against the level's own static geometry.
/// </summary>
/// <remarks>
/// <para>
/// Baked surfaces read the lightmap instead of evaluating those lights and sampling the sun's shadow maps per pixel: the
/// costly part of lighting on mobile GPUs. Moving objects (and surfaces the bake does not cover) keep real-time lighting
/// from Mixed and Realtime lights, sun shadows included, so they still match the baked level around them.
/// </para>
/// <para>
/// The bake (<see cref="Bake"/>) splits each static surface into charts of nearly coplanar triangles (one per chunk for
/// terrain), packs them into one atlas at <c>texelsPerUnit</c> (lowered until the atlas fits 2048 x 2048), and traces each
/// texel. Lighting uses the renderer's formulas (sun scale, light falloff, spot cones, Lambert diffuse) so baked and
/// real-time surfaces match. <see cref="Save"/> writes it beside the level (<c>level.bvl</c>), which the loader applies
/// (<see cref="TryLoad"/>) surface by surface, keyed by each surface's geometry: an edited surface falls back to real-time
/// lighting until the level is baked again.
/// </para>
/// </remarks>
public static class StaticLighting
{
    /// <summary>Lightmap texels per world unit when the atlas has room for them.</summary>
    public const float DefaultTexelsPerUnit = 4;
    private const int MaxAtlas = 2048, Padding = 2, MaxChartTexels = 512, KeyBytes = 16;
    /// <summary>The renderer's grey ambient for levels without a SceneLighting component (<see cref="SceneRenderer.Ambient"/>).</summary>
    private const float DefaultAmbient = .45f;
    private static ReadOnlySpan<byte> Magic => "BVL2"u8;

    private readonly record struct BakeLight(LightKind Kind, float3 Position, float3 Direction, float3 Color, float Range, float OuterCos, float InnerCos);

    /// <summary>The bake's per-surface results, kept on the scene until it is saved.</summary>
    internal sealed record BakeData(int Width, int Height, byte[] Pixels, byte[] LightsHash, List<SurfaceRecord> Surfaces);

    /// <summary>
    /// One baked surface: its geometry key; for split surfaces the source vertex of each new vertex and the new indices
    /// (null when the surface keeps its vertices); and each vertex's lightmap coordinate.
    /// </summary>
    internal sealed record SurfaceRecord(byte[] Key, int[]? Sources, uint[]? Indices, float2[] LightUV);

    /// <summary>Bakes the scene's Mixed and Baked lights into lightmaps for its static surfaces, and applies them.</summary>
    public static void Bake(SceneGeometry map, float texelsPerUnit = DefaultTexelsPerUnit)
    {
        if (map.Surfaces.Any(surface => surface.BakedLight))
            throw new InvalidOperationException("Bake a level loaded without its lighting bake (SceneGeometryLoader.LoadLightingBake = false).");
        var lights = Lights(map);
        var ambient = Ambient(map);
        var surfaces = new List<int>();
        var staticEntities = new Dictionary<string, bool>(StringComparer.Ordinal);
        var entities = map.GameData?.Descendants("entity").Where(e => e.Property("id") != null)
            .GroupBy(e => (string)e.Property("id")!).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal) ?? [];
        bool Static(MapSurface surface)
        {
            if (surface.Entity is not { } id)
                return true;
            if (!staticEntities.TryGetValue(id, out var result))
                staticEntities[id] = result = entities.TryGetValue(id, out var entity) && SceneRenderer.StaticEntity(entity);
            return result;
        }
        var occluders = new List<CollisionTriangle>();
        for (var i = 0; i < map.Surfaces.Count; i++)
        {
            var surface = map.Surfaces[i];
            if (surface.Billboard != null || surface.Morph != null || surface.Indices.Length < 3 || !Static(surface))
                continue;
            var material = map.Materials.GetValueOrDefault(surface.Material);
            var cutout = material is { Diffuse: not null, AlphaCutoff: > 0 } || material?.Transparent == true;
            if (surface.CastShadows != RendererShadowCasting.Off && !cutout && !surface.VertexOpacity)
                for (var t = 0; t + 2 < surface.Indices.Length; t += 3)
                    occluders.Add(new(surface.Vertices[surface.Indices[t]].Position, surface.Vertices[surface.Indices[t + 1]].Position, surface.Vertices[surface.Indices[t + 2]].Position));
            if (surface.CastShadows != RendererShadowCasting.ShadowsOnly && material?.Unlit != true && material?.ObjectCubemap != true)
                surfaces.Add(i);
        }
        var rays = occluders.Count > 0 ? new TriangleBvh(occluders) : null;

        // Charts at the wanted density; lowered until the atlas fits.
        var density = Math.Max(.05f, texelsPerUnit);
        List<Chart> charts;
        int width, height;
        while (true)
        {
            charts = [];
            foreach (var index in surfaces)
                charts.AddRange(BuildCharts(index, map.Surfaces[index], density));
            if (Pack(charts, out width, out height) || density < .05f)
                break;
            density *= .8f;
        }
        var pixels = new byte[width * height * 4];
        Parallel.ForEach(charts, chart => BakeChart(chart, map.Surfaces[chart.Surface], lights, ambient, rays, pixels, width));

        // Lightmap coordinates for each baked surface's (split) vertices.
        var records = new List<SurfaceRecord>();
        foreach (var group in charts.GroupBy(c => c.Surface))
        {
            var surface = map.Surfaces[group.Key];
            var key = SurfaceKey(surface);
            var chunked = surface.Chunks != null;
            var sources = new List<int>();
            var uvs = new List<float2>();
            uint[]? indices = chunked ? null : new uint[surface.Indices.Length];
            float2[] vertexUV = chunked ? new float2[surface.Vertices.Length] : [];
            Array.Fill(vertexUV, new float2(-1));
            var split = new Dictionary<(uint Vertex, int Chart), uint>();
            foreach (var chart in group)
            {
                float2 Uv(float3 position)
                {
                    var p = chart.Project(position);
                    return new((chart.X + Padding + .5f + (p.X - chart.Min.X) * chart.Density) / width,
                        (chart.Y + Padding + .5f + (p.Y - chart.Min.Y) * chart.Density) / height);
                }
                if (chunked)
                {
                    for (var v = chart.FirstVertex; v < chart.FirstVertex + chart.VertexCount; v++)
                        vertexUV[v] = Uv(surface.Vertices[v].Position);
                    continue;
                }
                foreach (var triangle in chart.Triangles)
                    for (var corner = 0; corner < 3; corner++)
                    {
                        var vertex = surface.Indices[triangle * 3 + corner];
                        if (!split.TryGetValue((vertex, chart.Id), out var next))
                        {
                            split[(vertex, chart.Id)] = next = (uint)sources.Count;
                            sources.Add((int)vertex);
                            uvs.Add(Uv(surface.Vertices[vertex].Position));
                        }
                        indices![triangle * 3 + corner] = next;
                    }
            }
            if (chunked)
                records.Add(new(key, null, null, vertexUV));
            else
            {
                // Degenerate triangles left out of every chart keep a vertex of their own, outside the lightmap.
                for (var t = 0; t + 2 < surface.Indices.Length; t += 3)
                {
                    if (group.Any(c => c.Contains(t / 3)))
                        continue;
                    for (var corner = 0; corner < 3; corner++)
                    {
                        indices![t + corner] = (uint)sources.Count;
                        sources.Add((int)surface.Indices[t + corner]);
                        uvs.Add(new(-1));
                    }
                }
                records.Add(new(key, sources.ToArray(), indices, uvs.ToArray()));
            }
        }
        var data = new BakeData(width, height, pixels, LightsHash(lights, ambient), records);
        map.LightingBake = data;
        Apply(map, data);
    }

    /// <summary>Writes the scene's last <see cref="Bake"/> to <paramref name="path"/> (a level's <c>.bvl</c> file).</summary>
    public static void Save(SceneGeometry map, string path)
    {
        if (map.LightingBake is not { } data)
            throw new InvalidOperationException("Bake lighting before saving it.");
        using (var file = File.Create(path + ".pending"))
        {
            file.Write(Magic);
            using var compressed = new DeflateStream(file, CompressionLevel.Optimal);
            using var w = new BinaryWriter(compressed);
            w.Write(data.LightsHash);
            w.Write(data.Width);
            w.Write(data.Height);
            w.Write(data.Pixels);
            w.Write(data.Surfaces.Count);
            foreach (var surface in data.Surfaces)
            {
                w.Write(surface.Key);
                w.Write(surface.Sources != null);
                w.Write(surface.LightUV.Length);
                foreach (var uv in surface.LightUV)
                {
                    w.Write(uv.X);
                    w.Write(uv.Y);
                }
                if (surface.Sources == null)
                    continue;
                foreach (var source in surface.Sources)
                    w.Write(source);
                w.Write(surface.Indices!.Length);
                foreach (var index in surface.Indices)
                    w.Write(index);
            }
        }
        File.Move(path + ".pending", path, true);
    }

    /// <summary>
    /// Applies the bake at <paramref name="path"/> to the surfaces it still matches; false when there is none (or none of it
    /// matches). Surfaces edited since the bake, and lights changed since, add a warning to the scene.
    /// </summary>
    public static bool TryLoad(SceneGeometry map, string path)
    {
        // BRUTALFORGE_NO_LIGHTING_BAKE=1 lights everything in real time, to compare against the bake.
        if (!File.Exists(path) || Environment.GetEnvironmentVariable("BRUTALFORGE_NO_LIGHTING_BAKE") == "1")
            return false;
        BakeData data;
        try
        {
            using var file = File.OpenRead(path);
            Span<byte> magic = stackalloc byte[4];
            file.ReadExactly(magic);
            if (!magic.SequenceEqual(Magic))
            {
                map.Warnings.Add("The lighting bake is from an older engine version; bake the level's lighting again.");
                return false;
            }
            using var compressed = new DeflateStream(file, CompressionMode.Decompress);
            using var r = new BinaryReader(compressed);
            var lightsHash = r.ReadBytes(32);
            var width = r.ReadInt32();
            var height = r.ReadInt32();
            if (width is < 1 or > MaxAtlas || height is < 1 or > MaxAtlas)
                throw new InvalidDataException("Invalid lightmap size.");
            var pixels = r.ReadBytes(width * height * 4);
            var count = r.ReadInt32();
            var surfaces = new List<SurfaceRecord>(count);
            for (var s = 0; s < count; s++)
            {
                var key = r.ReadBytes(KeyBytes);
                var split = r.ReadBoolean();
                var uvs = new float2[r.ReadInt32()];
                for (var i = 0; i < uvs.Length; i++)
                    uvs[i] = new(r.ReadSingle(), r.ReadSingle());
                int[]? sources = null;
                uint[]? indices = null;
                if (split)
                {
                    sources = new int[uvs.Length];
                    for (var i = 0; i < sources.Length; i++)
                        sources[i] = r.ReadInt32();
                    indices = new uint[r.ReadInt32()];
                    for (var i = 0; i < indices.Length; i++)
                        indices[i] = r.ReadUInt32();
                }
                surfaces.Add(new(key, sources, indices, uvs));
            }
            data = new(width, height, pixels, lightsHash, surfaces);
        }
        catch (Exception error) when (error is IOException or InvalidDataException or EndOfStreamException)
        {
            map.Warnings.Add($"The lighting bake could not be read ({error.Message}); bake the level's lighting again.");
            return false;
        }
        var applied = Apply(map, data);
        if (applied < data.Surfaces.Count)
            map.Warnings.Add($"{data.Surfaces.Count - applied} surfaces changed since the lighting bake and are lit in real time; bake the level's lighting again.");
        if (applied > 0 && !LightsHash(Lights(map), Ambient(map)).AsSpan().SequenceEqual(data.LightsHash))
            map.Warnings.Add("Lights changed since the lighting bake; bake the level's lighting again.");
        return applied > 0;
    }

    /// <summary>Gives the surfaces the bake still matches their lightmap coordinates; returns how many it matched.</summary>
    private static int Apply(SceneGeometry map, BakeData data)
    {
        var byKey = new Dictionary<string, Queue<SurfaceRecord>>(StringComparer.Ordinal);
        foreach (var record in data.Surfaces)
        {
            var key = Convert.ToHexString(record.Key);
            if (!byKey.TryGetValue(key, out var queue))
                byKey[key] = queue = new();
            queue.Enqueue(record);
        }
        var applied = 0;
        for (var i = 0; i < map.Surfaces.Count; i++)
        {
            var surface = map.Surfaces[i];
            if (surface.Billboard != null || surface.Indices.Length < 3
                || !byKey.TryGetValue(Convert.ToHexString(SurfaceKey(surface)), out var queue) || !queue.TryDequeue(out var record))
                continue;
            if (record.Sources == null)
            {
                if (record.LightUV.Length != surface.Vertices.Length)
                    continue;
                var vertices = new SceneVertex[surface.Vertices.Length];
                for (var v = 0; v < vertices.Length; v++)
                    vertices[v] = surface.Vertices[v] with { LightUV = record.LightUV[v] };
                map.Surfaces[i] = surface with { Vertices = vertices, BakedLight = true };
            }
            else
            {
                if (record.Indices!.Length != surface.Indices.Length || record.Sources.Any(s => (uint)s >= (uint)surface.Vertices.Length))
                    continue;
                var vertices = new SceneVertex[record.Sources.Length];
                for (var v = 0; v < vertices.Length; v++)
                    vertices[v] = surface.Vertices[record.Sources[v]] with { LightUV = record.LightUV[v] };
                float3[]? morph = surface.Morph == null ? null : record.Sources.Select(s => s < surface.Morph.Length ? surface.Morph[s] : float3.Zero).ToArray();
                map.Surfaces[i] = surface with { Vertices = vertices, Indices = record.Indices, Morph = morph, BakedLight = true };
            }
            applied++;
        }
        if (applied > 0)
        {
            map.BakedLighting = true;
            map.Lightmaps = new LightmapAtlas(data.Width, data.Height, data.Pixels);
        }
        return applied;
    }

    /// <summary>A surface's identity for the bake: its material, entity, vertex positions and normals, and indices.</summary>
    private static byte[] SurfaceKey(MapSurface surface)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hash.AppendData(Encoding.UTF8.GetBytes(surface.Material.ToLowerInvariant() + "\n" + surface.Entity + "\n"));
        Span<float> values = stackalloc float[6];
        foreach (var vertex in surface.Vertices)
        {
            values[0] = vertex.Position.X; values[1] = vertex.Position.Y; values[2] = vertex.Position.Z;
            values[3] = vertex.Normal.X; values[4] = vertex.Normal.Y; values[5] = vertex.Normal.Z;
            hash.AppendData(System.Runtime.InteropServices.MemoryMarshal.AsBytes(values));
        }
        hash.AppendData(System.Runtime.InteropServices.MemoryMarshal.AsBytes(surface.Indices.AsSpan()));
        return hash.GetHashAndReset()[..KeyBytes];
    }

    /// <summary>The scene's lights the bake includes, in render space, as the renderer evaluates them.</summary>
    /// <summary>
    /// Whether the bake includes this light component: authored active and enabled, not carried by the player's camera.
    /// Lights switched on only at runtime are not in the lightmaps, so they stay real-time whatever their mode.
    /// </summary>
    internal static bool AuthoredInBake(AssetNode entity, AssetNode component)
        => (bool?)component.Property("enabled") != false
            && !entity.AncestorsAndSelf("entity").Any(e => (bool?)e.Property("active") == false || (bool?)e.Property("activeInHierarchy") == false)
            && SceneRenderer.PlayerCameraFor(entity) == null;

    private static List<BakeLight> Lights(SceneGeometry map)
    {
        var lights = new List<BakeLight>();
        var sun = false;
        foreach (var entity in map.GameData?.Descendants("entity") ?? [])
        {
            if (entity.AncestorsAndSelf("entity").Any(e => (bool?)e.Property("active") == false || (bool?)e.Property("activeInHierarchy") == false))
                continue;
            // Lights carried by the player's camera move with it.
            if (SceneRenderer.PlayerCameraFor(entity) != null)
                continue;
            foreach (var component in entity.Children("component"))
            {
                if ((string?)component.Property("type") != "Engine.Light" || (bool?)component.Property("enabled") == false)
                    continue;
                var light = ComponentDocument.Load<Light>(component);
                if (!light.BakedIntoStatic || light.Intensity <= 0)
                    continue;
                var transform = SceneRenderer.AuthoredRenderWorld(entity);
                var colour = new float3(light.Color.R, light.Color.G, light.Color.B) * light.Intensity;
                if (light.Kind == LightKind.Directional)
                {
                    // Only the first directional light is the renderer's sun.
                    var towards = float3.TransformNormal(float3.UnitZ, transform);
                    if (sun || towards.LengthSquared() < 1e-10f)
                        continue;
                    sun = true;
                    lights.Add(new(LightKind.Directional, default, float3.Normalize(towards), colour * SceneRenderer.SunScale, 0, 0, 0));
                    continue;
                }
                if (light.Range <= 0)
                    continue;
                var shine = -float3.TransformNormal(float3.UnitZ, transform);
                shine = shine.LengthSquared() > 1e-10f ? float3.Normalize(shine) : -float3.UnitY;
                var half = Math.Clamp(light.SpotAngle, 1, 179) * MathF.PI / 360;
                var spot = light.Kind == LightKind.Spot;
                lights.Add(new(light.Kind, transform.Translation, shine, colour, light.Range, spot ? MathF.Cos(half) : -2, spot ? MathF.Cos(half * .75f) : 1));
            }
        }
        return lights;
    }

    private static float3 Ambient(SceneGeometry map)
    {
        if (map.GameData is { } root && SceneLighting.Find(root) is { } component)
        {
            var colour = SceneLighting.ReadSettings(component).AmbientColor;
            return float3.Max(new(colour.R, colour.G, colour.B), float3.Zero);
        }
        return new(DefaultAmbient);
    }

    private static byte[] LightsHash(List<BakeLight> lights, float3 ambient)
    {
        var text = new StringBuilder();
        text.Append(System.Globalization.CultureInfo.InvariantCulture, $"{ambient}");
        foreach (var light in lights)
            text.Append(System.Globalization.CultureInfo.InvariantCulture, $"|{light}");
        return SHA256.HashData(Encoding.UTF8.GetBytes(text.ToString()));
    }

    /// <summary>A packed rectangle of lightmap texels, projected from one plane.</summary>
    private sealed class Chart
    {
        public int Id, Surface, FirstVertex, VertexCount;
        public float3 Normal, U, V;
        public float2 Min, Max;
        public float Density;
        public int Width, Height, X, Y;
        public List<int> Triangles = [];
        private HashSet<int>? set;
        public float2 Project(float3 p) => new(float3.Dot(p, U), float3.Dot(p, V));
        public bool Contains(int triangle) => (set ??= [.. Triangles]).Contains(triangle);
        public void Size(float density)
        {
            var extent = Max - Min;
            Density = Math.Min(density, (MaxChartTexels - 1) / Math.Max(1e-4f, Math.Max(extent.X, extent.Y)));
            Width = (int)MathF.Ceiling(extent.X * Density) + 1 + 2 * Padding;
            Height = (int)MathF.Ceiling(extent.Y * Density) + 1 + 2 * Padding;
        }
    }

    private static int nextChart;

    private static List<Chart> BuildCharts(int surfaceIndex, MapSurface surface, float density)
    {
        var charts = new List<Chart>();
        var vertices = surface.Vertices;
        var indices = surface.Indices;
        if (surface.Chunks is { } chunks)
        {
            // Terrain: each chunk is a heightfield seen from above. Others (cliffs, overhangs) stay real-time.
            foreach (var chunk in chunks)
            {
                var upward = true;
                for (var t = chunk.FirstIndex; t + 2 < chunk.FirstIndex + chunk.IndexCount && upward; t += 3)
                {
                    var n = float3.Cross(vertices[indices[t + 1]].Position - vertices[indices[t]].Position, vertices[indices[t + 2]].Position - vertices[indices[t]].Position);
                    upward = n.LengthSquared() < 1e-12f || MathF.Abs(n.Y) > .2f * n.Length();
                }
                if (!upward)
                    return [];
                var chart = new Chart { Id = Interlocked.Increment(ref nextChart), Surface = surfaceIndex, FirstVertex = chunk.FirstVertex, VertexCount = chunk.VertexCount, Normal = float3.UnitY, U = float3.UnitX, V = float3.UnitZ, Min = new(float.MaxValue), Max = new(float.MinValue) };
                for (var v = chunk.FirstVertex; v < chunk.FirstVertex + chunk.VertexCount; v++)
                {
                    var p = chart.Project(vertices[v].Position);
                    chart.Min = float2.Min(chart.Min, p);
                    chart.Max = float2.Max(chart.Max, p);
                }
                for (var t = chunk.FirstIndex / 3; t < (chunk.FirstIndex + chunk.IndexCount) / 3; t++)
                    chart.Triangles.Add(t);
                chart.Size(density);
                charts.Add(chart);
            }
            return charts;
        }
        var triangleCount = indices.Length / 3;
        var normals = new float3[triangleCount];
        var degenerate = new bool[triangleCount];
        for (var t = 0; t < triangleCount; t++)
        {
            var n = float3.Cross(vertices[indices[t * 3 + 1]].Position - vertices[indices[t * 3]].Position, vertices[indices[t * 3 + 2]].Position - vertices[indices[t * 3]].Position);
            degenerate[t] = n.LengthSquared() < 1e-12f;
            normals[t] = degenerate[t] ? float3.UnitY : float3.Normalize(n);
        }
        // Triangles sharing an edge (by welded position) are neighbours.
        var welded = new int[vertices.Length];
        var positions = new Dictionary<(int, int, int), int>();
        for (var v = 0; v < vertices.Length; v++)
        {
            var p = vertices[v].Position * 1000;
            var key = ((int)MathF.Round(p.X), (int)MathF.Round(p.Y), (int)MathF.Round(p.Z));
            if (!positions.TryGetValue(key, out welded[v]))
                positions[key] = welded[v] = v;
        }
        var edges = new Dictionary<(int, int), List<int>>();
        for (var t = 0; t < triangleCount; t++)
            for (var e = 0; e < 3; e++)
            {
                int a = welded[indices[t * 3 + e]], b = welded[indices[t * 3 + (e + 1) % 3]];
                var key = a < b ? (a, b) : (b, a);
                if (!edges.TryGetValue(key, out var list))
                    edges[key] = list = [];
                list.Add(t);
            }
        var assigned = new bool[triangleCount];
        var limit = (MaxChartTexels - 1 - 2 * Padding) / density;
        var queue = new Queue<int>();
        for (var seed = 0; seed < triangleCount; seed++)
        {
            if (assigned[seed] || degenerate[seed])
                continue;
            var n = normals[seed];
            var u = float3.Normalize(float3.Cross(n, MathF.Abs(n.Y) < .99f ? float3.UnitY : float3.UnitX));
            var chart = new Chart { Id = Interlocked.Increment(ref nextChart), Surface = surfaceIndex, Normal = n, U = u, V = float3.Cross(n, u), Min = new(float.MaxValue), Max = new(float.MinValue) };
            assigned[seed] = true;
            queue.Enqueue(seed);
            while (queue.TryDequeue(out var t))
            {
                // A triangle that would stretch the chart past its size limit starts a chart of its own later.
                var min = chart.Min;
                var max = chart.Max;
                for (var c = 0; c < 3; c++)
                {
                    var p = chart.Project(vertices[indices[t * 3 + c]].Position);
                    min = float2.Min(min, p);
                    max = float2.Max(max, p);
                }
                if (t != seed && (max.X - min.X > limit || max.Y - min.Y > limit))
                {
                    assigned[t] = false;
                    continue;
                }
                chart.Min = min;
                chart.Max = max;
                chart.Triangles.Add(t);
                for (var e = 0; e < 3; e++)
                {
                    int a = welded[indices[t * 3 + e]], b = welded[indices[t * 3 + (e + 1) % 3]];
                    foreach (var neighbour in edges[a < b ? (a, b) : (b, a)])
                        if (!assigned[neighbour] && !degenerate[neighbour] && float3.Dot(normals[neighbour], n) > .9f)
                        {
                            assigned[neighbour] = true;
                            queue.Enqueue(neighbour);
                        }
                }
            }
            chart.Size(density);
            charts.Add(chart);
        }
        return charts;
    }

    /// <summary>Shelf-packs the charts (tallest first) into an atlas at most <see cref="MaxAtlas"/> on a side.</summary>
    private static bool Pack(List<Chart> charts, out int width, out int height)
    {
        width = height = 4;
        if (charts.Count == 0)
            return true;
        var area = charts.Sum(c => (long)c.Width * c.Height);
        width = Math.Min(MaxAtlas, Math.Max(charts.Max(c => c.Width), (int)MathF.Ceiling(MathF.Sqrt(area * 1.15f))));
        width = (width + 3) & ~3;
        if (width > MaxAtlas)
            return false;
        charts.Sort((a, b) => b.Height.CompareTo(a.Height));
        int x = 0, y = 0, shelf = 0;
        foreach (var chart in charts)
        {
            if (x + chart.Width > width)
            {
                y += shelf;
                x = shelf = 0;
            }
            chart.X = x;
            chart.Y = y;
            x += chart.Width;
            shelf = Math.Max(shelf, chart.Height);
        }
        height = (y + shelf + 3) & ~3;
        return height <= MaxAtlas;
    }

    private static void BakeChart(Chart chart, MapSurface surface, List<BakeLight> lights, float3 ambient, TriangleBvh? rays, byte[] pixels, int atlasWidth)
    {
        int w = chart.Width, h = chart.Height;
        var position = new float3[w * h];
        var normal = new float3[w * h];
        var score = new float[w * h];
        Array.Fill(score, float.NegativeInfinity);
        var vertices = surface.Vertices;
        var indices = surface.Indices;
        float2 Texel(float3 p)
        {
            var projected = chart.Project(p);
            return new(Padding + .5f + (projected.X - chart.Min.X) * chart.Density, Padding + .5f + (projected.Y - chart.Min.Y) * chart.Density);
        }
        // Rasterise each triangle into the chart: texels whose centre lies inside it, or within most of a texel of it so
        // bilinear filtering at the edges reads lit texels.
        foreach (var t in chart.Triangles)
        {
            var va = vertices[indices[t * 3]];
            var vb = vertices[indices[t * 3 + 1]];
            var vc = vertices[indices[t * 3 + 2]];
            float2 a = Texel(va.Position), b = Texel(vb.Position), c = Texel(vc.Position);
            var area = (b.X - a.X) * (c.Y - a.Y) - (b.Y - a.Y) * (c.X - a.X);
            if (MathF.Abs(area) < 1e-8f)
                continue;
            var face = float3.Cross(vb.Position - va.Position, vc.Position - va.Position);
            face = face.LengthSquared() > 1e-12f ? float3.Normalize(face) : chart.Normal;
            int x0 = Math.Max(0, (int)MathF.Floor(MathF.Min(a.X, MathF.Min(b.X, c.X))) - 1), x1 = Math.Min(w - 1, (int)MathF.Ceiling(MathF.Max(a.X, MathF.Max(b.X, c.X))) + 1);
            int y0 = Math.Max(0, (int)MathF.Floor(MathF.Min(a.Y, MathF.Min(b.Y, c.Y))) - 1), y1 = Math.Min(h - 1, (int)MathF.Ceiling(MathF.Max(a.Y, MathF.Max(b.Y, c.Y))) + 1);
            float lab = float2.Distance(a, b), lbc = float2.Distance(b, c), lca = float2.Distance(c, a);
            for (var y = y0; y <= y1; y++)
                for (var x = x0; x <= x1; x++)
                {
                    var p = new float2(x + .5f, y + .5f);
                    // Barycentric weights, and the texel's signed distance (in texels) inside each edge.
                    var wa = ((b.X - p.X) * (c.Y - p.Y) - (b.Y - p.Y) * (c.X - p.X)) / area;
                    var wb = ((c.X - p.X) * (a.Y - p.Y) - (c.Y - p.Y) * (a.X - p.X)) / area;
                    var wc = 1 - wa - wb;
                    var inside = MathF.Min(wa * MathF.Abs(area) / Math.Max(lbc, 1e-6f), MathF.Min(wb * MathF.Abs(area) / Math.Max(lca, 1e-6f), wc * MathF.Abs(area) / Math.Max(lab, 1e-6f)));
                    var at = y * w + x;
                    if (inside < -.75f || inside <= score[at])
                        continue;
                    score[at] = inside;
                    wa = Math.Max(0, wa); wb = Math.Max(0, wb); wc = Math.Max(0, wc);
                    var sum = Math.Max(1e-6f, wa + wb + wc);
                    position[at] = (va.Position * wa + vb.Position * wb + vc.Position * wc) / sum;
                    var n = va.Normal * wa + vb.Normal * wb + vc.Normal * wc;
                    normal[at] = n.LengthSquared() > 1e-10f ? float3.Normalize(n) : face;
                }
        }
        var colour = new float3[w * h];
        // The baked sun's visibility (1 lit, 0 shadowed), kept in the lightmap's alpha: the world shader removes the sun
        // where something the bake left out (a moving object) shadows a texel the bake saw lit.
        var sunVisible = new float[w * h];
        Array.Fill(sunVisible, 1f);
        var filled = new bool[w * h];
        // Shadow rays leave from four points spread over the texel, which softens shadow edges by a texel.
        var spread = .25f / chart.Density;
        Span<float2> offsets = [new(-spread, -spread), new(spread, -spread), new(-spread, spread), new(spread, spread)];
        for (var i = 0; i < colour.Length; i++)
        {
            if (float.IsNegativeInfinity(score[i]))
                continue;
            filled[i] = true;
            var n = normal[i];
            var light = ambient;
            foreach (var source in lights)
            {
                float3 direction;
                float attenuation = 1, reach;
                if (source.Kind == LightKind.Directional)
                {
                    direction = source.Direction;
                    reach = 5000;
                }
                else
                {
                    var toLight = source.Position - position[i];
                    var distanceSquared = toLight.LengthSquared();
                    var ratio = distanceSquared / (source.Range * source.Range);
                    if (ratio >= 1)
                        continue;
                    reach = MathF.Sqrt(distanceSquared);
                    direction = toLight / Math.Max(reach, 1e-4f);
                    // The world shader's falloff (lights.glsl), which reaches exactly zero at the range.
                    var window = Math.Clamp(1 - ratio * ratio, 0, 1);
                    attenuation = window * window / (1 + 25 * ratio);
                    if (source.OuterCos > -1.5f)
                        attenuation *= SmoothStep(source.OuterCos, source.InnerCos, float3.Dot(-direction, source.Direction));
                }
                var diffuse = float3.Dot(n, direction);
                if (diffuse <= 0 || attenuation <= 0)
                    continue;
                var visible = 0f;
                if (rays == null)
                    visible = 1;
                else
                    foreach (var offset in offsets)
                    {
                        var origin = position[i] + chart.U * offset.X + chart.V * offset.Y + n * .03f;
                        if (!rays.Occludes(origin, direction, reach - .05f, uint.MaxValue))
                            visible += .25f;
                    }
                light += source.Color * (diffuse * attenuation * visible);
                if (source.Kind == LightKind.Directional)
                    sunVisible[i] = visible;
            }
            colour[i] = light;
        }
        // Dilate into the padding so filtering at chart edges never reads unlit texels.
        for (var pass = 0; pass < Padding + 1; pass++)
        {
            var grown = (bool[])filled.Clone();
            for (var y = 0; y < h; y++)
                for (var x = 0; x < w; x++)
                {
                    var at = y * w + x;
                    if (filled[at])
                        continue;
                    var sum = float3.Zero;
                    var sunSum = 0f;
                    var count = 0;
                    for (var dy = -1; dy <= 1; dy++)
                        for (var dx = -1; dx <= 1; dx++)
                        {
                            int nx = x + dx, ny = y + dy;
                            if (nx < 0 || ny < 0 || nx >= w || ny >= h || !filled[ny * w + nx])
                                continue;
                            sum += colour[ny * w + nx];
                            sunSum += sunVisible[ny * w + nx];
                            count++;
                        }
                    if (count == 0)
                        continue;
                    colour[at] = sum / count;
                    sunVisible[at] = sunSum / count;
                    grown[at] = true;
                }
            filled = grown;
        }
        for (var y = 0; y < h; y++)
            for (var x = 0; x < w; x++)
            {
                // Stored at half brightness: the world shader doubles it (lighting.glsl, surfaceBakedLight).
                var value = float3.Clamp(colour[y * w + x] * .5f, float3.Zero, float3.One) * 255 + new float3(.5f);
                var at = ((chart.Y + y) * atlasWidth + chart.X + x) * 4;
                pixels[at] = (byte)value.X;
                pixels[at + 1] = (byte)value.Y;
                pixels[at + 2] = (byte)value.Z;
                pixels[at + 3] = (byte)(Math.Clamp(sunVisible[y * w + x], 0, 1) * 255 + .5f);
            }
    }

    private static float SmoothStep(float edge0, float edge1, float x)
    {
        var t = Math.Clamp((x - edge0) / (edge1 - edge0), 0, 1);
        return t * t * (3 - 2 * t);
    }
}
