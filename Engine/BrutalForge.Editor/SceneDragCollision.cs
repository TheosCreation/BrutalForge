using Brutal.Numerics;
using BrutalForge.Runtime.Documents;
using BrutalForge.Runtime.Scenes;

namespace BrutalForge.Editor;

/// <summary>
/// Temporary editor collision proxies for "stop movement at scene geometry". Queries never add bodies or components to
/// the authored scene. Objects with solid colliders collide as those colliders (mesh colliders as their triangles, or their
/// convex hull); objects without colliders as fitted boxes around their renderers. A blocked move slides along what it
/// hits, so dragging along a floor or into a wall keeps moving instead of sticking.
/// </summary>
internal static class SceneDragCollision
{
    /// <summary>A moving mesh with more triangles than this sweeps its fitted boxes instead (keeps dragging responsive).</summary>
    private const int MovingTriangleLimit = 1500;
    /// <summary>Gap kept from a surface after a hit, so the next move does not start touching it.</summary>
    private const float Skin = .0005f;

    /// <summary>A convex piece (box or triangle): its corners, face normals and edge directions, and its bounds.</summary>
    private sealed class Shape
    {
        public required float3[] Points;
        public required float3[] Normals;
        public required float3[] Edges;
        public float3 Min, Max;
        public static Shape Box(float3 center, float3 half, float4x4 world)
        {
            var c = float3.Transform(center, world);
            var x = float3.TransformNormal(new(half.X, 0, 0), world);
            var y = float3.TransformNormal(new(0, half.Y, 0), world);
            var z = float3.TransformNormal(new(0, 0, half.Z), world);
            var points = new float3[8];
            for (var i = 0; i < 8; i++)
                points[i] = c + ((i & 1) == 0 ? -x : x) + ((i & 2) == 0 ? -y : y) + ((i & 4) == 0 ? -z : z);
            return Bounded(new Shape { Points = points, Normals = [x, y, z], Edges = [x, y, z] });
        }
        public static Shape Triangle(float3 a, float3 b, float3 c) =>
            Bounded(new Shape { Points = [a, b, c], Normals = [float3.Cross(b - a, c - a)], Edges = [b - a, c - b, a - c] });
        private static Shape Bounded(Shape shape)
        {
            shape.Min = shape.Max = shape.Points[0];
            foreach (var point in shape.Points)
            {
                shape.Min = float3.Min(shape.Min, point);
                shape.Max = float3.Max(shape.Max, point);
            }
            return shape;
        }
    }

    /// <param name="geometry">Collision triangles of procedural geometry (CSG, terrain) without the moving objects, in the
    /// moving objects' space, three points per triangle.</param>
    /// <param name="geometryBounds">Local bounds of a moving object's procedural geometry (a CSG brush or terrain).</param>
    /// <param name="meshBoxes">Fitted boxes of a mesh asset by id, in mesh space, as <paramref name="rendererBoxes"/> uses.</param>
    /// <param name="meshTriangles">A mesh collider's collision triangles in mesh space (three points each), or null when
    /// unknown; <paramref name="meshBoxes"/> and the renderer bounds are the fallback.</param>
    /// <returns>How far the objects may move: <paramref name="delta"/> when nothing is in the way, otherwise up to the
    /// first contact and then along the surfaces hit.</returns>
    internal static float3 AllowedTranslation(AssetNode scene,AssetNode[] moving,float3 delta,Func<AssetNode,(float3 Min,float3 Max)?>? bounds=null,bool includeColliders=true,Func<AssetNode,(float3 Min,float3 Max)[]?>? rendererBoxes=null,
        IReadOnlyList<float3>? geometry=null,Func<AssetNode,(float3 Min,float3 Max)[]>? geometryBounds=null,Func<string,(float3 Min,float3 Max)[]?>? meshBoxes=null,
        Func<AssetNode,float3[]?>? meshTriangles=null)
    {
        if(delta.LengthSquared()<1e-12f) return delta;
        var movingNodes=moving.SelectMany(n=>n.DescendantsAndSelf("entity")).ToHashSet();
        var active=scene.DescendantsAndSelf("entity").Where(node=>!node.AncestorsAndSelf("entity").Any(n=>(bool?)n.Property("active")==false)).ToArray();
        var sources=new List<Shape>();
        foreach(var node in active.Where(movingNodes.Contains))
            Collect(node,true,sources,null);
        if(sources.Count==0) return delta;
        // Everything the move can reach: the moving shapes' bounds grown by the move's length (sliding never goes further).
        var reachMin=sources[0].Min;var reachMax=sources[0].Max;
        foreach(var source in sources){reachMin=float3.Min(reachMin,source.Min);reachMax=float3.Max(reachMax,source.Max);}
        var length=delta.Length()+Skin;
        reachMin-=new float3(length);reachMax+=new float3(length);
        bool Near(float3 min,float3 max)=>!(max.X<reachMin.X||max.Y<reachMin.Y||max.Z<reachMin.Z||min.X>reachMax.X||min.Y>reachMax.Y||min.Z>reachMax.Z);
        var obstacles=new List<Shape>();
        foreach(var node in active.Where(node=>!movingNodes.Contains(node)))
            Collect(node,false,obstacles,Near);
        if(geometry!=null)
            for(var i=0;i+2<geometry.Count;i+=3)
            {
                var (t0,t1,t2)=(geometry[i],geometry[i+1],geometry[i+2]);
                if(Near(float3.Min(t0,float3.Min(t1,t2)),float3.Max(t0,float3.Max(t1,t2))))
                    obstacles.Add(Shape.Triangle(t0,t1,t2));
            }
        obstacles.RemoveAll(shape=>!Near(shape.Min,shape.Max));
        return obstacles.Count==0 ? delta : Slide(sources,obstacles,delta);

        void Collect(AssetNode node,bool movingNode,List<Shape> target,Func<float3,float3,bool>? near)
        {
            var world=SceneDocument.World(node);
            void Box(float3 min,float3 max)=>target.Add(Shape.Box((min+max)*.5f,(max-min)*.5f,world));
            // A moving brush or terrain sweeps its own bounds; as an obstacle its triangles come from `geometry`.
            if(movingNode && geometryBounds?.Invoke(node) is { Length: > 0 } procedural)
                foreach(var box in procedural) Box(box.Min,box.Max);
            var colliders=includeColliders ? node.Children("collider").Where(c=>(bool?)c.Property("enabled")!=false && (bool?)c.Property("isTrigger")!=true && (bool?)c.Property("trigger")!=true).ToArray() : [];
            foreach(var collider in colliders)
            {
                if((string?)collider.Property("type")=="MeshCollider")
                {
                    // The collider's own shape, as the physics uses it: a tyre collides as a ring, not as its bounding box.
                    if(meshTriangles?.Invoke(collider) is { Length: >= 3 } local && (!movingNode || local.Length/3<=MovingTriangleLimit))
                    {
                        if(near!=null)
                        {
                            var min=new float3(float.PositiveInfinity);var max=new float3(float.NegativeInfinity);
                            foreach(var corner in Corners(local)){var p=float3.Transform(corner,world);min=float3.Min(min,p);max=float3.Max(max,p);}
                            if(!near(min,max)) continue;
                        }
                        for(var i=0;i+2<local.Length;i+=3)
                        {
                            var shape=Shape.Triangle(float3.Transform(local[i],world),float3.Transform(local[i+1],world),float3.Transform(local[i+2],world));
                            if(near==null || near(shape.Min,shape.Max)) target.Add(shape);
                        }
                    }
                    // Fallback: the mesh's fitted boxes (as a renderer of it), or its renderer bounds.
                    else if((string?)collider.Property("mesh") is { Length: > 0 } meshId && meshBoxes?.Invoke(meshId) is { Length: > 0 } fittedMesh)
                        foreach(var box in fittedMesh) Box(box.Min,box.Max);
                    else if(bounds?.Invoke(node) is { } mesh) Box(mesh.Min,mesh.Max);
                    continue;
                }
                var center=SceneDocument.Vector((string?)collider.Property("center"));
                var half=SceneDocument.Vector((string?)collider.Property("size"),float3.One)*.5f;
                if((string?)collider.Property("type") is "SphereCollider" or "CapsuleCollider")
                {
                    var radius=(float?)collider.Property("radius")??.5f;half=new(radius);
                    if((string?)collider.Property("type")=="CapsuleCollider") half[Math.Clamp((int?)collider.Property("axis")??1,0,2)]=Math.Max(radius,((float?)collider.Property("height")??2)*.5f);
                }
                target.Add(Shape.Box(center,half,world));
            }
            // Solid colliders are the object's collision shape; renderers stand in only for objects without them.
            if(colliders.Length>0) return;
            if(node.Children("component").Any(c=>(string?)c.Property("type") is "Engine.Mesh" or "Engine.PrimitiveMesh" && (bool?)c.Property("enabled")!=false))
                target.Add(Shape.Box(float3.Zero,new(.5f),world));
            else if(rendererBoxes?.Invoke(node) is { } fitted)
                foreach(var box in fitted) Box(box.Min,box.Max);
            else if((node.Child("render") != null || node.Children("component").Any(c=>(string?)c.Property("type")=="Engine.Renderer" && (bool?)c.Property("enabled")!=false)) && bounds?.Invoke(node) is { } rendered)
                Box(rendered.Min,rendered.Max);
        }
    }

    /// <summary>
    /// How much of <paramref name="delta"/> itself <see cref="AllowedTranslation"/> allows: 1 when nothing is in the way,
    /// otherwise the allowed move projected on <paramref name="delta"/> (sliding sideways counts for nothing).
    /// </summary>
    internal static float AllowedFraction(AssetNode scene,AssetNode[] moving,float3 delta,Func<AssetNode,(float3 Min,float3 Max)?>? bounds=null,bool includeColliders=true,Func<AssetNode,(float3 Min,float3 Max)[]?>? rendererBoxes=null,
        IReadOnlyList<float3>? geometry=null,Func<AssetNode,(float3 Min,float3 Max)[]>? geometryBounds=null,Func<string,(float3 Min,float3 Max)[]?>? meshBoxes=null,
        Func<AssetNode,float3[]?>? meshTriangles=null)
    {
        var moved=AllowedTranslation(scene,moving,delta,bounds,includeColliders,rendererBoxes,geometry,geometryBounds,meshBoxes,meshTriangles);
        return moved==delta ? 1 : delta.LengthSquared()<1e-12f ? 1 : float3.Dot(moved,delta)/delta.LengthSquared();
    }

    /// <summary>The 8 corners of the bounds of mesh-space points.</summary>
    private static IEnumerable<float3> Corners(float3[] points)
    {
        var min=points[0];var max=points[0];
        foreach(var point in points){min=float3.Min(min,point);max=float3.Max(max,point);}
        for(var i=0;i<8;i++) yield return new((i&1)==0?min.X:max.X,(i&2)==0?min.Y:max.Y,(i&4)==0?min.Z:max.Z);
    }

    /// <summary>Moves up to the first contact, then slides the rest of the move along the surfaces hit (at most a few).</summary>
    private static float3 Slide(List<Shape> sources,List<Shape> obstacles,float3 delta)
    {
        var moved=float3.Zero;var remaining=delta;
        Span<float3> planes=stackalloc float3[4];var planeCount=0;
        for(var iteration=0;iteration<4 && remaining.LengthSquared()>1e-12f;iteration++)
        {
            if(!Earliest(sources,obstacles,moved,remaining,out var time,out var normal))
            {
                moved+=remaining;
                return moved;
            }
            // Stop Skin short of the surface along its normal.
            var into=-float3.Dot(remaining,normal);
            var safe=into>1e-9f ? Math.Max(0,time-Skin/into) : time;
            moved+=remaining*safe;
            remaining*=1-safe;
            // Slide: drop the part of the move into the surface, and keep out of the earlier ones (along their crease).
            remaining-=normal*Math.Min(0,float3.Dot(remaining,normal));
            for(var i=0;i<planeCount;i++)
            {
                if(float3.Dot(remaining,planes[i])>=-1e-7f) continue;
                var crease=float3.Cross(normal,planes[i]);
                remaining=crease.LengthSquared()<1e-10f ? float3.Zero : float3.Normalize(crease)*float3.Dot(remaining,float3.Normalize(crease));
            }
            if(planeCount<planes.Length) planes[planeCount++]=normal;
        }
        return moved;
    }

    /// <summary>The first contact of the moving shapes (already moved by <paramref name="offset"/>) along <paramref name="delta"/>.</summary>
    private static bool Earliest(List<Shape> sources,List<Shape> obstacles,float3 offset,float3 delta,out float time,out float3 normal)
    {
        time=float.PositiveInfinity;normal=float3.Zero;
        var low=float3.Min(float3.Zero,delta)-new float3(Skin);var high=float3.Max(float3.Zero,delta)+new float3(Skin);
        foreach(var source in sources)
        {
            var min=source.Min+offset+low;var max=source.Max+offset+high;
            foreach(var obstacle in obstacles)
            {
                if(obstacle.Max.X<min.X||obstacle.Max.Y<min.Y||obstacle.Max.Z<min.Z||obstacle.Min.X>max.X||obstacle.Min.Y>max.Y||obstacle.Min.Z>max.Z) continue;
                if(Sweep(source,offset,obstacle,delta,out var t,out var n) && t<time){time=t;normal=n;}
            }
        }
        return normal!=float3.Zero;
    }

    /// <summary>
    /// Separating axis sweep of two convex pieces: the fraction of <paramref name="delta"/> at which the moving piece
    /// first touches the still one, and the contact normal (pointing back at the moving piece). Pieces that already
    /// overlap never block, so objects placed intersecting can always be dragged back out.
    /// </summary>
    private static bool Sweep(Shape a,float3 offset,Shape b,float3 delta,out float time,out float3 normal)
    {
        time=0;normal=float3.Zero;
        var entry=float.NegativeInfinity;var exit=1f;var overlapping=true;
        bool Axis(float3 raw,ref float entry,ref float exit,ref float3 normal,ref bool overlapping)
        {
            if(raw.LengthSquared()<1e-14f) return true;
            var axis=float3.Normalize(raw);
            float aMin=float.PositiveInfinity,aMax=float.NegativeInfinity,bMin=float.PositiveInfinity,bMax=float.NegativeInfinity;
            var shift=float3.Dot(offset,axis);
            foreach(var p in a.Points){var d=float3.Dot(p,axis)+shift;aMin=Math.Min(aMin,d);aMax=Math.Max(aMax,d);}
            foreach(var p in b.Points){var d=float3.Dot(p,axis);bMin=Math.Min(bMin,d);bMax=Math.Max(bMax,d);}
            overlapping&=aMax>bMin+.00001f&&aMin<bMax-.00001f;
            var velocity=float3.Dot(delta,axis);
            if(Math.Abs(velocity)<1e-9f)
                return !(aMax<=bMin+.00001f||aMin>=bMax-.00001f);
            float first,last;float3 facing;
            if(velocity>0){first=(bMin-aMax)/velocity;last=(bMax-aMin)/velocity;facing=-axis;}
            else{first=(bMax-aMin)/velocity;last=(bMin-aMax)/velocity;facing=axis;}
            if(first>entry){entry=first;normal=facing;}
            exit=Math.Min(exit,last);
            return entry<=exit && exit>0;
        }
        foreach(var axis in a.Normals) if(!Axis(axis,ref entry,ref exit,ref normal,ref overlapping)) return false;
        foreach(var axis in b.Normals) if(!Axis(axis,ref entry,ref exit,ref normal,ref overlapping)) return false;
        foreach(var edgeA in a.Edges) foreach(var edgeB in b.Edges)
            if(!Axis(float3.Cross(edgeA,edgeB),ref entry,ref exit,ref normal,ref overlapping)) return false;
        if(overlapping || normal==float3.Zero || entry>1) return false;
        time=Math.Max(0,entry);
        return true;
    }
}
