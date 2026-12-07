namespace BrutalForge.Graphics;

// Handles and enumerations of the immediate graphics API (Gpu). Enumeration values are OpenGL's, so the OpenGL backend
// passes them straight through; the Vulkan backend translates them. Handles are plain object names: 0 is "none".

/// <summary>A texture (2D, cube map, 2D array, 3D or texture buffer).</summary>
public record struct GpuTexture(uint Id)
{
    public static implicit operator uint(GpuTexture texture) => texture.Id;
    public readonly bool IsNull => Id == 0;
}

/// <summary>A buffer of GPU memory (vertices, indices, uniforms, storage, pixels, indirect commands).</summary>
public record struct GpuBuffer(uint Id)
{
    public static implicit operator uint(GpuBuffer buffer) => buffer.Id;
    public readonly bool IsNull => Id == 0;
    /// <summary>Binds the buffer to <paramref name="target"/> and returns it.</summary>
    public readonly GpuBuffer Bind(BufferTarget target)
    {
        Gpu.BindBuffer(target, this);
        return this;
    }
}

/// <summary>A set of render targets (colour attachments, depth); 0 is the window.</summary>
public record struct GpuFramebuffer(uint Id)
{
    public static implicit operator uint(GpuFramebuffer framebuffer) => framebuffer.Id;
}

/// <summary>A render target that is never sampled (depth for offscreen views).</summary>
public record struct GpuRenderbuffer(uint Id)
{
    public static implicit operator uint(GpuRenderbuffer renderbuffer) => renderbuffer.Id;
}

/// <summary>Vertex input state: attribute formats, the buffers they read and the index buffer.</summary>
public record struct GpuVertexArray(uint Id)
{
    public static implicit operator uint(GpuVertexArray vertexArray) => vertexArray.Id;
    /// <summary>Makes it the current vertex input and returns it.</summary>
    public readonly GpuVertexArray Bind()
    {
        Gpu.BindVertexArray(this);
        return this;
    }
}

/// <summary>An occlusion, primitive or timer query.</summary>
public record struct GpuQuery(uint Id)
{
    public static implicit operator uint(GpuQuery query) => query.Id;
}

/// <summary>Sampler state shared by textures (overrides a texture's own filtering while bound).</summary>
public record struct GpuSampler(uint Id)
{
    public static implicit operator uint(GpuSampler sampler) => sampler.Id;
}

/// <summary>A fence: signalled when the GPU reaches the point it was inserted.</summary>
public record struct GpuSync(nint Handle)
{
    public readonly bool IsNull => Handle == 0;
}

/// <summary>One shader stage's source, compiled when its program links (see <see cref="GpuProgram"/>).</summary>
public record struct GpuShader(uint Id) : IDisposable
{
    public static implicit operator uint(GpuShader shader) => shader.Id;
    public readonly GpuShader SetSource(ReadOnlySpan<byte> source) => SetSource(System.Text.Encoding.UTF8.GetString(source.IndexOf((byte)0) is var end and >= 0 ? source[..end] : source));
    public readonly GpuShader SetSource(string source)
    {
        Gpu.Api.ShaderSource(this, source);
        return this;
    }
    /// <summary>Compiles the source; throws <see cref="GpuShaderException"/> with the compiler's log when it fails.</summary>
    public readonly GpuShader Compile()
    {
        Gpu.Api.CompileShader(this);
        return this;
    }
    public readonly ShaderType Type => Gpu.Api.GetShaderType(this);
    public readonly void Dispose() => Gpu.Api.DeleteShader(this);
}

/// <summary>A shader or program that did not compile or link.</summary>
public sealed class GpuShaderException(string message) : Exception(message);

public enum Capability : uint
{
    Blend = 0x0BE2, DepthTest = 0x0B71, CullFace = 0x0B44, ScissorTest = 0x0C11, StencilTest = 0x0B90,
    PolygonOffsetFill = 0x8037, PolygonOffsetLine = 0x2A02, PrimitiveRestart = 0x8F9D, PrimitiveRestartFixedIndex = 0x8D69,
    TextureCubeMapSeamless = 0x884F, FramebufferSrgb = 0x8DB9, DebugOutput = 0x92E0, DebugOutputSynchronous = 0x8242,
    Multisample = 0x809D, ProgramPointSize = 0x8642, DepthClamp = 0x864F, RasterizerDiscard = 0x8C89,
    SampleAlphaToCoverage = 0x809E, Dither = 0x0BD0, ClipDistance0 = 0x3000
}

public enum TextureTarget : uint
{
    Texture2D = 0x0DE1, CubeMap = 0x8513, Texture2DArray = 0x8C1A, Texture3D = 0x806F, TextureBuffer = 0x8C2A,
    CubeMapPositiveX = 0x8515, CubeMapNegativeX = 0x8516, CubeMapPositiveY = 0x8517, CubeMapNegativeY = 0x8518,
    CubeMapPositiveZ = 0x8519, CubeMapNegativeZ = 0x851A
}

/// <summary>A texture's or render target's storage format.</summary>
public enum GpuFormat : uint
{
    Rgba = 0x1908, Rgb = 0x1907, Red = 0x1903, Rg = 0x8227, DepthComponent = 0x1902, DepthStencil = 0x84F9,
    Rgba8 = 0x8058, Rgb8 = 0x8051, Srgb8Alpha8 = 0x8C43, Rgb10A2 = 0x8059, R11G11B10F = 0x8C3A,
    R8 = 0x8229, Rg8 = 0x822B, R16F = 0x822D, R32F = 0x822E, Rg16F = 0x822F, Rg32F = 0x8230,
    R32I = 0x8235, R32UI = 0x8236, Rg32UI = 0x823C, Rgba8UI = 0x8D7C, Rgba32UI = 0x8D70,
    Rgba16F = 0x881A, Rgb16F = 0x881B, Rgba32F = 0x8814, Rgb32F = 0x8815,
    Depth16 = 0x81A5, Depth24 = 0x81A6, Depth32F = 0x8CAC, Depth24Stencil8 = 0x88F0, Depth32FStencil8 = 0x8CAD,
    Bc1Rgb = 0x83F0, Bc1Rgba = 0x83F1, Bc2Rgba = 0x83F2, Bc3Rgba = 0x83F3,
    Bc1SrgbRgb = 0x8C4C, Bc1SrgbRgba = 0x8C4D, Bc2Srgb = 0x8C4E, Bc3Srgb = 0x8C4F,
    Bc4 = 0x8DBB, Bc5 = 0x8DBD, Bc7 = 0x8E8C, Bc7Srgb = 0x8E8D, Etc2Rgb8 = 0x9274, Etc2Rgba8 = 0x9278, Astc4x4 = 0x93B0
}

/// <summary>The channels of pixel data passed to or read from a texture.</summary>
public enum PixelLayout : uint
{
    Red = 0x1903, Rg = 0x8227, Rgb = 0x1907, Rgba = 0x1908, Bgra = 0x80E1, Depth = 0x1902, DepthStencil = 0x84F9,
    RedInteger = 0x8D94, RgInteger = 0x8228, RgbaInteger = 0x8D99
}

/// <summary>The component type of pixel, vertex or index data.</summary>
public enum PixelType : uint
{
    Byte = 0x1400, UnsignedByte = 0x1401, Short = 0x1402, UnsignedShort = 0x1403, Int = 0x1404, UnsignedInt = 0x1405,
    Float = 0x1406, HalfFloat = 0x140B, UnsignedInt24x8 = 0x84FA
}

public enum TextureParameter : uint
{
    MinFilter = 0x2801, MagFilter = 0x2800, WrapS = 0x2802, WrapT = 0x2803, WrapR = 0x8072,
    BaseLevel = 0x813C, MaxLevel = 0x813D, MinLod = 0x813A, MaxLod = 0x813B, LodBias = 0x8501,
    CompareMode = 0x884C, CompareFunc = 0x884D, MaxAnisotropy = 0x84FE, BorderColor = 0x1004,
    SwizzleR = 0x8E42, SwizzleG = 0x8E43, SwizzleB = 0x8E44, SwizzleA = 0x8E45, SwizzleRgba = 0x8E46
}

/// <summary>Texture filtering (minification may also choose between mip levels).</summary>
public enum TextureFilterMode : uint
{
    Nearest = 0x2600, Linear = 0x2601, NearestMipmapNearest = 0x2700, LinearMipmapNearest = 0x2701,
    NearestMipmapLinear = 0x2702, LinearMipmapLinear = 0x2703
}

public enum TextureWrap : uint { Repeat = 0x2901, ClampToEdge = 0x812F, MirroredRepeat = 0x8370, ClampToBorder = 0x812D }

/// <summary>Values of <see cref="TextureParameter.CompareMode"/>.</summary>
public enum TextureCompareMode : uint { None = 0, CompareRefToTexture = 0x884E }

/// <summary>Swizzle sources (<see cref="TextureParameter.SwizzleR"/> and friends).</summary>
public enum TextureSwizzle : uint { Zero = 0, One = 1, Red = 0x1903, Green = 0x1904, Blue = 0x1905, Alpha = 0x1906 }

public enum BufferTarget : uint
{
    Vertex = 0x8892, Index = 0x8893, PixelPack = 0x88EB, PixelUnpack = 0x88EC, Uniform = 0x8A11, Texture = 0x8C2A,
    TransformFeedback = 0x8C8E, CopyRead = 0x8F36, CopyWrite = 0x8F37, DrawIndirect = 0x8F3F, Storage = 0x90D2,
    DispatchIndirect = 0x90EE, AtomicCounter = 0x92C0, Query = 0x9192
}

/// <summary>How a buffer's data will be updated and used.</summary>
public enum BufferUsageHint : uint
{
    StreamDraw = 0x88E0, StreamRead = 0x88E1, StreamCopy = 0x88E2, StaticDraw = 0x88E4, StaticRead = 0x88E5,
    StaticCopy = 0x88E6, DynamicDraw = 0x88E8, DynamicRead = 0x88E9, DynamicCopy = 0x88EA
}

[Flags]
public enum MapAccess : uint
{
    Read = 0x1, Write = 0x2, InvalidateRange = 0x4, InvalidateBuffer = 0x8, FlushExplicit = 0x10, Unsynchronized = 0x20,
    Persistent = 0x40, Coherent = 0x80
}

public enum FramebufferTarget : uint { Framebuffer = 0x8D40, Read = 0x8CA8, Draw = 0x8CA9 }

public enum RenderbufferTarget : uint { Renderbuffer = 0x8D41 }

/// <summary>A framebuffer attachment point; <c>Color0 + i</c> for colour attachment i.</summary>
public enum Attachment : uint
{
    None = 0, Back = 0x0405, Front = 0x0404, Color0 = 0x8CE0, Color1, Color2, Color3, Color4, Color5, Color6, Color7,
    Depth = 0x8D00, Stencil = 0x8D20, DepthStencil = 0x821A
}

public enum FramebufferStatus : uint
{
    Complete = 0x8CD5, IncompleteAttachment = 0x8CD6, MissingAttachment = 0x8CD7, IncompleteDrawBuffer = 0x8CDB,
    IncompleteReadBuffer = 0x8CDC, Unsupported = 0x8CDD, IncompleteMultisample = 0x8D56, Undefined = 0x8219
}

/// <summary>Framebuffer attachment queries (<see cref="Gpu.GetFramebufferAttachmentParameter"/>).</summary>
public enum FramebufferAttachmentParameter : uint
{
    ObjectType = 0x8CD0, ObjectName = 0x8CD1, ComponentType = 0x8211, DepthSize = 0x8216, TextureLevel = 0x8CD2
}

[Flags]
public enum ClearMask : uint { Color = 0x4000, Depth = 0x100, Stencil = 0x400 }

/// <summary>Which buffer <see cref="Gpu.ClearBuffer"/> clears.</summary>
public enum ClearBufferKind : uint { Color = 0x1800, Depth = 0x1801, Stencil = 0x1802 }

public enum BlendFactor : uint
{
    Zero = 0, One = 1, SrcColor = 0x300, OneMinusSrcColor = 0x301, SrcAlpha = 0x302, OneMinusSrcAlpha = 0x303,
    DstAlpha = 0x304, OneMinusDstAlpha = 0x305, DstColor = 0x306, OneMinusDstColor = 0x307, SrcAlphaSaturate = 0x308,
    ConstantColor = 0x8001, OneMinusConstantColor = 0x8002, ConstantAlpha = 0x8003, OneMinusConstantAlpha = 0x8004
}

public enum BlendOp : uint { Add = 0x8006, Subtract = 0x800A, ReverseSubtract = 0x800B, Min = 0x8007, Max = 0x8008 }

public enum CompareFunc : uint
{
    Never = 0x200, Less = 0x201, Equal = 0x202, LessEqual = 0x203, Greater = 0x204, NotEqual = 0x205, GreaterEqual = 0x206,
    Always = 0x207
}

public enum PolygonFace : uint { Front = 0x404, Back = 0x405, FrontAndBack = 0x408 }

public enum FrontFaceMode : uint { Clockwise = 0x900, CounterClockwise = 0x901 }

public enum PolygonFill : uint { Point = 0x1B00, Line = 0x1B01, Fill = 0x1B02 }

public enum Topology : uint
{
    Points = 0, Lines = 1, LineLoop = 2, LineStrip = 3, Triangles = 4, TriangleStrip = 5, TriangleFan = 6, Patches = 0xE
}

public enum IndexType : uint { UByte = 0x1401, UShort = 0x1403, UInt = 0x1405 }

public enum ShaderType : uint
{
    Vertex = 0x8B31, Fragment = 0x8B30, Geometry = 0x8DD9, TessControl = 0x8E88, TessEvaluation = 0x8E87, Compute = 0x91B9
}

/// <summary>How a vertex attribute's components reach the shader.</summary>
public enum AttributeScaling
{
    /// <summary>As floats (integers converted without scaling).</summary>
    Float,
    /// <summary>Integers scaled to 0..1 (unsigned) or -1..1 (signed).</summary>
    Normalized,
    /// <summary>As integers (<c>ivec</c>/<c>uvec</c> inputs).</summary>
    Integer
}

/// <summary>A vertex attribute read from the buffer bound to <see cref="BufferTarget.Vertex"/> when it is set.</summary>
public readonly record struct VertexAttrib(uint Location, int Count, PixelType Type, AttributeScaling Behavior, int Stride, int Offset);

public enum GpuError : uint
{
    None = 0, InvalidEnum = 0x500, InvalidValue = 0x501, InvalidOperation = 0x502, StackOverflow = 0x503,
    StackUnderflow = 0x504, OutOfMemory = 0x505, InvalidFramebufferOperation = 0x506
}

public enum PixelStore : uint
{
    UnpackRowLength = 0x0CF2, UnpackSkipRows = 0x0CF3, UnpackSkipPixels = 0x0CF4, UnpackAlignment = 0x0CF5,
    PackRowLength = 0x0D02, PackSkipRows = 0x0D03, PackSkipPixels = 0x0D04, PackAlignment = 0x0D05
}

/// <summary>State and limits read with <see cref="Gpu.GetIntegerv"/> / <see cref="Gpu.GetFloatv"/>.</summary>
public enum StateQuery : uint
{
    Viewport = 0x0BA2, ScissorBox = 0x0C10, CurrentProgram = 0x8B8D, DrawFramebufferBinding = 0x8CA6,
    ReadFramebufferBinding = 0x8CAA, VertexBufferBinding = 0x8894, IndexBufferBinding = 0x8895, VertexArrayBinding = 0x85B5,
    ActiveTexture = 0x84E0, TextureBinding2D = 0x8069, TextureBindingCubeMap = 0x8514, TextureBinding3D = 0x806A,
    TextureBinding2DArray = 0x8C1D, TextureBindingBuffer = 0x8C2C, PixelPackBufferBinding = 0x88ED,
    PixelUnpackBufferBinding = 0x88EF, UniformBufferBinding = 0x8A28, StorageBufferBinding = 0x90D3,
    DrawIndirectBufferBinding = 0x8F43, SamplerBinding = 0x8919, RenderbufferBinding = 0x8CA7,
    DepthWriteMask = 0x0B72, DepthFunc = 0x0B74, DepthRange = 0x0B70, FrontFace = 0x0B46, PolygonMode = 0x0B40,
    CullFaceMode = 0x0B45, ColorWriteMask = 0x0C23, ColorClearValue = 0x0C22, BlendSrcRgb = 0x80C9, BlendDstRgb = 0x80C8,
    BlendSrcAlpha = 0x80CB, BlendDstAlpha = 0x80CA, BlendEquationRgb = 0x8009, BlendEquationAlpha = 0x883D,
    PolygonOffsetFactor = 0x8038, PolygonOffsetUnits = 0x2A00,
    PackAlignment = 0x0D05, UnpackAlignment = 0x0CF5, PackRowLength = 0x0D02, PackSkipRows = 0x0D03, PackSkipPixels = 0x0D04,
    MajorVersion = 0x821B, MinorVersion = 0x821C, NumExtensions = 0x821D, MaxDrawBuffers = 0x8824,
    MaxColorAttachments = 0x8CDF, MaxVertexAttribs = 0x8869, MaxCombinedTextureImageUnits = 0x8B4D,
    MaxTextureImageUnits = 0x8872, MaxTextureSize = 0x0D33, MaxSamples = 0x8D57, MaxUniformBlockSize = 0x8A30,
    UniformBufferOffsetAlignment = 0x8A34, StorageBufferOffsetAlignment = 0x90DF, MaxComputeWorkGroupCount = 0x91BE,
    MaxTextureMaxAnisotropy = 0x84FF, MaxTextureBufferSize = 0x8C2B
}

public enum StringName : uint { Vendor = 0x1F00, Renderer = 0x1F01, Version = 0x1F02, ShadingLanguageVersion = 0x8B8C }

public enum QueryTarget : uint
{
    SamplesPassed = 0x8914, AnySamplesPassed = 0x8C2F, AnySamplesPassedConservative = 0x8D6A,
    PrimitivesGenerated = 0x8C87, TimeElapsed = 0x88BF, Timestamp = 0x8E28
}

public enum QueryResult : uint { Result = 0x8866, ResultAvailable = 0x8867, ResultNoWait = 0x9194 }

[Flags]
public enum MemoryBarrierMask : uint
{
    VertexAttribArray = 0x1, ElementArray = 0x2, Uniform = 0x4, TextureFetch = 0x8, ShaderImageAccess = 0x20,
    Command = 0x40, PixelBuffer = 0x80, TextureUpdate = 0x100, BufferUpdate = 0x200, Framebuffer = 0x400,
    TransformFeedback = 0x800, AtomicCounter = 0x1000, ShaderStorage = 0x2000, ClientMappedBuffer = 0x4000,
    QueryBuffer = 0x8000, All = 0xFFFFFFFF
}

public enum ImageAccess : uint { ReadOnly = 0x88B8, WriteOnly = 0x88B9, ReadWrite = 0x88BA }

public enum SyncResult : uint { AlreadySignaled = 0x911A, TimeoutExpired = 0x911B, ConditionSatisfied = 0x911C, WaitFailed = 0x911D }

/// <summary>Program queries (<see cref="Gpu.GetProgram"/>).</summary>
public enum ProgramParameter : uint
{
    LinkStatus = 0x8B82, ValidateStatus = 0x8B83, InfoLogLength = 0x8B84, ActiveUniforms = 0x8B86,
    ActiveUniformMaxLength = 0x8B87, ActiveAttributes = 0x8B89
}

/// <summary>Optional abilities a backend or device may lack (<see cref="Gpu.Supports"/>).</summary>
public enum GpuFeature
{
    /// <summary>Many indexed indirect draws in one call.</summary>
    MultiDrawIndirect,
    /// <summary>Instanced draws starting at an instance other than 0 (per-instance attributes offset by it).</summary>
    BaseInstance,
    /// <summary>Compute shaders, storage buffers and images.</summary>
    Compute,
    /// <summary>Timestamp queries.</summary>
    TimerQueries,
    /// <summary>Wireframe polygon mode.</summary>
    PolygonModeLine,
    /// <summary>Reading back buffer contents (<see cref="Gpu.GetBufferSubData"/>).</summary>
    BufferReadback,
    /// <summary>BC1-BC3 (S3TC/DXT) compressed textures stored compressed.</summary>
    S3tcTextures,
    /// <summary>Texture buffers (<c>samplerBuffer</c>).</summary>
    TextureBuffers,
    /// <summary>Occlusion queries.</summary>
    OcclusionQueries
}
