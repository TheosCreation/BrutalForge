using Brutal.Numerics;
using BrutalForge.Runtime.Assets;
using BrutalForge.Runtime.Documents;
using BrutalForge.Runtime.Scenes;

namespace BrutalForge.Runtime.Audio;

/// <summary>Exports authored world-space acoustic surfaces and probe grids without a dependency on a native SDK.</summary>
public static class AcousticScene
{
    public static bool Enabled(AssetNode node) => node.AncestorsAndSelf("entity").All(e => (bool?)e.Property("active") != false);
    public static AssetNode? Component(AssetNode entity, string type) => entity.Children("component")
        .FirstOrDefault(c => (string?)c.Property("type") == type && (bool?)c.Property("enabled") != false);
    public static AcousticWorld? Settings(SceneDocument scene) => scene.Entities.Where(Enabled)
        .Select(e => Component(e, "Engine.AcousticWorld")).Where(c => c != null)
        .Select(c => ComponentDocument.Load<AcousticWorld>(c!)).SingleOrDefault();
    public static string DataPath(string root, string relative)
    {
        var directory = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        var path = Path.GetFullPath(Path.Combine(directory, relative));
        if (!path.StartsWith(directory, StringComparison.OrdinalIgnoreCase) || Path.GetExtension(path) != ".bfacoustics")
            throw new InvalidDataException("Baked acoustics must be a .bfacoustics file inside the project's asset root.");
        return path;
    }
    public static AcousticBakeInput Export(SceneDocument scene, SceneGeometry? imported = null, GameAssetCatalog? catalog = null)
    {
        var settings = Settings(scene) ?? throw new InvalidDataException("Add one AcousticWorld component.");
        var triangles = new List<AcousticTriangle>();
        var materials = new List<AcousticMaterial>();
        var materialByEntity = new Dictionary<string, int>();
        foreach (var entity in scene.Entities.Where(Enabled))
        {
            var marker = entity.AncestorsAndSelf("entity").Select(e => (Entity: e, Component: Component(e, "Engine.AcousticGeometry")))
                .FirstOrDefault(pair => pair.Component != null && (pair.Entity == entity || ComponentDocument.Load<AcousticGeometry>(pair.Component).IncludeChildren));
            if (marker.Component == null) continue;
            var material = ComponentDocument.Load<AcousticGeometry>(marker.Component);
            if (material.Dynamic) continue;
            var index = materials.Count;
            materials.Add(new(material.Absorption, material.Scattering, material.Transmission));
            materialByEntity[(string)entity.Property("id")!] = index;
            if (Component(entity, "Engine.Mesh") != null || Component(entity, "Engine.PrimitiveMesh") != null)
            {
                var world = SceneDocument.World(entity);
                var corners = Enumerable.Range(0, 8).Select(i => float3.Transform(new float3(
                    (i & 1) == 0 ? -.5f : .5f, (i & 2) == 0 ? -.5f : .5f, (i & 4) == 0 ? -.5f : .5f), world)).ToArray();
                (int A, int B, int C, int D)[] faces = [(0,2,3,1),(4,5,7,6),(0,4,6,2),(1,3,7,5),(0,1,5,4),(2,6,7,3)];
                foreach (var face in faces)
                {
                    triangles.Add(new(corners[face.A], corners[face.B], corners[face.C], index));
                    triangles.Add(new(corners[face.A], corners[face.C], corners[face.D], index));
                }
            }
        }
        // Apply all cutters regardless of hierarchy order, preserving their own descendant solids.
        foreach (var provider in SceneGeometryExtensions.Providers)
            triangles.AddRange(provider.AcousticGeometry(scene,catalog,materialByEntity));
        if (catalog != null)
            foreach (var entity in scene.Entities.Where(Enabled))
            {
                if (!materialByEntity.TryGetValue((string)entity.Property("id")!, out var material)) continue;
                foreach (var render in entity.Children("render").Where(r => (bool?)r.Property("enabled") != false))
                {
                    var meshId = (string?)render.Property("mesh");
                    if (string.IsNullOrWhiteSpace(meshId)) continue;
                    var mesh = GameMesh.Load(catalog.PathFor(meshId));
                    var native = (bool?)entity.Child("transform")?.Property("native") == true;
                    var world = !native && render.Property("world") is { } authored ? GameAssetCatalog.Matrix(authored.Value) : SceneDocument.World(entity);
                    var vertices = mesh.Vertices.Select(v => native ? float3.Transform(v.Position,world) : SceneGeometryLoader.Position(v.Position, world)).ToArray();
                    foreach (var part in mesh.Parts)
                        for (var i = 0; i + 2 < part.Length; i += 3)
                            triangles.Add(new(vertices[part[i]], vertices[part[i + 1]], vertices[part[i + 2]], material));
                }
            }
        if (imported != null)
            foreach (var surface in imported.AllSurfaces)
            {
                if (surface.Entity == null || !materialByEntity.TryGetValue(surface.Entity, out var material)) continue;
                for (var i = 0; i + 2 < surface.Indices.Length; i += 3)
                    triangles.Add(new(surface.Vertices[surface.Indices[i]].Position, surface.Vertices[surface.Indices[i + 1]].Position,
                        surface.Vertices[surface.Indices[i + 2]].Position, material));
            }
        var probes = new List<float3>();
        var radius = 0f;
        foreach (var entity in scene.Entities.Where(Enabled))
        {
            if (Component(entity, "Engine.AcousticProbeVolume") is not { } component) continue;
            var volume = ComponentDocument.Load<AcousticProbeVolume>(component);
            probes.AddRange(ProbePositions(volume, SceneDocument.World(entity), 4096 - probes.Count));
            radius = Math.Max(radius, volume.InfluenceRadius);
        }
        return new(triangles.ToArray(), materials.ToArray(), probes.ToArray(), radius, settings.Rays, settings.Bounces, settings.Duration);
    }

    /// <summary>Exports moving acoustic blockers from explicit box colliders. Static door/window cutouts remain in the bake.</summary>
    public static (AcousticTriangle[] Triangles, AcousticMaterial[] Materials) DynamicGeometry(SceneDocument scene)
    {
        var triangles = new List<AcousticTriangle>(); var materials = new List<AcousticMaterial>();
        foreach (var entity in scene.Entities.Where(Enabled))
        {
            var marker = entity.AncestorsAndSelf("entity").Select(e => (Entity: e, Component: Component(e,"Engine.AcousticGeometry")))
                .FirstOrDefault(p => p.Component != null && (p.Entity == entity || ComponentDocument.Load<AcousticGeometry>(p.Component).IncludeChildren));
            if (marker.Component == null) continue;
            var settings = ComponentDocument.Load<AcousticGeometry>(marker.Component);
            if (!settings.Dynamic) continue;
            var index = materials.Count; materials.Add(new(settings.Absorption, settings.Scattering, settings.Transmission));
            foreach (var collider in entity.Children("collider").Where(c => (string?)c.Property("type") == "BoxCollider" && (bool?)c.Property("enabled") != false && (bool?)c.Property("trigger") != true))
            {
                var center = SceneDocument.Vector((string?)collider.Property("center"));
                var half = SceneDocument.Vector((string?)collider.Property("size"),float3.One)*.5f;
                var world = float4x4.CreateTranslation(center) * SceneDocument.World(entity);
                var corners = Enumerable.Range(0,8).Select(i => float3.Transform(new float3(
                    half.X*((i&1)==0 ? -1 : 1), half.Y*((i&2)==0 ? -1 : 1), half.Z*((i&4)==0 ? -1 : 1)),world)).ToArray();
                foreach (var (a,b,c,d) in new[] { (0,4,6,2),(1,3,7,5),(0,1,5,4),(2,6,7,3),(0,2,3,1),(4,5,7,6) })
                {
                    triangles.Add(new(corners[a],corners[b],corners[c],index));
                    triangles.Add(new(corners[a],corners[c],corners[d],index));
                }
            }
        }
        return (triangles.ToArray(),materials.ToArray());
    }

    /// <summary>Returns the world-space probe grid shared by baking and editor debug drawing.</summary>
    public static float3[] ProbePositions(AcousticProbeVolume volume, float4x4 world, int remaining = 4096)
    {
        var size = volume.Size;
        if (!float.IsFinite(volume.Spacing) || volume.Spacing <= 0 || !float.IsFinite(size.X + size.Y + size.Z) ||
            size.X <= 0 || size.Y <= 0 || size.Z <= 0 || !float.IsFinite(volume.InfluenceRadius) || volume.InfluenceRadius <= 0)
            throw new InvalidDataException("Probe size, spacing, and influence radius must be finite positive values.");
        var counts = new[] { Math.Max(1, Math.Ceiling(size.X / volume.Spacing)), Math.Max(1, Math.Ceiling(size.Y / volume.Spacing)), Math.Max(1, Math.Ceiling(size.Z / volume.Spacing)) };
        if (counts.Aggregate(1d, (a,b) => a*b) > remaining)
            throw new InvalidDataException("Probe volumes exceed the 4096-probe limit.");
        var probes = new List<float3>();
        for (var z = 0; z < counts[2]; z++)
        for (var y = 0; y < counts[1]; y++)
        for (var x = 0; x < counts[0]; x++)
            probes.Add(float3.Transform(new float3((float)((x + .5) / counts[0] - .5) * size.X,
                (float)((y + .5) / counts[1] - .5) * size.Y, (float)((z + .5) / counts[2] - .5) * size.Z), world));
        return probes.ToArray();
    }

}
