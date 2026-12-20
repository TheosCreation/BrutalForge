using System.Globalization;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Brutal.Numerics;
using BrutalForge.Runtime.Documents;
using BrutalForge.Runtime.Assets;

namespace BrutalForge.Runtime.Scenes;

/// <summary>Camera-independent box tessellation with shared-material voxel-corner or smooth vertex occlusion.</summary>
internal static class PrimitiveSceneGeometry
{
    [StructLayout(LayoutKind.Sequential)]
    internal readonly record struct Vertex(float3 Position,float3 Normal,float3 Color,float Alpha,float3 Emission,float Surface,float AmbientVisibility,float3 OcclusionTint,float OcclusionStrength,float OcclusionSteps,float3 Illumination=default,float2 UV=default,float Textured=0);
    private sealed record Instance(AssetNode Entity,float4x4 World,float4 Color,float3 Emission,int Surface,VertexOcclusionSettings Occlusion);
    private sealed record RenderInstance(AssetNode Entity,GameMesh Mesh,uint[] Indices,float4x4 World,float4 Color,float3 Emission,string? Texture);
    private sealed record SceneLight(float3 Position,float3 Direction,float3 Color,float Range,LightKind Kind,float Cone);
    private sealed record Lighting(SceneLight[] Lights);
    private sealed record BoundaryInstance(ISceneBoundary Solid, float4 Color, float3 Emission, int Surface, VertexOcclusionSettings Occlusion)
    {
        public string? Texture { get; init; }
        public SceneTextureProjection? Projection { get; init; }
        public float4 TextureST { get; init; }
        /// <summary>Samples at mesh vertices instead of a face grid (set for the largest surfaces of a level over budget).</summary>
        public bool PerVertex { get; init; }
        public float Area { get; } = Solid.Polygons.Sum(polygon =>
        {
            var sum = float3.Zero;
            for (var i = 1; i + 1 < polygon.Vertices.Length; i++) sum += float3.Cross(polygon.Vertices[i] - polygon.Vertices[0], polygon.Vertices[i + 1] - polygon.Vertices[0]);
            return sum.Length() * .5f;
        });
    }
    private readonly record struct Occluder(float4x4 Inverse,float3 Min,float3 Max,bool Valid, BoundaryOcclusionMesh? Mesh = null);
    internal readonly record struct DrawRange(int First,int Count,string? Texture,bool Transparent,bool Cull);
    internal sealed record Geometry(Vertex[] Vertices,int OpaqueVertexCount,DrawRange[] Ranges, Geometry? Environment = null);
    private sealed record PendingBake(CancellationTokenSource Cancellation,Task<Geometry> Work);
    private sealed class Cache
    {
        internal Instance[] Instances=[];
        internal RenderInstance[] Renders=[];
        internal BoundaryInstance[] Boundaries=[];
        internal readonly Dictionary<string,GameMesh> Meshes=new(StringComparer.Ordinal);
        internal readonly Dictionary<AssetNode,(string Text,float Height,GameMesh Mesh)> Displays=[];
        internal Lighting? Lighting;
        internal Geometry Geometry=new([],0,[]);
        internal Geometry? StaticGeometry;
        internal Vertex[] Stream = [];
        internal PendingBake? Pending;
    }
    private static readonly ConditionalWeakTable<AssetNode,Cache> caches=new();
    private static readonly (int A,int B,int C,int D)[] faces=[(0,2,3,1),(4,5,7,6),(0,4,6,2),(1,3,7,5),(0,1,5,4),(2,6,7,3)];
    private static readonly float3[] samples=Enumerable.Range(0,24).Select(i=>
    {
        var radius=MathF.Sqrt((i+.5f)/24);var angle=i*2.39996323f;
        return new float3(radius*MathF.Cos(angle),radius*MathF.Sin(angle),MathF.Sqrt(1-radius*radius));
    }).ToArray();

    internal static Geometry Get(SceneDocument scene,bool backgroundUpdates=false,PrimitiveMaterialLibrary? materials=null)
    {
        materials ??= scene.Materials;
        var cache=caches.GetValue(scene.Root,_=>new Cache());
        var stream = scene.BakedOcclusionOnly && backgroundUpdates ? cache : null;
        var shared=new Dictionary<string,GameMaterial>(StringComparer.Ordinal);
        var instances=new List<Instance>();
        foreach(var entity in scene.Entities.Where(e=>e.AncestorsAndSelf("entity").All(a=>(bool?)a.Property("active")!=false)))
        {
            var mesh=entity.Children("component").FirstOrDefault(c=>(string?)c.Property("type") is "Engine.Mesh" or "Engine.PrimitiveMesh" && (bool?)c.Property("enabled")!=false);
            if(mesh==null) continue;
            string? Read(string name)=>mesh.Children("property").FirstOrDefault(p=>(string?)p.Property("name")==name)?.Value;
            var materialField=mesh.Children("property").FirstOrDefault(p=>(string?)p.Property("name")=="material");
            var materialId=(string?)materialField?.Property("ref") ?? materialField?.Value ?? "";
            GameMaterial material;
            if(materialId.Length>0)
            {
                if(materials==null) throw new InvalidDataException("No material library is bound to this scene.");
                if(!shared.TryGetValue(materialId,out material!)) shared[materialId]=material=materials.Load(materialId);
            }
            else
            {
                // Legacy scenes retain their old surface colors until assigned a shared material.
                var color=SceneDocument.Vector(Read("color"),new(.65f));
                material=new GameMaterial { Color=new(color,1),Emission=SceneDocument.Vector(Read("emission")),PrimitiveSurface=Read("surface")??"Plain" };
            }
            instances.Add(new(entity,SceneDocument.World(entity),material.Color,material.Emission,
                material.PrimitiveSurface switch {"Carpet"=>1,"Wallpaper"=>2,"Ceiling"=>3,"Wood"=>4,_=>0},material.Occlusion));
        }
        var renders=new List<RenderInstance>();
        foreach (var entity in scene.Entities.Where(EntityEnabled))
        foreach (var component in entity.Children("component").Where(node => (string?)node.Property("type") == "Engine.SevenSegmentDisplay" && (bool?)node.Property("enabled") != false))
        {
            var display = ComponentDocument.Load<SevenSegmentDisplay>(component);
            if (!cache.Displays.TryGetValue(component, out var cached) || cached.Text != display.Text || cached.Height != display.Height)
                cache.Displays[component] = cached = (display.Text, display.Height, SevenSegmentDisplay.CreateMesh(display.Text, display.Height));
            var color = new float4(display.Color.R, display.Color.G, display.Color.B, display.Color.A);
            renders.Add(new(entity,cached.Mesh,cached.Mesh.Parts[0],entity.Transform.WorldMatrix,color,new float3(color.X,color.Y,color.Z)*Math.Max(0,display.Brightness),null));
        }
        if(materials!=null)
        foreach(var entity in scene.Entities.Where(EntityEnabled))
        foreach(var render in entity.Children("render").Where(render=>(bool?)render.Property("enabled")!=false))
        {
            var meshId=(string?)render.Property("mesh")??"";
            if(meshId.Length==0) continue;
            if(!scene.RuntimeMeshes.TryGetValue(meshId,out var mesh) && !cache.Meshes.TryGetValue(meshId,out mesh))
                cache.Meshes[meshId]=mesh=GameMesh.Load(materials.Catalog.PathFor(meshId));
            var materialIds=render.Children("material").Select(material=>(string?)material.Property("ref")??"").ToArray();
            for(var part=0;part<mesh.Parts.Length;part++)
            {
                var indices=mesh.Parts[part];
                if(indices.Length==0) continue;
                var materialId=materialIds.ElementAtOrDefault(part)??"";
                GameMaterial material;
                if(materialId.Length==0) material=new GameMaterial();
                else if(!shared.TryGetValue(materialId,out material!)) shared[materialId]=material=materials.Load(materialId);
                renders.Add(new(entity,mesh,indices,SceneDocument.World(entity),material.Color,material.Emission,
                    material.Diffuse==null ? null : materials.Catalog.Resolve(material.Diffuse)));
            }
        }
        var boundaries = SceneGeometryExtensions.GetParts(scene).Select(part =>
        {
            GameMaterial material;
            if (string.IsNullOrEmpty(part.MaterialId)) material = new GameMaterial();
            else if (!shared.TryGetValue(part.MaterialId, out material!))
                shared[part.MaterialId] = material = materials?.Load(part.MaterialId)
                    ?? throw new InvalidDataException("No material library is bound to this scene.");
            return new BoundaryInstance(part.Solid, material.Color, material.Emission,
                material.PrimitiveSurface switch { "Carpet" => 1, "Wallpaper" => 2, "Ceiling" => 3, "Wood" => 4, _ => 0 }, material.Occlusion)
            {
                Texture = material.Diffuse != null && part.Projection != null ? materials!.Catalog.Resolve(material.Diffuse) : null,
                Projection = part.Projection,
                TextureST = material.TextureST
            };
        }).ToArray();
        var lights=scene.Entities.Where(EntityEnabled).SelectMany(entity=>entity.Children("component")
            .Where(c=>(string?)c.Property("type")=="Engine.Light" && (bool?)c.Property("enabled")!=false)
            .Select(c=>
            {
                var light=ComponentDocument.Load<Light>(c);
                var world=SceneDocument.World(entity);
                return new SceneLight(world.Translation,float3.Normalize(float3.TransformNormal(float3.UnitZ,world)),
                    new float3(light.Color.R,light.Color.G,light.Color.B)*Math.Max(0,light.Intensity),Math.Max(.01f,light.Range),light.Kind,
                    MathF.Cos(Math.Clamp(light.SpotAngle,1,179)*MathF.PI/360));
            })).ToArray();
        var lighting=new Lighting(lights);
        if(instances.SequenceEqual(cache.Instances) && renders.SequenceEqual(cache.Renders) && boundaries.SequenceEqual(cache.Boundaries) && cache.Lighting is { } priorLighting
            && lighting.Lights.SequenceEqual(priorLighting.Lights))
        {
            if(cache.Pending is { } pending && (!backgroundUpdates || pending.Work.IsCompleted))
            {
                cache.Pending=null;
                try {cache.StaticGeometry=pending.Work.GetAwaiter().GetResult();cache.Geometry=Merge(cache.StaticGeometry,BuildRenders(cache.Renders,stream));}
                finally {pending.Cancellation.Dispose();}
            }
            return cache.Geometry;
        }
        // Imported meshes do not participate in baked occlusion. Moving a handle or door
        // must not rebake the unchanged primitive/CSG environment.
        if (cache.StaticGeometry != null && instances.SequenceEqual(cache.Instances) && boundaries.SequenceEqual(cache.Boundaries)
            && cache.Lighting is { } staticLighting && lighting.Lights.SequenceEqual(staticLighting.Lights))
        {
            if (cache.Pending is { } finished && finished.Work.IsCompleted)
            {
                cache.Pending = null;
                try { cache.StaticGeometry = finished.Work.GetAwaiter().GetResult(); }
                finally { finished.Cancellation.Dispose(); }
            }
            cache.Renders = renders.ToArray();
            cache.Geometry = Merge(cache.StaticGeometry, BuildRenders(cache.Renders, stream));
            return cache.Geometry;
        }
        if(cache.Pending is { } previous)
        {
            cache.Pending=null;
            previous.Cancellation.Cancel();
            _=previous.Work.ContinueWith(task=>{_=task.Exception;previous.Cancellation.Dispose();},TaskScheduler.Default);
        }
        var current=instances.ToArray();
        var currentRenders=renders.ToArray();
        string? artifact = null;
        var textures=boundaries.Select(b=>b.Texture).OfType<string>().Distinct(StringComparer.Ordinal).ToArray();
        if (materials != null)
        {
            var signature = string.Join("|", current.Select(v => $"{v.World}:{v.Color}:{v.Emission}:{v.Surface}:{v.Occlusion}"))
                + string.Join("|", boundaries.Select(v => $"{v.Color}:{v.Emission}:{v.Surface}:{v.Occlusion}:" + string.Join(";", v.Solid.Polygons.SelectMany(p => p.Vertices))))
                + string.Join("|", lighting.Lights.Select(l => l.ToString()));
            if (textures.Length>0)
                signature+="|projected:"+string.Join("|",boundaries.Select(b=>b.Texture==null ? "" :
                    $"{Path.GetRelativePath(materials.Catalog.Root,b.Texture).Replace('\\','/')}:{b.Projection}:{b.TextureST}"));
            artifact = PrimitiveOcclusionCache.PathFor(materials.Catalog.Root, signature);
            if (PrimitiveOcclusionCache.Read(artifact,textures) is { } saved)
            {
                cache.Instances=current; cache.Renders=currentRenders; cache.Boundaries=boundaries; cache.Lighting=lighting;
                cache.StaticGeometry=saved;
                cache.Geometry=Merge(saved,BuildRenders(currentRenders,stream));
                return cache.Geometry;
            }
        }
        if (scene.BakedOcclusionOnly)
        {
            cache.Instances=current; cache.Renders=currentRenders; cache.Boundaries=boundaries; cache.Lighting=lighting;
            cache.StaticGeometry=Bake(current,boundaries,[],lighting,preview:true);
            cache.Geometry=Merge(cache.StaticGeometry,BuildRenders(currentRenders,stream));
            BrutalForge.Runtime.Logging.DebugConsole.Runtime.Warning($"Saved vertex lighting is missing or stale. Save this scene in the editor to bake occlusion before playing.");
            return cache.Geometry;
        }
        var occluders=current.Select(instance=>
        {
            var points=Corners(instance.World);
            var min=points.Aggregate(new float3(float.PositiveInfinity),float3.Min);
            var max=points.Aggregate(new float3(float.NegativeInfinity),float3.Max);
            var valid=float4x4.Invert(instance.World,out var inverse);
            return new Occluder(inverse,min,max,valid && instance.Color.W >= .999f);
        }).ToArray();
        occluders = occluders.Concat(boundaries.Select(part =>
        {
            var mesh = new BoundaryOcclusionMesh(part.Solid.Triangulate());
            return new Occluder(default, mesh.Min, mesh.Max, mesh.Valid, mesh);
        })).ToArray();
        Geometry BakeAndSave(CancellationToken cancellation = default,int maximumParallelism=-1)
        {
            var result = Bake(current,boundaries,occluders,lighting,cancellation,maximumParallelism:maximumParallelism);
            cancellation.ThrowIfCancellationRequested();
            if (artifact != null) PrimitiveOcclusionCache.Write(artifact,result,textures);
            return result;
        }
        var hadGeometry=cache.Instances.Length>0 || cache.Renders.Length>0 || cache.Boundaries.Length>0;
        var sameShape = current.Length==cache.Instances.Length && current.Zip(cache.Instances).All(pair=>pair.First.Entity==pair.Second.Entity && pair.First.World==pair.Second.World)
            && currentRenders.Length==cache.Renders.Length && currentRenders.Zip(cache.Renders).All(pair=>pair.First.Entity==pair.Second.Entity && pair.First.World==pair.Second.World && ReferenceEquals(pair.First.Mesh,pair.Second.Mesh) && ReferenceEquals(pair.First.Indices,pair.Second.Indices))
            && boundaries.Length==cache.Boundaries.Length && boundaries.Zip(cache.Boundaries).All(pair=>ReferenceEquals(pair.First.Solid,pair.Second.Solid));
        cache.Instances=current;
        cache.Renders=currentRenders;
        cache.Boundaries=boundaries;
        cache.Lighting=lighting;
        if(backgroundUpdates)
        {
            // Transform edits show immediately; expensive ambient visibility refreshes on workers.
            // Keep the last shaded result during material-only rebakes. Geometry edits still preview immediately.
            if (!hadGeometry || !sameShape || cache.StaticGeometry == null) cache.StaticGeometry=Bake(current,boundaries,occluders,lighting,preview:true);
            var cancellation=new CancellationTokenSource();
            cache.Pending=new(cancellation,Task.Run(() =>
                BakeAndSave(cancellation.Token, BackgroundBakeParallelism()),cancellation.Token));
        }
        else cache.StaticGeometry=BakeAndSave();
        cache.Geometry = Merge(cache.StaticGeometry,BuildRenders(currentRenders,stream));
        return cache.Geometry;
    }

    internal static void TransferCache(AssetNode source,AssetNode target)
    {
        if(caches.TryGetValue(source,out var cache)) caches.Add(target,cache);
    }

    private static Geometry Merge(Geometry environment, Geometry meshes)
    {
        if (meshes.Vertices.Length == 0) return environment;
        if (environment.Vertices.Length == 0) return meshes;
        return meshes with { Environment = environment };
    }

    private static int BackgroundBakeParallelism() => Math.Max(1, Environment.ProcessorCount / 2);

    private static Geometry Bake(Instance[] instances,BoundaryInstance[] boundaries,Occluder[] occluders,Lighting lighting,CancellationToken cancellation=default,bool preview=false,int maximumParallelism=-1)
    {
        var boundaryOffset=instances.Length;
        // Face-grid sampling of every surface can exceed memory and the cache's vertex limit on very large levels (huge
        // terrains, kilometre-long roads): the largest surfaces sample per mesh vertex until the grid fits the budget.
        var gridSamples=boundaries.Sum(b=>(double)b.Area/(b.Occlusion.CellSize*b.Occlusion.CellSize));
        if (gridSamples>MaxBoundarySamples)
        {
            boundaries=[.. boundaries];
            foreach (var index in Enumerable.Range(0,boundaries.Length).OrderByDescending(i=>boundaries[i].Area/(boundaries[i].Occlusion.CellSize*boundaries[i].Occlusion.CellSize)))
            {
                if (gridSamples<=MaxBoundarySamples) break;
                var part=boundaries[index];
                gridSamples-=part.Area/(part.Occlusion.CellSize*part.Occlusion.CellSize);
                boundaries[index]=part with { PerVertex=true };
            }
        }
        var meshes=new Vertex[boundaryOffset+boundaries.Length][];
        Parallel.For(0,meshes.Length,new ParallelOptions {CancellationToken=cancellation,MaxDegreeOfParallelism=maximumParallelism},
            index=>
            {
                if (index < instances.Length)
                {
                    var instance = instances[index];
                    if (preview) instance = instance with { Occlusion = instance.Occlusion with { Strength = 0 } };
                    meshes[index] = Build(instance,index,occluders,lighting,cancellation,preview);
                }
                else
                {
                    var part = boundaries[index-boundaryOffset];
                    if (preview) part = part with { Occlusion = part.Occlusion with { Strength = 0 } };
                    meshes[index] = BuildBoundary(part,occluders,lighting,cancellation,preview);
                }
            });
        float Alpha(int index)=>index<boundaryOffset ? instances[index].Color.W : boundaries[index-boundaryOffset].Color.W;
        string? Texture(int index)=>index<boundaryOffset ? null : boundaries[index-boundaryOffset].Texture;
        var ordered=meshes.Select((vertices,index)=>(Vertices:vertices,Index:index)).OrderBy(item=>Alpha(item.Index)<.999f).ThenBy(item=>Texture(item.Index),StringComparer.Ordinal).ToArray();
        var vertices=new List<Vertex>();
        var ranges=new List<DrawRange>();
        foreach(var group in ordered.GroupBy(item=>(Transparent:Alpha(item.Index)<.999f,Texture:Texture(item.Index))))
        {
            var first=vertices.Count;
            foreach(var item in group) vertices.AddRange(item.Vertices);
            ranges.Add(new(first,vertices.Count-first,group.Key.Texture,group.Key.Transparent,true));
        }
        var opaque=ranges.Where(range=>!range.Transparent).Sum(range=>range.Count);
        return new Geometry(vertices.ToArray(),opaque,ranges.ToArray());
    }

    // Imported meshes never participate in the lighting bake. Write each part directly into its
    // final draw range, avoiding a per-part array and several full copies on every animation tick.
    private static Geometry BuildRenders(RenderInstance[] renders, Cache? stream)
    {
        var parts = new List<(RenderInstance Render, float4x4 Normal, int Offset)>(renders.Length);
        var ranges = new List<DrawRange>();
        var count = 0;
        var opaque = 0;
        foreach (var render in renders.OrderBy(r => r.Color.W < .999f).ThenBy(r => r.Texture, StringComparer.Ordinal))
        {
            if (!float4x4.Invert(render.World, out var inverse)) continue;
            var transparent = render.Color.W < .999f;
            if (ranges.Count == 0 || ranges[^1].Texture != render.Texture || ranges[^1].Transparent != transparent)
                ranges.Add(new(count, 0, render.Texture, transparent, false));
            parts.Add((render, float4x4.Transpose(inverse), count));
            count += render.Indices.Length;
            ranges[^1] = ranges[^1] with { Count = count - ranges[^1].First };
            if (!transparent) opaque = count;
        }
        // Only the running player's upload path consumes and releases vertex data immediately.
        // Editor and synchronous bake callers retain independent snapshots.
        var vertices = stream != null && stream.Stream.Length == count ? stream.Stream : new Vertex[count];
        if (stream != null) stream.Stream = vertices;
        Parallel.For(0, parts.Count, i =>
        {
            var (render, normal, offset) = parts[i];
            BuildRender(render, normal, vertices.AsSpan(offset, render.Indices.Length));
        });
        return new(vertices, opaque, ranges.ToArray());
    }

    private static void BuildRender(RenderInstance instance, float4x4 normalMatrix, Span<Vertex> result)
    {
        var clockwise=instance.World.GetDeterminant()>0;
        for(var triangle=0;triangle<instance.Indices.Length;triangle+=3)
        for(var corner=0;corner<3;corner++)
        {
            var sourceCorner=clockwise && corner>0 ? 3-corner : corner;
            var source=instance.Mesh.Vertices[instance.Indices[triangle+sourceCorner]];
            var position=float3.Transform(source.Position,instance.World);
            var normal=float3.Normalize(float3.TransformNormal(source.Normal,normalMatrix));
            var color=source.Color*new float3(instance.Color.X,instance.Color.Y,instance.Color.Z);
            result[triangle+corner]=new(position,normal,color,instance.Color.W,instance.Emission,0,1,float3.One,0,0,default,new(source.UV.X,1-source.UV.Y),instance.Texture==null ? 0 : 1);
        }
    }

    private static float3[] Corners(float4x4 world)=>Enumerable.Range(0,8).Select(i=>float3.Transform(new float3(
        (i&1)==0?-.5f:.5f,(i&2)==0?-.5f:.5f,(i&4)==0?-.5f:.5f),world)).ToArray();

    private static Vertex[] Build(Instance instance,int index,Occluder[] occluders,Lighting lighting,CancellationToken cancellation=default,bool preview=false)
    {
        var points=Corners(instance.World);var vertices=new List<Vertex>();
        foreach(var face in faces)
        {
            cancellation.ThrowIfCancellationRequested();
            var a=points[face.A];var b=points[face.B];var d=points[face.D];
            var cross=float3.Cross(b-a,d-a);
            if(cross.LengthSquared()<1e-12f) continue;
            var normal=float3.Normalize(cross);
            // Refine large faces so contact shading can appear between the original box corners.
            var settings=instance.Occlusion;
            var enabled=settings.Style!=VertexOcclusionStyle.Off && settings.Strength>0 || lighting.Lights.Length>0 && !preview;
            var spacing=settings.CellSize;
            var nx=enabled?Math.Clamp((int)MathF.Ceiling((b-a).Length()/spacing),1,128):1;
            var ny=enabled?Math.Clamp((int)MathF.Ceiling((d-a).Length()/spacing),1,128):1;
            var grid=new Vertex[(nx+1)*(ny+1)];
            var tangent=float3.Normalize(float3.Cross(Math.Abs(normal.Y)<.9f?float3.UnitY:float3.UnitX,normal));
            var bitangent=float3.Cross(normal,tangent);
            for(var x=0;x<=nx;x++) for(var y=0;y<=ny;y++)
            {
                if(y==0) cancellation.ThrowIfCancellationRequested();
                var p=a+(b-a)*(x/(float)nx)+(d-a)*(y/(float)ny);
                var visibility=settings.Style==VertexOcclusionStyle.Blocky
                    ? BlockVisibility(p,normal,tangent,bitangent,settings,index,occluders)
                    : settings.Style==VertexOcclusionStyle.Off ? 1 : Visibility(p,normal,tangent,bitangent,settings,index,occluders);
                grid[x*(ny+1)+y]=new(p,normal,new(instance.Color.X,instance.Color.Y,instance.Color.Z),instance.Color.W,instance.Emission,instance.Surface,visibility,settings.Tint,settings.Strength,settings.Style==VertexOcclusionStyle.Blocky?settings.Levels:0,Illumination(p,normal,index,occluders,lighting,preview));
            }
            for(var x=0;x<nx;x++) for(var y=0;y<ny;y++)
            {
                var p=grid[x*(ny+1)+y];var q=grid[(x+1)*(ny+1)+y];var r=grid[(x+1)*(ny+1)+y+1];var s=grid[x*(ny+1)+y+1];
                // Pick the diagonal from corner light values, as with voxel face triangulation.
                if(p.AmbientVisibility+r.AmbientVisibility>q.AmbientVisibility+s.AmbientVisibility)
                {vertices.Add(p);vertices.Add(q);vertices.Add(s);vertices.Add(q);vertices.Add(r);vertices.Add(s);}
                else {vertices.Add(p);vertices.Add(q);vertices.Add(r);vertices.Add(p);vertices.Add(r);vertices.Add(s);}
            }
        }
        return vertices.ToArray();
    }

    /// <summary>Face-grid samples a whole scene's boundary surfaces may take (a few hundred MB of vertices) before its largest surfaces sample per vertex.</summary>
    internal const double MaxBoundarySamples=500_000;

    private static Vertex[] BuildBoundary(BoundaryInstance part, Occluder[] occluders, Lighting lighting, CancellationToken cancellation,bool preview=false)
    {
        var settings=part.Occlusion;
        var enabled=settings.Style!=VertexOcclusionStyle.Off && settings.Strength>0 || lighting.Lights.Length>0 && !preview;
        var polygons=part.Solid.Polygons;
        var meshes=new Vertex[polygons.Count][];
        var perVertex=part.PerVertex;
        var cellSize=settings.CellSize;
        Parallel.For(0,polygons.Count,new ParallelOptions { CancellationToken=cancellation },index=>
        {
            var polygon=polygons[index];
            var normal=polygon.PlaneNormal;
            var tangent=float3.Normalize(float3.Cross(Math.Abs(normal.Y)<.9f ? float3.UnitY : float3.UnitX,normal));
            var bitangent=float3.Cross(normal,tangent);
            var plane=normal*polygon.PlaneD;
            var loop=polygon.Vertices.Select(p=>new float2(float3.Dot(p,tangent),float3.Dot(p,bitangent))).ToList();
            var vertices=new List<Vertex>();
            var samples=new Dictionary<(int,int),Vertex>();
            if (!enabled || perVertex)
            {
                var corners=new Dictionary<float3,Vertex>();
                for (var i=1;i+1<polygon.Vertices.Length;i++)
                    foreach (var point in new[] { polygon.Vertices[0],polygon.Vertices[i],polygon.Vertices[i+1] })
                    {
                        if (!corners.TryGetValue(point,out var corner))
                        {
                            var visibility=!enabled || settings.Style==VertexOcclusionStyle.Off ? 1 : settings.Style==VertexOcclusionStyle.Blocky
                                ? BlockVisibility(point,normal,tangent,bitangent,settings,-1,occluders)
                                : Visibility(point,normal,tangent,bitangent,settings,-1,occluders);
                            corners[point]=corner=VertexAt(point,visibility,Illumination(point,normal,-1,occluders,lighting,preview));
                        }
                        vertices.Add(corner);
                    }
            }
            else
            {
                // Use a regular face grid, as primitive boxes do. Clip that grid to the final CSG boundary.
                // Original boolean triangulation must not determine AO sampling or interpolation diagonals.
                var spacing=cellSize;
                var minX=(int)MathF.Floor(loop.Min(p=>p.X)/spacing);
                var minY=(int)MathF.Floor(loop.Min(p=>p.Y)/spacing);
                var maxX=(int)MathF.Ceiling(loop.Max(p=>p.X)/spacing);
                var maxY=(int)MathF.Ceiling(loop.Max(p=>p.Y)/spacing);
                for (var x=minX;x<maxX;x++)
                {
                    cancellation.ThrowIfCancellationRequested();
                    for (var y=minY;y<maxY;y++)
                    {
                        var clipped=Clip(Clip(Clip(Clip(loop,0,x*spacing,true),0,(x+1)*spacing,false),1,y*spacing,true),1,(y+1)*spacing,false);
                        if (clipped.Count<3) continue;
                        var p=Sample(x,y); var q=Sample(x+1,y); var r=Sample(x+1,y+1); var t=Sample(x,y+1);
                        var uv=new float2(x*spacing,y*spacing);
                        if (p.AmbientVisibility+r.AmbientVisibility>q.AmbientVisibility+t.AmbientVisibility)
                        {
                            Emit(clipped,uv,uv+new float2(spacing,0),uv+new float2(0,spacing),p,q,t);
                            Emit(clipped,uv+new float2(spacing,0),uv+new float2(spacing),uv+new float2(0,spacing),q,r,t);
                        }
                        else
                        {
                            Emit(clipped,uv,uv+new float2(spacing,0),uv+new float2(spacing),p,q,r);
                            Emit(clipped,uv,uv+new float2(spacing),uv+new float2(0,spacing),p,r,t);
                        }
                    }
                }
            }
            meshes[index]=vertices.ToArray();
            Vertex VertexAt(float3 point,float visibility,float3 illumination=default)
            {
                var uv=float2.Zero;
                if(part.Texture!=null && part.Projection is { } projection)
                {
                    var st=part.TextureST;
                    var projected=projection.Project(point,normal);
                    uv=new float2(projected.X*st.X+st.Z,1-(projected.Y*st.Y+st.W));
                }
                return new(point,normal,new(part.Color.X,part.Color.Y,part.Color.Z),part.Color.W,part.Emission,part.Surface,visibility,settings.Tint,settings.Strength,
                    settings.Style==VertexOcclusionStyle.Blocky ? settings.Levels : 0,illumination,uv,part.Texture==null ? 0 : 1);
            }
            Vertex Sample(int x,int y)
            {
                if (samples.TryGetValue((x,y),out var vertex)) return vertex;
                var point=plane+tangent*(x*cellSize)+bitangent*(y*cellSize);
                var visibility=settings.Style==VertexOcclusionStyle.Off ? 1 : settings.Style==VertexOcclusionStyle.Blocky
                    ? BlockVisibility(point,normal,tangent,bitangent,settings,-1,occluders)
                    : Visibility(point,normal,tangent,bitangent,settings,-1,occluders);
                vertex=VertexAt(point,visibility,Illumination(point,normal,-1,occluders,lighting,preview)); samples[(x,y)]=vertex; return vertex;
            }
            void Emit(List<float2> source,float2 a,float2 b,float2 c,Vertex va,Vertex vb,Vertex vc)
            {
                var clipped=source;
                foreach (var (start,end) in new[] { (a,b),(b,c),(c,a) })
                    clipped=ClipEdge(clipped,start,end);
                for (var i=1;i+1<clipped.Count;i++)
                {
                    if (Math.Abs(Cross(clipped[i]-clipped[0],clipped[i+1]-clipped[0]))<1e-10f) continue;
                    foreach (var point in new[] { clipped[0],clipped[i],clipped[i+1] })
                    {
                        var denominator=Cross(b-a,c-a);
                        var u=Cross(point-a,c-a)/denominator;
                        var v=Cross(b-a,point-a)/denominator;
                        var visibility=va.AmbientVisibility+(vb.AmbientVisibility-va.AmbientVisibility)*u+(vc.AmbientVisibility-va.AmbientVisibility)*v;
                        var illumination=va.Illumination+(vb.Illumination-va.Illumination)*u+(vc.Illumination-va.Illumination)*v;
                        vertices.Add(VertexAt(plane+tangent*point.X+bitangent*point.Y,Math.Clamp(visibility,0,1),illumination));
                    }
                }
            }
        });
        return meshes.SelectMany(vertices=>vertices).ToArray();
    }

    private static bool EntityEnabled(AssetNode entity)=>entity.AncestorsAndSelf("entity").All(e=>(bool?)e.Property("active")!=false);

    private static float3 Illumination(float3 point,float3 normal,int self,Occluder[] occluders,Lighting lighting,bool preview)
    {
        var result=float3.Zero;
        var origin=point+normal*.01f;
        foreach (var light in lighting.Lights)
        {
            var delta=light.Kind==LightKind.Directional ? -light.Direction : light.Position-origin;
            var distance=delta.Length();
            if (distance<.001f || light.Kind!=LightKind.Directional && distance>=light.Range) continue;
            var direction=delta/distance;
            var diffuse=Math.Max(0,float3.Dot(normal,direction));
            if (diffuse<=0 || light.Kind==LightKind.Spot && float3.Dot(-direction,light.Direction)<light.Cone) continue;
            var limit=light.Kind==LightKind.Directional ? 5000 : Math.Max(0,distance-.02f);
            var blocked=false;
            if (!preview)
                for (var i=0;i<occluders.Length;i++)
                {
                    if (i==self) continue;
                    if (Hit(occluders[i],origin,direction,limit)<limit) { blocked=true; break; }
                }
            if (blocked) continue;
            var attenuation=light.Kind==LightKind.Directional ? 1 : MathF.Pow(1-distance/light.Range,2);
            result+=light.Color*(diffuse*attenuation);
        }
        return float3.Min(new(4),float3.Max(float3.Zero,result));
    }

    private static float Cross(float2 a,float2 b)=>a.X*b.Y-a.Y*b.X;
    private static List<float2> Clip(List<float2> polygon,int axis,float boundary,bool greater)
        => ClipPolygon(polygon,p=>(p[axis]-boundary)*(greater ? 1 : -1));
    private static List<float2> ClipEdge(List<float2> polygon,float2 a,float2 b)
        => ClipPolygon(polygon,p=>Cross(b-a,p-a));
    private static List<float2> ClipPolygon(List<float2> polygon,Func<float2,float> distance)
    {
        var result=new List<float2>();
        if (polygon.Count==0) return result;
        var previous=polygon[^1]; var before=distance(previous);
        foreach (var point in polygon)
        {
            var after=distance(point);
            if ((before>=0)!=(after>=0)) result.Add(previous+(point-previous)*(before/(before-after)));
            if (after>=0) result.Add(point);
            previous=point; before=after;
        }
        return result;
    }

    private static float BlockVisibility(float3 p,float3 normal,float3 tangent,float3 bitangent,VertexOcclusionSettings settings,int self,Occluder[] boxes)
    {
        if(settings.Strength<=0) return 1;
        var origin=p+normal*Math.Min(.04f,settings.Radius*.25f);
        var side1=Occupied(origin+tangent*settings.Radius)||Occupied(origin-tangent*settings.Radius);
        var side2=Occupied(origin+bitangent*settings.Radius)||Occupied(origin-bitangent*settings.Radius);
        var corner=Occupied(origin+(tangent+bitangent)*settings.Radius)||Occupied(origin+(tangent-bitangent)*settings.Radius)
            ||Occupied(origin+(-tangent+bitangent)*settings.Radius)||Occupied(origin-(tangent+bitangent)*settings.Radius);
        var occlusion=side1&&side2?1f:((side1?1:0)+(side2?1:0)+(corner?1:0))/3f;
        occlusion=MathF.Pow(occlusion,settings.Contrast);
        occlusion=MathF.Round(occlusion*(settings.Levels-1))/(settings.Levels-1);
        return 1-settings.Strength*occlusion;
        bool Occupied(float3 point)
        {
            for(var i=0;i<boxes.Length;i++)
            {
                var box=boxes[i];if(i==self || !box.Valid || point.X<box.Min.X || point.X>box.Max.X || point.Y<box.Min.Y || point.Y>box.Max.Y || point.Z<box.Min.Z || point.Z>box.Max.Z) continue;
                if (box.Mesh != null) { if (box.Mesh.Contains(point)) return true; continue; }
                var local=float3.Abs(float3.Transform(point,box.Inverse));
                if(local.X<=.50001f && local.Y<=.50001f && local.Z<=.50001f) return true;
            }
            return false;
        }
    }

    private static float Visibility(float3 point,float3 normal,float3 tangent,float3 bitangent,VertexOcclusionSettings settings,int self,Occluder[] occluders)
    {
        var strength=settings.Strength;var radius=settings.Radius;
        if(strength<=0) return 1;
        var origin=point+normal*.003f;
        Span<int> neighbors=stackalloc int[Math.Min(occluders.Length,256)];
        var count=0;
        // The common room case has few nearby boxes. A second pass handles arbitrarily dense scenes.
        for(var i=0;i<occluders.Length && count<neighbors.Length;i++)
            if(i!=self && Near(origin,occluders[i],radius)) neighbors[count++]=i;
        if(count==0) return 1;
        var occlusion=0f;
        foreach(var sample in samples)
        {
            var ray=tangent*sample.X+bitangent*sample.Y+normal*sample.Z;
            var nearest=radius;
            for(var i=0;i<count;i++) nearest=Math.Min(nearest,Hit(occluders[neighbors[i]],origin,ray,radius));
            if(count==neighbors.Length && occluders.Length>neighbors.Length)
                for(var i=0;i<occluders.Length;i++) if(i!=self && Near(origin,occluders[i],radius)) nearest=Math.Min(nearest,Hit(occluders[i],origin,ray,radius));
            var weight=1-nearest/radius;
            occlusion+=weight*weight;
        }
        return Math.Clamp(1-strength*MathF.Pow(occlusion/samples.Length,settings.Contrast),0,1);
    }
    private static bool Near(float3 p,Occluder b,float radius)
    {
        if(!b.Valid) return false;
        var closest=float3.Max(b.Min,float3.Min(b.Max,p));
        return float3.DistanceSquared(p,closest)<radius*radius;
    }
    private static float Hit(Occluder box,float3 origin,float3 direction,float radius)
    {
        if (box.Mesh != null) return box.Mesh.Hit(origin,direction,radius);
        var p=float3.Transform(origin,box.Inverse);var d=float3.TransformNormal(direction,box.Inverse);
        var near=0f;var far=radius;
        for(var axis=0;axis<3;axis++)
        {
            if(Math.Abs(d[axis])<1e-8f) {if(p[axis]<-.5f || p[axis]>.5f) return radius;continue;}
            var a=(-.5f-p[axis])/d[axis];var b=(.5f-p[axis])/d[axis];
            near=Math.Max(near,Math.Min(a,b));far=Math.Min(far,Math.Max(a,b));
            if(near>far) return radius;
        }
        return near;
    }
}
