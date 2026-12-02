using System.Runtime.InteropServices;
using Brutal.ImGuiApi;
using Brutal.ImGuiApi.Backends;
using Brutal.OpenGlApi;
using static Brutal.OpenGlApi.OpenGl;

namespace BrutalForge.Runtime.Rendering;

// BRUTAL's current backend manages dynamic font textures but skips user draw
// callbacks. Retain its texture lifecycle and render the ordered command stream
// here so font shaders, clipping, and UI layering all work together.
internal sealed unsafe class UiDrawRenderer : IDisposable
{
    private GlProgram program;
    private GlVertexArray vao;
    private GlBuffer vertices, indices;
    private void Initialize()
    {
        if (program.Id != 0)
            return;
        using var vertex = CreateShader(GlShaderType.Vertex);
        using var fragment = CreateShader(GlShaderType.Fragment);
        ShaderSourceLoader.Compile(vertex, Path.Combine(EnginePaths.Shaders, "ui-text.glsl"), ShaderStage.Vertex);
        ShaderSourceLoader.Compile(fragment, Path.Combine(EnginePaths.Shaders, "ui-plain.frag"), ShaderStage.Fragment);
        program = CreateProgram();
        program.Attach(vertex).Attach(fragment).Link();
        vao = GenVertexArray().Bind();
        vertices = GenBuffer().Bind(GlBindTarget.ArrayBuffer);
        indices = GenBuffer().Bind(GlBindTarget.ElementArrayBuffer);
        VertexAttribute(new(0, 2, (GlEnum)GL_FLOAT, GlScaling.Float, 20, 0));
        VertexAttribute(new(1, 2, (GlEnum)GL_FLOAT, GlScaling.Float, 20, 8));
        VertexAttribute(new(2, 4, (GlEnum)GL_UNSIGNED_BYTE, GlScaling.Normalized, 20, 16));
        EnableVertexAttribArray(0);
        EnableVertexAttribArray(1);
        EnableVertexAttribArray(2);
    }
    public void Render(OpenGlBackend backend, ImDrawDataPtr data)
    {
        var width = (int)(data.DisplaySize.X * data.FramebufferScale.X);
        var height = (int)(data.DisplaySize.Y * data.FramebufferScale.Y);
        if (width <= 0 || height <= 0)
            return;
        Initialize();
        // A zero-list submission still processes the backend's pending texture
        // creates/updates/deletes. It emits no triangles and retains the scene.
        // Only when a texture needs work: the backend saves and restores GL state
        // with glGet* queries, which make threaded drivers wait for queued work.
        var count = data.CmdListsCount;
        if (TexturesPending(data))
        {
            data.CmdListsCount = 0;
            try
            {
                backend.RenderDrawData(data);
            }
            finally { data.CmdListsCount = count; }
        }
        void Setup()
        {
            Enable(GlCapability.Blend);
            BlendEquation((GlEnum)GL_FUNC_ADD);
            BlendFunc(GL_SRC_ALPHA, GL_ONE_MINUS_SRC_ALPHA);
            Disable(GlCapability.CullFace);
            Disable(GlCapability.DepthTest);
            Disable(GlCapability.StencilTest);
            Enable(GlCapability.ScissorTest);
            Viewport(0, 0, width, height);
            ActiveTexture(GL_TEXTURE0);
            BindSampler(0, default);
            vao.Bind();
            program.Use();
            program.Uniform(program.GetUniformLocation("uDisplayPos\0"u8), data.DisplayPos);
            program.Uniform(program.GetUniformLocation("uDisplaySize\0"u8), data.DisplaySize);
            program.Uniform(program.GetUniformLocation("Texture\0"u8), 0);
        }
        Setup();
        for (var listIndex = 0; listIndex < count; listIndex++)
        {
            var list = data.CmdLists.Data[listIndex];
            vao.Bind();
            vertices.Bind(GlBindTarget.ArrayBuffer);
            indices.Bind(GlBindTarget.ElementArrayBuffer);
            BufferData<ImDrawVert>(GlBindTarget.ArrayBuffer, list.VtxBuffer.Span, GlBufferUsage.StreamDraw);
            BufferData<ushort>(GlBindTarget.ElementArrayBuffer, list.IdxBuffer.Span, GlBufferUsage.StreamDraw);
            for (var commandIndex = 0; commandIndex < list.CmdBuffer.Count; commandIndex++)
            {
                var command = list.CmdBuffer.DataRaw + commandIndex;
                if (command->UserCallback != 0)
                {
                    if (command->UserCallback == -8)
                        Setup();
                    else
                        Marshal.GetDelegateForFunctionPointer<ImDrawCallback>(command->UserCallback)(list, command);
                    continue;
                }
                var clip = command->ClipRect;
                var origin = data.DisplayPos;
                var scale = data.FramebufferScale;
                var left = Math.Clamp((int)((clip.X - origin.X) * scale.X), 0, width);
                var top = Math.Clamp((int)((clip.Y - origin.Y) * scale.Y), 0, height);
                var right = Math.Clamp((int)((clip.Z - origin.X) * scale.X), 0, width);
                var bottom = Math.Clamp((int)((clip.W - origin.Y) * scale.Y), 0, height);
                if (right <= left || bottom <= top || command->ElemCount == 0)
                    continue;
                Scissor(left, height - bottom, right - left, bottom - top);
                var texture = ImGui.PInvoke.ImDrawCmd_GetTexID(command);
                BindTexture(GL_TEXTURE_2D, (uint)(nint)texture);
                // BRUTAL forwards firstIndex as a byte offset to glDrawElements.
                DrawIndexed(GlTopology.Triangles, GlIndexType.UShort, (int)command->ElemCount, 1, (int)command->IdxOffset * sizeof(ushort), (int)command->VtxOffset, 0);
            }
        }
        Disable(GlCapability.ScissorTest);
    }
    private static bool TexturesPending(ImDrawDataPtr data)
    {
        var textures = data.Textures;
        if (textures.IsNull())
            return false;
        var list = textures.Value;
        for (var i = 0; i < list.Count; i++)
            if (list.Data[i].Status != ImTextureStatus.OK)
                return true;
        return false;
    }
    public void Dispose()
    {
        if (program.Id == 0)
            return;
        program.Dispose();
        DeleteBuffers([vertices, indices]);
        DeleteVertexArrays([vao]);
        program = default;
    }
}
