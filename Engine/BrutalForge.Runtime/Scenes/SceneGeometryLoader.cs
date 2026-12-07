using Brutal.Numerics;
using BrutalForge.Runtime.Assets;
using BrutalForge.Runtime.Documents;
using BrutalForge.Runtime.Physics;
using BrutalForge.Runtime.Rendering;

namespace BrutalForge.Runtime.Scenes;

/// <summary>Loads engine scene geometry from an authored scene or imported level document.</summary>
public class SceneGeometryLoader
{
    public GameAssetCatalog? Catalog
    {
        get; init;
    }

    public static string AssetRoot(string path)
    {
        for (var directory = new DirectoryInfo(Path.GetDirectoryName(Path.GetFullPath(path))!); directory != null; directory = directory.Parent)
            if (File.Exists(GameAssetCatalog.CatalogFilePath(directory.FullName)))
                return directory.FullName;
        throw new InvalidDataException("The scene needs an assets.json catalog.");
    }

    /// <summary>Whether the level's lighting bake (<c>.bvl</c> beside it) is applied; off for baking it again.</summary>
    public bool LoadLightingBake { get; init; } = true;

    public virtual SceneGeometry Load(string path)
    {
        var document = GameAssetCatalog.ReadDocument(path);
        LinkedPrefabs.Refresh(document, path, Catalog);
        return LoadDocument(path, document);
    }

    /// <summary>Build geometry from an in-memory document without saving or reloading a scene.</summary>
    public virtual SceneGeometry LoadDocument(string path, AssetNode document)
    {
        var catalog = Catalog ?? new GameAssetCatalog(AssetRoot(path));
        if (document.Name is not ("scene" or "level") || (int?)document.Property("version") != 1)
            throw new InvalidDataException("Unsupported scene document.");
        var scene = CreateScene(path, document, catalog);
        Prepare(scene, document);
        var meshes = new Dictionary<string, GameMesh>();
        GameMesh Mesh(string id)
        {
            if (!meshes.TryGetValue(id, out var mesh))
                meshes[id] = mesh = GameMesh.Load(catalog.PathFor(id));
            return mesh;
        }
        string Material(string id)
        {
            var key = string.IsNullOrEmpty(id) ? "builtin/untextured" : id.ToLowerInvariant();
            if (!scene.Materials.ContainsKey(key))
                scene.Materials[key] = GameMaterial.Load(catalog, id);
            return key;
        }
        foreach (var entity in document.Descendants("entity"))
        {
            var entityId = (string)entity.Property("id")!;
            var transformElement = entity.Child("transform");
            var worldMatrix = (string?)transformElement?.Property("world");
            var isNative = (bool?)transformElement?.Property("native") == true;
            var transform = worldMatrix != null && !isNative ? GameAssetCatalog.Matrix(worldMatrix) :
                isNative ? SceneDocument.World(entity) :
                throw new InvalidDataException($"Entity '{(string?)entity.Property("name") ?? entityId}' is missing its world transform.");
            if (IncludeRender(entity))
            foreach (var render in entity.Children("render"))
            {
                if ((bool?)render.Property("enabled") == false)
                    continue;
                var mesh = Mesh((string)render.Property("mesh")!);
                var world = render.Property("world") is { } renderWorld ? GameAssetCatalog.Matrix(renderWorld.Value) : transform;
                if (!float4x4.Invert(world, out float4x4 inverse))
                {
                    scene.Warnings.Add("Singular transform: " + (string?)entity.Property("name"));
                    continue;
                }
                var normalMatrix = float4x4.Transpose(inverse);
                var materialIds = render.Children("material").Select(m => (string?)m.Property("ref") ?? "").ToArray();
                var castShadows = ShadowCasting(entity);
                var vertices = mesh.Vertices.Select(v => v with { Position = Position(v.Position, world), Normal = Normal(v.Normal, normalMatrix), UV = new(v.UV.X, 1 - v.UV.Y), LightUV = new(-1) }).ToArray();
                if (Visible(scene, entity))
                foreach (var vertex in vertices)
                {
                    scene.Min = float3.Min(scene.Min, vertex.Position);
                    scene.Max = float3.Max(scene.Max, vertex.Position);
                }
                for (var part = 0; part < mesh.Parts.Length; part++)
                {
                    if (mesh.Parts[part].Length == 0)
                        continue;
                    scene.Surfaces.Add(new(Material(materialIds.Length > part ? materialIds[part] : ""), vertices, mesh.Parts[part])
                    {
                        Entity = entityId,
                        Clockwise = world.GetDeterminant() > 0,
                        CastShadows = castShadows,
                        Morph = SurfaceMorphs.Names.Select(name => mesh.BlendShapes.GetValueOrDefault(name)).FirstOrDefault(shape => shape != null) is { } morph
                            ? morph.Select(value => { var delta = float3.TransformNormal(value, world); delta.Z = -delta.Z; return delta; }).ToArray() : null
                    });
                }
            }
            ProcessEntity(scene, entity, transform);
            if (!IncludeCollider(entity))
                continue;
            var collisionOwner = CollisionOwner(entity);
            var dynamicOwner = DynamicCollisionOwner(entity);
            foreach (var collider in entity.Children("collider"))
            {
                if ((bool?)collider.Property("enabled") == false || (bool?)collider.Property("trigger") == true)
                    continue;
                var dynamicTriangles = dynamicOwner == null ? null : new List<CollisionTriangle>();
                var colliderWorld = (string?)collider.Property("world");
                var colliderNative = (bool?)collider.Property("native") == true;
                var world = colliderWorld != null && !colliderNative ? GameAssetCatalog.Matrix(colliderWorld) : transform;
                var type = (string?)collider.Property("type");
                // Per-collider physics layer; Unity-imported colliders inherit their entity's layer.
                var layer = PhysicsLayerSettings.Clamp((int?)collider.Property("layer") ?? (int?)entity.Property("layer") ?? PhysicsLayerSettings.Default);
                if (type == "MeshCollider" && (string?)collider.Property("mesh") is { Length: > 0 } id)
                {
                    var mesh = Mesh(id);
                    var shape = CollisionHulls.ShapeOf((string?)collider.Property("shape"), (bool?)collider.Property("convex"));
                    var hulls = shape == MeshColliderShape.Mesh ? [] : shape == MeshColliderShape.Convex
                        ? CollisionHulls.Convex(mesh.Vertices.Select(vertex => vertex.Position)) is { } convex ? [convex] : []
                        : CollisionHulls.Concave(mesh.Vertices.Select(vertex => vertex.Position).ToArray(),
                            mesh.Parts.SelectMany(part => part).Select(index => (int)index).ToArray(), (float?)collider.Property("concavity") ?? .05f);
                    // Flat meshes (billboards, planes) have no hull volume; keep their exact triangles.
                    if (hulls.Length == 0)
                    {
                        foreach (var indices in mesh.Parts)
                            for (var index = 0; index < indices.Length; index += 3)
                                AddTriangle(mesh.Vertices[indices[index]].Position, mesh.Vertices[indices[index + 1]].Position, mesh.Vertices[indices[index + 2]].Position, world);
                    }
                    else
                    {
                        // Hull in mesh space, then transform like the exact triangles. Hulls wind counter-clockwise;
                        // AddTriangle flips winding the same way it does for mesh triangles, so pass (a, c, b).
                        foreach (var hull in hulls)
                        {
                            foreach (var (a, b, c) in hull.Triangles())
                                AddTriangle(a, c, b, world);
                            // Each hull becomes its own convex piece of a dynamic body.
                            if (dynamicTriangles is { Count: > 0 } && hulls.Length > 1)
                            {
                                scene.DynamicColliders.Add(new(dynamicOwner!, entityId, [.. dynamicTriangles]));
                                dynamicTriangles.Clear();
                            }
                        }
                    }
                }
                else if (type == "BoxCollider")
                {
                    var center = GameAssetCatalog.Vector((string?)collider.Property("center"));
                    var size = GameAssetCatalog.Vector((string?)collider.Property("size")) * .5f;
                    var cube = PrimitiveMeshes.Cube();
                    for (var index = 0; index < cube.Length; index += 3)
                        AddTriangle(center + cube[index].Position * size, center + cube[index + 1].Position * size, center + cube[index + 2].Position * size, world);
                }
                else if (type is "SphereCollider" or "CapsuleCollider")
                    RoundCollider(collider, world, AddTriangle);
                else
                    scene.Warnings.Add("Unsupported collider: " + type);
                if (dynamicTriangles is { Count: > 0 })
                    scene.DynamicColliders.Add(new(dynamicOwner!, entityId, [.. dynamicTriangles]));

                void AddTriangle(float3 a, float3 b, float3 c, float4x4 matrix)
                {
                    a = Position(a, matrix);
                    b = Position(b, matrix);
                    c = Position(c, matrix);
                    if (float3.Cross(c - a, b - a).LengthSquared() <= 1e-12f)
                        return;
                    var triangle = new CollisionTriangle(a, c, b) { Entity = entityId, Layer = layer };
                    scene.CollisionOrigins.Add((entityId, collisionOwner, triangle));
                    dynamicTriangles?.Add(triangle);
                    if (collisionOwner == null)
                        scene.Collision.Add(triangle);
                    else
                    {
                        if (!scene.EntityCollision.TryGetValue(collisionOwner, out var list))
                            scene.EntityCollision[collisionOwner] = list = [];
                        list.Add(triangle);
                    }
                }
            }
        }
        if (scene.Min.X == float.MaxValue)
        {
            scene.Min = new(-100);
            scene.Max = new(100);
        }
        SceneGeometryExtensions.Append(scene, document, catalog);
        if (LoadLightingBake)
            StaticLighting.TryLoad(scene, Path.ChangeExtension(path.EndsWith(".bfbin", StringComparison.OrdinalIgnoreCase) ? path[..^6] : path, ".bvl"));
        Finish(scene, document, catalog);
        return scene;
    }

    protected virtual SceneGeometry CreateScene(string path, AssetNode document, GameAssetCatalog catalog) => new()
    {
        Name = (string?)document.Property("name") ?? Path.GetFileNameWithoutExtension(path),
        GameData = document,
        GameAssets = catalog
    };
    protected virtual void Prepare(SceneGeometry scene, AssetNode document)
    {
    }
    protected virtual bool IncludeRender(AssetNode entity) => true;
    protected virtual bool IncludeCollider(AssetNode entity) => true;
    protected virtual bool Visible(SceneGeometry scene, AssetNode entity) => entity.AncestorsAndSelf("entity").All(item => (bool?)item.Property("active") != false);
    protected virtual string? CollisionOwner(AssetNode entity) => (string?)Rigidbody.DynamicOwner(entity)?.Property("id");
    protected virtual string? DynamicCollisionOwner(AssetNode entity) => (string?)Rigidbody.DynamicOwner(entity)?.Property("id");
    protected virtual void ProcessEntity(SceneGeometry scene, AssetNode entity, float4x4 transform)
    {
    }
    protected virtual void Finish(SceneGeometry scene, AssetNode document, GameAssetCatalog catalog)
    {
    }

    public static float3 Position(float3 value, float4x4 world)
    {
        value = float3.Transform(value, world);
        value.Z = -value.Z;
        return value;
    }
    private static float3 Normal(float3 value, float4x4 matrix)
    {
        value = float3.TransformNormal(value, matrix);
        value.Z = -value.Z;
        return value.LengthSquared() > 1e-12f ? float3.Normalize(value) : float3.UnitY;
    }
    private static void RoundCollider(AssetNode collider, float4x4 world, Action<float3, float3, float3, float4x4> triangle)
    {
        var center = GameAssetCatalog.Vector((string?)collider.Property("center"));
        var radius = (float)collider.Property("radius")!;
        var height = (float?)collider.Property("height") ?? radius * 2;
        var half = Math.Max(0, height * .5f - radius);
        var axis = (int?)collider.Property("axis") ?? 1;
        const int rings = 12, slices = 16;
        float3 Point(int ring, int slice)
        {
            var latitude = ring * MathF.PI / rings;
            var longitude = slice * MathF.Tau / slices;
            var point = new float3(MathF.Sin(latitude) * MathF.Cos(longitude), MathF.Cos(latitude), MathF.Sin(latitude) * MathF.Sin(longitude)) * radius;
            point.Y += ring <= rings / 2 ? half : -half;
            point = axis switch
            {
                0 => new(point.Y, point.X, point.Z),
                2 => new(point.X, point.Z, point.Y),
                _ => point
            };
            return center + point;
        }
        for (var y = 0; y < rings; y++)
        for (var x = 0; x < slices; x++)
        {
            triangle(Point(y, x), Point(y + 1, x), Point(y, x + 1), world);
            triangle(Point(y, x + 1), Point(y + 1, x), Point(y + 1, x + 1), world);
        }
    }
    /// <summary>The entity's renderer Cast Shadows setting (m_CastShadows); On when it has none.</summary>
    internal static RendererShadowCasting ShadowCasting(AssetNode entity)
    {
        foreach (var component in entity.Children("component"))
        {
            if ((string?)component.Property("type") is not ("Engine.Renderer" or "Engine.MeshRenderer"))
                continue;
            foreach (var field in component.Children("field"))
                if ((string?)field.Property("name") == "m_CastShadows")
                    return int.TryParse(field.Value, out var value) && value is >= 0 and <= 3 ? (RendererShadowCasting)value : RendererShadowCasting.On;
        }
        return RendererShadowCasting.On;
    }
}
