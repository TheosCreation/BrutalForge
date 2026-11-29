using System.Runtime.InteropServices;
using Brutal;
using Brutal.MeshOptimizer;

namespace BrutalForge.Runtime.Rendering;

internal sealed record IndexedMesh(SceneVertex[] Vertices, int[] Indices)
{
    public static unsafe IndexedMesh Build(SceneVertex[] source, bool reorderTriangles)
    {
        if (source.Length == 0)
            return new([], []);
        var remap = new int[source.Length];
        var indices = new int[source.Length];
        var stride = (ByteSize64)Marshal.SizeOf<SceneVertex>();
        int unique;
        fixed (SceneVertex* input = source)
        fixed (int* map = remap)
            unique = checked((int)MeshOptimizer.GenerateVertexRemap(map, default, source.Length, input, source.Length, stride));
        var vertices = new SceneVertex[unique];
        fixed (SceneVertex* input = source)
        fixed (SceneVertex* output = vertices)
        fixed (int* map = remap)
        fixed (int* index = indices)
        {
            MeshOptimizer.RemapVertexBuffer(output, input, source.Length, stride, map);
            MeshOptimizer.RemapIndexBuffer(index, default, source.Length, map);
            // Keep decal triangle order; only opaque ranges can be reordered freely.
            if (reorderTriangles)
                MeshOptimizer.OptimizeVertexCache(index, index, indices.Length, unique);
        }
        return new(vertices, indices);
    }
}
