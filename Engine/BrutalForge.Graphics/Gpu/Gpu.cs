using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using Brutal.Numerics;

namespace BrutalForge.Graphics;

/// <summary>
/// The immediate graphics API the renderer, editor and games draw with (see GRAPHICS.md): resources named by handles,
/// render state set by calls, draws recorded in order. <see cref="Api"/> sends them to the backend of the current
/// <see cref="GraphicsDevice"/>: OpenGL directly, or Vulkan through a state tracker that builds pipelines, render passes
/// and descriptor sets from the state at each draw.
/// </summary>
/// <remarks>
/// Conventions are OpenGL's on every backend: clip-space depth -1..1, framebuffer and texture rows from the bottom,
/// counter-clockwise front faces, texture units chosen by setting a sampler uniform. Shaders are desktop GLSL (430+).
/// </remarks>
public static unsafe class Gpu
{
    private static GpuApi? api;

    /// <summary>The backend calls go to. Set by <see cref="GraphicsDevice"/> (OpenGL until a device says otherwise).</summary>
    public static GpuApi Api
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => api ??= new OpenGl.OpenGlApi();
        set => api = value;
    }

    public static GraphicsBackend Backend => Api.Backend;
    /// <summary>
    /// Decodes compressed texture data (format, width, height, blocks) to RGBA8 for GPUs that cannot store the format (BC
    /// textures on phones); set by the engine, which has the decoders.
    /// </summary>
    public static Func<GpuFormat, int, int, byte[], byte[]?>? CompressedDecoder { get; set; }
    /// <summary>True once the backend can take calls (an OpenGL context's functions are loaded, or a Vulkan device exists).</summary>
    public static bool IsReady => Api.IsReady;
    /// <summary>True on OpenGL ES (Android's OpenGL backend).</summary>
    public static bool IsEs => Api.IsEs;
    public static bool Supports(GpuFeature feature) => Api.Supports(feature);
    /// <summary>True when the device's driver lists <paramref name="name"/> (OpenGL extension names; Vulkan answers for
    /// the ones it emulates).</summary>
    public static bool HasExtension(string name) => Api.HasExtension(name);

    // ---- State ----
    public static void Enable(Capability capability) => Api.Enable(capability);
    public static void Disable(Capability capability) => Api.Disable(capability);
    public static bool IsEnabled(Capability capability) => Api.IsEnabled(capability);
    public static void BlendFunc(BlendFactor source, BlendFactor destination) => Api.BlendFuncSeparate(source, destination, source, destination);
    public static void BlendFuncSeparate(BlendFactor source, BlendFactor destination, BlendFactor sourceAlpha, BlendFactor destinationAlpha)
        => Api.BlendFuncSeparate(source, destination, sourceAlpha, destinationAlpha);
    public static void BlendEquation(BlendOp op) => Api.BlendEquationSeparate(op, op);
    public static void BlendEquationSeparate(BlendOp color, BlendOp alpha) => Api.BlendEquationSeparate(color, alpha);
    public static void DepthMask(bool write) => Api.DepthMask(write);
    public static void DepthFunc(CompareFunc func) => Api.DepthFunc(func);
    public static void ColorMask(bool red, bool green, bool blue, bool alpha) => Api.ColorMask(red, green, blue, alpha);
    public static void CullFace(PolygonFace face) => Api.CullFace(face);
    public static void FrontFace(FrontFaceMode mode) => Api.FrontFace(mode);
    public static void PolygonMode(PolygonFace face, PolygonFill fill) => Api.PolygonMode(face, fill);
    public static void PolygonOffset(float factor, float units) => Api.PolygonOffset(factor, units);
    public static void Viewport(int x, int y, int width, int height) => Api.Viewport(x, y, width, height);
    public static void Scissor(int x, int y, int width, int height) => Api.Scissor(x, y, width, height);
    public static void ClearColor(float4 color) => Api.ClearColor(color);
    public static void ClearColor(float red, float green, float blue, float alpha) => Api.ClearColor(new float4(red, green, blue, alpha));
    public static void ClearDepth(float depth) => Api.ClearDepth(depth);
    /// <summary>Clears the bound framebuffer's buffers (respecting the scissor test and colour/depth write masks).</summary>
    public static void Clear(ClearMask mask) => Api.Clear(mask);
    /// <summary>Clears one buffer: colour attachment <paramref name="drawBuffer"/> (four floats) or depth (one float).</summary>
    public static void ClearBuffer(ClearBufferKind buffer, int drawBuffer, ReadOnlySpan<float> value) => Api.ClearBuffer(buffer, drawBuffer, value);
    /// <summary>Waits until the GPU has finished everything submitted.</summary>
    public static void Finish() => Api.Finish();
    /// <summary>Sends recorded work to the GPU without waiting.</summary>
    public static void Flush() => Api.Flush();
    public static GpuError GetError() => Api.GetError();
    public static void GetIntegerv(StateQuery query, Span<int> values) => Api.GetIntegerv(query, values);
    public static int GetInteger(StateQuery query)
    {
        Span<int> value = stackalloc int[4];
        Api.GetIntegerv(query, value);
        return value[0];
    }
    public static void GetIntegerv(PixelStore parameter, Span<int> values) => Api.GetIntegerv((StateQuery)(uint)parameter, values);
    public static void GetFloatv(StateQuery query, Span<float> values) => Api.GetFloatv(query, values);
    public static string GetString(StringName name) => Api.GetString(name);

    // ---- Textures ----
    public static GpuTexture GenTexture() => Api.GenTexture();
    public static void GenTextures(Span<GpuTexture> textures)
    {
        for (var i = 0; i < textures.Length; i++)
            textures[i] = Api.GenTexture();
    }
    public static void DeleteTexture(GpuTexture texture)
    {
        if (texture.Id != 0)
            Api.DeleteTexture(texture);
    }
    public static void DeleteTextures(ReadOnlySpan<GpuTexture> textures)
    {
        foreach (var texture in textures)
            DeleteTexture(texture);
    }
    /// <summary>Selects the texture unit <see cref="BindTexture(TextureTarget, uint)"/> binds to.</summary>
    public static void ActiveTexture(int unit) => Api.ActiveTexture(unit);
    public static void ActiveTexture(uint unit) => Api.ActiveTexture((int)unit);
    public static void BindTexture(TextureTarget target, uint texture) => Api.BindTexture(target, texture);
    public static void BindTexture(TextureTarget target, GpuTexture texture) => Api.BindTexture(target, texture.Id);
    /// <summary>Allocates (and fills, when <paramref name="pixels"/> is not null) mip <paramref name="level"/> of the
    /// bound texture. Rows are bottom first.</summary>
    public static void TexImage2D(TextureTarget target, int level, GpuFormat internalFormat, int width, int height, int border, PixelLayout format, PixelType type, void* pixels)
        => Api.TexImage2D(target, level, internalFormat, width, height, format, type, pixels);
    public static void TexImage2D(TextureTarget target, int level, int internalFormat, int width, int height, int border, PixelLayout format, PixelType type, void* pixels)
        => Api.TexImage2D(target, level, (GpuFormat)internalFormat, width, height, format, type, pixels);
    public static void TexImage3D(TextureTarget target, int level, GpuFormat internalFormat, int width, int height, int depth, int border, PixelLayout format, PixelType type, void* pixels)
        => Api.TexImage3D(target, level, internalFormat, width, height, depth, format, type, pixels);
    public static void TexSubImage2D(TextureTarget target, int level, int x, int y, int width, int height, PixelLayout format, PixelType type, void* pixels)
        => Api.TexSubImage2D(target, level, x, y, width, height, format, type, pixels);
    public static void TexSubImage3D(TextureTarget target, int level, int x, int y, int z, int width, int height, int depth, PixelLayout format, PixelType type, void* pixels)
        => Api.TexSubImage3D(target, level, x, y, z, width, height, depth, format, type, pixels);
    public static void TexStorage2D(TextureTarget target, int levels, GpuFormat format, int width, int height) => Api.TexStorage2D(target, levels, format, width, height);
    public static void CompressedTexImage2D(TextureTarget target, int level, GpuFormat format, int width, int height, int border, int imageSize, void* data)
        => Api.CompressedTexImage2D(target, level, format, width, height, imageSize, data);
    public static void TexParameter(TextureTarget target, TextureParameter parameter, int value) => Api.TexParameter(target, parameter, value);
    public static void TexParameter(TextureTarget target, TextureParameter parameter, float value) => Api.TexParameter(target, parameter, value);
    public static void TexParameter(TextureTarget target, TextureParameter parameter, TextureFilterMode value) => Api.TexParameter(target, parameter, (int)value);
    public static void TexParameter(TextureTarget target, TextureParameter parameter, TextureWrap value) => Api.TexParameter(target, parameter, (int)value);
    public static void TexParameter(TextureTarget target, TextureParameter parameter, ReadOnlySpan<float> values) => Api.TexParameter(target, parameter, values);
    public static void TexParameter(TextureTarget target, TextureParameter parameter, ReadOnlySpan<int> values)
    {
        Span<float> floats = stackalloc float[values.Length];
        for (var i = 0; i < values.Length; i++)
            floats[i] = values[i];
        if (parameter is TextureParameter.SwizzleRgba)
            for (var i = 0; i < values.Length; i++)
                Api.TexParameter(target, TextureParameter.SwizzleR + (uint)i, values[i]);
        else
            Api.TexParameter(target, parameter, floats);
    }
    /// <summary>Filtering and wrapping of the bound texture in one call.</summary>
    public static void TexSampling(TextureTarget target, TextureFilterMode min, TextureFilterMode mag, TextureWrap wrap)
    {
        Api.TexParameter(target, TextureParameter.MinFilter, (int)min);
        Api.TexParameter(target, TextureParameter.MagFilter, (int)mag);
        Api.TexParameter(target, TextureParameter.WrapS, (int)wrap);
        Api.TexParameter(target, TextureParameter.WrapT, (int)wrap);
        if (target is TextureTarget.CubeMap or TextureTarget.Texture3D)
            Api.TexParameter(target, TextureParameter.WrapR, (int)wrap);
    }
    public static void GenerateMipmap(TextureTarget target) => Api.GenerateMipmap(target);
    /// <summary>Reads mip <paramref name="level"/> of the bound texture (bottom row first). Waits for the GPU.</summary>
    public static void GetTexImage(TextureTarget target, int level, PixelLayout format, PixelType type, void* pixels) => Api.GetTexImage(target, level, format, type, pixels);
    /// <summary>Makes the bound texture buffer texture read <paramref name="buffer"/> as <paramref name="format"/> texels.</summary>
    public static void TexBuffer(GpuFormat format, GpuBuffer buffer) => Api.TexBuffer(format, buffer);
    public static void BindImageTexture(uint unit, GpuTexture texture, int level, bool layered, int layer, ImageAccess access, GpuFormat format)
        => Api.BindImageTexture(unit, texture, level, layered, layer, access, format);
    public static void BindImageTexture(uint unit, uint texture, int level, bool layered, int layer, ImageAccess access, GpuFormat format)
        => Api.BindImageTexture(unit, new GpuTexture(texture), level, layered, layer, access, format);
    public static void BindSampler(uint unit, GpuSampler sampler) => Api.BindSampler(unit, sampler);
    public static void PixelStorei(PixelStore parameter, int value) => Api.PixelStore(parameter, value);

    // ---- Buffers ----
    public static GpuBuffer GenBuffer() => Api.GenBuffer();
    public static void GenBuffers(Span<GpuBuffer> buffers)
    {
        for (var i = 0; i < buffers.Length; i++)
            buffers[i] = Api.GenBuffer();
    }
    public static void DeleteBuffer(GpuBuffer buffer)
    {
        if (buffer.Id != 0)
            Api.DeleteBuffer(buffer);
    }
    public static void DeleteBuffers(ReadOnlySpan<GpuBuffer> buffers)
    {
        foreach (var buffer in buffers)
            DeleteBuffer(buffer);
    }
    public static void BindBuffer(BufferTarget target, GpuBuffer buffer) => Api.BindBuffer(target, buffer);
    public static void BindBuffer(BufferTarget target, uint buffer) => Api.BindBuffer(target, new GpuBuffer(buffer));
    /// <summary>Binds the whole buffer to indexed binding <paramref name="index"/> (uniform or storage block binding).</summary>
    public static void BindBufferBase(BufferTarget target, uint index, GpuBuffer buffer) => Api.BindBufferRange(target, index, buffer, 0, -1);
    public static void BindBufferBase(BufferTarget target, uint index, uint buffer) => Api.BindBufferRange(target, index, new GpuBuffer(buffer), 0, -1);
    public static void BindBufferRange(BufferTarget target, uint index, GpuBuffer buffer, nint offset, nint size) => Api.BindBufferRange(target, index, buffer, offset, size);
    /// <summary>Replaces the bound buffer's storage with <paramref name="size"/> bytes (from <paramref name="data"/> when not null).</summary>
    public static void BufferData(BufferTarget target, nint size, void* data, BufferUsageHint usage) => Api.BufferData(target, size, data, usage);
    public static void BufferData<T>(BufferTarget target, ReadOnlySpan<T> data, BufferUsageHint usage) where T : unmanaged
    {
        fixed (T* pointer = data)
            Api.BufferData(target, data.Length * sizeof(T), pointer, usage);
    }
    public static void BufferSubData(BufferTarget target, nint offset, nint size, void* data) => Api.BufferSubData(target, offset, size, data);
    public static void BufferSubData<T>(BufferTarget target, nint offset, ReadOnlySpan<T> data) where T : unmanaged
    {
        fixed (T* pointer = data)
            Api.BufferSubData(target, offset, data.Length * sizeof(T), pointer);
    }
    /// <summary>Reads part of the bound buffer back. Waits for the GPU.</summary>
    public static void GetBufferSubData(BufferTarget target, nint offset, nint size, void* data) => Api.GetBufferSubData(target, offset, size, data);
    public static void* MapBufferRange(BufferTarget target, nint offset, nint length, MapAccess access) => Api.MapBufferRange(target, offset, length, access);
    public static bool UnmapBuffer(BufferTarget target) => Api.UnmapBuffer(target);
    public static void CopyBufferSubData(BufferTarget readTarget, BufferTarget writeTarget, nint readOffset, nint writeOffset, nint size)
        => Api.CopyBufferSubData(readTarget, writeTarget, readOffset, writeOffset, size);

    // ---- Vertex input ----
    public static GpuVertexArray GenVertexArray() => Api.GenVertexArray();
    public static void DeleteVertexArray(GpuVertexArray vertexArray)
    {
        if (vertexArray.Id != 0)
            Api.DeleteVertexArray(vertexArray);
    }
    public static void DeleteVertexArrays(ReadOnlySpan<GpuVertexArray> vertexArrays)
    {
        foreach (var vertexArray in vertexArrays)
            DeleteVertexArray(vertexArray);
    }
    public static void BindVertexArray(GpuVertexArray vertexArray) => Api.BindVertexArray(vertexArray);
    /// <summary>Points attribute <see cref="VertexAttrib.Location"/> at the buffer bound to <see cref="BufferTarget.Vertex"/>.</summary>
    public static void VertexAttribute(VertexAttrib attribute) => Api.VertexAttribPointer(attribute.Location, attribute.Count, attribute.Type, attribute.Behavior, attribute.Stride, attribute.Offset);
    public static void VertexAttribPointer(uint location, int count, PixelType type, bool normalized, int stride, nint offset)
        => Api.VertexAttribPointer(location, count, type, normalized ? AttributeScaling.Normalized : AttributeScaling.Float, stride, offset);
    public static void VertexAttribIPointer(uint location, int count, PixelType type, int stride, nint offset)
        => Api.VertexAttribPointer(location, count, type, AttributeScaling.Integer, stride, offset);
    public static void EnableVertexAttribArray(uint location) => Api.EnableVertexAttribArray(location, true);
    public static void DisableVertexAttribArray(uint location) => Api.EnableVertexAttribArray(location, false);
    public static void VertexAttribDivisor(uint location, uint divisor) => Api.VertexAttribDivisor(location, divisor);

    // ---- Programs ----
    public static GpuShader CreateShader(ShaderType type) => Api.CreateShader(type);
    public static GpuProgram CreateProgram() => Api.CreateProgram();
    public static void UseProgram(GpuProgram program) => Api.UseProgram(program);
    /// <summary>The program <see cref="UseProgram"/> last bound.</summary>
    public static GpuProgram CurrentProgram => Api.CurrentProgram;
    public static int GetUniformLocation(GpuProgram program, string name) => Api.GetUniformLocation(program, name);
    public static int GetUniformLocation(GpuProgram program, ReadOnlySpan<byte> name) => Api.GetUniformLocation(program, Utf8Name(name));
    public static int GetProgram(GpuProgram program, ProgramParameter parameter) => Api.GetProgram(program, parameter);

    internal static string Utf8Name(ReadOnlySpan<byte> name)
    {
        var end = name.IndexOf((byte)0);
        return Encoding.UTF8.GetString(end < 0 ? name : name[..end]);
    }

    // Uniforms of the program in use.
    public static void Uniform(int location, int value) => Api.SetUniform(0, location, UniformType.Int, 1, &value);
    public static void Uniform(int location, bool value) { var v = value ? 1 : 0; Api.SetUniform(0, location, UniformType.Int, 1, &v); }
    public static void Uniform(int location, uint value) => Api.SetUniform(0, location, UniformType.UInt, 1, &value);
    public static void Uniform(int location, float value) => Api.SetUniform(0, location, UniformType.Float, 1, &value);
    public static void Uniform(int location, int2 value) => Api.SetUniform(0, location, UniformType.Int2, 1, &value);
    public static void Uniform(int location, int3 value) => Api.SetUniform(0, location, UniformType.Int3, 1, &value);
    public static void Uniform(int location, int4 value) => Api.SetUniform(0, location, UniformType.Int4, 1, &value);
    public static void Uniform(int location, uint2 value) => Api.SetUniform(0, location, UniformType.UInt2, 1, &value);
    public static void Uniform(int location, uint3 value) => Api.SetUniform(0, location, UniformType.UInt3, 1, &value);
    public static void Uniform(int location, uint4 value) => Api.SetUniform(0, location, UniformType.UInt4, 1, &value);
    public static void Uniform(int location, float2 value) => Api.SetUniform(0, location, UniformType.Float2, 1, &value);
    public static void Uniform(int location, float3 value) => Api.SetUniform(0, location, UniformType.Float3, 1, &value);
    public static void Uniform(int location, float4 value) => Api.SetUniform(0, location, UniformType.Float4, 1, &value);
    public static void Uniform(int location, in float2x2 value, bool transpose = false) { fixed (float2x2* p = &value) Api.SetUniform(0, location, UniformType.Mat2, 1, p, transpose); }
    public static void Uniform(int location, in float3x3 value, bool transpose = false) { fixed (float3x3* p = &value) Api.SetUniform(0, location, UniformType.Mat3, 1, p, transpose); }
    public static void Uniform(int location, in float4x4 value, bool transpose = false) { fixed (float4x4* p = &value) Api.SetUniform(0, location, UniformType.Mat4, 1, p, transpose); }
    public static void UniformArray(int location, ReadOnlySpan<int> values) { fixed (int* p = values) Api.SetUniform(0, location, UniformType.Int, values.Length, p); }
    public static void UniformArray(int location, ReadOnlySpan<float> values) { fixed (float* p = values) Api.SetUniform(0, location, UniformType.Float, values.Length, p); }
    public static void UniformArray(int location, ReadOnlySpan<float2> values) { fixed (float2* p = values) Api.SetUniform(0, location, UniformType.Float2, values.Length, p); }
    public static void UniformArray(int location, ReadOnlySpan<float3> values) { fixed (float3* p = values) Api.SetUniform(0, location, UniformType.Float3, values.Length, p); }
    public static void UniformArray(int location, ReadOnlySpan<float4> values) { fixed (float4* p = values) Api.SetUniform(0, location, UniformType.Float4, values.Length, p); }
    public static void UniformArray(int location, ReadOnlySpan<int4> values) { fixed (int4* p = values) Api.SetUniform(0, location, UniformType.Int4, values.Length, p); }
    public static void UniformArray(int location, ReadOnlySpan<float4x4> values, bool transpose = false) { fixed (float4x4* p = values) Api.SetUniform(0, location, UniformType.Mat4, values.Length, p, transpose); }

    // ---- Drawing ----
    /// <summary>Draws <paramref name="vertexCount"/> vertices from <paramref name="firstVertex"/>, instanced.</summary>
    public static void Draw(Topology topology, int vertexCount, int instanceCount = 1, int firstVertex = 0, int firstInstance = 0)
        => Api.Draw(topology, vertexCount, instanceCount, firstVertex, firstInstance);
    public static void DrawArrays(Topology topology, int firstVertex, int vertexCount) => Api.Draw(topology, vertexCount, 1, firstVertex, 0);
    /// <summary>Indexed draw from the vertex array's index buffer; <paramref name="indexByteOffset"/> is in bytes.</summary>
    public static void DrawIndexed(Topology topology, IndexType type, int indexCount, int instanceCount, int indexByteOffset, int baseVertex, int firstInstance)
        => Api.DrawIndexed(topology, type, indexCount, instanceCount, indexByteOffset, baseVertex, firstInstance);
    /// <summary>Indexed indirect draws read from the buffer bound to <see cref="BufferTarget.DrawIndirect"/>.</summary>
    public static void MultiDrawIndexedIndirect(Topology topology, IndexType type, nint byteOffset, int drawCount, int stride)
        => Api.MultiDrawIndexedIndirect(topology, type, byteOffset, drawCount, stride);
    public static void MultiDrawIndirect(Topology topology, nint byteOffset, int drawCount, int stride) => Api.MultiDrawIndirect(topology, byteOffset, drawCount, stride);
    public static void DispatchCompute(uint groupsX, uint groupsY, uint groupsZ) => Api.DispatchCompute(groupsX, groupsY, groupsZ);
    /// <summary>Makes the effects of earlier shader writes visible to the uses <paramref name="mask"/> names.</summary>
    public static void MemoryBarrier(MemoryBarrierMask mask) => Api.MemoryBarrier(mask);

    // ---- Framebuffers ----
    public static GpuFramebuffer GenFramebuffer() => Api.GenFramebuffer();
    public static void GenFramebuffers(Span<GpuFramebuffer> framebuffers)
    {
        for (var i = 0; i < framebuffers.Length; i++)
            framebuffers[i] = Api.GenFramebuffer();
    }
    public static void DeleteFramebuffer(GpuFramebuffer framebuffer)
    {
        if (framebuffer.Id != 0)
            Api.DeleteFramebuffer(framebuffer);
    }
    public static void DeleteFramebuffers(ReadOnlySpan<GpuFramebuffer> framebuffers)
    {
        foreach (var framebuffer in framebuffers)
            DeleteFramebuffer(framebuffer);
    }
    public static void BindFramebuffer(FramebufferTarget target, GpuFramebuffer framebuffer) => Api.BindFramebuffer(target, framebuffer);
    public static void BindFramebuffer(FramebufferTarget target, uint framebuffer) => Api.BindFramebuffer(target, new GpuFramebuffer(framebuffer));
    public static void FramebufferTexture2D(FramebufferTarget target, Attachment attachment, TextureTarget textureTarget, uint texture, int level)
        => Api.FramebufferTexture(target, attachment, textureTarget, texture, level, 0);
    public static void FramebufferTextureLayer(FramebufferTarget target, Attachment attachment, uint texture, int level, int layer)
        => Api.FramebufferTexture(target, attachment, TextureTarget.Texture2DArray, texture, level, layer);
    public static void FramebufferRenderbuffer(FramebufferTarget target, Attachment attachment, RenderbufferTarget renderbufferTarget, GpuRenderbuffer renderbuffer)
        => Api.FramebufferRenderbuffer(target, attachment, renderbuffer);
    public static FramebufferStatus CheckFramebufferStatus(FramebufferTarget target) => Api.CheckFramebufferStatus(target);
    public static void DrawBuffers(ReadOnlySpan<Attachment> buffers) => Api.DrawBuffers(buffers);
    public static void DrawBuffer(Attachment buffer) => Api.DrawBuffers([buffer]);
    public static void ReadBuffer(Attachment buffer) => Api.ReadBuffer(buffer);
    public static void BlitFramebuffer(int srcX0, int srcY0, int srcX1, int srcY1, int dstX0, int dstY0, int dstX1, int dstY1, ClearMask mask, TextureFilterMode filter)
        => Api.BlitFramebuffer(srcX0, srcY0, srcX1, srcY1, dstX0, dstY0, dstX1, dstY1, mask, filter);
    /// <summary>Reads pixels of the read framebuffer (bottom row first), or into the buffer bound to
    /// <see cref="BufferTarget.PixelPack"/> at byte offset <paramref name="pixels"/>. Without a pack buffer it waits for the GPU.</summary>
    public static void ReadPixels(int x, int y, int width, int height, PixelLayout format, PixelType type, void* pixels)
        => Api.ReadPixels(x, y, width, height, format, type, pixels);
    public static int GetFramebufferAttachmentParameter(FramebufferTarget target, Attachment attachment, FramebufferAttachmentParameter parameter)
        => Api.GetFramebufferAttachmentParameter(target, attachment, parameter);
    public static void GetFramebufferAttachmentParameteriv(FramebufferTarget target, Attachment attachment, FramebufferAttachmentParameter parameter, Span<int> value)
        => value[0] = Api.GetFramebufferAttachmentParameter(target, attachment, parameter);

    public static GpuRenderbuffer GenRenderbuffer() => Api.GenRenderbuffer();
    public static void GenRenderbuffers(Span<GpuRenderbuffer> renderbuffers)
    {
        for (var i = 0; i < renderbuffers.Length; i++)
            renderbuffers[i] = Api.GenRenderbuffer();
    }
    public static void DeleteRenderbuffers(ReadOnlySpan<GpuRenderbuffer> renderbuffers)
    {
        foreach (var renderbuffer in renderbuffers)
            if (renderbuffer.Id != 0)
                Api.DeleteRenderbuffer(renderbuffer);
    }
    public static void BindRenderbuffer(RenderbufferTarget target, GpuRenderbuffer renderbuffer) => Api.BindRenderbuffer(renderbuffer);
    public static void RenderbufferStorage(RenderbufferTarget target, GpuFormat format, int width, int height) => Api.RenderbufferStorage(format, width, height);

    // ---- Queries and fences ----
    public static GpuQuery GenQuery() => Api.GenQuery();
    public static void GenQueries(Span<GpuQuery> queries)
    {
        for (var i = 0; i < queries.Length; i++)
            queries[i] = Api.GenQuery();
    }
    public static void DeleteQueries(ReadOnlySpan<GpuQuery> queries)
    {
        foreach (var query in queries)
            if (query.Id != 0)
                Api.DeleteQuery(query);
    }
    public static void BeginQuery(QueryTarget target, GpuQuery query) => Api.BeginQuery(target, query);
    public static void EndQuery(QueryTarget target) => Api.EndQuery(target);
    /// <summary>Writes the GPU time into <paramref name="query"/> when the GPU gets here.</summary>
    public static void QueryCounter(GpuQuery query) => Api.QueryCounter(query);
    /// <summary>A query's result or availability. Asking for the result waits for it.</summary>
    public static ulong GetQueryObject(GpuQuery query, QueryResult parameter) => Api.GetQueryObject(query, parameter);
    public static void GetQueryObjectuiv(uint query, QueryResult parameter, Span<uint> value) => value[0] = (uint)Api.GetQueryObject(new GpuQuery(query), parameter);
    public static void GetQueryObjectiv(uint query, QueryResult parameter, Span<int> value) => value[0] = (int)Api.GetQueryObject(new GpuQuery(query), parameter);
    public static void GetQueryObjectui64v(uint query, QueryResult parameter, Span<ulong> value) => value[0] = Api.GetQueryObject(new GpuQuery(query), parameter);
    public static GpuSync FenceSync() => Api.FenceSync();
    public static SyncResult ClientWaitSync(GpuSync sync, bool flush, ulong timeoutNanoseconds) => Api.ClientWaitSync(sync, flush, timeoutNanoseconds);
    public static void DeleteSync(GpuSync sync)
    {
        if (!sync.IsNull)
            Api.DeleteSync(sync);
    }
}

/// <summary>Value types of uniforms set through <see cref="Gpu"/>.</summary>
public enum UniformType : byte
{
    Int, UInt, Float, Int2, Int3, Int4, UInt2, UInt3, UInt4, Float2, Float3, Float4, Mat2, Mat3, Mat4
}

/// <summary>A linked shader program. Uniform setters write the program's own values whether or not it is in use.</summary>
public record struct GpuProgram(uint Id) : IDisposable
{
    public static implicit operator uint(GpuProgram program) => program.Id;
    /// <summary>Makes this the program draws use, and returns it.</summary>
    public readonly GpuProgram Use()
    {
        Gpu.Api.UseProgram(this);
        return this;
    }
    public readonly GpuProgram Attach(GpuShader shader)
    {
        Gpu.Api.AttachShader(this, shader);
        return this;
    }
    /// <summary>Links the attached stages; throws <see cref="GpuShaderException"/> with the linker's log when it fails.</summary>
    public readonly GpuProgram Link()
    {
        Gpu.Api.LinkProgram(this);
        return this;
    }
    public readonly int GetUniformLocation(ReadOnlySpan<byte> name) => Gpu.Api.GetUniformLocation(this, Gpu.Utf8Name(name));
    public readonly int GetUniformLocation(string name) => Gpu.Api.GetUniformLocation(this, name);
    public readonly void Dispose()
    {
        if (Id != 0)
            Gpu.Api.DeleteProgram(this);
    }

    private readonly unsafe void Set(int location, UniformType type, int count, void* data, bool transpose = false) => Gpu.Api.SetUniform(Id, location, type, count, data, transpose);
    public readonly unsafe void Uniform(int location, int value) => Set(location, UniformType.Int, 1, &value);
    public readonly unsafe void Uniform(int location, uint value) => Set(location, UniformType.UInt, 1, &value);
    public readonly unsafe void Uniform(int location, float value) => Set(location, UniformType.Float, 1, &value);
    public readonly unsafe void Uniform(int location, int2 value) => Set(location, UniformType.Int2, 1, &value);
    public readonly unsafe void Uniform(int location, int3 value) => Set(location, UniformType.Int3, 1, &value);
    public readonly unsafe void Uniform(int location, int4 value) => Set(location, UniformType.Int4, 1, &value);
    public readonly unsafe void Uniform(int location, uint2 value) => Set(location, UniformType.UInt2, 1, &value);
    public readonly unsafe void Uniform(int location, uint3 value) => Set(location, UniformType.UInt3, 1, &value);
    public readonly unsafe void Uniform(int location, uint4 value) => Set(location, UniformType.UInt4, 1, &value);
    public readonly unsafe void Uniform(int location, float2 value) => Set(location, UniformType.Float2, 1, &value);
    public readonly unsafe void Uniform(int location, float3 value) => Set(location, UniformType.Float3, 1, &value);
    public readonly unsafe void Uniform(int location, float4 value) => Set(location, UniformType.Float4, 1, &value);
    public readonly unsafe void Uniform(int location, in float2x2 value, bool transpose = false) { fixed (float2x2* p = &value) Set(location, UniformType.Mat2, 1, p, transpose); }
    public readonly unsafe void Uniform(int location, in float3x3 value, bool transpose = false) { fixed (float3x3* p = &value) Set(location, UniformType.Mat3, 1, p, transpose); }
    public readonly unsafe void Uniform(int location, in float4x4 value, bool transpose = false) { fixed (float4x4* p = &value) Set(location, UniformType.Mat4, 1, p, transpose); }
    public readonly unsafe void UniformArray(int location, ReadOnlySpan<int> values) { fixed (int* p = values) Set(location, UniformType.Int, values.Length, p); }
    public readonly unsafe void UniformArray(int location, ReadOnlySpan<float> values) { fixed (float* p = values) Set(location, UniformType.Float, values.Length, p); }
    public readonly unsafe void UniformArray(int location, ReadOnlySpan<float2> values) { fixed (float2* p = values) Set(location, UniformType.Float2, values.Length, p); }
    public readonly unsafe void UniformArray(int location, ReadOnlySpan<float3> values) { fixed (float3* p = values) Set(location, UniformType.Float3, values.Length, p); }
    public readonly unsafe void UniformArray(int location, ReadOnlySpan<float4> values) { fixed (float4* p = values) Set(location, UniformType.Float4, values.Length, p); }
    public readonly unsafe void UniformArray(int location, ReadOnlySpan<int4> values) { fixed (int4* p = values) Set(location, UniformType.Int4, values.Length, p); }
    public readonly unsafe void UniformArray(int location, ReadOnlySpan<float4x4> values, bool transpose = false) { fixed (float4x4* p = values) Set(location, UniformType.Mat4, values.Length, p, transpose); }
    public readonly void Uniform(ReadOnlySpan<byte> name, uint value) => Uniform(GetUniformLocation(name), value);
    public readonly void Uniform(ReadOnlySpan<byte> name, int value) => Uniform(GetUniformLocation(name), value);
    public readonly void Uniform(ReadOnlySpan<byte> name, float value) => Uniform(GetUniformLocation(name), value);
    public readonly void Uniform(ReadOnlySpan<byte> name, float2 value) => Uniform(GetUniformLocation(name), value);
    public readonly void Uniform(ReadOnlySpan<byte> name, float3 value) => Uniform(GetUniformLocation(name), value);
    public readonly void Uniform(ReadOnlySpan<byte> name, float4 value) => Uniform(GetUniformLocation(name), value);
    public readonly void Uniform(ReadOnlySpan<byte> name, in float4x4 value, bool transpose = false) => Uniform(GetUniformLocation(name), in value, transpose);
    /// <summary>Reads back a float uniform (diagnostics).</summary>
    public readonly unsafe void GetUniform(int location, out float value) { float v; Gpu.Api.GetUniform(Id, location, UniformType.Float, &v); value = v; }
    public readonly unsafe void GetUniform(int location, out int value) { int v; Gpu.Api.GetUniform(Id, location, UniformType.Int, &v); value = v; }
    public readonly unsafe void GetUniform(int location, out float4 value) { float4 v; Gpu.Api.GetUniform(Id, location, UniformType.Float4, &v); value = v; }
}

/// <summary>
/// One backend of <see cref="Gpu"/>. Calls arrive in recording order on the thread that owns the device.
/// </summary>
public abstract unsafe class GpuApi
{
    public abstract GraphicsBackend Backend { get; }
    public virtual bool IsEs => false;
    public virtual bool IsReady => true;
    public abstract bool Supports(GpuFeature feature);
    public abstract bool HasExtension(string name);

    public abstract void Enable(Capability capability);
    public abstract void Disable(Capability capability);
    public abstract bool IsEnabled(Capability capability);
    public abstract void BlendFuncSeparate(BlendFactor source, BlendFactor destination, BlendFactor sourceAlpha, BlendFactor destinationAlpha);
    public abstract void BlendEquationSeparate(BlendOp color, BlendOp alpha);
    public abstract void DepthMask(bool write);
    public abstract void DepthFunc(CompareFunc func);
    public abstract void ColorMask(bool red, bool green, bool blue, bool alpha);
    public abstract void CullFace(PolygonFace face);
    public abstract void FrontFace(FrontFaceMode mode);
    public abstract void PolygonMode(PolygonFace face, PolygonFill fill);
    public abstract void PolygonOffset(float factor, float units);
    public abstract void Viewport(int x, int y, int width, int height);
    public abstract void Scissor(int x, int y, int width, int height);
    public abstract void ClearColor(float4 color);
    public abstract void ClearDepth(float depth);
    public abstract void Clear(ClearMask mask);
    public abstract void ClearBuffer(ClearBufferKind buffer, int drawBuffer, ReadOnlySpan<float> value);
    public abstract void Finish();
    public abstract void Flush();
    public abstract GpuError GetError();
    public abstract void GetIntegerv(StateQuery query, Span<int> values);
    public abstract void GetFloatv(StateQuery query, Span<float> values);
    public abstract string GetString(StringName name);

    public abstract GpuTexture GenTexture();
    public abstract void DeleteTexture(GpuTexture texture);
    public abstract void ActiveTexture(int unit);
    public abstract void BindTexture(TextureTarget target, uint texture);
    public abstract void TexImage2D(TextureTarget target, int level, GpuFormat internalFormat, int width, int height, PixelLayout format, PixelType type, void* pixels);
    public abstract void TexImage3D(TextureTarget target, int level, GpuFormat internalFormat, int width, int height, int depth, PixelLayout format, PixelType type, void* pixels);
    public abstract void TexSubImage2D(TextureTarget target, int level, int x, int y, int width, int height, PixelLayout format, PixelType type, void* pixels);
    public abstract void TexSubImage3D(TextureTarget target, int level, int x, int y, int z, int width, int height, int depth, PixelLayout format, PixelType type, void* pixels);
    public abstract void TexStorage2D(TextureTarget target, int levels, GpuFormat format, int width, int height);
    public abstract void CompressedTexImage2D(TextureTarget target, int level, GpuFormat format, int width, int height, int imageSize, void* data);
    public abstract void TexParameter(TextureTarget target, TextureParameter parameter, int value);
    public abstract void TexParameter(TextureTarget target, TextureParameter parameter, float value);
    public abstract void TexParameter(TextureTarget target, TextureParameter parameter, ReadOnlySpan<float> values);
    public abstract void GenerateMipmap(TextureTarget target);
    public abstract void GetTexImage(TextureTarget target, int level, PixelLayout format, PixelType type, void* pixels);
    public abstract void TexBuffer(GpuFormat format, GpuBuffer buffer);
    public abstract void BindImageTexture(uint unit, GpuTexture texture, int level, bool layered, int layer, ImageAccess access, GpuFormat format);
    public abstract void BindSampler(uint unit, GpuSampler sampler);
    public abstract void PixelStore(PixelStore parameter, int value);

    public abstract GpuBuffer GenBuffer();
    public abstract void DeleteBuffer(GpuBuffer buffer);
    public abstract void BindBuffer(BufferTarget target, GpuBuffer buffer);
    /// <summary>A negative <paramref name="size"/> binds the whole buffer.</summary>
    public abstract void BindBufferRange(BufferTarget target, uint index, GpuBuffer buffer, nint offset, nint size);
    public abstract void BufferData(BufferTarget target, nint size, void* data, BufferUsageHint usage);
    public abstract void BufferSubData(BufferTarget target, nint offset, nint size, void* data);
    public abstract void GetBufferSubData(BufferTarget target, nint offset, nint size, void* data);
    public abstract void* MapBufferRange(BufferTarget target, nint offset, nint length, MapAccess access);
    public abstract bool UnmapBuffer(BufferTarget target);
    public abstract void CopyBufferSubData(BufferTarget readTarget, BufferTarget writeTarget, nint readOffset, nint writeOffset, nint size);

    public abstract GpuVertexArray GenVertexArray();
    public abstract void DeleteVertexArray(GpuVertexArray vertexArray);
    public abstract void BindVertexArray(GpuVertexArray vertexArray);
    public abstract void VertexAttribPointer(uint location, int count, PixelType type, AttributeScaling scaling, int stride, nint offset);
    public abstract void EnableVertexAttribArray(uint location, bool enable);
    public abstract void VertexAttribDivisor(uint location, uint divisor);

    public abstract GpuShader CreateShader(ShaderType type);
    public abstract void ShaderSource(GpuShader shader, string source);
    public abstract void CompileShader(GpuShader shader);
    public abstract ShaderType GetShaderType(GpuShader shader);
    public abstract void DeleteShader(GpuShader shader);
    public abstract GpuProgram CreateProgram();
    public abstract void AttachShader(GpuProgram program, GpuShader shader);
    public abstract void LinkProgram(GpuProgram program);
    public abstract void DeleteProgram(GpuProgram program);
    public abstract void UseProgram(GpuProgram program);
    /// <summary>The program last bound (0 when unknown), tracked without asking the driver.</summary>
    public abstract GpuProgram CurrentProgram { get; }
    /// <summary>Forgets the tracked program (code outside the API may have bound another).</summary>
    public virtual void ForgetCurrentProgram() { }
    public abstract int GetUniformLocation(GpuProgram program, string name);
    public abstract int GetProgram(GpuProgram program, ProgramParameter parameter);
    /// <summary>Sets <paramref name="count"/> values (an array from <paramref name="location"/>) of program
    /// <paramref name="program"/>, or of the program in use when it is 0. Matrices are column-major unless transposed.</summary>
    public abstract void SetUniform(uint program, int location, UniformType type, int count, void* data, bool transpose = false);
    public abstract void GetUniform(uint program, int location, UniformType type, void* data);

    public abstract void Draw(Topology topology, int vertexCount, int instanceCount, int firstVertex, int firstInstance);
    public abstract void DrawIndexed(Topology topology, IndexType type, int indexCount, int instanceCount, int indexByteOffset, int baseVertex, int firstInstance);
    public abstract void MultiDrawIndexedIndirect(Topology topology, IndexType type, nint byteOffset, int drawCount, int stride);
    public abstract void MultiDrawIndirect(Topology topology, nint byteOffset, int drawCount, int stride);
    public abstract void DispatchCompute(uint groupsX, uint groupsY, uint groupsZ);
    public abstract void MemoryBarrier(MemoryBarrierMask mask);

    public abstract GpuFramebuffer GenFramebuffer();
    public abstract void DeleteFramebuffer(GpuFramebuffer framebuffer);
    public abstract void BindFramebuffer(FramebufferTarget target, GpuFramebuffer framebuffer);
    public abstract void FramebufferTexture(FramebufferTarget target, Attachment attachment, TextureTarget textureTarget, uint texture, int level, int layer);
    public abstract void FramebufferRenderbuffer(FramebufferTarget target, Attachment attachment, GpuRenderbuffer renderbuffer);
    public abstract FramebufferStatus CheckFramebufferStatus(FramebufferTarget target);
    public abstract void DrawBuffers(ReadOnlySpan<Attachment> buffers);
    public abstract void ReadBuffer(Attachment buffer);
    public abstract void BlitFramebuffer(int srcX0, int srcY0, int srcX1, int srcY1, int dstX0, int dstY0, int dstX1, int dstY1, ClearMask mask, TextureFilterMode filter);
    public abstract void ReadPixels(int x, int y, int width, int height, PixelLayout format, PixelType type, void* pixels);
    public abstract int GetFramebufferAttachmentParameter(FramebufferTarget target, Attachment attachment, FramebufferAttachmentParameter parameter);
    public abstract GpuRenderbuffer GenRenderbuffer();
    public abstract void DeleteRenderbuffer(GpuRenderbuffer renderbuffer);
    public abstract void BindRenderbuffer(GpuRenderbuffer renderbuffer);
    public abstract void RenderbufferStorage(GpuFormat format, int width, int height);

    public abstract GpuQuery GenQuery();
    public abstract void DeleteQuery(GpuQuery query);
    public abstract void BeginQuery(QueryTarget target, GpuQuery query);
    public abstract void EndQuery(QueryTarget target);
    public abstract void QueryCounter(GpuQuery query);
    public abstract ulong GetQueryObject(GpuQuery query, QueryResult parameter);
    public abstract GpuSync FenceSync();
    public abstract SyncResult ClientWaitSync(GpuSync sync, bool flush, ulong timeoutNanoseconds);
    public abstract void DeleteSync(GpuSync sync);

    /// <summary>Diagnostics: the vertex input, first triangle and samplers of the indexed draw about to be made with
    /// <paramref name="program"/> (see the renderer's GPU diagnostics).</summary>
    public virtual string DescribeDraw(GpuProgram program, int firstIndexBytes, int indexCount, int baseVertex) => $"{Backend}: draw description unavailable";
    /// <summary>Diagnostics: the bound framebuffer's depth attachment and the depth and cull state.</summary>
    public virtual string DescribeDepthState() => $"{Backend}: depth state unavailable";
}
