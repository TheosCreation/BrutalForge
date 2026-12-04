using Brutal.Numerics;
using Brutal;
using Brutal.Collections;
using Brutal.Render.Mesh;

namespace BrutalForge.Runtime.Rendering;

/// <summary>The editor's primitive shapes as triangle lists (every three vertices one counter-clockwise triangle).</summary>
public static class PrimitiveMeshes
{
    /// <summary>A cube from -1 to 1 on each axis.</summary>
    public static SceneVertex[] Cube()
    {
        using var positions = new NativeStrideList(ByteSize.Of<float3>());
        using var normals = new NativeStrideList(ByteSize.Of<float3>());
        using var uvs = new NativeStrideList(ByteSize.Of<float2>());
        var output = new ProcGenMesh(positions, outNormals: normals, outUVs: uvs);
        ProcGenMeshLibrary.GenerateCube(output, default, 2, 1);
        var p = positions.ToSpan<float3>();
        var n = normals.ToSpan<float3>();
        var uv = uvs.ToSpan<float2>();
        var vertices = new SceneVertex[p.Length];
        for (var i = 0; i < vertices.Length; i++)
            vertices[i] = new(new(p[i].X, p[i].Y, p[i].Z), new(n[i].X, n[i].Y, n[i].Z), new float2(uv[i].X, uv[i].Y), float3.One);
        // BRUTAL primitives use clockwise triangles; this renderer uses OpenGL's default CCW front faces.
        for (var i = 0; i < vertices.Length; i += 3)
            (vertices[i + 1], vertices[i + 2]) = (vertices[i + 2], vertices[i + 1]);
        return vertices;
    }
    /// <summary>
    /// A unit primitive centred on the origin: <c>Cube</c>, <c>Plane</c> (XZ), <c>Quad</c> (XY), <c>Cylinder</c> and
    /// <c>Capsule</c> (2 tall, 1 wide); any other name gives a sphere of diameter 1.
    /// </summary>
    public static SceneVertex[] Create(string primitive)
    {
        if (primitive == "Cube")
            return Cube().Select(v => v with { Position = v.Position * .5f }).ToArray();
        var vertices = new List<SceneVertex>();
        void Triangle(SceneVertex a, SceneVertex b, SceneVertex c)
        {
            if (float3.Dot(float3.Cross(b.Position - a.Position, c.Position - a.Position), a.Normal + b.Normal + c.Normal) < 0)
                (b, c) = (c, b);
            vertices.Add(a);
            vertices.Add(b);
            vertices.Add(c);
        }
        if (primitive is "Plane" or "Quad")
        {
            var vertical = primitive == "Quad";
            float3 normal = vertical ? float3.UnitZ : float3.UnitY;
            SceneVertex V(float x, float y) => new(vertical ? new(x, y, 0) : new(x, 0, y), normal, new(x + .5f, y + .5f), float3.One);
            Triangle(V(-.5f, -.5f), V(.5f, -.5f), V(.5f, .5f));
            Triangle(V(-.5f, -.5f), V(.5f, .5f), V(-.5f, .5f));
        }
        else if (primitive == "Cylinder")
        {
            const int slices = 32;
            for (var i = 0; i < slices; i++)
            {
                SceneVertex V(int slice, float y, bool cap)
                {
                    var a = slice * MathF.Tau / slices;
                    float3 n = new float3(MathF.Cos(a), 0, MathF.Sin(a));
                    return new(new(n.X * .5f, y, n.Z * .5f), cap ? new(0, y, 0) : n, new(slice / (float)slices, (y + 1) * .5f), float3.One);
                }
                var a = V(i, -1, false);
                var b = V(i, 1, false);
                var c = V(i + 1, 1, false);
                var d = V(i + 1, -1, false);
                Triangle(a, b, c);
                Triangle(a, c, d);
                foreach (var y in new[] { -1f, 1f })
                    Triangle(new(new(0, y, 0), new(0, y, 0), new(.5f), float3.One), V(i, y, true), V(i + 1, y, true));
            }
        }
        else
        {
            const int rings = 20, slices = 32;
            SceneVertex V(int ring, int slice)
            {
                var v = ring / (float)rings;
                var u = slice / (float)slices;
                var a = v * MathF.PI;
                var yaw = u * MathF.Tau;
                float3 n = new float3(MathF.Sin(a) * MathF.Cos(yaw), MathF.Cos(a), MathF.Sin(a) * MathF.Sin(yaw));
                float3 p = n * .5f;
                if (primitive == "Capsule")
                    p.Y += n.Y >= 0 ? .5f : -.5f;
                return new(p, n, new(u, v), float3.One);
            }
            for (var y = 0; y < rings; y++)
            for (var x = 0; x < slices; x++)
            {
                Triangle(V(y, x), V(y + 1, x), V(y + 1, x + 1));
                Triangle(V(y, x), V(y + 1, x + 1), V(y, x + 1));
            }
        }
        return vertices.ToArray();
    }
}
