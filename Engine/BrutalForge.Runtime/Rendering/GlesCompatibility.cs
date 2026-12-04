using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using Brutal.GlfwApi;
using Brutal.OpenGlApi;

namespace BrutalForge.Runtime.Rendering;

/// <summary>
/// Makes the desktop OpenGL calls the engine makes valid on OpenGL ES, so renderer code stays single-path. Installed
/// after the OpenGL functions are loaded (<see cref="Load"/>); on desktop OpenGL it does nothing.
/// </summary>
/// <remarks>
/// <list type="bullet">
/// <item>Desktop GLSL handed to glShaderSource (by code that does not go through <see cref="ShaderSourceLoader"/>, such
/// as the ImGui backend or game code) is translated to OpenGL ES GLSL with <see cref="GlesShaderTranslator"/>.</item>
/// <item>Texture allocations without data get the format and type OpenGL ES requires for their internal format (desktop
/// OpenGL accepts any combination when no data is passed, for example RGBA16F with GL_UNSIGNED_BYTE).</item>
/// <item>Functions OpenGL ES lacks are emulated: glDrawBuffer (glDrawBuffers), glGetBufferSubData (buffer mapping), timer
/// queries (GL_EXT_disjoint_timer_query when present, otherwise they report zero), glPolygonMode (ignored: OpenGL ES
/// only fills).</item>
/// <item>Instanced draws with a base instance (OpenGL 4.2) use GL_EXT_base_instance when the device has it; otherwise the
/// per-instance vertex attributes are offset by the base instance for the draw.</item>
/// <item>Desktop-only functions that have no emulation are cleared, so feature checks (<c>Native.glX == null</c>) take
/// their fallback paths: glMultiDrawElementsIndirect (GPU-driven rendering draws batch by batch instead).</item>
/// </list>
/// </remarks>
public static unsafe class GlesCompatibility
{
    private static delegate* unmanaged[Cdecl]<GlEnum, int, int, int, void> drawArraysInstanced;
    private static delegate* unmanaged[Cdecl]<GlEnum, int, GlEnum, void*, int, int, void> drawElementsInstancedBaseVertex;
    private static delegate* unmanaged[Cdecl]<uint, GlEnum, int*, void> getVertexAttribiv;
    private static delegate* unmanaged[Cdecl]<uint, GlEnum, void**, void> getVertexAttribPointerv;
    private static delegate* unmanaged[Cdecl]<uint, int, GlEnum, Brutal.Bool8, int, void*, void> vertexAttribPointer;
    private static delegate* unmanaged[Cdecl]<uint, int, GlEnum, int, void*, void> vertexAttribIPointer;
    private static delegate* unmanaged[Cdecl]<GlEnum, GlBuffer, void> bindBuffer;
    private static delegate* unmanaged[Cdecl]<GlEnum, int*, void> getIntegerv;
    private static delegate* unmanaged[Cdecl]<GlShader, int, byte**, int*, void> shaderSource;
    private static delegate* unmanaged[Cdecl]<GlShader, GlEnum, int*, void> getShaderiv;
    private static delegate* unmanaged[Cdecl]<GlEnum, int, int, int, int, int, GlEnum, GlEnum, void*, void> texImage2D;
    private static delegate* unmanaged[Cdecl]<GlEnum, int, int, int, int, int, int, GlEnum, GlEnum, void*, void> texImage3D;
    private static delegate* unmanaged[Cdecl]<int, GlEnum*, void> drawBuffers;
    private static delegate* unmanaged[Cdecl]<GlEnum, nint, nint, GlBitfield, void*> mapBufferRange;
    private static delegate* unmanaged[Cdecl]<GlEnum, Brutal.Bool8> unmapBuffer;
    private static delegate* unmanaged[Cdecl]<uint, GlEnum, void> queryCounterExt;
    private static delegate* unmanaged[Cdecl]<uint, GlEnum, ulong*, void> getQueryObjectUi64Ext;
    private static delegate* unmanaged[Cdecl]<uint, GlEnum, int*, void> getQueryObjectIExt;

    /// <summary>
    /// Loads the OpenGL functions of the current context (BRUTAL's loader, through GLFW) and, on OpenGL ES, installs the
    /// compatibility layer. Use it wherever the engine loads OpenGL.
    /// </summary>
    public static bool Load()
    {
        if (!Glad.Initialize(name => Glfw.GetProcAddress(MemoryMarshal.CreateReadOnlySpanFromNullTerminated(name))))
            return false;
        if (ShaderSourceLoader.IsEs)
            Install();
        return true;
    }

    /// <summary>Installs the layer over the loaded functions. Call again after the functions are reloaded.</summary>
    public static void Install()
    {
        // Desktop drivers (NVIDIA's OpenGL ES contexts) also hand out desktop-only functions. BRUTALFORGE_GLES_STRICT=1
        // clears everything outside OpenGL ES 3.2 core first, so a desktop test fails where a phone would.
        if (Environment.GetEnvironmentVariable("BRUTALFORGE_GLES_STRICT") is "1" or "true")
            ClearNonEsFunctions();
        // A reload puts the driver's functions back; installing twice would wrap our own wrappers.
        delegate* unmanaged[Cdecl]<GlEnum, int, int, int, int, int, GlEnum, GlEnum, void*, void> wrap2D = &TexImage2D;
        delegate* unmanaged[Cdecl]<GlEnum, int, int, int, int, int, int, GlEnum, GlEnum, void*, void> wrap3D = &TexImage3D;
        if ((nint)OpenGl.Native.glTexImage2D != (nint)wrap2D)
        {
            texImage2D = OpenGl.Native.glTexImage2D;
            OpenGl.Native.glTexImage2D = wrap2D;
        }
        if (OpenGl.Native.glTexImage3D != null && (nint)OpenGl.Native.glTexImage3D != (nint)wrap3D)
        {
            texImage3D = OpenGl.Native.glTexImage3D;
            OpenGl.Native.glTexImage3D = wrap3D;
        }
        delegate* unmanaged[Cdecl]<GlShader, int, byte**, int*, void> wrapSource = &ShaderSource;
        if ((nint)OpenGl.Native.glShaderSource != (nint)wrapSource)
        {
            shaderSource = OpenGl.Native.glShaderSource;
            getShaderiv = OpenGl.Native.glGetShaderiv;
            OpenGl.Native.glShaderSource = wrapSource;
        }
        // glTexParameterI* is OpenGL ES 3.2 (or OES/EXT_texture_border_clamp). BRUTAL's TexParameterInt calls it, so on
        // ES 3.1 (the Android emulator) every filter and wrap setting failed with INVALID_ENUM: textures kept the mipmapped
        // default filter, were incomplete and sampled as opaque (UI text drew as white blocks). For the non-integer
        // parameters the engine sets, glTexParameteriv is equivalent.
        if (ShaderSourceLoader.EsVersion < 320 && !GlesShaderTranslator.HasExtension("GL_OES_texture_border_clamp")
            && !GlesShaderTranslator.HasExtension("GL_EXT_texture_border_clamp"))
        {
            OpenGl.Native.glTexParameterIiv = OpenGl.Native.glTexParameteriv;
            OpenGl.Native.glTexParameterIuiv = (delegate* unmanaged[Cdecl]<GlEnum, GlEnum, uint*, void>)OpenGl.Native.glTexParameteriv;
            OpenGl.Native.glGetTexParameterIiv = OpenGl.Native.glGetTexParameteriv;
            OpenGl.Native.glGetTexParameterIuiv = (delegate* unmanaged[Cdecl]<GlEnum, GlEnum, uint*, void>)OpenGl.Native.glGetTexParameteriv;
        }
        drawBuffers = OpenGl.Native.glDrawBuffers;
        mapBufferRange = OpenGl.Native.glMapBufferRange;
        unmapBuffer = OpenGl.Native.glUnmapBuffer;
        if (drawBuffers != null)
            OpenGl.Native.glDrawBuffer = &DrawBuffer;
        if (mapBufferRange != null && unmapBuffer != null)
            OpenGl.Native.glGetBufferSubData = &GetBufferSubData;
        queryCounterExt = (delegate* unmanaged[Cdecl]<uint, GlEnum, void>)Glfw.GetProcAddress("glQueryCounterEXT\0"u8);
        getQueryObjectUi64Ext = (delegate* unmanaged[Cdecl]<uint, GlEnum, ulong*, void>)Glfw.GetProcAddress("glGetQueryObjectui64vEXT\0"u8);
        getQueryObjectIExt = (delegate* unmanaged[Cdecl]<uint, GlEnum, int*, void>)Glfw.GetProcAddress("glGetQueryObjectivEXT\0"u8);
        var timers = queryCounterExt != null && getQueryObjectUi64Ext != null && getQueryObjectIExt != null
            && GlesShaderTranslator.HasExtension("GL_EXT_disjoint_timer_query");
        OpenGl.Native.glQueryCounter = timers ? queryCounterExt : &QueryCounter;
        OpenGl.Native.glGetQueryObjectui64v = timers ? getQueryObjectUi64Ext : &GetQueryObjectUi64;
        OpenGl.Native.glGetQueryObjectiv = timers ? getQueryObjectIExt : &GetQueryObjectI;
        OpenGl.Native.glPolygonMode = &PolygonMode;
        OpenGl.Native.glMultiDrawElementsIndirect = null;
        OpenGl.Native.glMultiDrawArraysIndirect = null;
        InstallBaseInstance();
        ReportMissing();
        InstallDebugOutput();
    }

    /// <summary>The GPU and driver (GL_RENDERER, GL_VERSION) and the limits phones differ in most, for problem reports.</summary>
    public static string DeviceDescription
    {
        get
        {
            var text = $"{GlString(0x1F01)} | {GlString(0x1F02)}";
            if (OpenGl.Native.glGetIntegerv == null)
                return text;
            int Limit(uint name)
            {
                var value = 0;
                OpenGl.Native.glGetIntegerv(new GlEnum(name), &value);
                return value;
            }
            return text + $" | draw buffers {Limit(0x8824)}, varyings {Limit(0x8DFC)}, uniform vectors {Limit(0x8DFB)}/{Limit(0x8DFD)}, textures {Limit(0x8872)}, vertex attributes {Limit(0x8869)}";
        }
    }

    private static string GlString(uint name)
    {
        var getString = (delegate* unmanaged[Cdecl]<uint, byte*>)Glfw.GetProcAddress("glGetString\0"u8);
        return getString == null ? "?" : Marshal.PtrToStringUTF8((nint)getString(name)) ?? "?";
    }

    // ---- Driver messages ----

    /// <summary>
    /// Asks the driver (glDebugMessageCallback, OpenGL ES 3.2 or KHR_debug) to report API errors as they happen, such as a
    /// draw call it rejects. They go to <see cref="Platform.ProblemReports"/>: on a phone that is the only way to see why
    /// something does not draw.
    /// </summary>
    private static void InstallDebugOutput()
    {
        var callback = (delegate* unmanaged[Cdecl]<delegate* unmanaged[Cdecl]<uint, uint, uint, uint, int, byte*, void*, void>, void*, void>)Glfw.GetProcAddress("glDebugMessageCallback\0"u8);
        if (callback == null)
            callback = (delegate* unmanaged[Cdecl]<delegate* unmanaged[Cdecl]<uint, uint, uint, uint, int, byte*, void*, void>, void*, void>)Glfw.GetProcAddress("glDebugMessageCallbackKHR\0"u8);
        var enable = (delegate* unmanaged[Cdecl]<uint, void>)Glfw.GetProcAddress("glEnable\0"u8);
        if (callback == null || enable == null)
            return;
        enable(0x92E0); // GL_DEBUG_OUTPUT
        enable(0x8242); // GL_DEBUG_OUTPUT_SYNCHRONOUS: messages arrive on the GL thread, during the call that caused them
        callback(&DebugMessage, null);
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(System.Runtime.CompilerServices.CallConvCdecl)])]
    private static void DebugMessage(uint source, uint type, uint id, uint severity, int length, byte* message, void* user)
    {
        // Only errors (GL_DEBUG_TYPE_ERROR): drivers also send performance hints and notifications.
        if (type != 0x824C || message == null)
            return;
        try
        {
            var text = length > 0 ? Encoding.UTF8.GetString(message, length) : Marshal.PtrToStringUTF8((nint)message) ?? "";
            Platform.ProblemReports.Report("The GPU driver reported an error", $"{text.Trim()}\n{DeviceDescription}");
        }
        catch
        {
            // Never throw into the driver.
        }
    }

    // ---- Base instance ----

    private static void InstallBaseInstance()
    {
        drawArraysInstanced = OpenGl.Native.glDrawArraysInstanced;
        drawElementsInstancedBaseVertex = OpenGl.Native.glDrawElementsInstancedBaseVertex;
        getVertexAttribiv = OpenGl.Native.glGetVertexAttribiv;
        getVertexAttribPointerv = OpenGl.Native.glGetVertexAttribPointerv;
        vertexAttribPointer = OpenGl.Native.glVertexAttribPointer;
        vertexAttribIPointer = OpenGl.Native.glVertexAttribIPointer;
        bindBuffer = OpenGl.Native.glBindBuffer;
        getIntegerv = OpenGl.Native.glGetIntegerv;
        var arraysExt = (delegate* unmanaged[Cdecl]<GlEnum, int, int, int, uint, void>)Glfw.GetProcAddress("glDrawArraysInstancedBaseInstanceEXT\0"u8);
        var elementsExt = (delegate* unmanaged[Cdecl]<GlEnum, int, GlEnum, void*, int, int, uint, void>)Glfw.GetProcAddress("glDrawElementsInstancedBaseVertexBaseInstanceEXT\0"u8);
        var extension = GlesShaderTranslator.HasExtension("GL_EXT_base_instance") && arraysExt != null && elementsExt != null;
        OpenGl.Native.glDrawArraysInstancedBaseInstance = extension ? arraysExt : &DrawArraysInstancedBaseInstance;
        OpenGl.Native.glDrawElementsInstancedBaseVertexBaseInstance = extension ? elementsExt : &DrawElementsInstancedBaseVertexBaseInstance;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void DrawArraysInstancedBaseInstance(GlEnum mode, int first, int count, int instances, uint baseInstance)
    {
        var restore = OffsetInstanceAttributes(baseInstance);
        drawArraysInstanced(mode, first, count, instances);
        RestoreInstanceAttributes(restore);
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void DrawElementsInstancedBaseVertexBaseInstance(GlEnum mode, int count, GlEnum type, void* indices, int instances, int baseVertex, uint baseInstance)
    {
        var restore = OffsetInstanceAttributes(baseInstance);
        drawElementsInstancedBaseVertex(mode, count, type, indices, instances, baseVertex);
        RestoreInstanceAttributes(restore);
    }

    private readonly record struct InstanceAttribute(uint Index, int Buffer, int Size, uint Type, bool Normalized, bool Integer, int Stride, nint Offset);

    /// <summary>
    /// Points every enabled per-instance attribute (divisor &gt; 0) <paramref name="baseInstance"/> instances further on,
    /// which is what a base instance does; returns the original pointers.
    /// </summary>
    private static List<InstanceAttribute>? OffsetInstanceAttributes(uint baseInstance)
    {
        if (baseInstance == 0)
            return null;
        const uint Enabled = 0x8622, Size = 0x8623, Stride = 0x8624, Type = 0x8625, Normalized = 0x886A, Integer = 0x88FD, Divisor = 0x88FE, BufferBinding = 0x889F, Pointer = 0x8645;
        var attributes = 0;
        getIntegerv(new GlEnum(0x8869), &attributes); // GL_MAX_VERTEX_ATTRIBS
        var saved = new List<InstanceAttribute>();
        var bound = 0;
        getIntegerv(new GlEnum(0x8894), &bound); // GL_ARRAY_BUFFER_BINDING
        for (var index = 0u; index < (uint)attributes; index++)
        {
            int enabled = 0, divisor = 0;
            getVertexAttribiv(index, new GlEnum(Enabled), &enabled);
            if (enabled == 0)
                continue;
            getVertexAttribiv(index, new GlEnum(Divisor), &divisor);
            if (divisor == 0)
                continue;
            int buffer = 0, size = 0, type = 0, normalized = 0, integer = 0, stride = 0;
            void* offset = null;
            getVertexAttribiv(index, new GlEnum(BufferBinding), &buffer);
            getVertexAttribiv(index, new GlEnum(Size), &size);
            getVertexAttribiv(index, new GlEnum(Type), &type);
            getVertexAttribiv(index, new GlEnum(Normalized), &normalized);
            getVertexAttribiv(index, new GlEnum(Integer), &integer);
            getVertexAttribiv(index, new GlEnum(Stride), &stride);
            getVertexAttribPointerv(index, new GlEnum(Pointer), &offset);
            var attribute = new InstanceAttribute(index, buffer, size, (uint)type, normalized != 0, integer != 0, stride, (nint)offset);
            saved.Add(attribute);
            var elementStride = stride != 0 ? stride : size * TypeSize((uint)type);
            Point(attribute, attribute.Offset + (nint)(baseInstance / (uint)divisor) * elementStride);
        }
        bindBuffer(new GlEnum(0x8892), new GlBuffer((uint)bound));
        return saved;
    }

    private static void RestoreInstanceAttributes(List<InstanceAttribute>? saved)
    {
        if (saved == null)
            return;
        var bound = 0;
        getIntegerv(new GlEnum(0x8894), &bound);
        foreach (var attribute in saved)
            Point(attribute, attribute.Offset);
        bindBuffer(new GlEnum(0x8892), new GlBuffer((uint)bound));
    }

    private static void Point(InstanceAttribute attribute, nint offset)
    {
        bindBuffer(new GlEnum(0x8892), new GlBuffer((uint)attribute.Buffer)); // GL_ARRAY_BUFFER
        if (attribute.Integer)
            vertexAttribIPointer(attribute.Index, attribute.Size, new GlEnum(attribute.Type), attribute.Stride, (void*)offset);
        else
            vertexAttribPointer(attribute.Index, attribute.Size, new GlEnum(attribute.Type), attribute.Normalized, attribute.Stride, (void*)offset);
    }

    private static int TypeSize(uint type) => type switch
    {
        0x1400 or 0x1401 => 1, // BYTE, UNSIGNED_BYTE
        0x1402 or 0x1403 or 0x140B => 2, // SHORT, UNSIGNED_SHORT, HALF_FLOAT
        _ => 4,
    };

    // ---- Missing functions ----

    // The engine functions OpenGL ES 3.2 core lacks, each emulated above or behind a feature check.
    private static readonly string[] EngineDesktopFunctions =
    [
        "glDrawArraysInstancedBaseInstance", "glDrawElementsInstancedBaseVertexBaseInstance", "glGetBufferSubData", "glGetQueryObjectiv",
        "glGetQueryObjectui64v", "glQueryCounter", "glPolygonMode", "glDrawBuffer",
    ];

    /// <summary>Logs engine functions still missing after installation: calling one would crash.</summary>
    private static void ReportMissing()
    {
        var missing = EngineDesktopFunctions.Where(name => typeof(OpenGl.Native).GetField(name) is { } field && IsNull(field.GetValue(null))).ToArray();
        if (missing.Length > 0)
            Logging.DebugConsole.Renderer.Warning($"OpenGL ES is missing {string.Join(", ", missing)}; calls to them will fail.");
    }

    private static void ClearNonEsFunctions()
    {
        var core = new HashSet<string>(Es32Functions.Split(' ', StringSplitOptions.RemoveEmptyEntries), StringComparer.Ordinal);
        foreach (var field in typeof(OpenGl.Native).GetFields(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static))
            if (!core.Contains(field.Name) && field.FieldType.IsFunctionPointer)
                field.SetValue(null, (nint)0);
    }

    // Function pointer fields read back as IntPtr (or a boxed Pointer on older runtimes).
    private static bool IsNull(object? value) => value switch
    {
        nint pointer => pointer == 0,
        System.Reflection.Pointer boxed => System.Reflection.Pointer.Unbox(boxed) == null,
        _ => value == null,
    };

    // OpenGL ES 3.2 core functions (GLES3/gl32.h).
    private const string Es32Functions =
        "glActiveShaderProgram glActiveTexture glAttachShader glBeginQuery glBeginTransformFeedback " +
        "glBindAttribLocation glBindBuffer glBindBufferBase glBindBufferRange glBindFramebuffer glBindImageTexture " +
        "glBindProgramPipeline glBindRenderbuffer glBindSampler glBindTexture glBindTransformFeedback " +
        "glBindVertexArray glBindVertexBuffer glBlendBarrier glBlendColor glBlendEquation glBlendEquationSeparate " +
        "glBlendEquationSeparatei glBlendEquationi glBlendFunc glBlendFuncSeparate glBlendFuncSeparatei glBlendFunci " +
        "glBlitFramebuffer glBufferData glBufferSubData glCheckFramebufferStatus glClear glClearBufferfi " +
        "glClearBufferfv glClearBufferiv glClearBufferuiv glClearColor glClearDepthf glClearStencil glClientWaitSync " +
        "glColorMask glColorMaski glCompileShader glCompressedTexImage2D glCompressedTexImage3D " +
        "glCompressedTexSubImage2D glCompressedTexSubImage3D glCopyBufferSubData glCopyImageSubData glCopyTexImage2D " +
        "glCopyTexSubImage2D glCopyTexSubImage3D glCreateProgram glCreateShader glCreateShaderProgramv glCullFace " +
        "glDebugMessageCallback glDebugMessageControl glDebugMessageInsert glDeleteBuffers glDeleteFramebuffers " +
        "glDeleteProgram glDeleteProgramPipelines glDeleteQueries glDeleteRenderbuffers glDeleteSamplers " +
        "glDeleteShader glDeleteSync glDeleteTextures glDeleteTransformFeedbacks glDeleteVertexArrays glDepthFunc " +
        "glDepthMask glDepthRangef glDetachShader glDisable glDisableVertexAttribArray glDisablei glDispatchCompute " +
        "glDispatchComputeIndirect glDrawArrays glDrawArraysIndirect glDrawArraysInstanced glDrawBuffers " +
        "glDrawElements glDrawElementsBaseVertex glDrawElementsIndirect glDrawElementsInstanced " +
        "glDrawElementsInstancedBaseVertex glDrawRangeElements glDrawRangeElementsBaseVertex glEnable " +
        "glEnableVertexAttribArray glEnablei glEndQuery glEndTransformFeedback glFenceSync glFinish glFlush " +
        "glFlushMappedBufferRange glFramebufferParameteri glFramebufferRenderbuffer glFramebufferTexture " +
        "glFramebufferTexture2D glFramebufferTextureLayer glFrontFace glGenBuffers glGenFramebuffers " +
        "glGenProgramPipelines glGenQueries glGenRenderbuffers glGenSamplers glGenTextures glGenTransformFeedbacks " +
        "glGenVertexArrays glGenerateMipmap glGetActiveAttrib glGetActiveUniform glGetActiveUniformBlockName " +
        "glGetActiveUniformBlockiv glGetActiveUniformsiv glGetAttachedShaders glGetAttribLocation glGetBooleani " +
        "glGetBooleanv glGetBufferParameteri64v glGetBufferParameteriv glGetBufferPointerv glGetDebugMessageLog " +
        "glGetError glGetFloatv glGetFragDataLocation glGetFramebufferAttachmentParameteriv " +
        "glGetFramebufferParameteriv glGetGraphicsResetStatus glGetInteger64i glGetInteger64v glGetIntegeri " +
        "glGetIntegerv glGetInternalformativ glGetMultisamplefv glGetObjectLabel glGetObjectPtrLabel glGetPointerv " +
        "glGetProgramBinary glGetProgramInfoLog glGetProgramInterfaceiv glGetProgramPipelineInfoLog " +
        "glGetProgramPipelineiv glGetProgramResourceIndex glGetProgramResourceLocation glGetProgramResourceName " +
        "glGetProgramResourceiv glGetProgramiv glGetQueryObjectuiv glGetQueryiv glGetRenderbufferParameteriv " +
        "glGetSamplerParameterIiv glGetSamplerParameterIuiv glGetSamplerParameterfv glGetSamplerParameteriv " +
        "glGetShaderInfoLog glGetShaderPrecisionFormat glGetShaderSource glGetShaderiv glGetString glGetStringi " +
        "glGetSynciv glGetTexLevelParameterfv glGetTexLevelParameteriv glGetTexParameterIiv glGetTexParameterIuiv " +
        "glGetTexParameterfv glGetTexParameteriv glGetTransformFeedbackVarying glGetUniformBlockIndex " +
        "glGetUniformIndices glGetUniformLocation glGetUniformfv glGetUniformiv glGetUniformuiv glGetVertexAttribIiv " +
        "glGetVertexAttribIuiv glGetVertexAttribPointerv glGetVertexAttribfv glGetVertexAttribiv glGetnUniformfv " +
        "glGetnUniformiv glGetnUniformuiv glHint glInvalidateFramebuffer glInvalidateSubFramebuffer glIsBuffer " +
        "glIsEnabled glIsEnabledi glIsFramebuffer glIsProgram glIsProgramPipeline glIsQuery glIsRenderbuffer " +
        "glIsSampler glIsShader glIsSync glIsTexture glIsTransformFeedback glIsVertexArray glLineWidth glLinkProgram " +
        "glMapBufferRange glMemoryBarrier glMemoryBarrierByRegion glMinSampleShading glObjectLabel glObjectPtrLabel " +
        "glPatchParameteri glPauseTransformFeedback glPixelStorei glPolygonOffset glPopDebugGroup " +
        "glPrimitiveBoundingBox glProgramBinary glProgramParameteri glProgramUniform1f glProgramUniform1fv " +
        "glProgramUniform1i glProgramUniform1iv glProgramUniform1ui glProgramUniform1uiv glProgramUniform2f " +
        "glProgramUniform2fv glProgramUniform2i glProgramUniform2iv glProgramUniform2ui glProgramUniform2uiv " +
        "glProgramUniform3f glProgramUniform3fv glProgramUniform3i glProgramUniform3iv glProgramUniform3ui " +
        "glProgramUniform3uiv glProgramUniform4f glProgramUniform4fv glProgramUniform4i glProgramUniform4iv " +
        "glProgramUniform4ui glProgramUniform4uiv glProgramUniformMatrix2fv glProgramUniformMatrix2x3fv " +
        "glProgramUniformMatrix2x4fv glProgramUniformMatrix3fv glProgramUniformMatrix3x2fv glProgramUniformMatrix3x4fv " +
        "glProgramUniformMatrix4fv glProgramUniformMatrix4x2fv glProgramUniformMatrix4x3fv glPushDebugGroup " +
        "glReadBuffer glReadPixels glReadnPixels glReleaseShaderCompiler glRenderbufferStorage " +
        "glRenderbufferStorageMultisample glResumeTransformFeedback glSampleCoverage glSampleMaski " +
        "glSamplerParameterIiv glSamplerParameterIuiv glSamplerParameterf glSamplerParameterfv glSamplerParameteri " +
        "glSamplerParameteriv glScissor glShaderBinary glShaderSource glStencilFunc glStencilFuncSeparate " +
        "glStencilMask glStencilMaskSeparate glStencilOp glStencilOpSeparate glTexBuffer glTexBufferRange glTexImage2D " +
        "glTexImage3D glTexParameterIiv glTexParameterIuiv glTexParameterf glTexParameterfv glTexParameteri " +
        "glTexParameteriv glTexStorage2D glTexStorage2DMultisample glTexStorage3D glTexStorage3DMultisample " +
        "glTexSubImage2D glTexSubImage3D glTransformFeedbackVaryings glUniform1f glUniform1fv glUniform1i glUniform1iv " +
        "glUniform1ui glUniform1uiv glUniform2f glUniform2fv glUniform2i glUniform2iv glUniform2ui glUniform2uiv " +
        "glUniform3f glUniform3fv glUniform3i glUniform3iv glUniform3ui glUniform3uiv glUniform4f glUniform4fv " +
        "glUniform4i glUniform4iv glUniform4ui glUniform4uiv glUniformBlockBinding glUniformMatrix2fv " +
        "glUniformMatrix2x3fv glUniformMatrix2x4fv glUniformMatrix3fv glUniformMatrix3x2fv glUniformMatrix3x4fv " +
        "glUniformMatrix4fv glUniformMatrix4x2fv glUniformMatrix4x3fv glUnmapBuffer glUseProgram glUseProgramStages " +
        "glValidateProgram glValidateProgramPipeline glVertexAttrib1f glVertexAttrib1fv glVertexAttrib2f " +
        "glVertexAttrib2fv glVertexAttrib3f glVertexAttrib3fv glVertexAttrib4f glVertexAttrib4fv glVertexAttribBinding " +
        "glVertexAttribDivisor glVertexAttribFormat glVertexAttribI4i glVertexAttribI4iv glVertexAttribI4ui " +
        "glVertexAttribI4uiv glVertexAttribIFormat glVertexAttribIPointer glVertexAttribPointer glVertexBindingDivisor " +
        "glViewport glWaitSync ";

    // ---- Shader source ----

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void ShaderSource(GlShader shader, int count, byte** strings, int* lengths)
    {
        var text = new System.Text.StringBuilder();
        for (var i = 0; i < count; i++)
            text.Append(lengths == null || lengths[i] < 0 ? Marshal.PtrToStringUTF8((nint)strings[i]) : Marshal.PtrToStringUTF8((nint)strings[i], lengths[i]));
        var source = text.ToString();
        if (!IsDesktopGlsl(source))
        {
            shaderSource(shader, count, strings, lengths);
            return;
        }
        var type = 0;
        getShaderiv(shader, new GlEnum(0x8B4F), &type); // GL_SHADER_TYPE
        var stage = type switch { 0x8B31 => ShaderStage.Vertex, 0x91B9 => ShaderStage.Compute, 0x8DD9 => ShaderStage.Geometry, _ => ShaderStage.Fragment };
        try
        {
            source = GlesShaderTranslator.Translate(ShaderSourceLoader.UpgradeVersion(source, ShaderSourceLoader.ContextVersion), stage, ShaderSourceLoader.EsVersion);
        }
        catch (InvalidOperationException error)
        {
            // Leave the source as it was: the driver's compile error then reports the problem.
            Logging.DebugConsole.Renderer.Warning($"{error.Message}");
            shaderSource(shader, count, strings, lengths);
            return;
        }
        var bytes = System.Text.Encoding.UTF8.GetBytes(source + '\0');
        fixed (byte* translated = bytes)
        {
            var pointer = translated;
            shaderSource(shader, 1, &pointer, null);
        }
    }

    /// <summary>True for desktop GLSL: a #version line that is not an OpenGL ES ("es") version.</summary>
    internal static bool IsDesktopGlsl(string source)
    {
        foreach (var raw in source.AsSpan().EnumerateLines())
        {
            var line = raw.Trim();
            if (line.StartsWith("#version", StringComparison.Ordinal))
                return !line.EndsWith(" es", StringComparison.Ordinal) && !line["#version".Length..].Trim().StartsWith("100", StringComparison.Ordinal);
            if (!line.IsEmpty && !line.StartsWith("//", StringComparison.Ordinal))
                return false;
        }
        return false;
    }

    // ---- Texture allocation ----

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void TexImage2D(GlEnum target, int level, int internalFormat, int width, int height, int border, GlEnum format, GlEnum type, void* pixels)
    {
        if (pixels == null)
            (format, type) = FormatFor(internalFormat, format, type);
        texImage2D(target, level, internalFormat, width, height, border, format, type, pixels);
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void TexImage3D(GlEnum target, int level, int internalFormat, int width, int height, int depth, int border, GlEnum format, GlEnum type, void* pixels)
    {
        if (pixels == null)
            (format, type) = FormatFor(internalFormat, format, type);
        texImage3D(target, level, internalFormat, width, height, depth, border, format, type, pixels);
    }

    /// <summary>The (format, type) OpenGL ES requires for an internal format; unknown formats keep the caller's.</summary>
    internal static (GlEnum Format, GlEnum Type) FormatFor(int internalFormat, GlEnum format, GlEnum type)
    {
        const uint Red = 0x1903, Rg = 0x8227, Rgb = 0x1907, Rgba = 0x1908, RedInteger = 0x8D94, RgInteger = 0x8228, RgbaInteger = 0x8D99;
        const uint DepthComponent = 0x1902, DepthStencil = 0x84F9;
        const uint UnsignedByte = 0x1401, UnsignedShort = 0x1403, UnsignedInt = 0x1405, Int = 0x1404, Float = 0x1406, HalfFloat = 0x140B;
        const uint UnsignedInt248 = 0x84FA, Float32UnsignedInt248Rev = 0x8DAD, UnsignedInt2101010Rev = 0x8368, UnsignedInt10F11F11FRev = 0x8C3B;
        (uint f, uint t) result = (uint)internalFormat switch
        {
            0x8058 or 0x8C43 => (Rgba, UnsignedByte), // RGBA8, SRGB8_ALPHA8
            0x8051 or 0x8C41 => (Rgb, UnsignedByte), // RGB8, SRGB8
            0x822B => (Rg, UnsignedByte), // RG8
            0x8229 => (Red, UnsignedByte), // R8
            0x881A => (Rgba, HalfFloat), // RGBA16F
            0x881B => (Rgb, HalfFloat), // RGB16F
            0x822F => (Rg, HalfFloat), // RG16F
            0x822D => (Red, HalfFloat), // R16F
            0x8814 => (Rgba, Float), // RGBA32F
            0x8815 => (Rgb, Float), // RGB32F
            0x8230 => (Rg, Float), // RG32F
            0x822E => (Red, Float), // R32F
            0x8C3A => (Rgb, UnsignedInt10F11F11FRev), // R11F_G11F_B10F
            0x8059 => (Rgba, UnsignedInt2101010Rev), // RGB10_A2
            0x8236 => (RedInteger, UnsignedInt), // R32UI
            0x8235 => (RedInteger, Int), // R32I
            0x823C => (RgInteger, UnsignedInt), // RG32UI
            0x8D70 => (RgbaInteger, UnsignedInt), // RGBA32UI
            0x81A5 => (DepthComponent, UnsignedShort), // DEPTH_COMPONENT16
            0x81A6 => (DepthComponent, UnsignedInt), // DEPTH_COMPONENT24
            0x8CAC => (DepthComponent, Float), // DEPTH_COMPONENT32F
            0x88F0 => (DepthStencil, UnsignedInt248), // DEPTH24_STENCIL8
            0x8CAD => (DepthStencil, Float32UnsignedInt248Rev), // DEPTH32F_STENCIL8
            _ => (format.Id, type.Id),
        };
        return (new GlEnum(result.f), new GlEnum(result.t));
    }

    // ---- Emulated functions ----

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void DrawBuffer(GlEnum mode)
    {
        // OpenGL ES takes GL_BACK for the default framebuffer and GL_NONE or GL_COLOR_ATTACHMENTi for framebuffers.
        var buffer = mode.Id is 0x0404 or 0x0405 or 0x0408 or 0x0402 ? new GlEnum(0x0405) : mode; // FRONT/BACK/FRONT_AND_BACK/BACK_LEFT -> BACK
        drawBuffers(1, &buffer);
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void GetBufferSubData(GlEnum target, nint offset, nint size, void* data)
    {
        var mapped = mapBufferRange(target, offset, size, new GlBitfield(0x0001)); // GL_MAP_READ_BIT
        if (mapped == null)
            return;
        Buffer.MemoryCopy(mapped, data, size, size);
        unmapBuffer(target);
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void QueryCounter(uint id, GlEnum target) { }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void GetQueryObjectUi64(uint id, GlEnum name, ulong* result) => *result = 0;

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void GetQueryObjectI(uint id, GlEnum name, int* result) => *result = name.Id == 0x8867 ? 1 : 0; // GL_QUERY_RESULT_AVAILABLE

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void PolygonMode(GlFace face, GlEnum mode) { }
}
