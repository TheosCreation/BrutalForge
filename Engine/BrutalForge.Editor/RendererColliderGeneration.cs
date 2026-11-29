using Brutal.Numerics;
using BrutalForge.Runtime.Assets;
using BrutalForge.Runtime.Documents;

namespace BrutalForge.Editor;

/// <summary>Fits box compounds to the occupied silhouette of thin architectural meshes.</summary>
internal static class RendererColliderGeneration
{
    internal static AssetNode[] Boxes(GameMesh mesh)
    {
        var indices = mesh.Parts.SelectMany(p => p).ToArray();
        if (indices.Length == 0) return [];
        var points = indices.Select(i => mesh.Vertices[i].Position).ToArray();
        var min = points.Aggregate(float3.Min); var max = points.Aggregate(float3.Max); var size = max - min;
        var depth = 0; if (size.Y < size[depth]) depth = 1; if (size.Z < size[depth]) depth = 2;
        var x = (depth + 1) % 3; var y = (depth + 2) % 3;
        // A fixed silhouette grid keeps bevel-heavy imported meshes bounded in cost.
        const int resolution = 48;
        var occupied = new bool[resolution, resolution];
        for (var ix = 0; ix < resolution; ix++) for (var iy = 0; iy < resolution; iy++)
        {
            var px = min[x] + size[x] * (ix + .5f) / resolution;
            var py = min[y] + size[y] * (iy + .5f) / resolution;
            for (var t = 0; t + 2 < indices.Length; t += 3)
            {
                var a = mesh.Vertices[indices[t]].Position; var b = mesh.Vertices[indices[t+1]].Position; var c = mesh.Vertices[indices[t+2]].Position;
                var area = Cross(b[x]-a[x],b[y]-a[y],c[x]-a[x],c[y]-a[y]);
                if (Math.Abs(area) < 1e-10f) continue;
                var u = Cross(px-a[x],py-a[y],c[x]-a[x],c[y]-a[y]) / area;
                var v = Cross(b[x]-a[x],b[y]-a[y],px-a[x],py-a[y]) / area;
                if (u >= -1e-5f && v >= -1e-5f && u+v <= 1.00001f) { occupied[ix,iy] = true; break; }
            }
        }
        var boxes = new List<AssetNode>();
        for (var iy = 0; iy < resolution; iy++) for (var ix = 0; ix < resolution; ix++)
        {
            if (!occupied[ix,iy]) continue;
            var width = 1; while (ix+width < resolution && occupied[ix+width,iy]) width++;
            var height = 1;
            while (iy+height < resolution && Enumerable.Range(ix,width).All(i => occupied[i,iy+height])) height++;
            var low = min; var high = max;
            low[x] = min[x]+size[x]*ix/resolution; high[x] = min[x]+size[x]*(ix+width)/resolution;
            low[y] = min[y]+size[y]*iy/resolution; high[y] = min[y]+size[y]*(iy+height)/resolution;
            boxes.Add(Box((low+high)*.5f, high-low));
            for(var a=ix;a<ix+width;a++) for(var b=iy;b<iy+height;b++) occupied[a,b]=false;
        }
        return boxes.Count is > 0 and <= 32 ? boxes.ToArray() : [Box((min+max)*.5f,size)];
    }
    private static float Cross(float ax,float ay,float bx,float by) => ax*by-ay*bx;
    private static AssetNode Box(float3 center,float3 size) => new("collider",new AssetProperty("type","BoxCollider"),new AssetProperty("enabled",true),
        new AssetProperty("trigger",false),new AssetProperty("center",BrutalForge.Runtime.Scenes.SceneDocument.Text(center)),
        new AssetProperty("size",BrutalForge.Runtime.Scenes.SceneDocument.Text(float3.Max(size,new(.001f)))));
}
