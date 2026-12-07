using System.Runtime.InteropServices;
using Brutal.ImGuiApi;
using Brutal.ImGuiApi.Backends;
using BrutalForge.Graphics;
using static BrutalForge.Graphics.Gpu;
namespace BrutalForge.Runtime.Rendering;

// BRUTAL's current backend manages dynamic font textures but skips user draw
// callbacks. Retain its texture lifecycle and render the ordered command stream
// here so font shaders, clipping, and UI layering all work together.
internal sealed unsafe class UiDrawRenderer : IDisposable
{
    private GpuProgram program;
    // Looked up once: location queries make threaded drivers wait for queued work.
    private int displayPosition, displaySize, textureSampler;
    private GpuVertexArray vao;
    private GpuBuffer vertices, indices;
    private readonly HashSet<uint> textures = [];
    private void Initialize()
    {
        if (program.Id != 0)
            return;
        using var vertex = CreateShader(ShaderType.Vertex);
        using var fragment = CreateShader(ShaderType.Fragment);
        ShaderSourceLoader.Compile(vertex, Path.Combine(EnginePaths.Shaders, "ui-text.glsl"), ShaderStage.Vertex);
        ShaderSourceLoader.Compile(fragment, Path.Combine(EnginePaths.Shaders, "ui-plain.frag"), ShaderStage.Fragment);
        program = CreateProgram();
        program.Attach(vertex).Attach(fragment).Link();
        displayPosition = program.GetUniformLocation("uDisplayPos\0"u8);
        displaySize = program.GetUniformLocation("uDisplaySize\0"u8);
        textureSampler = program.GetUniformLocation("Texture\0"u8);
        vao = GenVertexArray().Bind();
        vertices = GenBuffer().Bind(BufferTarget.Vertex);
        indices = GenBuffer().Bind(BufferTarget.Index);
        VertexAttribute(new(0, 2, PixelType.Float, AttributeScaling.Float, 20, 0));
        VertexAttribute(new(1, 2, PixelType.Float, AttributeScaling.Float, 20, 8));
        VertexAttribute(new(2, 4, PixelType.UnsignedByte, AttributeScaling.Normalized, 20, 16));
        EnableVertexAttribArray(0);
        EnableVertexAttribArray(1);
        EnableVertexAttribArray(2);
    }
    /// <summary>Draws with ImGui's OpenGL backend handling its textures (kept for callers that still create one).</summary>
    public void Render(OpenGlBackend backend, ImDrawDataPtr data) => Render(data);

    /// <summary>
    /// Draws the draw data into the bound framebuffer through the graphics layer, managing ImGui's own textures (call
    /// <see cref="ImGuiTextures.Enable"/> once after creating the context).
    /// </summary>
    public void Render(ImDrawDataPtr data)
    {
        ImGuiTextures.Update(data, textures);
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
        void Setup()
        {
            Enable(Capability.Blend);
            BlendEquation(BlendOp.Add);
            BlendFunc(BlendFactor.SrcAlpha, BlendFactor.OneMinusSrcAlpha);
            Disable(Capability.CullFace);
            Disable(Capability.DepthTest);
            Disable(Capability.StencilTest);
            Enable(Capability.ScissorTest);
            Viewport(0, 0, width, height);
            ActiveTexture(0);
            BindSampler(0, default);
            vao.Bind();
            program.Use();
            program.Uniform(displayPosition, data.DisplayPos);
            program.Uniform(displaySize, data.DisplaySize);
            program.Uniform(textureSampler, 0);
        }
        Setup();
        for (var listIndex = 0; listIndex < count; listIndex++)
        {
            var list = data.CmdLists.Data[listIndex];
            vao.Bind();
            vertices.Bind(BufferTarget.Vertex);
            indices.Bind(BufferTarget.Index);
            BufferData<ImDrawVert>(BufferTarget.Vertex, list.VtxBuffer.Span, BufferUsageHint.StreamDraw);
            BufferData<ushort>(BufferTarget.Index, list.IdxBuffer.Span, BufferUsageHint.StreamDraw);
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
                BindTexture(TextureTarget.Texture2D, (uint)(nint)texture);
                // BRUTAL forwards firstIndex as a byte offset to glDrawElements.
                DrawIndexed(Topology.Triangles, IndexType.UShort, (int)command->ElemCount, 1, (int)command->IdxOffset * sizeof(ushort), (int)command->VtxOffset, 0);
            }
        }
        Disable(Capability.ScissorTest);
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
        ImGuiTextures.Destroy(textures);
        if (program.Id == 0)
            return;
        program.Dispose();
        DeleteBuffers([vertices, indices]);
        DeleteVertexArrays([vao]);
        program = default;
    }
}
