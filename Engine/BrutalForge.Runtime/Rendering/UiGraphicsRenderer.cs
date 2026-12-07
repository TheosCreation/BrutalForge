using System.Runtime.InteropServices;
using Brutal.ImGuiApi;
using Brutal.Numerics;
using BrutalForge.Graphics;
using BrutalForge.Runtime.UI;
using static BrutalForge.Graphics.Gpu;

namespace BrutalForge.Runtime.Rendering;

/// <summary>
/// Draws Dear ImGui through the graphics layer (<see cref="Gpu"/>), on OpenGL or Vulkan: ImGui's own textures (fonts),
/// the UI text and scanline effects (<see cref="TextShader"/>, <see cref="ScanlineShader"/> callbacks), clipping, and
/// images. An image's ImGui texture id is its <see cref="GpuTexture"/> id.
/// </summary>
internal sealed unsafe class UiGraphicsRenderer : IDisposable
{
    private enum Mode { Plain, Text, Scanlines }

    private readonly GpuProgram[] programs = new GpuProgram[3];
    private readonly int[,] locations = new int[3, 8];
    private const int Display = 0, Timing = 1, Background = 2, LineColor = 3, Lines = 4, Noise = 5, Misc = 6, TextureUnit = 7;
    private readonly GpuVertexArray vertexArray;
    private readonly GpuBuffer vertices, indices;
    private readonly GpuTexture white;
    private readonly HashSet<uint> textures = [];

    public UiGraphicsRenderer()
    {
        var source = File.ReadAllText(Path.Combine(EnginePaths.Shaders, "ui-graphics.glsl"));
        var vertex = ShaderSourceLoader.SelectStage(source, ShaderStage.Vertex);
        var fragment = ShaderSourceLoader.SelectStage(source, ShaderStage.Fragment);
        string[] names = ["uDisplay", "uTiming", "uBackground", "uLineColor", "uLines", "uNoise", "uMisc", "uTexture"];
        for (var mode = 0; mode < 3; mode++)
        {
            using var vertexShader = CreateShader(ShaderType.Vertex);
            using var fragmentShader = CreateShader(ShaderType.Fragment);
            ShaderSourceLoader.CompileSource(vertexShader, vertex, ShaderStage.Vertex);
            ShaderSourceLoader.CompileSource(fragmentShader, (Mode)mode switch
            {
                Mode.Text => Define(fragment, "UI_TEXT"),
                Mode.Scanlines => Define(fragment, "UI_SCANLINES"),
                _ => fragment
            }, ShaderStage.Fragment);
            programs[mode] = CreateProgram().Attach(vertexShader).Attach(fragmentShader).Link();
            for (var i = 0; i < names.Length; i++)
                locations[mode, i] = programs[mode].GetUniformLocation(names[i]);
            programs[mode].Uniform(locations[mode, TextureUnit], 0);
            programs[mode].Uniform(locations[mode, Misc], new float4(1, 0, 0, 0));
        }
        vertexArray = GenVertexArray().Bind();
        vertices = GenBuffer().Bind(BufferTarget.Vertex);
        indices = GenBuffer().Bind(BufferTarget.Index);
        var stride = sizeof(ImDrawVert);
        VertexAttribute(new VertexAttrib(0, 2, PixelType.Float, AttributeScaling.Float, stride, 0));
        VertexAttribute(new VertexAttrib(1, 2, PixelType.Float, AttributeScaling.Float, stride, 8));
        VertexAttribute(new VertexAttrib(2, 4, PixelType.UnsignedByte, AttributeScaling.Normalized, stride, 16));
        for (var i = 0u; i < 3; i++)
            EnableVertexAttribArray(i);
        BindVertexArray(default);
        white = GenTexture();
        BindTexture(TextureTarget.Texture2D, white);
        var pixel = 0xFFFFFFFFu;
        TexImage2D(TextureTarget.Texture2D, 0, GpuFormat.Rgba8, 1, 1, 0, PixelLayout.Rgba, PixelType.UnsignedByte, &pixel);
        TexSampling(TextureTarget.Texture2D, TextureFilterMode.Nearest, TextureFilterMode.Nearest, TextureWrap.ClampToEdge);
        BindTexture(TextureTarget.Texture2D, 0);
    }

    private static string Define(string source, string name)
    {
        var line = source.IndexOf('\n', source.IndexOf("#version", StringComparison.Ordinal));
        return source[..(line + 1)] + "#define " + name + "\n" + source[(line + 1)..];
    }

    /// <summary>Creates, updates and destroys ImGui's own textures as it asks.</summary>
    private void UpdateTextures(ImDrawDataPtr data) => ImGuiTextures.Update(data, textures);

    /// <summary>
    /// Draws the draw data into <paramref name="framebuffer"/> (0: the window), on top of what is there, leaving the render
    /// state it changed as it found it.
    /// </summary>
    public void Render(ImDrawDataPtr data, uint framebuffer = 0)
    {
        UpdateTextures(data);
        var width = (int)(data.DisplaySize.X * data.FramebufferScale.X);
        var height = (int)(data.DisplaySize.Y * data.FramebufferScale.Y);
        if (width <= 0 || height <= 0 || data.TotalVtxCount == 0)
            return;
        Span<int> saved = stackalloc int[12];
        GetIntegerv(StateQuery.Viewport, saved[..4]);
        var program = CurrentProgram;
        var drawFramebuffer = GetInteger(StateQuery.DrawFramebufferBinding);
        var activeTexture = GetInteger(StateQuery.ActiveTexture);
        ActiveTexture(0);
        var texture2D = GetInteger(StateQuery.TextureBinding2D);
        var vertexArrayBinding = GetInteger(StateQuery.VertexArrayBinding);
        bool blend = IsEnabled(Capability.Blend), depth = IsEnabled(Capability.DepthTest), cull = IsEnabled(Capability.CullFace), scissor = IsEnabled(Capability.ScissorTest);
        var depthMask = GetInteger(StateQuery.DepthWriteMask) != 0;

        // One upload of this frame's vertices and indices; new storage each frame, so frames in flight keep theirs.
        var vertexBytes = data.TotalVtxCount * sizeof(ImDrawVert);
        var indexBytes = data.TotalIdxCount * sizeof(ushort);
        var vertexData = new byte[vertexBytes];
        var indexData = new byte[indexBytes];
        int vertexOffset = 0, indexOffset = 0;
        for (var i = 0; i < data.CmdListsCount; i++)
        {
            var list = data.CmdLists.Data[i];
            var listVertices = MemoryMarshal.AsBytes(list.VtxBuffer.Span);
            var listIndices = MemoryMarshal.AsBytes(list.IdxBuffer.Span);
            listVertices.CopyTo(vertexData.AsSpan(vertexOffset));
            listIndices.CopyTo(indexData.AsSpan(indexOffset));
            vertexOffset += listVertices.Length;
            indexOffset += listIndices.Length;
        }
        BindVertexArray(vertexArray);
        vertices.Bind(BufferTarget.Vertex);
        BufferData<byte>(BufferTarget.Vertex, vertexData, BufferUsageHint.StreamDraw);
        indices.Bind(BufferTarget.Index);
        BufferData<byte>(BufferTarget.Index, indexData, BufferUsageHint.StreamDraw);

        BindFramebuffer(FramebufferTarget.Draw, framebuffer);
        Viewport(0, 0, width, height);
        Enable(Capability.Blend);
        BlendEquation(BlendOp.Add);
        BlendFuncSeparate(BlendFactor.SrcAlpha, BlendFactor.OneMinusSrcAlpha, BlendFactor.One, BlendFactor.OneMinusSrcAlpha);
        Disable(Capability.DepthTest);
        Disable(Capability.CullFace);
        Enable(Capability.ScissorTest);
        DepthMask(false);

        var mode = Mode.Plain;
        var display = new float4(data.DisplayPos.X, data.DisplayPos.Y, data.DisplaySize.X, data.DisplaySize.Y);
        void Use()
        {
            var current = programs[(int)mode].Use();
            current.Uniform(locations[(int)mode, Display], display);
        }
        Use();
        var textBegin = TextShader.BeginCallback;
        var textEnd = TextShader.EndCallback;
        var scanBegin = ScanlineShader.BeginCallback;
        var scanEnd = ScanlineShader.EndCallback;
        int baseVertex = 0, firstIndex = 0;
        for (var i = 0; i < data.CmdListsCount; i++)
        {
            var list = data.CmdLists.Data[i];
            for (var c = 0; c < list.CmdBuffer.Count; c++)
            {
                var command = list.CmdBuffer.DataRaw + c;
                var callback = command->UserCallback;
                if (callback != 0)
                {
                    if (callback == textBegin)
                    {
                        var p = *(TextShader.Parameters*)command->UserCallbackData;
                        mode = Mode.Text;
                        display = new float4(p.Position.X, p.Position.Y, p.Size.X, p.Size.Y);
                        Use();
                        programs[(int)mode].Uniform(locations[(int)mode, Timing], new float4(p.Time, 0, 0, 0));
                    }
                    else if (callback == scanBegin)
                    {
                        var p = *(ScanlineShader.Parameters*)command->UserCallbackData;
                        mode = Mode.Scanlines;
                        display = new float4(p.DisplayPosition.X, p.DisplayPosition.Y, p.DisplaySize.X, p.DisplaySize.Y);
                        Use();
                        var scan = programs[(int)mode];
                        scan.Uniform(locations[(int)mode, Timing], new float4(p.Time, 0, 0, 0));
                        scan.Uniform(locations[(int)mode, Background], p.Background);
                        scan.Uniform(locations[(int)mode, LineColor], p.LineColor);
                        scan.Uniform(locations[(int)mode, Lines], new float4(p.LineCount, p.BandWidth, p.ScrollSpeed, p.FlickerAmount));
                        scan.Uniform(locations[(int)mode, Noise], new float4(p.NoiseAmount, p.NoiseScale, p.NoiseSpeed.X, p.NoiseSpeed.Y));
                        scan.Uniform(locations[(int)mode, Misc], new float4(p.Opacity, 0, 0, 0));
                    }
                    else if (callback == textEnd || callback == scanEnd || callback == -8)
                    {
                        // ImDrawCallback_ResetRenderState is -8.
                        mode = Mode.Plain;
                        display = new float4(data.DisplayPos.X, data.DisplayPos.Y, data.DisplaySize.X, data.DisplaySize.Y);
                        Use();
                    }
                    continue; // Other callbacks drew for themselves; they have no place in a layer-drawn UI.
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
                var id = (uint)ImGui.PInvoke.ImDrawCmd_GetTexID(command).Value;
                Scissor(left, height - bottom, right - left, bottom - top);
                BindTexture(TextureTarget.Texture2D, id == 0 ? white : id);
                DrawIndexed(Topology.Triangles, IndexType.UShort, (int)command->ElemCount, 1, (firstIndex + (int)command->IdxOffset) * sizeof(ushort),
                    baseVertex + (int)command->VtxOffset, 0);
            }
            baseVertex += list.VtxBuffer.Span.Length;
            firstIndex += list.IdxBuffer.Span.Length;
        }

        // Back as found.
        SetEnabled(Capability.Blend, blend);
        SetEnabled(Capability.DepthTest, depth);
        SetEnabled(Capability.CullFace, cull);
        SetEnabled(Capability.ScissorTest, scissor);
        DepthMask(depthMask);
        BindTexture(TextureTarget.Texture2D, (uint)texture2D);
        ActiveTexture(activeTexture - 0x84C0);
        BindVertexArray(new GpuVertexArray((uint)vertexArrayBinding));
        UseProgram(program);
        BindFramebuffer(FramebufferTarget.Draw, (uint)drawFramebuffer);
        Viewport(saved[0], saved[1], saved[2], saved[3]);
    }

    private static void SetEnabled(Capability capability, bool enabled)
    {
        if (enabled)
            Enable(capability);
        else
            Disable(capability);
    }

    public void Dispose()
    {
        foreach (var program in programs)
            program.Dispose();
        DeleteVertexArray(vertexArray);
        DeleteBuffer(vertices);
        DeleteBuffer(indices);
        foreach (var texture in textures)
            DeleteTexture(new GpuTexture(texture));
        DeleteTexture(white);
    }
}
