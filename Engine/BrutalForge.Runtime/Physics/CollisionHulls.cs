using Brutal.Numerics;
using CoACD;
using ConvexDecomposition;
using MIConvexHull;

namespace BrutalForge.Runtime.Physics;

/// <summary>How a mesh collider turns its source mesh into collision geometry.</summary>
public enum MeshColliderShape
{
    /// <summary>The exact source triangles. Best for static level geometry.</summary>
    Mesh,
    /// <summary>One convex hull around every vertex (MIConvexHull). Fast and solid, but fills in concave areas.</summary>
    Convex,
    /// <summary>Approximate convex decomposition (CoACD): several convex hulls that follow concave shapes.</summary>
    Concave
}

/// <summary>A closed convex hull as an indexed triangle list with outward (counter-clockwise) winding.</summary>
public sealed record CollisionHull(float3[] Vertices, int[] Indices)
{
    public IEnumerable<(float3 A, float3 B, float3 C)> Triangles()
    {
        for (var i = 0; i + 2 < Indices.Length; i += 3)
            yield return (Vertices[Indices[i]], Vertices[Indices[i + 1]], Vertices[Indices[i + 2]]);
    }
}

/// <summary>
/// Convex hulls (MIConvexHull) and approximate convex decomposition (CoACD.NET) for collision shapes.
/// Used by mesh colliders' <see cref="MeshColliderShape"/> modes and by generated colliders such as CSG stair slopes.
/// </summary>
public static class CollisionHulls
{
    private static readonly MemoryDecompositionCache cache = new();
    private static readonly Lock decomposerLock = new();
    private static readonly Dictionary<float, IConvexDecomposer> decomposers = [];

    /// <summary>The convex hull of <paramref name="points"/>, or null when they are flat or too few.</summary>
    public static CollisionHull? Convex(IEnumerable<float3> points)
    {
        var unique = points.Where(p => float.IsFinite(p.X) && float.IsFinite(p.Y) && float.IsFinite(p.Z))
            .Distinct().Select(p => new[] { (double)p.X, p.Y, p.Z }).ToList();
        if (unique.Count < 4)
            return null;
        var result = MIConvexHull.ConvexHull.Create(unique, 1e-6);
        if (result.Outcome != ConvexHullCreationResultOutcome.Success || result.Result == null)
            return null;
        var vertices = new List<float3>();
        var lookup = new Dictionary<DefaultVertex, int>(ReferenceEqualityComparer.Instance);
        var indices = new List<int>();
        int Index(DefaultVertex vertex)
        {
            if (!lookup.TryGetValue(vertex, out var index))
            {
                lookup.Add(vertex, index = vertices.Count);
                vertices.Add(new((float)vertex.Position[0], (float)vertex.Position[1], (float)vertex.Position[2]));
            }
            return index;
        }
        foreach (var face in result.Result.Faces)
        {
            int a = Index(face.Vertices[0]), b = Index(face.Vertices[1]), c = Index(face.Vertices[2]);
            var normal = new float3((float)face.Normal[0], (float)face.Normal[1], (float)face.Normal[2]);
            // MIConvexHull reports the outward normal; wind each triangle to match it.
            if (float3.Dot(float3.Cross(vertices[b] - vertices[a], vertices[c] - vertices[a]), normal) < 0)
                (b, c) = (c, b);
            indices.Add(a);
            indices.Add(b);
            indices.Add(c);
        }
        return new([.. vertices], [.. indices]);
    }

    /// <summary>
    /// Splits a concave mesh into convex hulls with CoACD. <paramref name="concavity"/> is CoACD's threshold (0.01-1):
    /// low values follow small dents closely, high values merge more. Falls back to one convex hull when CoACD fails.
    /// </summary>
    public static CollisionHull[] Concave(IReadOnlyList<float3> vertices, IReadOnlyList<int> indices, float concavity = .05f, int? maxHulls = null)
    {
        if (vertices.Count < 4 || indices.Count < 12)
            return Convex(vertices) is { } single ? [single] : [];
        concavity = Math.Clamp(float.IsFinite(concavity) ? concavity : .05f, .01f, 1);
        var input = new System.Numerics.Vector3[vertices.Count];
        for (var i = 0; i < input.Length; i++)
            input[i] = new(vertices[i].X, vertices[i].Y, vertices[i].Z);
        IReadOnlyList<Mesh> hulls;
        try
        {
            hulls = Decomposer(concavity, maxHulls).Decompose(input, indices.ToArray());
        }
        catch (CoAcdException)
        {
            return Convex(vertices) is { } fallback ? [fallback] : [];
        }
        var result = new List<CollisionHull>(hulls.Count);
        foreach (var hull in hulls)
        {
            // Rebuild with MIConvexHull so every piece has consistent outward winding.
            if (Convex(hull.Vertices.Select(v => new float3(v.X, v.Y, v.Z))) is { } convex)
                result.Add(convex);
        }
        return result.Count > 0 ? [.. result] : Convex(vertices) is { } whole ? [whole] : [];
    }

    private static IConvexDecomposer Decomposer(float concavity, int? maxHulls)
    {
        var key = maxHulls is { } limit ? concavity + limit * 10 : concavity;
        lock (decomposerLock)
        {
            if (!decomposers.TryGetValue(key, out var decomposer))
                decomposers.Add(key, decomposer = new CachingDecomposer(new CoAcdDecomposer(new CoAcdOptions
                {
                    Threshold = concavity,
                    MaxConvexHulls = maxHulls,
                    MaxHullVertices = 64
                }), cache));
            return decomposer;
        }
    }

    /// <summary>Collision triangles for <paramref name="shape"/> built from an indexed source mesh.</summary>
    public static IEnumerable<(float3 A, float3 B, float3 C)> Triangles(MeshColliderShape shape, IReadOnlyList<float3> vertices, IReadOnlyList<int> indices, float concavity = .05f)
    {
        switch (shape)
        {
            case MeshColliderShape.Convex:
                return Convex(vertices)?.Triangles() ?? [];
            case MeshColliderShape.Concave:
                return Concave(vertices, indices, concavity).SelectMany(hull => hull.Triangles());
            default:
                return Enumerable.Range(0, indices.Count / 3).Select(t => (vertices[indices[t * 3]], vertices[indices[t * 3 + 1]], vertices[indices[t * 3 + 2]]));
        }
    }

    /// <summary>Reads a mesh collider's shape mode, honoring the legacy <c>convex</c> flag.</summary>
    public static MeshColliderShape ShapeOf(string? shape, bool? legacyConvex)
        => Enum.TryParse<MeshColliderShape>(shape, true, out var parsed) ? parsed : legacyConvex == true ? MeshColliderShape.Convex : MeshColliderShape.Mesh;
}
