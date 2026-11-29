using Brutal.Numerics;

namespace BrutalForge.Runtime.Scenes;

/// <summary>Immutable BVH of the final CSG boundary for parallel ambient occlusion queries.</summary>
internal sealed class BoundaryOcclusionMesh
{
    private readonly SceneTriangle[] triangles;
    private readonly List<Node> nodes = [];
    private readonly record struct Node(float3 Min, float3 Max, int Start, int Count, int Left, int Right);
    internal bool Valid => nodes.Count > 0;
    internal float3 Min => Valid ? nodes[0].Min : float3.Zero;
    internal float3 Max => Valid ? nodes[0].Max : float3.Zero;

    internal BoundaryOcclusionMesh(IEnumerable<SceneTriangle> source)
    {
        triangles = source.Where(t => float3.Cross(t.B-t.A,t.C-t.A).LengthSquared() > 1e-16f).ToArray();
        if (triangles.Length > 0) Build(0, triangles.Length);
    }

    private int Build(int start, int count)
    {
        var min = new float3(float.PositiveInfinity);
        var max = new float3(float.NegativeInfinity);
        for (var i=start;i<start+count;i++)
        {
            var t=triangles[i];
            min=float3.Min(min,float3.Min(t.A,float3.Min(t.B,t.C)));
            max=float3.Max(max,float3.Max(t.A,float3.Max(t.B,t.C)));
        }
        var index=nodes.Count;
        nodes.Add(default);
        if (count<=8) nodes[index]=new(min,max,start,count,-1,-1);
        else
        {
            var extent=max-min;
            var axis=extent.X>extent.Y ? 0 : 1;
            if (extent.Z>extent[axis]) axis=2;
            Array.Sort(triangles,start,count,Comparer<SceneTriangle>.Create((a,b) =>
                (a.A[axis]+a.B[axis]+a.C[axis]).CompareTo(b.A[axis]+b.B[axis]+b.C[axis])));
            var left=Build(start,count/2);
            var right=Build(start+count/2,count-count/2);
            nodes[index]=new(min,max,0,0,left,right);
        }
        return index;
    }

    internal float Hit(float3 origin, float3 direction, float radius)
    {
        var normal=float3.Zero;
        if (Valid) Visit(0,origin,direction,ref radius,ref normal);
        return radius;
    }

    internal bool Contains(float3 point)
    {
        if (!Valid || point.X<Min.X || point.Y<Min.Y || point.Z<Min.Z || point.X>Max.X || point.Y>Max.Y || point.Z>Max.Z) return false;
        // The first crossing of a closed, outward-wound boundary exits only from inside.
        var direction=float3.Normalize(new float3(1,.37139f,.69427f));
        var distance=float.PositiveInfinity;
        var normal=float3.Zero;
        return Visit(0,point,direction,ref distance,ref normal) && float3.Dot(normal,direction)>0;
    }

    private bool Visit(int index, float3 origin, float3 direction, ref float distance, ref float3 normal)
    {
        var node=nodes[index];
        var near=0f;
        var far=distance;
        for (var axis=0;axis<3;axis++)
        {
            if (Math.Abs(direction[axis])<1e-8f)
            {
                if (origin[axis]<node.Min[axis] || origin[axis]>node.Max[axis]) return false;
            }
            else
            {
                var a=(node.Min[axis]-origin[axis])/direction[axis];
                var b=(node.Max[axis]-origin[axis])/direction[axis];
                near=Math.Max(near,Math.Min(a,b)); far=Math.Min(far,Math.Max(a,b));
                if (near>far) return false;
            }
        }
        if (node.Count==0)
        {
            var left=Visit(node.Left,origin,direction,ref distance,ref normal);
            return Visit(node.Right,origin,direction,ref distance,ref normal) || left;
        }
        var hit=false;
        for (var i=node.Start;i<node.Start+node.Count;i++)
        {
            var t=triangles[i];
            var edge1=t.B-t.A; var edge2=t.C-t.A;
            var p=float3.Cross(direction,edge2);
            var determinant=float3.Dot(edge1,p);
            if (Math.Abs(determinant)<1e-8f) continue;
            var offset=origin-t.A;
            var u=float3.Dot(offset,p)/determinant;
            if (u<0 || u>1) continue;
            var q=float3.Cross(offset,edge1);
            var v=float3.Dot(direction,q)/determinant;
            if (v<0 || u+v>1) continue;
            var d=float3.Dot(edge2,q)/determinant;
            if (d>=0 && d<distance) { distance=d; normal=t.Normal; hit=true; }
        }
        return hit;
    }
}
