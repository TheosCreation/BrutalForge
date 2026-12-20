using Brutal.Numerics;
using BrutalForge.Runtime.Assets;
using Brutal.ImGuiApi;
using BrutalForge.Graphics;
using Brutal.TextureApi;
using BrutalForge.Runtime.Rendering;
using static BrutalForge.Graphics.Gpu;
namespace BrutalForge.Runtime.Scenes;

/// <summary>Depth-tested box geometry with procedural surfaces shared by editor and player.</summary>
internal static class PrimitiveScenePresentation
{
    private static readonly Dictionary<ImGuiContextPtr, Dictionary<uint, Presenter>> presenters = [];
    internal static void Release(ImGuiContextPtr context)
    {
        if (!presenters.Remove(context, out var windows)) return;
        foreach (var presenter in windows.Values) presenter.Dispose();
    }

    /// <param name="nearBlur">Optional near depth of field: distance, largest radius (pixels at 720 lines) and the clip planes.</param>
    internal static void Draw(SceneDocument scene, float2 origin, float2 size, float3 eye, float4x4 vp, PrimitiveMaterialLibrary? materials = null, SceneViewMode viewMode = SceneViewMode.Lit,
        (float Distance, float Radius, float Near, float Far) nearBlur = default)
    {
        if(size.X<1 || size.Y<1) return;
        var geometry=PrimitiveSceneGeometry.Get(scene,backgroundUpdates:true,materials:materials);
        if(geometry.Vertices.Length==0 && geometry.Environment == null) return;
        var context=ImGui.GetCurrentContext();
        if(!presenters.TryGetValue(context,out var windows)) presenters[context]=windows=[];
        var id=ImGui.GetID("primitive-scene"u8);
        if(!windows.TryGetValue(id,out var presenter)) windows[id]=presenter=new Presenter();
        var ambient=SceneLighting.ReadAmbient(scene.Root);
        presenter.Draw(geometry,origin,size,vp,new float3(ambient.R,ambient.G,ambient.B),viewMode,nearBlur,eye,Outline(scene),
            viewMode==SceneViewMode.Lit?Retro(scene):null);
    }

    /// <summary>The scene's first enabled <see cref="RetroLook"/> on an active entity.</summary>
    private static RetroLook? Retro(SceneDocument scene)
    {
        foreach (var entity in scene.Entities)
        foreach (var component in entity.Children("component"))
        {
            if ((string?)component.Property("type") is not { } type || type != nameof(RetroLook) && type != typeof(RetroLook).FullName
                || (bool?)component.Property("enabled") == false || entity.AncestorsAndSelf("entity").Any(e => (bool?)e.Property("active") == false))
                continue;
            var settings = new RetroLook();
            try { ComponentAuthoring.Apply(settings, component, static (_, _) => null); }
            catch (System.Text.Json.JsonException) { continue; }
            return settings;
        }
        return null;
    }

    /// <summary>The scene's first enabled <see cref="PixelOutline"/> on an active entity, as SceneRenderer reads it.</summary>
    private static PixelOutline? Outline(SceneDocument scene)
    {
        foreach (var entity in scene.Entities)
        foreach (var component in entity.Children("component"))
        {
            if (!SceneRenderer.IsPixelOutlineComponent(component) || (bool?)component.Property("enabled") == false
                || entity.AncestorsAndSelf("entity").Any(e => (bool?)e.Property("active") == false))
                continue;
            var settings = new PixelOutline();
            try { ComponentAuthoring.Apply(settings, component, static (_, _) => null); }
            catch (System.Text.Json.JsonException) { continue; }
            return float.IsFinite(settings.Width) && settings.Width > 0 ? settings : null;
        }
        return null;
    }

    private sealed class Presenter : IDisposable
    {
        // Depth is sampleable so the optional near-blur pass can read it.
        private readonly RenderTarget target = new() { SampleDepth = true }, blurred = new();
        private GpuProgram program, blurProgram, outlineProgram;
        private bool outlineFailed;
        // Averaged normals per layer (environment, dynamic), rebuilt when the layer changes.
        private readonly GpuBuffer[] outlineNormals = new GpuBuffer[2];
        private readonly PrimitiveSceneGeometry.Geometry?[] outlineNormalsFor = new PrimitiveSceneGeometry.Geometry?[2];
        private GpuVertexArray emptyVao;
        private GpuVertexArray vao;
        private GpuBuffer buffer, environmentBuffer;
        private readonly Dictionary<string,GpuTexture> textures=new(StringComparer.OrdinalIgnoreCase);
        private PrimitiveSceneGeometry.Geometry? uploaded, uploadedEnvironment;
        private void Initialize()
        {
            if(program.Id!=0) return;
            using var vs=CreateShader(ShaderType.Vertex);using var fs=CreateShader(ShaderType.Fragment);
            ShaderSourceLoader.Compile(vs, Path.Combine(EnginePaths.Shaders, "primitive-scene.glsl"), ShaderStage.Vertex);
            ShaderSourceLoader.Compile(fs, Path.Combine(EnginePaths.Shaders, "primitive-scene.glsl"), ShaderStage.Fragment);
            program=CreateProgram();program.Attach(vs).Attach(fs).Link();
            vao=GenVertexArray().Bind();environmentBuffer=GenBuffer();buffer=GenBuffer().Bind(BufferTarget.Vertex);
            uint[] widths=[3,3,3,1,3,1,1,3,2,3,2,1];int[] offsets=[0,12,24,36,40,52,56,60,72,80,92,100];
            for(uint i=0;i<widths.Length;i++)
            {
                VertexAttribute(new(i,(int)widths[i],PixelType.Float,AttributeScaling.Float,104,offsets[i]));EnableVertexAttribArray(i);
            }
        }
        private unsafe GpuTexture Texture(string path)
        {
            if(textures.TryGetValue(path,out var cached)) return cached;
            var image=TextureImage.Decode(File.ReadAllBytes(path));
            Span<GpuTexture> created=stackalloc GpuTexture[1];GenTextures(created);
            var texture=created[0];BindTexture(TextureTarget.Texture2D,texture.Id);
            fixed(byte* pixels=image.Pixels)
            {
                if(image.IsCompressed)
                {
                    var format=image.Format switch
                    {
                        TextureFormat.BC1Rgb_UNorm_Block=>0x83F0u,
                        TextureFormat.BC1Rgba_UNorm_Block=>0x83F1u,
                        TextureFormat.BC2_UNorm_Block=>0x83F2u,
                        _=>0x83F3u
                    };
                    CompressedTexImage2D(TextureTarget.Texture2D,0,(GpuFormat)format,image.Width,image.Height,0,image.Pixels.Length,pixels);
                }
                else TexImage2D(TextureTarget.Texture2D,0,GpuFormat.Rgba8,image.Width,image.Height,0,PixelLayout.Rgba,PixelType.UnsignedByte,pixels);
            }
            TexParameter(TextureTarget.Texture2D,TextureParameter.MinFilter,TextureFilterMode.Nearest);
            TexParameter(TextureTarget.Texture2D,TextureParameter.MagFilter,TextureFilterMode.Nearest);
            TexParameter(TextureTarget.Texture2D,TextureParameter.WrapS,TextureWrap.Repeat);
            TexParameter(TextureTarget.Texture2D,TextureParameter.WrapT,TextureWrap.Repeat);
            textures[path]=texture;return texture;
        }
        private void InitializeBlur()
        {
            if(blurProgram.Id!=0) return;
            using var vs=CreateShader(ShaderType.Vertex);using var fs=CreateShader(ShaderType.Fragment);
            ShaderSourceLoader.Compile(vs, Path.Combine(EnginePaths.Shaders, "near-blur.glsl"), ShaderStage.Vertex);
            ShaderSourceLoader.Compile(fs, Path.Combine(EnginePaths.Shaders, "near-blur.glsl"), ShaderStage.Fragment);
            blurProgram=CreateProgram();blurProgram.Attach(vs).Attach(fs).Link();
            emptyVao=GenVertexArray();
        }

        // Full-screen pass from the scene target into the blurred target.
        private void DrawNearBlur(int width, int height, (float Distance, float Radius, float Near, float Far) settings)
        {
            InitializeBlur();
            blurred.Resize(width,height);
            BindFramebuffer(FramebufferTarget.Framebuffer,blurred.Framebuffer);Viewport(0,0,width,height);
            Disable(Capability.DepthTest);Disable(Capability.Blend);Disable(Capability.CullFace);
            blurProgram.Use();emptyVao.Bind();
            ActiveTexture(1);BindTexture(TextureTarget.Texture2D,target.DepthTexture.Id);
            ActiveTexture(0);BindTexture(TextureTarget.Texture2D,target.Texture.Id);
            blurProgram.Uniform(blurProgram.GetUniformLocation("uColor\0"u8),0);
            blurProgram.Uniform(blurProgram.GetUniformLocation("uDepth\0"u8),1);
            blurProgram.Uniform(blurProgram.GetUniformLocation("uTexel\0"u8),new float2(1f/width,1f/height));
            blurProgram.Uniform(blurProgram.GetUniformLocation("uNear\0"u8),settings.Near);
            blurProgram.Uniform(blurProgram.GetUniformLocation("uFar\0"u8),settings.Far);
            blurProgram.Uniform(blurProgram.GetUniformLocation("uDistance\0"u8),settings.Distance);
            blurProgram.Uniform(blurProgram.GetUniformLocation("uRadius\0"u8),Math.Clamp(settings.Radius,0,32)*height/720f);
            Gpu.Draw(Topology.Triangles,3,1,0,0);
            ActiveTexture(1);BindTexture(TextureTarget.Texture2D,0);
        }

        private static float3[] AveragedNormals(PrimitiveSceneGeometry.Vertex[] vertices)
        {
            var sums = new Dictionary<float3, float3>(vertices.Length / 3);
            foreach (var v in vertices)
                sums[v.Position] = sums.GetValueOrDefault(v.Position) + v.Normal;
            var result = new float3[vertices.Length];
            for (var i = 0; i < vertices.Length; i++)
            {
                var n = sums[vertices[i].Position];
                result[i] = n.LengthSquared() > 1e-12f ? float3.Normalize(n) : vertices[i].Normal;
            }
            return result;
        }

        // PixelOutline hulls of the opaque ranges (outline.glsl's technique, see primitive-outline.glsl).
        private void DrawOutline(PrimitiveSceneGeometry.Geometry geometry, float4x4 vp, float3 eye, float2 size, PixelOutline outline)
        {
            if (outlineFailed) return;
            if (outlineProgram.Id == 0)
            {
                try
                {
                    using var vs=CreateShader(ShaderType.Vertex);using var fs=CreateShader(ShaderType.Fragment);
                    ShaderSourceLoader.Compile(vs, Path.Combine(EnginePaths.Shaders, "primitive-outline.glsl"), ShaderStage.Vertex);
                    ShaderSourceLoader.Compile(fs, Path.Combine(EnginePaths.Shaders, "primitive-outline.glsl"), ShaderStage.Fragment);
                    outlineProgram=CreateProgram();outlineProgram.Attach(vs).Attach(fs).Link();
                }
                catch (Exception e)
                {
                    outlineFailed = true;
                    BrutalForge.Runtime.Logging.DebugConsole.Renderer.Warning($"Primitive outline shader failed to compile: {e.Message}");
                    return;
                }
            }
            outlineProgram.Use();
            outlineProgram.Uniform(outlineProgram.GetUniformLocation("uViewProjection\0"u8),vp);
            outlineProgram.Uniform(outlineProgram.GetUniformLocation("uEye\0"u8),eye);
            outlineProgram.Uniform(outlineProgram.GetUniformLocation("uColor\0"u8),new float3(Math.Clamp(outline.Color.R,0,1),Math.Clamp(outline.Color.G,0,1),Math.Clamp(outline.Color.B,0,1)));
            outlineProgram.Uniform(outlineProgram.GetUniformLocation("uPixelScale\0"u8),new float2(2*outline.Width/size.X,2*outline.Width/size.Y));
            outlineProgram.Uniform(outlineProgram.GetUniformLocation("uSmoothNormals\0"u8),outline.SmoothNormals?1:0);
            Enable(Capability.DepthTest);DepthMask(true);Disable(Capability.Blend);Disable(Capability.CullFace);
            // As SceneRenderer: push the hull behind the surface it came from; equal still passes against empty background.
            Enable(Capability.PolygonOffsetFill);PolygonOffset(outline.Width+1,4);DepthFunc(CompareFunc.LessEqual);
            var layers = geometry.Environment is { } environment ? new[] { environment, geometry } : new[] { geometry };
            for (var i = 0; i < layers.Length; i++)
            {
                var layer = layers[i];
                var slot = ReferenceEquals(layer, geometry.Environment) ? 0 : 1;
                (slot == 0 ? environmentBuffer : buffer).Bind(BufferTarget.Vertex);
                VertexAttribute(new(0,3,PixelType.Float,AttributeScaling.Float,104,0));
                VertexAttribute(new(1,3,PixelType.Float,AttributeScaling.Float,104,12));
                if (outline.SmoothNormals)
                {
                    if (outlineNormals[slot].Id == 0) outlineNormals[slot] = GenBuffer();
                    outlineNormals[slot].Bind(BufferTarget.Vertex);
                    if (!ReferenceEquals(outlineNormalsFor[slot], layer))
                    {
                        BufferData<float3>(BufferTarget.Vertex, AveragedNormals(layer.Vertices), BufferUsageHint.DynamicDraw);
                        outlineNormalsFor[slot] = layer;
                    }
                    VertexAttribute(new(12,3,PixelType.Float,AttributeScaling.Float,12,0));
                    EnableVertexAttribArray(12);
                }
                foreach (var range in layer.Ranges.Where(r => !r.Transparent))
                    Gpu.Draw(Topology.Triangles,range.Count,1,range.First,0);
            }
            DisableVertexAttribArray(12);
            PolygonOffset(0,0);Disable(Capability.PolygonOffsetFill);DepthFunc(CompareFunc.Less);
            program.Use();
        }

        public unsafe void Draw(PrimitiveSceneGeometry.Geometry geometry, float2 origin, float2 size, float4x4 vp, float3 ambient, SceneViewMode viewMode,
            (float Distance, float Radius, float Near, float Far) nearBlur = default, float3 eye = default, PixelOutline? outline = null, RetroLook? retro = null)
        {
            var blur=nearBlur.Distance>0 && nearBlur.Radius>0 && viewMode==SceneViewMode.Lit;
            // RetroLook renders a smaller image and shows it with hard pixels.
            var full=size;
            if(retro is { Lines: > 0 } && retro.Lines<size.Y)
                size=new float2(MathF.Max(1,MathF.Round(size.X*retro.Lines/size.Y)),retro.Lines);
            Span<int> framebuffer=stackalloc int[1];GetIntegerv(StateQuery.DrawFramebufferBinding,framebuffer);
            Span<int> viewport=stackalloc int[4];GetIntegerv(StateQuery.Viewport,viewport);
            Span<int> priorProgram=stackalloc int[1];GetIntegerv(StateQuery.CurrentProgram,priorProgram);
            Span<int> priorVao=stackalloc int[1];GetIntegerv(StateQuery.VertexArrayBinding,priorVao);
            Span<int> priorBuffer=stackalloc int[1];GetIntegerv(StateQuery.VertexBufferBinding,priorBuffer);
            ActiveTexture(0);Span<int> priorTexture=stackalloc int[1];GetIntegerv(StateQuery.TextureBinding2D,priorTexture);
            var wireframe=viewMode==SceneViewMode.Wireframe;
            var depth=IsEnabled(Capability.DepthTest);var blend=IsEnabled(Capability.Blend);
            var cull=IsEnabled(Capability.CullFace);var scissor=IsEnabled(Capability.ScissorTest);
            Span<int> winding=stackalloc int[1];GetIntegerv(StateQuery.FrontFace,winding);
            Span<int> depthMask=stackalloc int[1];GetIntegerv(StateQuery.DepthWriteMask,depthMask);
            try
            {
                target.Resize((int)size.X,(int)size.Y);Initialize();
                BindFramebuffer(FramebufferTarget.Framebuffer,target.Framebuffer);Viewport(0,0,(int)size.X,(int)size.Y);
                Disable(Capability.ScissorTest);Disable(Capability.Blend);Enable(Capability.CullFace);
                FrontFace(FrontFaceMode.CounterClockwise);
                Enable(Capability.DepthTest);DepthMask(true);
                var fog=retro is { } r && r.FogEnd>r.FogStart ? new float3(r.FogColor.R,r.FogColor.G,r.FogColor.B) : new float3(.094f,.11f,.145f);
                ClearColor(new float4(fog,0));Clear(ClearMask.Color|ClearMask.Depth);
                vao.Bind();buffer.Bind(BufferTarget.Vertex);
                program.Use();program.Uniform(program.GetUniformLocation("uViewProjection\0"u8),vp);
                program.Uniform(program.GetUniformLocation("uSnap\0"u8),retro is { VertexSnap: true } ? size*.5f : float2.Zero);
                program.Uniform(program.GetUniformLocation("uEye\0"u8),eye);
                program.Uniform(program.GetUniformLocation("uFogColor\0"u8),fog);
                program.Uniform(program.GetUniformLocation("uFog\0"u8),retro is { } f && f.FogEnd>f.FogStart ? new float2(f.FogStart,f.FogEnd) : float2.Zero);
                program.Uniform(program.GetUniformLocation("uLevels\0"u8),retro is { ColorBits: >= 1 and < 8 } c ? (float)(1<<c.ColorBits) : 0f);
                program.Uniform(program.GetUniformLocation("uDither\0"u8),retro is { Dither: true } ? 1 : 0);
                // Ambient is scene-wide and changes directly with the inspector; only direct light needs a bake.
                program.Uniform(program.GetUniformLocation("uAmbient\0"u8),ambient);
                program.Uniform(program.GetUniformLocation("uTexture\0"u8),0);
                // Editor view modes (SceneViewMode): 1 unlit, 2 wireframe (triangle edges in one colour, back faces included).
                program.Uniform(program.GetUniformLocation("uViewMode\0"u8),(int)viewMode);
                if(wireframe) PolygonMode(PolygonFace.FrontAndBack,PolygonFill.Line);
                // Keep static room vertices resident while uploading only animated mesh vertices.
                foreach (var transparent in new[] { false, true })
                {
                if (transparent && outline != null && !wireframe && viewMode == SceneViewMode.Lit) DrawOutline(geometry, vp, eye, size, outline);
                foreach (var layer in geometry.Environment is { } environment ? new[] { environment, geometry } : new[] { geometry })
                {
                    var isEnvironment = ReferenceEquals(layer, geometry.Environment);
                    (isEnvironment ? environmentBuffer : buffer).Bind(BufferTarget.Vertex);
                    if (!ReferenceEquals(isEnvironment ? uploadedEnvironment : uploaded, layer))
                    {
                        BufferData<PrimitiveSceneGeometry.Vertex>(BufferTarget.Vertex, layer.Vertices, BufferUsageHint.DynamicDraw);
                        if (isEnvironment) uploadedEnvironment = layer; else uploaded = layer;
                    }
                    uint[] widths=[3,3,3,1,3,1,1,3,2,3,2,1];int[] offsets=[0,12,24,36,40,52,56,60,72,80,92,100];
                    for(uint i=0;i<widths.Length;i++) VertexAttribute(new(i,(int)widths[i],PixelType.Float,AttributeScaling.Float,104,offsets[i]));
                    foreach(var range in layer.Ranges.Where(r => r.Transparent == transparent))
                    {
                        if(range.Cull && !wireframe) Enable(Capability.CullFace);else Disable(Capability.CullFace);
                        if(range.Transparent) {Enable(Capability.Blend);BlendFunc(BlendFactor.SrcAlpha,BlendFactor.OneMinusSrcAlpha);DepthMask(false);}
                        else {Disable(Capability.Blend);DepthMask(true);}
                        ActiveTexture(0);BindTexture(TextureTarget.Texture2D,range.Texture==null?0:Texture(range.Texture).Id);
                        Gpu.Draw(Topology.Triangles,range.Count,1,range.First,0);
                    }
                }
                }
                if(blur) DrawNearBlur((int)size.X,(int)size.Y,nearBlur);
                // Upscaled RetroLook images keep hard pixels; full-resolution images filter as before.
                var hard=size.Y<full.Y;
                ActiveTexture(0);BindTexture(TextureTarget.Texture2D,(blur?blurred.Texture:target.Texture).Id);
                TexParameter(TextureTarget.Texture2D,TextureParameter.MinFilter,hard?TextureFilterMode.Nearest:TextureFilterMode.Linear);
                TexParameter(TextureTarget.Texture2D,TextureParameter.MagFilter,hard?TextureFilterMode.Nearest:TextureFilterMode.Linear);
            }
            finally
            {
                if(wireframe) PolygonMode(PolygonFace.FrontAndBack,PolygonFill.Fill);
                BindFramebuffer(FramebufferTarget.Framebuffer,new GpuFramebuffer((uint)framebuffer[0]));
                Viewport(viewport[0],viewport[1],viewport[2],viewport[3]);
                new GpuProgram((uint)priorProgram[0]).Use();new GpuVertexArray((uint)priorVao[0]).Bind();
                new GpuBuffer((uint)priorBuffer[0]).Bind(BufferTarget.Vertex);
                Restore(Capability.DepthTest,depth);Restore(Capability.Blend,blend);
                Restore(Capability.CullFace,cull);Restore(Capability.ScissorTest,scissor);DepthMask(depthMask[0]!=0);
                FrontFace(winding[0]==(int)FrontFaceMode.Clockwise?FrontFaceMode.Clockwise:FrontFaceMode.CounterClockwise);
                ActiveTexture(0);BindTexture(TextureTarget.Texture2D,(uint)priorTexture[0]);
            }
            var image=blur ? blurred.Texture : target.Texture;
            ImGui.GetWindowDrawList().AddImage(new ImTextureRef { _TexID=new ImTextureID((nint)image.Id) },origin,origin+full,new(0,1),new(1,0));
        }
        private static void Restore(Capability capability,bool enabled) {if(enabled) Enable(capability);else Disable(capability);}
        public void Dispose() {target.Dispose();blurred.Dispose();program.Dispose();if(blurProgram.Id!=0){blurProgram.Dispose();DeleteVertexArrays([emptyVao]);}if(outlineProgram.Id!=0)outlineProgram.Dispose();foreach(var b in outlineNormals)if(b.Id!=0)DeleteBuffers([b]);DeleteVertexArrays([vao]);DeleteBuffers([buffer,environmentBuffer]);if(textures.Count>0) DeleteTextures(textures.Values.ToArray());textures.Clear();}
    }
}

