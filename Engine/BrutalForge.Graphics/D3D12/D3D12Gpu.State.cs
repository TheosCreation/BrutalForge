using System.Runtime.Versioning;
using Brutal.Numerics;
using BrutalForge.Graphics.Vulkan;

namespace BrutalForge.Graphics.D3D12;

[SupportedOSPlatform("windows")]
internal sealed unsafe partial class D3D12Gpu
{
    internal readonly ObjectTable<D3D12Buffer> Buffers = new();
    internal readonly ObjectTable<D3D12Texture> Textures = new();
    internal readonly ObjectTable<FramebufferObject> Framebuffers = new();
    internal readonly ObjectTable<D3D12Texture> Renderbuffers = new();
    internal readonly ObjectTable<VertexArrayObject> VertexArrays = new();
    internal readonly ObjectTable<ShaderObject> Shaders = new();
    internal readonly ObjectTable<D3D12Program> Programs = new();
    internal readonly ObjectTable<D3D12Query> Queries = new();

    internal RenderState State;
    internal (int X, int Y, int Width, int Height) ViewportRect, ScissorRect;
    internal float4 ClearColorValue;
    internal float ClearDepthValue = 1;
    private int activeUnit;
    internal const int TextureUnits = 48, IndexedBindings = 32, ImageUnits = 8;
    /// <summary>The window framebuffer 0 draws into.</summary>
    internal D3D12Swapchain? CurrentWindow;
    /// <summary>Per texture unit: the texture bound to each target.</summary>
    internal readonly uint[,] UnitTextures = new uint[TextureUnits, 5];
    internal readonly (uint Buffer, long Offset, long Size)[] UniformBindings = new (uint, long, long)[IndexedBindings];
    internal readonly (uint Buffer, long Offset, long Size)[] StorageBindings = new (uint, long, long)[IndexedBindings];
    internal readonly (uint Texture, int Level, bool Layered, int Layer, GpuFormat Format)[] ImageBindings = new (uint, int, bool, int, GpuFormat)[ImageUnits];
    private readonly Dictionary<BufferTarget, uint> boundBuffers = [];
    internal uint CurrentProgramId, CurrentVertexArray, DrawFramebuffer, ReadFramebuffer, CurrentRenderbuffer;
    internal Attachment ReadAttachment = Attachment.Color0;
    internal int PackAlignment = 4, UnpackAlignment = 4, PackRowLength, UnpackRowLength, PackSkipRows, PackSkipPixels, UnpackSkipRows, UnpackSkipPixels;

    internal uint BoundBuffer(BufferTarget target)
    {
        if (target == BufferTarget.Index)
            return VertexArrays[CurrentVertexArray]?.IndexBuffer ?? 0;
        return boundBuffers.GetValueOrDefault(target);
    }

    private void InitializeObjects()
    {
        State = new RenderState
        {
            SrcColor = BlendFactor.One, DstColor = BlendFactor.Zero, SrcAlpha = BlendFactor.One, DstAlpha = BlendFactor.Zero,
            ColorOp = BlendOp.Add, AlphaOp = BlendOp.Add, DepthWrite = true, DepthFunc = CompareFunc.Less, ColorMask = 0xF,
            CullFaceMode = PolygonFace.Back, FrontFace = FrontFaceMode.CounterClockwise, PolygonMode = PolygonFill.Fill
        };
        // Vertex array 0: OpenGL ES draws without one; keep that working.
        VertexArrays.Add(new VertexArrayObject());
        InitializeDefaults();
    }

    private void ResetRecordingState()
    {
        ResetTransient();
        ResetDrawCaches();
    }

    // ---- State ----

    public override void Enable(Capability capability) => SetCapability(capability, true);
    public override void Disable(Capability capability) => SetCapability(capability, false);

    private void SetCapability(Capability capability, bool on)
    {
        switch (capability)
        {
            case Capability.Blend: State.Blend = on; break;
            case Capability.DepthTest: State.DepthTest = on; break;
            case Capability.CullFace: State.CullFace = on; break;
            case Capability.ScissorTest: State.ScissorTest = on; break;
            case Capability.PolygonOffsetFill: State.PolygonOffsetFill = on; break;
            case Capability.PrimitiveRestart or Capability.PrimitiveRestartFixedIndex: State.PrimitiveRestart = on; break;
            case Capability.RasterizerDiscard: State.RasterizerDiscard = on; break;
            case Capability.DepthClamp: State.DepthClamp = on; break;
        }
    }

    public override bool IsEnabled(Capability capability) => capability switch
    {
        Capability.Blend => State.Blend,
        Capability.DepthTest => State.DepthTest,
        Capability.CullFace => State.CullFace,
        Capability.ScissorTest => State.ScissorTest,
        Capability.PolygonOffsetFill => State.PolygonOffsetFill,
        Capability.PrimitiveRestart or Capability.PrimitiveRestartFixedIndex => State.PrimitiveRestart,
        Capability.RasterizerDiscard => State.RasterizerDiscard,
        Capability.DepthClamp => State.DepthClamp,
        Capability.TextureCubeMapSeamless => true,
        _ => false
    };

    public override void BlendFuncSeparate(BlendFactor source, BlendFactor destination, BlendFactor sourceAlpha, BlendFactor destinationAlpha)
        => (State.SrcColor, State.DstColor, State.SrcAlpha, State.DstAlpha) = (source, destination, sourceAlpha, destinationAlpha);
    public override void BlendEquationSeparate(BlendOp color, BlendOp alpha) => (State.ColorOp, State.AlphaOp) = (color, alpha);
    public override void DepthMask(bool write) => State.DepthWrite = write;
    public override void DepthFunc(CompareFunc func) => State.DepthFunc = func;
    public override void ColorMask(bool red, bool green, bool blue, bool alpha)
        => State.ColorMask = (byte)((red ? 1 : 0) | (green ? 2 : 0) | (blue ? 4 : 0) | (alpha ? 8 : 0));
    public override void CullFace(PolygonFace face) => State.CullFaceMode = face;
    public override void FrontFace(FrontFaceMode mode) => State.FrontFace = mode;
    // Direct3D has no point fill: points draw as lines.
    public override void PolygonMode(PolygonFace face, PolygonFill fill) => State.PolygonMode = fill == PolygonFill.Point ? PolygonFill.Line : fill;
    public override void PolygonOffset(float factor, float units) => (State.OffsetFactor, State.OffsetUnits) = (factor, units);
    public override void Viewport(int x, int y, int width, int height) => ViewportRect = (x, y, width, height);
    public override void Scissor(int x, int y, int width, int height) => ScissorRect = (x, y, width, height);
    public override void ClearColor(float4 color) => ClearColorValue = color;
    public override void ClearDepth(float depth) => ClearDepthValue = depth;

    public override void GetFloatv(StateQuery query, Span<float> values)
    {
        Span<int> ints = stackalloc int[Math.Max(4, values.Length)];
        switch (query)
        {
            case StateQuery.ColorClearValue:
                values[0] = ClearColorValue.X; values[1] = ClearColorValue.Y; values[2] = ClearColorValue.Z; values[3] = ClearColorValue.W;
                return;
            case StateQuery.DepthRange:
                values[0] = 0; values[1] = 1;
                return;
            case StateQuery.PolygonOffsetFactor: values[0] = State.OffsetFactor; return;
            case StateQuery.PolygonOffsetUnits: values[0] = State.OffsetUnits; return;
            case StateQuery.MaxTextureMaxAnisotropy: values[0] = 16; return;
        }
        GetIntegerv(query, ints);
        for (var i = 0; i < values.Length; i++)
            values[i] = ints[i];
    }

    public override void GetIntegerv(StateQuery query, Span<int> values)
    {
        switch (query)
        {
            case StateQuery.Viewport:
                values[0] = ViewportRect.X; values[1] = ViewportRect.Y; values[2] = ViewportRect.Width; values[3] = ViewportRect.Height;
                return;
            case StateQuery.ScissorBox:
                values[0] = ScissorRect.X; values[1] = ScissorRect.Y; values[2] = ScissorRect.Width; values[3] = ScissorRect.Height;
                return;
            case StateQuery.ColorWriteMask:
                for (var i = 0; i < 4; i++)
                    values[i] = (State.ColorMask >> i) & 1;
                return;
        }
        values[0] = query switch
        {
            StateQuery.CurrentProgram => (int)CurrentProgramId,
            StateQuery.DrawFramebufferBinding => (int)DrawFramebuffer,
            StateQuery.ReadFramebufferBinding => (int)ReadFramebuffer,
            StateQuery.RenderbufferBinding => (int)CurrentRenderbuffer,
            StateQuery.VertexBufferBinding => (int)BoundBuffer(BufferTarget.Vertex),
            StateQuery.IndexBufferBinding => (int)BoundBuffer(BufferTarget.Index),
            StateQuery.PixelPackBufferBinding => (int)BoundBuffer(BufferTarget.PixelPack),
            StateQuery.PixelUnpackBufferBinding => (int)BoundBuffer(BufferTarget.PixelUnpack),
            StateQuery.UniformBufferBinding => (int)BoundBuffer(BufferTarget.Uniform),
            StateQuery.StorageBufferBinding => (int)BoundBuffer(BufferTarget.Storage),
            StateQuery.DrawIndirectBufferBinding => (int)BoundBuffer(BufferTarget.DrawIndirect),
            StateQuery.VertexArrayBinding => (int)CurrentVertexArray,
            StateQuery.ActiveTexture => 0x84C0 + activeUnit,
            StateQuery.TextureBinding2D => (int)UnitTextures[activeUnit, 0],
            StateQuery.TextureBindingCubeMap => (int)UnitTextures[activeUnit, 1],
            StateQuery.TextureBinding2DArray => (int)UnitTextures[activeUnit, 2],
            StateQuery.TextureBinding3D => (int)UnitTextures[activeUnit, 3],
            StateQuery.TextureBindingBuffer => (int)UnitTextures[activeUnit, 4],
            StateQuery.SamplerBinding => 0,
            StateQuery.DepthWriteMask => State.DepthWrite ? 1 : 0,
            StateQuery.DepthFunc => (int)State.DepthFunc,
            StateQuery.FrontFace => (int)State.FrontFace,
            StateQuery.PolygonMode => (int)State.PolygonMode,
            StateQuery.CullFaceMode => (int)State.CullFaceMode,
            StateQuery.BlendSrcRgb => (int)State.SrcColor,
            StateQuery.BlendDstRgb => (int)State.DstColor,
            StateQuery.BlendSrcAlpha => (int)State.SrcAlpha,
            StateQuery.BlendDstAlpha => (int)State.DstAlpha,
            StateQuery.BlendEquationRgb => (int)State.ColorOp,
            StateQuery.BlendEquationAlpha => (int)State.AlphaOp,
            StateQuery.PackAlignment => PackAlignment,
            StateQuery.UnpackAlignment => UnpackAlignment,
            StateQuery.PackRowLength => PackRowLength,
            StateQuery.PackSkipRows => PackSkipRows,
            StateQuery.PackSkipPixels => PackSkipPixels,
            StateQuery.MajorVersion => 4,
            StateQuery.MinorVersion => 5,
            StateQuery.NumExtensions => 0,
            StateQuery.MaxDrawBuffers or StateQuery.MaxColorAttachments => 8,
            StateQuery.MaxVertexAttribs => 16,
            StateQuery.MaxCombinedTextureImageUnits => TextureUnits,
            StateQuery.MaxTextureImageUnits => TextureUnits,
            StateQuery.MaxTextureSize => 16384,
            StateQuery.MaxSamples => 1,
            StateQuery.MaxUniformBlockSize => 65536,
            StateQuery.UniformBufferOffsetAlignment => BufferAlignment,
            StateQuery.StorageBufferOffsetAlignment => BufferAlignment,
            StateQuery.MaxComputeWorkGroupCount => 65535,
            StateQuery.MaxTextureBufferSize => 1 << 27,
            _ => 0
        };
    }

    public override void ActiveTexture(int unit) => activeUnit = Math.Clamp(unit, 0, TextureUnits - 1);

    public override void BindTexture(TextureTarget target, uint texture)
    {
        UnitTextures[activeUnit, VulkanGpu.TargetSlot(target)] = texture;
        if (texture != 0 && Textures[texture] is { } created && created.Target == 0)
            created.Target = target is >= TextureTarget.CubeMapPositiveX and <= TextureTarget.CubeMapNegativeZ ? TextureTarget.CubeMap : target;
    }

    /// <summary>The texture bound to <paramref name="target"/> on the active unit.</summary>
    internal D3D12Texture? BoundTexture(TextureTarget target) => Textures[UnitTextures[activeUnit, VulkanGpu.TargetSlot(target)]];

    // Sampler objects are never created through the API; texture parameters always apply.
    public override void BindSampler(uint unit, GpuSampler sampler) { }

    public override void PixelStore(PixelStore parameter, int value)
    {
        switch (parameter)
        {
            case Graphics.PixelStore.PackAlignment: PackAlignment = Math.Max(1, value); break;
            case Graphics.PixelStore.UnpackAlignment: UnpackAlignment = Math.Max(1, value); break;
            case Graphics.PixelStore.PackRowLength: PackRowLength = value; break;
            case Graphics.PixelStore.UnpackRowLength: UnpackRowLength = value; break;
            case Graphics.PixelStore.PackSkipRows: PackSkipRows = value; break;
            case Graphics.PixelStore.PackSkipPixels: PackSkipPixels = value; break;
            case Graphics.PixelStore.UnpackSkipRows: UnpackSkipRows = value; break;
            case Graphics.PixelStore.UnpackSkipPixels: UnpackSkipPixels = value; break;
        }
    }

    private void DisposeObjects()
    {
        foreach (var texture in Textures.All.Concat(Renderbuffers.All))
            texture.Destroy(this);
        foreach (var program in Programs.All)
            program.Destroy(this);
        foreach (var buffer in Buffers.All)
            buffer.Destroy(this);
        DisposeDraw();
        DisposeQueries();
        DisposeDefaults();
    }
}
