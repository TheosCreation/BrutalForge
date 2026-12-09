using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using Brutal.Numerics;
using Brutal.OpenGlApi;
using GL = Brutal.OpenGlApi.OpenGl;
using N = Brutal.OpenGlApi.OpenGl.Native;

namespace BrutalForge.Graphics.OpenGl;

/// <summary>
/// <see cref="Gpu"/> on OpenGL (desktop 4.x, OpenGL ES 3.x): every call goes straight to the driver. The enumerations
/// carry OpenGL's values, so nothing is translated. Functions are the context's loaded ones, including any wrappers the
/// engine's OpenGL ES compatibility layer installed over them.
/// </summary>
public sealed unsafe partial class OpenGlApi : GpuApi
{
    private static GlEnum E(uint value) => (GlEnum)value;

    public override GraphicsBackend Backend => GraphicsBackend.OpenGl;
    public override bool IsReady => N.glGetIntegerv != null && N.glGetString != null;

    private int isEs = -1;
    public override bool IsEs
    {
        get
        {
            if (isEs < 0 && N.glGetString != null)
            {
                var version = N.glGetString(E(0x1F02));
                isEs = version != null && Marshal.PtrToStringUTF8((nint)version)?.StartsWith("OpenGL ES", StringComparison.Ordinal) == true ? 1 : 0;
            }
            return isEs == 1;
        }
    }

    public override bool Supports(GpuFeature feature) => feature switch
    {
        GpuFeature.MultiDrawIndirect => Version >= (IsEs ? 999 : 43) && N.glMultiDrawElementsIndirect != null,
        GpuFeature.BaseInstance => N.glDrawElementsInstancedBaseVertexBaseInstance != null || HasExtension("GL_EXT_base_instance"),
        GpuFeature.Compute => Version >= (IsEs ? 31 : 43) && N.glDispatchCompute != null && N.glMemoryBarrier != null && N.glBindBufferBase != null,
        GpuFeature.TimerQueries => N.glQueryCounter != null,
        GpuFeature.PolygonModeLine => !IsEs && N.glPolygonMode != null,
        GpuFeature.BufferReadback => N.glGetBufferSubData != null || N.glMapBufferRange != null,
        GpuFeature.S3tcTextures => !IsEs || HasExtension("GL_EXT_texture_compression_s3tc"),
        GpuFeature.TextureBuffers => N.glTexBuffer != null,
        GpuFeature.OcclusionQueries => N.glBeginQuery != null,
        _ => false
    };

    private int version = -1;
    /// <summary>The context's version as major * 10 + minor.</summary>
    public int Version
    {
        get
        {
            if (version < 0 && N.glGetIntegerv != null)
            {
                int major = 0, minor = 0;
                N.glGetIntegerv(E(0x821B), &major);
                N.glGetIntegerv(E(0x821C), &minor);
                version = major * 10 + minor;
            }
            return Math.Max(version, 0);
        }
    }

    private HashSet<string>? extensions;
    public override bool HasExtension(string name)
    {
        if (extensions == null)
        {
            var found = new HashSet<string>(StringComparer.Ordinal);
            if (N.glGetIntegerv != null && N.glGetStringi != null)
            {
                var count = 0;
                N.glGetIntegerv(E(0x821D), &count);
                for (var i = 0; i < count; i++)
                    if (Marshal.PtrToStringUTF8((nint)N.glGetStringi(E(0x1F03), (uint)i)) is { } extension)
                        found.Add(extension);
            }
            foreach (var hidden in (Environment.GetEnvironmentVariable("BRUTALFORGE_GLES_HIDE_EXTENSIONS") ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                found.Remove(hidden);
            extensions = found;
        }
        return extensions.Contains(name);
    }

    public override void Enable(Capability capability) => N.glEnable((GlCapability)(uint)capability);
    public override void Disable(Capability capability) => N.glDisable((GlCapability)(uint)capability);
    public override bool IsEnabled(Capability capability) => N.glIsEnabled(E((uint)capability));
    public override void BlendFuncSeparate(BlendFactor source, BlendFactor destination, BlendFactor sourceAlpha, BlendFactor destinationAlpha)
        => N.glBlendFuncSeparate(E((uint)source), E((uint)destination), E((uint)sourceAlpha), E((uint)destinationAlpha));
    public override void BlendEquationSeparate(BlendOp color, BlendOp alpha) => N.glBlendEquationSeparate(E((uint)color), E((uint)alpha));
    public override void DepthMask(bool write) => N.glDepthMask(write);
    public override void DepthFunc(CompareFunc func) => N.glDepthFunc((GlFunc)(uint)func);
    public override void ColorMask(bool red, bool green, bool blue, bool alpha) => N.glColorMask(red, green, blue, alpha);
    public override void CullFace(PolygonFace face) => N.glCullFace((GlFace)(uint)face);
    public override void FrontFace(FrontFaceMode mode) => N.glFrontFace((GlFrontFace)(uint)mode);
    public override void PolygonMode(PolygonFace face, PolygonFill fill)
    {
        if (N.glPolygonMode != null)
            N.glPolygonMode((GlFace)(uint)face, E((uint)fill));
    }
    public override void PolygonOffset(float factor, float units) => N.glPolygonOffset(factor, units);
    public override void Viewport(int x, int y, int width, int height) => N.glViewport(x, y, width, height);
    public override void Scissor(int x, int y, int width, int height) => N.glScissor(x, y, width, height);
    public override void ClearColor(float4 color) => N.glClearColor(color.X, color.Y, color.Z, color.W);
    public override void ClearDepth(float depth)
    {
        if (N.glClearDepthf != null)
            N.glClearDepthf(depth);
        else
            N.glClearDepth(depth);
    }
    public override void Clear(ClearMask mask) => N.glClear((GlBitfield)(uint)mask);
    public override void ClearBuffer(ClearBufferKind buffer, int drawBuffer, ReadOnlySpan<float> value)
    {
        fixed (float* pointer = value)
            N.glClearBufferfv(new GlBuffer((uint)buffer), drawBuffer, pointer);
    }
    public override void Finish() => N.glFinish();
    public override void Flush() => N.glFlush();
    public override GpuError GetError() => (GpuError)N.glGetError().Id;
    public override void GetIntegerv(StateQuery query, Span<int> values)
    {
        fixed (int* pointer = values)
            N.glGetIntegerv(E((uint)query), pointer);
    }
    public override void GetFloatv(StateQuery query, Span<float> values)
    {
        fixed (float* pointer = values)
            N.glGetFloatv(E((uint)query), pointer);
    }
    public override string GetString(StringName name)
    {
        var text = N.glGetString == null ? null : N.glGetString(E((uint)name));
        return text == null ? "" : Marshal.PtrToStringUTF8((nint)text) ?? "";
    }

    public override GpuTexture GenTexture()
    {
        GlTexture texture;
        N.glGenTextures(1, &texture);
        return new GpuTexture(texture.Id);
    }
    public override void DeleteTexture(GpuTexture texture)
    {
        var name = new GlTexture(texture.Id);
        N.glDeleteTextures(1, &name);
    }
    public override void ActiveTexture(int unit) => N.glActiveTexture(E(0x84C0u + (uint)unit));
    public override void BindTexture(TextureTarget target, uint texture) => N.glBindTexture(E((uint)target), texture);
    public override void TexImage2D(TextureTarget target, int level, GpuFormat internalFormat, int width, int height, PixelLayout format, PixelType type, void* pixels)
        => N.glTexImage2D(E((uint)target), level, (int)internalFormat, width, height, 0, E((uint)format), E((uint)type), pixels);
    public override void TexImage3D(TextureTarget target, int level, GpuFormat internalFormat, int width, int height, int depth, PixelLayout format, PixelType type, void* pixels)
        => N.glTexImage3D(E((uint)target), level, (int)internalFormat, width, height, depth, 0, E((uint)format), E((uint)type), pixels);
    public override void TexSubImage2D(TextureTarget target, int level, int x, int y, int width, int height, PixelLayout format, PixelType type, void* pixels)
        => N.glTexSubImage2D(E((uint)target), level, x, y, width, height, E((uint)format), E((uint)type), pixels);
    public override void TexSubImage3D(TextureTarget target, int level, int x, int y, int z, int width, int height, int depth, PixelLayout format, PixelType type, void* pixels)
        => N.glTexSubImage3D(E((uint)target), level, x, y, z, width, height, depth, E((uint)format), E((uint)type), pixels);
    public override void TexStorage2D(TextureTarget target, int levels, GpuFormat format, int width, int height)
        => N.glTexStorage2D(E((uint)target), levels, E((uint)format), width, height);
    public override void CompressedTexImage2D(TextureTarget target, int level, GpuFormat format, int width, int height, int imageSize, void* data)
        => N.glCompressedTexImage2D(E((uint)target), level, E((uint)format), width, height, 0, imageSize, data);
    public override void TexParameter(TextureTarget target, TextureParameter parameter, int value) => N.glTexParameteri(E((uint)target), E((uint)parameter), value);
    public override void TexParameter(TextureTarget target, TextureParameter parameter, float value) => N.glTexParameterf(E((uint)target), E((uint)parameter), value);
    public override void TexParameter(TextureTarget target, TextureParameter parameter, ReadOnlySpan<float> values)
    {
        fixed (float* pointer = values)
            N.glTexParameterfv(E((uint)target), E((uint)parameter), pointer);
    }
    public override void GenerateMipmap(TextureTarget target) => N.glGenerateMipmap(E((uint)target));
    public override void GetTexImage(TextureTarget target, int level, PixelLayout format, PixelType type, void* pixels)
        => N.glGetTexImage(E((uint)target), level, E((uint)format), E((uint)type), pixels);
    public override void TexBuffer(GpuFormat format, GpuBuffer buffer) => N.glTexBuffer(E((uint)TextureTarget.TextureBuffer), E((uint)format), new GlBuffer(buffer.Id));
    public override void BindImageTexture(uint unit, GpuTexture texture, int level, bool layered, int layer, ImageAccess access, GpuFormat format)
        => N.glBindImageTexture(unit, texture.Id, level, layered, layer, E((uint)access), E((uint)format));
    public override void BindSampler(uint unit, GpuSampler sampler) => N.glBindSampler(unit, new GlSampler(sampler.Id));
    public override void PixelStore(PixelStore parameter, int value) => N.glPixelStorei(E((uint)parameter), value);

    public override GpuBuffer GenBuffer()
    {
        GlBuffer buffer;
        N.glGenBuffers(1, &buffer);
        return new GpuBuffer(buffer.Id);
    }
    public override void DeleteBuffer(GpuBuffer buffer)
    {
        var name = new GlBuffer(buffer.Id);
        N.glDeleteBuffers(1, &name);
    }
    public override void BindBuffer(BufferTarget target, GpuBuffer buffer) => N.glBindBuffer(E((uint)target), new GlBuffer(buffer.Id));
    public override void BindBufferRange(BufferTarget target, uint index, GpuBuffer buffer, nint offset, nint size)
    {
        if (size < 0)
            N.glBindBufferBase(E((uint)target), index, new GlBuffer(buffer.Id));
        else
            N.glBindBufferRange(E((uint)target), index, new GlBuffer(buffer.Id), offset, size);
    }
    public override void BufferData(BufferTarget target, nint size, void* data, BufferUsageHint usage) => N.glBufferData(E((uint)target), size, data, E((uint)usage));
    public override void BufferSubData(BufferTarget target, nint offset, nint size, void* data) => N.glBufferSubData(E((uint)target), offset, size, data);
    public override void GetBufferSubData(BufferTarget target, nint offset, nint size, void* data) => N.glGetBufferSubData(E((uint)target), offset, size, data);
    public override void* MapBufferRange(BufferTarget target, nint offset, nint length, MapAccess access) => N.glMapBufferRange(E((uint)target), offset, length, (GlBitfield)(uint)access);
    public override bool UnmapBuffer(BufferTarget target) => N.glUnmapBuffer(E((uint)target));
    public override void CopyBufferSubData(BufferTarget readTarget, BufferTarget writeTarget, nint readOffset, nint writeOffset, nint size)
        => N.glCopyBufferSubData(E((uint)readTarget), E((uint)writeTarget), readOffset, writeOffset, size);

    public override GpuVertexArray GenVertexArray()
    {
        GlVertexArray vertexArray;
        N.glGenVertexArrays(1, &vertexArray);
        return new GpuVertexArray(vertexArray.Id);
    }
    public override void DeleteVertexArray(GpuVertexArray vertexArray)
    {
        var name = new GlVertexArray(vertexArray.Id);
        N.glDeleteVertexArrays(1, &name);
    }
    public override void BindVertexArray(GpuVertexArray vertexArray) => N.glBindVertexArray(new GlVertexArray(vertexArray.Id));
    public override void VertexAttribPointer(uint location, int count, PixelType type, AttributeScaling scaling, int stride, nint offset)
    {
        if (scaling == AttributeScaling.Integer)
            N.glVertexAttribIPointer(location, count, E((uint)type), stride, (void*)offset);
        else
            N.glVertexAttribPointer(location, count, E((uint)type), scaling == AttributeScaling.Normalized, stride, (void*)offset);
    }
    public override void EnableVertexAttribArray(uint location, bool enable)
    {
        if (enable)
            N.glEnableVertexAttribArray(location);
        else
            N.glDisableVertexAttribArray(location);
    }
    public override void VertexAttribDivisor(uint location, uint divisor) => N.glVertexAttribDivisor(location, divisor);

    public override GpuShader CreateShader(ShaderType type) => new(N.glCreateShader((GlShaderType)(uint)type).Id);
    public override void ShaderSource(GpuShader shader, string source)
    {
        var bytes = Encoding.UTF8.GetBytes(source);
        fixed (byte* pointer = bytes)
        {
            var text = pointer;
            var length = bytes.Length;
            N.glShaderSource(new GlShader(shader.Id), 1, &text, &length);
        }
    }
    public override void CompileShader(GpuShader shader)
    {
        var name = new GlShader(shader.Id);
        N.glCompileShader(name);
        int status;
        N.glGetShaderiv(name, E(0x8B81), &status);
        if (status != 0)
            return;
        int length;
        N.glGetShaderiv(name, E(0x8B84), &length);
        var log = new byte[Math.Max(1, length)];
        fixed (byte* pointer = log)
            N.glGetShaderInfoLog(name, log.Length, &length, pointer);
        throw new GpuShaderException(Encoding.UTF8.GetString(log, 0, Math.Max(0, length)).Trim());
    }
    public override ShaderType GetShaderType(GpuShader shader)
    {
        int type;
        N.glGetShaderiv(new GlShader(shader.Id), E(0x8B4F), &type);
        return (ShaderType)type;
    }
    public override void DeleteShader(GpuShader shader)
    {
        if (shader.Id != 0)
            N.glDeleteShader(new GlShader(shader.Id));
    }
    public override GpuProgram CreateProgram() => new(N.glCreateProgram().Id);
    public override void AttachShader(GpuProgram program, GpuShader shader) => N.glAttachShader(new GlProgram(program.Id), new GlShader(shader.Id));
    public override void LinkProgram(GpuProgram program)
    {
        var name = new GlProgram(program.Id);
        N.glLinkProgram(name);
        int status;
        N.glGetProgramiv(name, E(0x8B82), &status);
        if (status != 0)
            return;
        throw new GpuShaderException(ProgramLog(program));
    }
    /// <summary>The program's info log (link and validation messages).</summary>
    public static string ProgramLog(GpuProgram program)
    {
        var name = new GlProgram(program.Id);
        int length;
        N.glGetProgramiv(name, E(0x8B84), &length);
        var log = new byte[Math.Max(1, length)];
        fixed (byte* pointer = log)
            N.glGetProgramInfoLog(name, log.Length, &length, pointer);
        return Encoding.UTF8.GetString(log, 0, Math.Max(0, length)).Trim();
    }
    public override void DeleteProgram(GpuProgram program) => N.glDeleteProgram(new GlProgram(program.Id));
    public override void UseProgram(GpuProgram program) => N.glUseProgram(new GlProgram(program.Id));
    // glUseProgram is wrapped so the bound program is known without asking the driver (which stalls threaded drivers);
    // the wrapper also sees programs bound by code that calls OpenGL itself (ImGui's backend).
    private static delegate* unmanaged[Cdecl]<GlProgram, void> driverUseProgram;
    private static uint trackedProgram;

    private static bool TrackPrograms()
    {
        var current = N.glUseProgram;
        delegate* unmanaged[Cdecl]<GlProgram, void> wrapper = &TrackedUseProgram;
        if (current == null)
            return false;
        // Compared as addresses: the wrapper's address is the one this method stored.
        if ((nint)current != (nint)wrapper)
        {
            driverUseProgram = current;
            trackedProgram = 0;
            N.glUseProgram = wrapper;
        }
        return true;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void TrackedUseProgram(GlProgram program)
    {
        trackedProgram = program.Id;
        driverUseProgram(program);
    }

    public override GpuProgram CurrentProgram
    {
        get
        {
            if (TrackPrograms())
                return new GpuProgram(trackedProgram);
            int current;
            N.glGetIntegerv(E(0x8B8D), &current);
            return new GpuProgram((uint)current);
        }
    }

    public override void ForgetCurrentProgram()
    {
        TrackPrograms();
        trackedProgram = 0;
    }
    public override int GetUniformLocation(GpuProgram program, string name)
    {
        var bytes = Encoding.UTF8.GetBytes(name + '\0');
        fixed (byte* pointer = bytes)
            return N.glGetUniformLocation(new GlProgram(program.Id), pointer);
    }
    public override int GetProgram(GpuProgram program, ProgramParameter parameter)
    {
        int value;
        N.glGetProgramiv(new GlProgram(program.Id), E((uint)parameter), &value);
        return value;
    }

    public override void SetUniform(uint program, int location, UniformType type, int count, void* data, bool transpose = false)
    {
        if (location < 0)
            return;
        if (program != 0 && N.glProgramUniform1fv == null)
        {
            // OpenGL ES 3.0 has no glProgramUniform: set it on the program in use, then put the previous one back.
            var previous = CurrentProgram;
            if (previous.Id != program)
                N.glUseProgram(new GlProgram(program));
            SetUniform(0, location, type, count, data, transpose);
            if (previous.Id != program)
                N.glUseProgram(new GlProgram(previous.Id));
            return;
        }
        var p = new GlProgram(program);
        if (program == 0)
            switch (type)
            {
                case UniformType.Int: N.glUniform1iv(location, count, (int*)data); break;
                case UniformType.Int2: N.glUniform2iv(location, count, (int*)data); break;
                case UniformType.Int3: N.glUniform3iv(location, count, (int*)data); break;
                case UniformType.Int4: N.glUniform4iv(location, count, (int*)data); break;
                case UniformType.UInt: N.glUniform1uiv(location, count, (uint*)data); break;
                case UniformType.UInt2: N.glUniform2uiv(location, count, (uint*)data); break;
                case UniformType.UInt3: N.glUniform3uiv(location, count, (uint*)data); break;
                case UniformType.UInt4: N.glUniform4uiv(location, count, (uint*)data); break;
                case UniformType.Float: N.glUniform1fv(location, count, (float*)data); break;
                case UniformType.Float2: N.glUniform2fv(location, count, (float*)data); break;
                case UniformType.Float3: N.glUniform3fv(location, count, (float*)data); break;
                case UniformType.Float4: N.glUniform4fv(location, count, (float*)data); break;
                case UniformType.Mat2: N.glUniformMatrix2fv(location, count, transpose, (float*)data); break;
                case UniformType.Mat3: N.glUniformMatrix3fv(location, count, transpose, (float*)data); break;
                case UniformType.Mat4: N.glUniformMatrix4fv(location, count, transpose, (float*)data); break;
            }
        else
            switch (type)
            {
                case UniformType.Int: N.glProgramUniform1iv(p, location, count, (int*)data); break;
                case UniformType.Int2: N.glProgramUniform2iv(p, location, count, (int*)data); break;
                case UniformType.Int3: N.glProgramUniform3iv(p, location, count, (int*)data); break;
                case UniformType.Int4: N.glProgramUniform4iv(p, location, count, (int*)data); break;
                case UniformType.UInt: N.glProgramUniform1uiv(p, location, count, (uint*)data); break;
                case UniformType.UInt2: N.glProgramUniform2uiv(p, location, count, (uint*)data); break;
                case UniformType.UInt3: N.glProgramUniform3uiv(p, location, count, (uint*)data); break;
                case UniformType.UInt4: N.glProgramUniform4uiv(p, location, count, (uint*)data); break;
                case UniformType.Float: N.glProgramUniform1fv(p, location, count, (float*)data); break;
                case UniformType.Float2: N.glProgramUniform2fv(p, location, count, (float*)data); break;
                case UniformType.Float3: N.glProgramUniform3fv(p, location, count, (float*)data); break;
                case UniformType.Float4: N.glProgramUniform4fv(p, location, count, (float*)data); break;
                case UniformType.Mat2: N.glProgramUniformMatrix2fv(p, location, count, transpose, (float*)data); break;
                case UniformType.Mat3: N.glProgramUniformMatrix3fv(p, location, count, transpose, (float*)data); break;
                case UniformType.Mat4: N.glProgramUniformMatrix4fv(p, location, count, transpose, (float*)data); break;
            }
    }

    public override void GetUniform(uint program, int location, UniformType type, void* data)
    {
        var p = new GlProgram(program == 0 ? CurrentProgram.Id : program);
        if (type is UniformType.Int or UniformType.Int2 or UniformType.Int3 or UniformType.Int4)
            N.glGetUniformiv(p, location, (int*)data);
        else if (type is UniformType.UInt or UniformType.UInt2 or UniformType.UInt3 or UniformType.UInt4)
            N.glGetUniformuiv(p, location, (uint*)data);
        else
            N.glGetUniformfv(p, location, (float*)data);
    }

    public override void Draw(Topology topology, int vertexCount, int instanceCount, int firstVertex, int firstInstance)
    {
        if (firstInstance != 0 && N.glDrawArraysInstancedBaseInstance != null)
            N.glDrawArraysInstancedBaseInstance(E((uint)topology), firstVertex, vertexCount, instanceCount, (uint)firstInstance);
        else if (instanceCount != 1)
            N.glDrawArraysInstanced(E((uint)topology), firstVertex, vertexCount, instanceCount);
        else
            N.glDrawArrays(E((uint)topology), firstVertex, vertexCount);
    }
    public override void DrawIndexed(Topology topology, IndexType type, int indexCount, int instanceCount, int indexByteOffset, int baseVertex, int firstInstance)
    {
        if (firstInstance != 0 && N.glDrawElementsInstancedBaseVertexBaseInstance != null)
            N.glDrawElementsInstancedBaseVertexBaseInstance(E((uint)topology), indexCount, E((uint)type), (void*)indexByteOffset, instanceCount, baseVertex, (uint)firstInstance);
        else
            N.glDrawElementsInstancedBaseVertex(E((uint)topology), indexCount, E((uint)type), (void*)indexByteOffset, instanceCount, baseVertex);
    }
    public override void MultiDrawIndexedIndirect(Topology topology, IndexType type, nint byteOffset, int drawCount, int stride)
        => N.glMultiDrawElementsIndirect(E((uint)topology), E((uint)type), (void*)byteOffset, drawCount, stride);
    public override void MultiDrawIndirect(Topology topology, nint byteOffset, int drawCount, int stride)
        => N.glMultiDrawArraysIndirect(E((uint)topology), (void*)byteOffset, drawCount, stride);
    public override void DispatchCompute(uint groupsX, uint groupsY, uint groupsZ) => N.glDispatchCompute(groupsX, groupsY, groupsZ);
    public override void MemoryBarrier(MemoryBarrierMask mask) => N.glMemoryBarrier((GlBitfield)(uint)mask);

    public override GpuFramebuffer GenFramebuffer()
    {
        GlFramebuffer framebuffer;
        N.glGenFramebuffers(1, &framebuffer);
        return new GpuFramebuffer(framebuffer.Id);
    }
    public override void DeleteFramebuffer(GpuFramebuffer framebuffer)
    {
        var name = new GlFramebuffer(framebuffer.Id);
        N.glDeleteFramebuffers(1, &name);
    }
    public override void BindFramebuffer(FramebufferTarget target, GpuFramebuffer framebuffer) => N.glBindFramebuffer(E((uint)target), new GlFramebuffer(framebuffer.Id));
    public override void FramebufferTexture(FramebufferTarget target, Attachment attachment, TextureTarget textureTarget, uint texture, int level, int layer)
    {
        if (textureTarget is TextureTarget.Texture2DArray or TextureTarget.Texture3D)
            N.glFramebufferTextureLayer(E((uint)target), E((uint)attachment), texture, level, layer);
        else
            N.glFramebufferTexture2D(E((uint)target), E((uint)attachment), E((uint)textureTarget), texture, level);
    }
    public override void FramebufferRenderbuffer(FramebufferTarget target, Attachment attachment, GpuRenderbuffer renderbuffer)
        => N.glFramebufferRenderbuffer(E((uint)target), E((uint)attachment), E(0x8D41), new GlRenderbuffer(renderbuffer.Id));
    public override FramebufferStatus CheckFramebufferStatus(FramebufferTarget target) => (FramebufferStatus)N.glCheckFramebufferStatus(E((uint)target)).Id;
    public override void DrawBuffers(ReadOnlySpan<Attachment> buffers)
    {
        Span<GlEnum> names = stackalloc GlEnum[buffers.Length];
        for (var i = 0; i < buffers.Length; i++)
            names[i] = E((uint)buffers[i]);
        fixed (GlEnum* pointer = names)
            N.glDrawBuffers(names.Length, pointer);
    }
    public override void ReadBuffer(Attachment buffer) => N.glReadBuffer(E((uint)buffer));
    public override void BlitFramebuffer(int srcX0, int srcY0, int srcX1, int srcY1, int dstX0, int dstY0, int dstX1, int dstY1, ClearMask mask, TextureFilterMode filter)
        => N.glBlitFramebuffer(srcX0, srcY0, srcX1, srcY1, dstX0, dstY0, dstX1, dstY1, (GlBitfield)(uint)mask, E((uint)filter));
    public override void ReadPixels(int x, int y, int width, int height, PixelLayout format, PixelType type, void* pixels)
        => N.glReadPixels(x, y, width, height, E((uint)format), E((uint)type), pixels);
    public override int GetFramebufferAttachmentParameter(FramebufferTarget target, Attachment attachment, FramebufferAttachmentParameter parameter)
    {
        int value = 0;
        N.glGetFramebufferAttachmentParameteriv(E((uint)target), E((uint)attachment), E((uint)parameter), &value);
        return value;
    }
    public override GpuRenderbuffer GenRenderbuffer()
    {
        GlRenderbuffer renderbuffer;
        N.glGenRenderbuffers(1, &renderbuffer);
        return new GpuRenderbuffer(renderbuffer.Id);
    }
    public override void DeleteRenderbuffer(GpuRenderbuffer renderbuffer)
    {
        var name = new GlRenderbuffer(renderbuffer.Id);
        N.glDeleteRenderbuffers(1, &name);
    }
    public override void BindRenderbuffer(GpuRenderbuffer renderbuffer) => N.glBindRenderbuffer(E(0x8D41), new GlRenderbuffer(renderbuffer.Id));
    public override void RenderbufferStorage(GpuFormat format, int width, int height) => N.glRenderbufferStorage(E(0x8D41), E((uint)format), width, height);

    public override GpuQuery GenQuery()
    {
        GlQuery query;
        N.glGenQueries(1, &query);
        return new GpuQuery(query.Id);
    }
    public override void DeleteQuery(GpuQuery query)
    {
        var name = new GlQuery(query.Id);
        N.glDeleteQueries(1, &name);
    }
    public override void BeginQuery(QueryTarget target, GpuQuery query) => N.glBeginQuery(E((uint)target), new GlQuery(query.Id));
    public override void EndQuery(QueryTarget target) => N.glEndQuery(E((uint)target));
    public override void QueryCounter(GpuQuery query)
    {
        if (N.glQueryCounter != null)
            N.glQueryCounter(query.Id, E((uint)QueryTarget.Timestamp));
    }
    public override ulong GetQueryObject(GpuQuery query, QueryResult parameter)
    {
        if (N.glGetQueryObjectui64v != null)
        {
            ulong value = 0;
            N.glGetQueryObjectui64v(query.Id, E((uint)parameter), &value);
            return value;
        }
        uint small = 0;
        N.glGetQueryObjectuiv(query.Id, E((uint)parameter), &small);
        return small;
    }
    public override GpuSync FenceSync()
    {
        var sync = N.glFenceSync(E(0x9117), (GlBitfield)0u);
        return new GpuSync(Unsafe.As<GlSync, nint>(ref sync));
    }
    public override SyncResult ClientWaitSync(GpuSync sync, bool flush, ulong timeoutNanoseconds)
        => (SyncResult)N.glClientWaitSync(new GlSync((void*)sync.Handle), (GlBitfield)(flush ? 1u : 0u), timeoutNanoseconds).Id;
    public override void DeleteSync(GpuSync sync) => N.glDeleteSync(new GlSync((void*)sync.Handle));
}
