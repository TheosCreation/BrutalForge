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

    internal static void Draw(SceneDocument scene, float2 origin, float2 size, float3 eye, float4x4 vp, PrimitiveMaterialLibrary? materials = null, SceneViewMode viewMode = SceneViewMode.Lit)
    {
        if(size.X<1 || size.Y<1) return;
        var geometry=PrimitiveSceneGeometry.Get(scene,backgroundUpdates:true,materials:materials);
        if(geometry.Vertices.Length==0 && geometry.Environment == null) return;
        var context=ImGui.GetCurrentContext();
        if(!presenters.TryGetValue(context,out var windows)) presenters[context]=windows=[];
        var id=ImGui.GetID("primitive-scene"u8);
        if(!windows.TryGetValue(id,out var presenter)) windows[id]=presenter=new Presenter();
        var ambient=SceneLighting.ReadAmbient(scene.Root);
        presenter.Draw(geometry,origin,size,vp,new float3(ambient.R,ambient.G,ambient.B),viewMode);
    }

    private sealed class Presenter : IDisposable
    {
        private readonly RenderTarget target = new();
        private GpuProgram program;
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
        public unsafe void Draw(PrimitiveSceneGeometry.Geometry geometry, float2 origin, float2 size, float4x4 vp, float3 ambient, SceneViewMode viewMode)
        {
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
                ClearColor(new float4(.094f,.11f,.145f,0));Clear(ClearMask.Color|ClearMask.Depth);
                vao.Bind();buffer.Bind(BufferTarget.Vertex);
                program.Use();program.Uniform(program.GetUniformLocation("uViewProjection\0"u8),vp);
                // Ambient is scene-wide and changes directly with the inspector; only direct light needs a bake.
                program.Uniform(program.GetUniformLocation("uAmbient\0"u8),ambient);
                program.Uniform(program.GetUniformLocation("uTexture\0"u8),0);
                // Editor view modes (SceneViewMode): 1 unlit, 2 wireframe (triangle edges in one colour, back faces included).
                program.Uniform(program.GetUniformLocation("uViewMode\0"u8),(int)viewMode);
                if(wireframe) PolygonMode(PolygonFace.FrontAndBack,PolygonFill.Line);
                // Keep static room vertices resident while uploading only animated mesh vertices.
                foreach (var transparent in new[] { false, true })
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
            ImGui.GetWindowDrawList().AddImage(new ImTextureRef { _TexID=new ImTextureID((nint)target.Texture.Id) },origin,origin+size,new(0,1),new(1,0));
        }
        private static void Restore(Capability capability,bool enabled) {if(enabled) Enable(capability);else Disable(capability);}
        public void Dispose() {target.Dispose();program.Dispose();DeleteVertexArrays([vao]);DeleteBuffers([buffer,environmentBuffer]);if(textures.Count>0) DeleteTextures(textures.Values.ToArray());textures.Clear();}
    }
}

