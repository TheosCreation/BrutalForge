using Brutal.Numerics;
using BrutalForge.Runtime.Documents;
using BrutalForge.Editor.Contracts;
using BrutalForge.Runtime.Assets;
using BrutalForge.Runtime.Scenes;

namespace BrutalForge.Editor;

/// <summary>Ray tests against the same visible box faces used by the native scene presenter.</summary>
internal static class ScenePicking
{
    private static readonly (int A, int B, int C, int D)[] Faces =
        [(0,2,3,1), (4,5,7,6), (0,4,6,2), (1,3,7,5), (0,1,5,4), (2,6,7,3)];

    internal static (float3 Origin,float3 Direction) Ray(ViewCamera camera,float2 point,float2 size)
    {
        var forward=float3.Normalize(camera.Forward);
        var right=float3.Normalize(float3.Cross(forward,camera.Up));
        var up=float3.Normalize(float3.Cross(right,forward));
        var horizontal=(2*point.X-1)*size.X/size.Y;
        var vertical=1-2*point.Y;
        if(camera.Orthographic)
            return (camera.Eye+(right*horizontal+up*vertical)*(camera.OrthographicHeight*.5f),forward);
        var tangent=MathF.Tan(camera.Fov*MathF.PI/360);
        return (camera.Eye,float3.Normalize(forward+(right*horizontal+up*vertical)*tangent));
    }
    internal static float3 RayDirection(ViewCamera camera,float2 point,float2 size)=>Ray(camera,point,size).Direction;

    internal static bool HasPrimitive(AssetNode entity) => entity.Children("render").Any(r => (bool?)r.Property("enabled") != false)
        || entity.Children("component").Any(c => (string?)c.Property("type") is "Engine.Mesh" or "Engine.PrimitiveMesh" || SceneGeometryExtensions.Supports(c));

    internal static AssetNode? PickPrimitive(AssetNode scene, float3 origin, float3 direction, PrimitiveMaterialLibrary? materials = null)
    {
        if (!float.IsFinite(direction.LengthSquared()) || direction.LengthSquared() < 1e-12f)
            return null;
        direction = float3.Normalize(direction);
        var nearest = float.PositiveInfinity;
        AssetNode? picked = null;
        Span<float3> points = stackalloc float3[8];
        var meshes = new Dictionary<string, GameMesh>(StringComparer.Ordinal);
        var providers = SceneGeometryExtensions.Providers.Select(provider => provider.PreparePicking(scene)).ToArray();
        foreach (var entity in scene.DescendantsAndSelf("entity"))
        {
            if (entity.AncestorsAndSelf("entity").Any(a => (bool?)a.Property("active") == false || (bool?)a.Property("activeInHierarchy") == false))
                continue;
            foreach (var provider in providers)
                foreach (var triangle in provider(entity)) Test(triangle.A,triangle.B,triangle.C);
            if (entity.Children("component").Any(c => (string?)c.Property("type") is "Engine.Mesh" or "Engine.PrimitiveMesh" && (bool?)c.Property("enabled") != false))
            {
                var world = SceneDocument.World(entity);
                for (var i = 0; i < 8; i++)
                    points[i] = float3.Transform(new float3((i & 1) == 0 ? -.5f : .5f,
                        (i & 2) == 0 ? -.5f : .5f, (i & 4) == 0 ? -.5f : .5f), world);
                foreach (var face in Faces)
                {
                    Test(points[face.A], points[face.B], points[face.C]);
                    Test(points[face.A], points[face.C], points[face.D]);
                }
            }
            if (materials != null)
            foreach (var render in entity.Children("render").Where(r => (bool?)r.Property("enabled") != false))
            {
                var meshId = (string?)render.Property("mesh") ?? "";
                if (meshId.Length == 0 || !materials.Catalog.Assets.ContainsKey(meshId))
                    continue;
                if (!meshes.TryGetValue(meshId, out var mesh))
                {
                    try { meshes[meshId] = mesh = GameMesh.Load(materials.Catalog.PathFor(meshId)); }
                    catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException) { continue; }
                }
                var world = SceneDocument.World(entity);
                foreach (var part in mesh.Parts)
                for (var triangle = 0; triangle + 2 < part.Length; triangle += 3)
                    Test(float3.Transform(mesh.Vertices[part[triangle]].Position, world),
                        float3.Transform(mesh.Vertices[part[triangle + 1]].Position, world),
                        float3.Transform(mesh.Vertices[part[triangle + 2]].Position, world), twoSided: true);
            }
            void Test(float3 a, float3 b, float3 c, bool twoSided = false)
            {
                // Primitive/CSG triangles are culled. Imported editor meshes are presented two-sided.
                var edge = b - a; var other = c - a;
                var cross = float3.Cross(direction, other);
                var determinant = float3.Dot(edge, cross);
                if (twoSided ? Math.Abs(determinant) <= 1e-8f : determinant <= 1e-8f) return;
                var offset = origin - a;
                var u = float3.Dot(offset, cross) / determinant;
                if (u < 0 || u > 1) return;
                var q = float3.Cross(offset, edge);
                var v = float3.Dot(direction, q) / determinant;
                if (v < 0 || u + v > 1) return;
                var distance = float3.Dot(other, q) / determinant;
                if (distance >= .05f && distance < nearest)
                {
                    nearest = distance;
                    picked = entity;
                }
            }
        }
        return picked;
    }
}
