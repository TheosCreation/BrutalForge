using Brutal.Numerics;
using BrutalForge.Runtime.Rendering;

namespace BrutalForge.Runtime.Assets;

/// <summary>
/// Finds modelled "inverted hull" outlines: a closed shell that is a slightly larger copy of another shell in the same
/// submesh (a grapple orb's dark rim around its blue body). Its far side lies only a few centimetres behind the body's, so
/// beyond some distance the depth buffer cannot separate them and the rim shows through as black speckles. Marked
/// vertices (<see cref="SceneVertex.OutlineHullTransparency"/>) get a constant depth bias in world.glsl instead.
/// </summary>
internal static class OutlineHulls
{
    private const int MaximumTriangles = 20_000, MaximumComponents = 16;
    private const float MinimumScale = 1.002f, MaximumScale = 1.3f, RequiredMatch = .95f;

    /// <summary>Marks the vertices of each hull shell in <paramref name="parts"/> (triangle lists into <paramref name="vertices"/>).</summary>
    internal static void Mark(SceneVertex[] vertices, uint[][] parts)
    {
        foreach (var indices in parts)
            if (indices.Length >= 24 && indices.Length / 3 <= MaximumTriangles)
                MarkPart(vertices, indices);
    }

    private static void MarkPart(SceneVertex[] vertices, uint[] indices)
    {
        var min = new float3(float.PositiveInfinity);
        var max = new float3(float.NegativeInfinity);
        foreach (var index in indices)
        {
            min = float3.Min(min, vertices[index].Position);
            max = float3.Max(max, vertices[index].Position);
        }
        var extent = MathF.Max(max.X - min.X, MathF.Max(max.Y - min.Y, max.Z - min.Z));
        if (!(extent > 0) || !float.IsFinite(extent))
            return;
        // Shells are joined through shared positions (meshes are often unwelded: three vertices per triangle).
        var weld = extent * 1e-4f;
        var keyOwner = new Dictionary<(int, int, int), int>();
        var parent = new int[indices.Length];
        for (var i = 0; i < parent.Length; i++)
            parent[i] = i;
        int Find(int i)
        {
            while (parent[i] != i)
                i = parent[i] = parent[parent[i]];
            return i;
        }
        void Union(int a, int b)
        {
            a = Find(a);
            b = Find(b);
            if (a != b)
                parent[b] = a;
        }
        for (var corner = 0; corner < indices.Length; corner++)
        {
            if (corner % 3 != 0)
                Union(corner - corner % 3, corner);
            var p = vertices[indices[corner]].Position / weld;
            var key = ((int)MathF.Round(p.X), (int)MathF.Round(p.Y), (int)MathF.Round(p.Z));
            if (keyOwner.TryGetValue(key, out var owner))
                Union(owner, corner);
            else
                keyOwner[key] = corner;
        }
        var components = new Dictionary<int, List<int>>();
        for (var corner = 0; corner < indices.Length; corner += 3)
        {
            var root = Find(corner);
            if (!components.TryGetValue(root, out var triangles))
            {
                if (components.Count == MaximumComponents)
                    return;
                components[root] = triangles = [];
            }
            triangles.Add(corner);
        }
        if (components.Count < 2)
            return;
        var shells = components.Values.Select(triangles => Shell(vertices, indices, triangles)).ToArray();
        foreach (var hull in shells)
        foreach (var body in shells)
            if (!ReferenceEquals(hull, body) && !hull.Marked && hull.Triangles.Count == body.Triangles.Count && IsScaledCopy(hull, body))
            {
                foreach (var corner in hull.Triangles)
                for (var k = 0; k < 3; k++)
                    vertices[indices[corner + k]] = vertices[indices[corner + k]] with { Transparency = SceneVertex.OutlineHullTransparency };
                hull.Marked = true;
            }
    }

    private sealed class ShellData(List<int> triangles, float3[] points, float3 centre, float radius)
    {
        public readonly List<int> Triangles = triangles;
        public readonly float3[] Points = points;
        public readonly float3 Centre = centre;
        public readonly float Radius = radius;
        public bool Marked;
    }

    private static ShellData Shell(SceneVertex[] vertices, uint[] indices, List<int> triangles)
    {
        var points = new float3[triangles.Count * 3];
        var centre = float3.Zero;
        for (var t = 0; t < triangles.Count; t++)
        for (var k = 0; k < 3; k++)
            centre += points[t * 3 + k] = vertices[indices[triangles[t] + k]].Position;
        centre /= points.Length;
        var radius = 0f;
        foreach (var point in points)
            radius += float3.Distance(point, centre);
        return new(triangles, points, centre, radius / points.Length);
    }

    /// <summary>True when <paramref name="hull"/> is <paramref name="body"/> scaled up slightly about their shared centre.</summary>
    private static bool IsScaledCopy(ShellData hull, ShellData body)
    {
        if (!(body.Radius > 0) || float3.Distance(hull.Centre, body.Centre) > body.Radius * .02f)
            return false;
        var scale = hull.Radius / body.Radius;
        if (scale < MinimumScale || scale > MaximumScale)
            return false;
        var cell = body.Radius * .01f;
        (int, int, int) Key(float3 p) => ((int)MathF.Floor(p.X / cell), (int)MathF.Floor(p.Y / cell), (int)MathF.Floor(p.Z / cell));
        var grid = new HashSet<(int, int, int)>();
        foreach (var point in body.Points)
            grid.Add(Key(point));
        var matched = 0;
        foreach (var point in hull.Points)
        {
            var (x, y, z) = Key(body.Centre + (point - hull.Centre) / scale);
            var found = false;
            for (var dx = -1; dx <= 1 && !found; dx++)
            for (var dy = -1; dy <= 1 && !found; dy++)
            for (var dz = -1; dz <= 1 && !found; dz++)
                found = grid.Contains((x + dx, y + dy, z + dz));
            if (found)
                matched++;
        }
        return matched >= hull.Points.Length * RequiredMatch;
    }
}
