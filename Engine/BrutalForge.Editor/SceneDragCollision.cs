using Brutal.Numerics;
using BrutalForge.Runtime.Documents;
using BrutalForge.Runtime.Scenes;

namespace BrutalForge.Editor;

/// <summary>Temporary editor collision proxies. Queries never add bodies or components to the authored scene.</summary>
internal static class SceneDragCollision
{
    private readonly record struct Box(float3 Center,float3 X,float3 Y,float3 Z);
    /// <param name="geometry">Collision triangles of procedural geometry (CSG, terrain) without the moving objects, in the
    /// moving objects' space, three points per triangle.</param>
    /// <param name="geometryBounds">Local bounds of a moving object's procedural geometry (a CSG brush or terrain).</param>
    /// <param name="meshBoxes">Fitted boxes of a mesh asset by id, in mesh space, as <paramref name="rendererBoxes"/> uses.</param>
    internal static float AllowedTranslation(AssetNode scene,AssetNode[] moving,float3 delta,Func<AssetNode,(float3 Min,float3 Max)?>? bounds=null,bool includeColliders=true,Func<AssetNode,(float3 Min,float3 Max)[]?>? rendererBoxes=null,
        IReadOnlyList<float3>? geometry=null,Func<AssetNode,(float3 Min,float3 Max)[]>? geometryBounds=null,Func<string,(float3 Min,float3 Max)[]?>? meshBoxes=null)
    {
        if(delta.LengthSquared()<1e-12f) return 1;
        var movingNodes=moving.SelectMany(n=>n.DescendantsAndSelf("entity")).ToHashSet();
        var sources=new List<Box>();var obstacles=new List<Box>();
        foreach(var node in scene.DescendantsAndSelf("entity"))
        {
            if(node.AncestorsAndSelf("entity").Any(n=>(bool?)n.Property("active")==false)) continue;
            var target=movingNodes.Contains(node)?sources:obstacles;
            var world=SceneDocument.World(node);
            // A moving brush or terrain sweeps its own bounds; as an obstacle its triangles come from `geometry`.
            if(target==sources && geometryBounds?.Invoke(node) is { Length: > 0 } procedural)
                foreach(var box in procedural)
                    sources.Add(Create((box.Min+box.Max)*.5f,(box.Max-box.Min)*.5f,world));
            var colliders=node.Children("collider").Where(c=>(bool?)c.Property("enabled")!=false && (bool?)c.Property("isTrigger")!=true && (bool?)c.Property("trigger")!=true).ToArray();
            if(includeColliders && colliders.Length>0)
            {
                foreach(var collider in colliders)
                {
                    // A mesh collider has no center or size: it sweeps its mesh's bounds (the renderer's), not a unit cube
                    // around the pivot, which left a gap under objects such as vehicles placed on the ground.
                    // It uses the same fitted boxes as a renderer of that mesh: one box around an irregular mesh (a rock
                    // under its parent) sticks out past the surface and leaves a gap.
                    if((string?)collider.Property("type")=="MeshCollider")
                    {
                        if((string?)collider.Property("mesh") is { Length: > 0 } meshId && meshBoxes?.Invoke(meshId) is { Length: > 0 } fittedMesh)
                            foreach(var box in fittedMesh) target.Add(Create((box.Min+box.Max)*.5f,(box.Max-box.Min)*.5f,world));
                        else if(bounds?.Invoke(node) is { } mesh) target.Add(Create((mesh.Min+mesh.Max)*.5f,(mesh.Max-mesh.Min)*.5f,world));
                        continue;
                    }
                    var center=SceneDocument.Vector((string?)collider.Property("center"));
                    var half=SceneDocument.Vector((string?)collider.Property("size"),float3.One)*.5f;
                    if((string?)collider.Property("type") is "SphereCollider" or "CapsuleCollider")
                    {
                        var radius=(float?)collider.Property("radius")??.5f;half=new(radius);
                        if((string?)collider.Property("type")=="CapsuleCollider") half[Math.Clamp((int?)collider.Property("axis")??1,0,2)]=Math.Max(radius,((float?)collider.Property("height")??2)*.5f);
                    }
                    target.Add(Create(center,half,world));
                }
            }
            if(node.Children("component").Any(c=>(string?)c.Property("type") is "Engine.Mesh" or "Engine.PrimitiveMesh" && (bool?)c.Property("enabled")!=false))
                target.Add(Create(float3.Zero,new(.5f),world));
            else if(rendererBoxes?.Invoke(node) is { } fitted)
            {
                foreach(var box in fitted)
                    target.Add(Create((box.Min+box.Max)*.5f,(box.Max-box.Min)*.5f,world));
            }
            else if((node.Child("render") != null || node.Children("component").Any(c=>(string?)c.Property("type")=="Engine.Renderer" && (bool?)c.Property("enabled")!=false)) && bounds?.Invoke(node) is { } local)
                target.Add(Create((local.Min+local.Max)*.5f,(local.Max-local.Min)*.5f,world));
        }
        var allowed=1f;
        foreach(var source in sources) foreach(var obstacle in obstacles)
            allowed=Math.Min(allowed,Sweep(source,obstacle,delta));
        if(geometry!=null)
        foreach(var source in sources)
        {
            // Broad phase: the box's swept bounds against each triangle's bounds.
            var extent=new float3(Math.Abs(source.X.X)+Math.Abs(source.Y.X)+Math.Abs(source.Z.X),Math.Abs(source.X.Y)+Math.Abs(source.Y.Y)+Math.Abs(source.Z.Y),Math.Abs(source.X.Z)+Math.Abs(source.Y.Z)+Math.Abs(source.Z.Z));
            var min=float3.Min(source.Center,source.Center+delta)-extent;var max=float3.Max(source.Center,source.Center+delta)+extent;
            for(var i=0;i+2<geometry.Count;i+=3)
            {
                var (t0,t1,t2)=(geometry[i],geometry[i+1],geometry[i+2]);
                var tmin=float3.Min(t0,float3.Min(t1,t2));var tmax=float3.Max(t0,float3.Max(t1,t2));
                if(tmax.X<min.X||tmax.Y<min.Y||tmax.Z<min.Z||tmin.X>max.X||tmin.Y>max.Y||tmin.Z>max.Z) continue;
                allowed=Math.Min(allowed,SweepTriangle(source,t0,t1,t2,delta));
            }
        }
        return Math.Clamp(allowed- (allowed<1 ? .0001f/Math.Max(.0001f,delta.Length()):0),0,1);
    }
    /// <summary>Earliest fraction of <paramref name="delta"/> at which a moving box touches a triangle (separating axis test).</summary>
    private static float SweepTriangle(Box a,float3 t0,float3 t1,float3 t2,float3 delta)
    {
        float3 e0=t1-t0,e1=t2-t1,e2=t0-t2;
        Span<float3> axes=stackalloc float3[13] {a.X,a.Y,a.Z,float3.Cross(e0,e1),
            float3.Cross(e0,a.X),float3.Cross(e0,a.Y),float3.Cross(e0,a.Z),float3.Cross(e1,a.X),float3.Cross(e1,a.Y),float3.Cross(e1,a.Z),
            float3.Cross(e2,a.X),float3.Cross(e2,a.Y),float3.Cross(e2,a.Z)};
        var entry=0f;var exit=1f;var initiallyOverlapping=true;
        foreach(var raw in axes)
        {
            if(raw.LengthSquared()<1e-16f) continue;
            var axis=float3.Normalize(raw);
            var center=float3.Dot(a.Center,axis);
            var radius=Math.Abs(float3.Dot(a.X,axis))+Math.Abs(float3.Dot(a.Y,axis))+Math.Abs(float3.Dot(a.Z,axis));
            float p0=float3.Dot(t0,axis),p1=float3.Dot(t1,axis),p2=float3.Dot(t2,axis);
            var low=Math.Min(p0,Math.Min(p1,p2));var high=Math.Max(p0,Math.Max(p1,p2));
            initiallyOverlapping&=center+radius>low+.00001f&&center-radius<high-.00001f;
            var velocity=float3.Dot(delta,axis);
            if(Math.Abs(velocity)<1e-8f)
            {
                if(center+radius<=low+.00001f||center-radius>=high-.00001f) return 1;
                continue;
            }
            var first=(low-radius-center)/velocity;var last=(high+radius-center)/velocity;
            entry=Math.Max(entry,Math.Min(first,last));exit=Math.Min(exit,Math.Max(first,last));
            if(entry>exit||exit<=0) return 1;
        }
        // Existing intersections must not trap objects; allow dragging them back out.
        return initiallyOverlapping?1:entry;
    }
    private static Box Create(float3 center,float3 half,float4x4 world)=>new(float3.Transform(center,world),
        float3.TransformNormal(new(half.X,0,0),world),float3.TransformNormal(new(0,half.Y,0),world),float3.TransformNormal(new(0,0,half.Z),world));
    private static float Sweep(Box a,Box b,float3 delta)
    {
        Span<float3> axes=stackalloc float3[15] {float3.Cross(a.X,a.Y),float3.Cross(a.Y,a.Z),float3.Cross(a.Z,a.X),
            float3.Cross(b.X,b.Y),float3.Cross(b.Y,b.Z),float3.Cross(b.Z,b.X),
            float3.Cross(a.X,b.X),float3.Cross(a.X,b.Y),float3.Cross(a.X,b.Z),float3.Cross(a.Y,b.X),float3.Cross(a.Y,b.Y),float3.Cross(a.Y,b.Z),float3.Cross(a.Z,b.X),float3.Cross(a.Z,b.Y),float3.Cross(a.Z,b.Z)};
        var entry=0f;var exit=1f;var initiallyOverlapping=true;
        foreach(var raw in axes)
        {
            if(raw.LengthSquared()<1e-16f) continue;
            var axis=float3.Normalize(raw);
            var separation=float3.Dot(a.Center-b.Center,axis);
            var radius=Math.Abs(float3.Dot(a.X,axis))+Math.Abs(float3.Dot(a.Y,axis))+Math.Abs(float3.Dot(a.Z,axis))
                +Math.Abs(float3.Dot(b.X,axis))+Math.Abs(float3.Dot(b.Y,axis))+Math.Abs(float3.Dot(b.Z,axis));
            initiallyOverlapping &= Math.Abs(separation)<radius-.00001f;
            var velocity=float3.Dot(delta,axis);
            if(Math.Abs(velocity)<1e-8f)
            {
                if(Math.Abs(separation)>=radius-.00001f) return 1;
                continue;
            }
            var first=(-radius-separation)/velocity;var last=(radius-separation)/velocity;
            entry=Math.Max(entry,Math.Min(first,last));exit=Math.Min(exit,Math.Max(first,last));
            if(entry>exit || exit<=0) return 1;
        }
        // Existing intersections must not trap objects; allow dragging them back out.
        return initiallyOverlapping?1:entry;
    }
}
