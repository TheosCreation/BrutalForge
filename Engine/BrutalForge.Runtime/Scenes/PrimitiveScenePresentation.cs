using Brutal.Numerics;
using BrutalForge.Runtime.Assets;
using Brutal.ImGuiApi;
using Brutal.OpenGlApi;
using Brutal.TextureApi;
using BrutalForge.Runtime.Rendering;
using static Brutal.OpenGlApi.OpenGl;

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
        private GlProgram program;
        private GlVertexArray vao;
        private GlBuffer buffer, environmentBuffer;
        private readonly Dictionary<string,GlTexture> textures=new(StringComparer.OrdinalIgnoreCase);
        private PrimitiveSceneGeometry.Geometry? uploaded, uploadedEnvironment;
        private void Initialize()
        {
            if(program.Id!=0) return;
            using var vs=CreateShader(GlShaderType.Vertex);using var fs=CreateShader(GlShaderType.Fragment);
            vs.SetSource(ShaderSourceLoader.ReadFile(Path.Combine(EnginePaths.Shaders,"primitive-scene.glsl"),ShaderStage.Vertex)).Compile();
            fs.SetSource(ShaderSourceLoader.ReadFile(Path.Combine(EnginePaths.Shaders,"primitive-scene.glsl"),ShaderStage.Fragment)).Compile();
            program=CreateProgram();program.Attach(vs).Attach(fs).Link();
            vao=GenVertexArray().Bind();environmentBuffer=GenBuffer();buffer=GenBuffer().Bind(GlBindTarget.ArrayBuffer);
            uint[] widths=[3,3,3,1,3,1,1,3,2,3,2,1];int[] offsets=[0,12,24,36,40,52,56,60,72,80,92,100];
            for(uint i=0;i<widths.Length;i++)
            {
                VertexAttribute(new(i,(int)widths[i],(GlEnum)GL_FLOAT,GlScaling.Float,104,offsets[i]));EnableVertexAttribArray(i);
            }
        }
        private unsafe GlTexture Texture(string path)
        {
            if(textures.TryGetValue(path,out var cached)) return cached;
            var image=TextureImage.Decode(File.ReadAllBytes(path));
            Span<GlTexture> created=stackalloc GlTexture[1];GenTextures(created);
            var texture=created[0];BindTexture(GL_TEXTURE_2D,texture.Id);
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
                    CompressedTexImage2D(GL_TEXTURE_2D,0,(GlEnum)format,image.Width,image.Height,0,image.Pixels.Length,pixels);
                }
                else TexImage2D(GL_TEXTURE_2D,0,(int)GL_RGBA8,image.Width,image.Height,0,GL_RGBA,GL_UNSIGNED_BYTE,pixels);
            }
            TexParameterFloat(GL_TEXTURE_2D,GL_TEXTURE_MIN_FILTER,(int)GL_NEAREST);
            TexParameterFloat(GL_TEXTURE_2D,GL_TEXTURE_MAG_FILTER,(int)GL_NEAREST);
            TexParameterFloat(GL_TEXTURE_2D,GL_TEXTURE_WRAP_S,(int)GL_REPEAT);
            TexParameterFloat(GL_TEXTURE_2D,GL_TEXTURE_WRAP_T,(int)GL_REPEAT);
            textures[path]=texture;return texture;
        }
        public unsafe void Draw(PrimitiveSceneGeometry.Geometry geometry, float2 origin, float2 size, float4x4 vp, float3 ambient, SceneViewMode viewMode)
        {
            Span<int> framebuffer=stackalloc int[1];GetIntegerv(GL_FRAMEBUFFER_BINDING,framebuffer);
            Span<int> viewport=stackalloc int[4];GetIntegerv(GL_VIEWPORT,viewport);
            Span<int> priorProgram=stackalloc int[1];GetIntegerv(GL_CURRENT_PROGRAM,priorProgram);
            Span<int> priorVao=stackalloc int[1];GetIntegerv(GL_VERTEX_ARRAY_BINDING,priorVao);
            Span<int> priorBuffer=stackalloc int[1];GetIntegerv(GL_ARRAY_BUFFER_BINDING,priorBuffer);
            ActiveTexture(GL_TEXTURE0);Span<int> priorTexture=stackalloc int[1];GetIntegerv(GL_TEXTURE_BINDING_2D,priorTexture);
            var wireframe=viewMode==SceneViewMode.Wireframe;
            var depth=IsEnabled(GL_DEPTH_TEST);var blend=IsEnabled(GL_BLEND);
            var cull=IsEnabled(GL_CULL_FACE);var scissor=IsEnabled(GL_SCISSOR_TEST);
            Span<int> winding=stackalloc int[1];GetIntegerv(GL_FRONT_FACE,winding);
            Span<int> depthMask=stackalloc int[1];GetIntegerv(GL_DEPTH_WRITEMASK,depthMask);
            try
            {
                target.Resize((int)size.X,(int)size.Y);Initialize();
                BindFramebuffer(GL_FRAMEBUFFER,target.Framebuffer);Viewport(0,0,(int)size.X,(int)size.Y);
                Disable(GlCapability.ScissorTest);Disable(GlCapability.Blend);Enable(GlCapability.CullFace);
                FrontFace(GlFrontFace.CounterClockwise);
                Enable(GlCapability.DepthTest);DepthMask(true);
                ClearColor(new float4(.094f,.11f,.145f,0));Clear(GlClearBit.Color|GlClearBit.Depth);
                vao.Bind();buffer.Bind(GlBindTarget.ArrayBuffer);
                program.Use();program.Uniform(program.GetUniformLocation("uViewProjection\0"u8),vp);
                // Ambient is scene-wide and changes directly with the inspector; only direct light needs a bake.
                program.Uniform(program.GetUniformLocation("uAmbient\0"u8),ambient);
                program.Uniform(program.GetUniformLocation("uTexture\0"u8),0);
                // Editor view modes (SceneViewMode): 1 unlit, 2 wireframe (triangle edges in one colour, back faces included).
                program.Uniform(program.GetUniformLocation("uViewMode\0"u8),(int)viewMode);
                if(wireframe) Native.glPolygonMode(GlFace.FrontAndBack,(GlEnum)GL_LINE);
                // Keep static room vertices resident while uploading only animated mesh vertices.
                foreach (var transparent in new[] { false, true })
                foreach (var layer in geometry.Environment is { } environment ? new[] { environment, geometry } : new[] { geometry })
                {
                    var isEnvironment = ReferenceEquals(layer, geometry.Environment);
                    (isEnvironment ? environmentBuffer : buffer).Bind(GlBindTarget.ArrayBuffer);
                    if (!ReferenceEquals(isEnvironment ? uploadedEnvironment : uploaded, layer))
                    {
                        BufferData<PrimitiveSceneGeometry.Vertex>(GlBindTarget.ArrayBuffer, layer.Vertices, GlBufferUsage.DynamicDraw);
                        if (isEnvironment) uploadedEnvironment = layer; else uploaded = layer;
                    }
                    uint[] widths=[3,3,3,1,3,1,1,3,2,3,2,1];int[] offsets=[0,12,24,36,40,52,56,60,72,80,92,100];
                    for(uint i=0;i<widths.Length;i++) VertexAttribute(new(i,(int)widths[i],(GlEnum)GL_FLOAT,GlScaling.Float,104,offsets[i]));
                    foreach(var range in layer.Ranges.Where(r => r.Transparent == transparent))
                    {
                        if(range.Cull && !wireframe) Enable(GlCapability.CullFace);else Disable(GlCapability.CullFace);
                        if(range.Transparent) {Enable(GlCapability.Blend);BlendFunc(GL_SRC_ALPHA,GL_ONE_MINUS_SRC_ALPHA);DepthMask(false);}
                        else {Disable(GlCapability.Blend);DepthMask(true);}
                        ActiveTexture(GL_TEXTURE0);BindTexture(GL_TEXTURE_2D,range.Texture==null?0:Texture(range.Texture).Id);
                        OpenGl.Draw(GlTopology.Triangles,range.Count,1,range.First,0);
                    }
                }
            }
            finally
            {
                if(wireframe) Native.glPolygonMode(GlFace.FrontAndBack,(GlEnum)GL_FILL);
                BindFramebuffer(GL_FRAMEBUFFER,new GlFramebuffer((uint)framebuffer[0]));
                Viewport(viewport[0],viewport[1],viewport[2],viewport[3]);
                new GlProgram((uint)priorProgram[0]).Use();new GlVertexArray((uint)priorVao[0]).Bind();
                new GlBuffer((uint)priorBuffer[0]).Bind(GlBindTarget.ArrayBuffer);
                Restore(GlCapability.DepthTest,depth);Restore(GlCapability.Blend,blend);
                Restore(GlCapability.CullFace,cull);Restore(GlCapability.ScissorTest,scissor);DepthMask(depthMask[0]!=0);
                FrontFace(winding[0]==GL_CW?GlFrontFace.Clockwise:GlFrontFace.CounterClockwise);
                ActiveTexture(GL_TEXTURE0);BindTexture(GL_TEXTURE_2D,(uint)priorTexture[0]);
            }
            ImGui.GetWindowDrawList().AddImage(new ImTextureRef { _TexID=new ImTextureID((nint)target.Texture.Id) },origin,origin+size,new(0,1),new(1,0));
        }
        private static void Restore(GlCapability capability,bool enabled) {if(enabled) Enable(capability);else Disable(capability);}
        public void Dispose() {target.Dispose();program.Dispose();DeleteVertexArrays([vao]);DeleteBuffers([buffer,environmentBuffer]);if(textures.Count>0) DeleteTextures(textures.Values.ToArray());textures.Clear();}
    }
}

