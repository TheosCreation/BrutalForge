using System.Runtime.Versioning;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using BrutalForge.Graphics.Vulkan;
using Vortice;
using Vortice.Direct3D12;
using Vortice.Mathematics;
using Vortice.DXGI;

namespace BrutalForge.Graphics.D3D12;

[SupportedOSPlatform("windows")]
internal sealed unsafe partial class D3D12Gpu
{
    // ---- Pipelines ----

    [InlineArray(16)]
    private struct InputLayout
    {
        private ulong element;
    }

    [InlineArray(8)]
    private struct TargetFormats
    {
        private Format element;
    }

    /// <summary>Everything a graphics pipeline state object is made from.</summary>
    private struct PipelineKey : IEquatable<PipelineKey>
    {
        public D3D12Program Program;
        public int ProgramVersion;
        public PrimitiveTopologyType Topology;
        public IndexBufferStripCutValue StripCut;
        public RenderState State;
        public int ColorCount;
        public TargetFormats Colors;
        public Format Depth;
        public int InputCount;
        public InputLayout Inputs;

        public readonly bool Equals(PipelineKey other)
        {
            if (!ReferenceEquals(Program, other.Program) || ProgramVersion != other.ProgramVersion || Topology != other.Topology || StripCut != other.StripCut
                || ColorCount != other.ColorCount || Depth != other.Depth || InputCount != other.InputCount
                || !MemoryMarshal.AsBytes(new ReadOnlySpan<RenderState>(in State)).SequenceEqual(MemoryMarshal.AsBytes(new ReadOnlySpan<RenderState>(in other.State))))
                return false;
            for (var i = 0; i < ColorCount; i++)
                if (Colors[i] != other.Colors[i])
                    return false;
            for (var i = 0; i < InputCount; i++)
                if (Inputs[i] != other.Inputs[i])
                    return false;
            return true;
        }

        public override readonly bool Equals(object? obj) => obj is PipelineKey other && Equals(other);

        public override readonly int GetHashCode()
        {
            var hash = new HashCode();
            hash.Add(RuntimeHelpers.GetHashCode(Program));
            hash.Add(ProgramVersion);
            hash.Add(Topology);
            hash.Add(Depth);
            hash.AddBytes(MemoryMarshal.AsBytes(new ReadOnlySpan<RenderState>(in State)));
            for (var i = 0; i < ColorCount; i++)
                hash.Add(Colors[i]);
            for (var i = 0; i < InputCount; i++)
                hash.Add(Inputs[i]);
            return hash.ToHashCode();
        }
    }

    private readonly Dictionary<PipelineKey, ID3D12PipelineState> pipelines = [];
    private readonly Dictionary<D3D12Program, ID3D12PipelineState> computePipelines = [];

    internal void ForgetPipelines(D3D12Program program)
    {
        if (ReferenceEquals(lastPipelineKey.Program, program))
        {
            lastPipelineKey = default;
            lastPipeline = null;
        }
        foreach (var key in pipelines.Keys.Where(key => ReferenceEquals(key.Program, program)).ToArray())
        {
            DisposeLater(pipelines[key]);
            pipelines.Remove(key);
        }
        if (computePipelines.Remove(program, out var compute))
            DisposeLater(compute);
    }

    private static (PrimitiveTopologyType Type, Vortice.Direct3D.PrimitiveTopology Topology) Topologies(Topology topology) => topology switch
    {
        Topology.Points => (PrimitiveTopologyType.Point, Vortice.Direct3D.PrimitiveTopology.PointList),
        Topology.Lines => (PrimitiveTopologyType.Line, Vortice.Direct3D.PrimitiveTopology.LineList),
        Topology.LineStrip or Topology.LineLoop => (PrimitiveTopologyType.Line, Vortice.Direct3D.PrimitiveTopology.LineStrip),
        Topology.TriangleStrip => (PrimitiveTopologyType.Triangle, Vortice.Direct3D.PrimitiveTopology.TriangleStrip),
        _ => (PrimitiveTopologyType.Triangle, Vortice.Direct3D.PrimitiveTopology.TriangleList)
    };

    private static Format AttributeFormat(int count, PixelType type, AttributeScaling scaling)
    {
        count = Math.Clamp(count, 1, 4);
        // No three-component 8 and 16 bit formats: they read four (the fourth is the next attribute's, unused).
        var normalized = scaling == AttributeScaling.Normalized;
        var integer = scaling == AttributeScaling.Integer;
        return type switch
        {
            PixelType.UnsignedByte => count switch
            {
                1 => normalized ? Format.R8_UNorm : Format.R8_UInt,
                2 => normalized ? Format.R8G8_UNorm : Format.R8G8_UInt,
                _ => normalized ? Format.R8G8B8A8_UNorm : Format.R8G8B8A8_UInt
            },
            PixelType.Byte => count switch
            {
                1 => normalized ? Format.R8_SNorm : Format.R8_SInt,
                2 => normalized ? Format.R8G8_SNorm : Format.R8G8_SInt,
                _ => normalized ? Format.R8G8B8A8_SNorm : Format.R8G8B8A8_SInt
            },
            PixelType.UnsignedShort => count switch
            {
                1 => normalized ? Format.R16_UNorm : Format.R16_UInt,
                2 => normalized ? Format.R16G16_UNorm : Format.R16G16_UInt,
                _ => normalized ? Format.R16G16B16A16_UNorm : Format.R16G16B16A16_UInt
            },
            PixelType.Short => count switch
            {
                1 => normalized ? Format.R16_SNorm : Format.R16_SInt,
                2 => normalized ? Format.R16G16_SNorm : Format.R16G16_SInt,
                _ => normalized ? Format.R16G16B16A16_SNorm : Format.R16G16B16A16_SInt
            },
            PixelType.HalfFloat => count switch { 1 => Format.R16_Float, 2 => Format.R16G16_Float, _ => Format.R16G16B16A16_Float },
            PixelType.UnsignedInt => count switch { 1 => Format.R32_UInt, 2 => Format.R32G32_UInt, 3 => Format.R32G32B32_UInt, _ => Format.R32G32B32A32_UInt },
            PixelType.Int => count switch { 1 => Format.R32_SInt, 2 => Format.R32G32_SInt, 3 => Format.R32G32B32_SInt, _ => Format.R32G32B32A32_SInt },
            _ when integer => count switch { 1 => Format.R32_UInt, 2 => Format.R32G32_UInt, 3 => Format.R32G32B32_UInt, _ => Format.R32G32B32A32_UInt },
            _ => count switch { 1 => Format.R32_Float, 2 => Format.R32G32_Float, 3 => Format.R32G32B32_Float, _ => Format.R32G32B32A32_Float }
        };
    }

    private static Format ConstantFormat(UniformScalar scalar) => scalar switch
    {
        UniformScalar.Int => Format.R32G32B32A32_SInt,
        UniformScalar.UInt or UniformScalar.Bool => Format.R32G32B32A32_UInt,
        _ => Format.R32G32B32A32_Float
    };

    /// <summary>An input's layout: format (bits 0-7), slot (8-11), offset (12-23), per instance (24), step rate (25-56).</summary>
    private static ulong PackInput(Format format, int slot, int offset, bool instance, uint stepRate)
        => (ulong)(uint)format | (ulong)slot << 8 | (ulong)offset << 12 | (instance ? 1UL << 24 : 0) | (ulong)stepRate << 25;

    private static Vortice.Direct3D12.Blend Factor(BlendFactor factor, bool alpha) => factor switch
    {
        BlendFactor.Zero => Vortice.Direct3D12.Blend.Zero,
        BlendFactor.One => Vortice.Direct3D12.Blend.One,
        BlendFactor.SrcColor => alpha ? Vortice.Direct3D12.Blend.SourceAlpha : Vortice.Direct3D12.Blend.SourceColor,
        BlendFactor.OneMinusSrcColor => alpha ? Vortice.Direct3D12.Blend.InverseSourceAlpha : Vortice.Direct3D12.Blend.InverseSourceColor,
        BlendFactor.SrcAlpha => Vortice.Direct3D12.Blend.SourceAlpha,
        BlendFactor.OneMinusSrcAlpha => Vortice.Direct3D12.Blend.InverseSourceAlpha,
        BlendFactor.DstAlpha => Vortice.Direct3D12.Blend.DestinationAlpha,
        BlendFactor.OneMinusDstAlpha => Vortice.Direct3D12.Blend.InverseDestinationAlpha,
        BlendFactor.DstColor => alpha ? Vortice.Direct3D12.Blend.DestinationAlpha : Vortice.Direct3D12.Blend.DestinationColor,
        BlendFactor.OneMinusDstColor => alpha ? Vortice.Direct3D12.Blend.InverseDestinationAlpha : Vortice.Direct3D12.Blend.InverseDestinationColor,
        BlendFactor.SrcAlphaSaturate => Vortice.Direct3D12.Blend.SourceAlphaSaturate,
        BlendFactor.ConstantColor or BlendFactor.ConstantAlpha => Vortice.Direct3D12.Blend.BlendFactor,
        _ => Vortice.Direct3D12.Blend.InverseBlendFactor
    };

    private static BlendOperation Op(BlendOp op) => op switch
    {
        BlendOp.Subtract => BlendOperation.Subtract,
        BlendOp.ReverseSubtract => BlendOperation.RevSubtract,
        BlendOp.Min => BlendOperation.Min,
        BlendOp.Max => BlendOperation.Max,
        _ => BlendOperation.Add
    };

    private PipelineKey lastPipelineKey;
    private ID3D12PipelineState? lastPipeline;

    private ID3D12PipelineState GraphicsPipeline(D3D12Program program, PrimitiveTopologyType topology, D3D12Target target, bool stripCut, IndexType indexType)
    {
        var key = new PipelineKey { Program = program, ProgramVersion = program.Version, Topology = topology, State = State, ColorCount = target.ColorCount };
        // State that does not change the pipeline is normalised, so it does not make new ones.
        if (!key.State.Blend)
        {
            key.State.SrcColor = key.State.DstColor = key.State.SrcAlpha = key.State.DstAlpha = default;
            key.State.ColorOp = key.State.AlphaOp = default;
        }
        if (!key.State.CullFace)
            key.State.CullFaceMode = default;
        key.State.ScissorTest = false;
        if (!key.State.PolygonOffsetFill)
            key.State.OffsetFactor = key.State.OffsetUnits = 0;
        if (!key.State.DepthTest || target.Depth == null)
        {
            key.State.DepthTest = false;
            key.State.DepthFunc = CompareFunc.Always;
        }
        if (stripCut && key.State.PrimitiveRestart && topology != PrimitiveTopologyType.Point)
            key.StripCut = indexType == IndexType.UShort ? IndexBufferStripCutValue.Value0xFFFF : IndexBufferStripCutValue.Value0xFFFFFFFF;
        key.State.PrimitiveRestart = false;
        for (var i = 0; i < target.ColorCount; i++)
            key.Colors[i] = target.Colors[i]?.Info.Target ?? Format.Unknown;
        key.Depth = target.Depth?.Info.Target ?? Format.Unknown;
        var vertexArray = VertexArrays[CurrentVertexArray];
        key.InputCount = Math.Min(16, program.Inputs.Length);
        for (var i = 0; i < key.InputCount; i++)
        {
            var input = program.Inputs[i];
            if (input.Location < 16 && vertexArray?.Attributes[input.Location] is { Enabled: true } attribute && Buffers[attribute.Buffer] is { HasStorage: true })
                key.Inputs[i] = PackInput(AttributeFormat(attribute.Count, attribute.Type, attribute.Scaling), inputBinding[i], inputOffset[i], attribute.Divisor > 0, attribute.Divisor);
            else
                key.Inputs[i] = PackInput(ConstantFormat(input.Scalar), inputBinding[i], 0, false, 0);
        }
        // Consecutive draws mostly use the same pipeline: compare with the last one before hashing.
        if (lastPipeline != null && key.Equals(lastPipelineKey))
            return lastPipeline;
        if (!pipelines.TryGetValue(key, out var pipeline))
        {
            StatPipelines++;
            pipelines[key] = pipeline = CreateGraphicsPipeline(program, key);
        }
        lastPipelineKey = key;
        lastPipeline = pipeline;
        return pipeline;
    }

    private ID3D12PipelineState CreateGraphicsPipeline(D3D12Program program, PipelineKey key)
    {
        var state = key.State;
        var elements = new InputElementDescription[key.InputCount];
        for (var i = 0; i < key.InputCount; i++)
        {
            var packed = key.Inputs[i];
            var instance = (packed >> 24 & 1) != 0;
            elements[i] = new InputElementDescription("TEXCOORD", (uint)program.Inputs[i].Location, (Format)(packed & 0xFF), (uint)(packed >> 12 & 0xFFF),
                (uint)(packed >> 8 & 0xF), instance ? InputClassification.PerInstanceData : InputClassification.PerVertexData, instance ? (uint)(packed >> 25) : 0);
        }
        // Culling front and back draws nothing (Direct3D cannot cull both), nor does discarding: the pipeline writes nothing.
        var writesNothing = state.CullFace && state.CullFaceMode == PolygonFace.FrontAndBack || state.RasterizerDiscard;
        var blend = new BlendDescription();
        var target = new RenderTargetBlendDescription
        {
            BlendEnable = state.Blend,
            SourceBlend = Factor(state.SrcColor, false),
            DestinationBlend = Factor(state.DstColor, false),
            BlendOperation = Op(state.ColorOp),
            SourceBlendAlpha = Factor(state.SrcAlpha, true),
            DestinationBlendAlpha = Factor(state.DstAlpha, true),
            BlendOperationAlpha = Op(state.AlphaOp),
            RenderTargetWriteMask = writesNothing ? ColorWriteEnable.None : (ColorWriteEnable)state.ColorMask
        };
        for (var i = 0; i < 8; i++)
            blend.RenderTarget[i] = target;
        var description = new GraphicsPipelineStateDescription
        {
            RootSignature = program.RootSignature,
            InputLayout = new InputLayoutDescription(elements),
            BlendState = blend,
            SampleMask = uint.MaxValue,
            // Rows keep OpenGL's order (vertex shaders negate Y), which mirrors the winding: front faces swap.
            RasterizerState = new RasterizerDescription
            {
                FillMode = state.PolygonMode == PolygonFill.Line ? FillMode.Wireframe : FillMode.Solid,
                CullMode = !state.CullFace || writesNothing ? CullMode.None : state.CullFaceMode == PolygonFace.Front ? CullMode.Front : CullMode.Back,
                FrontCounterClockwise = state.FrontFace == FrontFaceMode.Clockwise,
                // OpenGL's units scale the minimum resolvable depth difference, as Direct3D's depth bias does.
                DepthBias = (int)MathF.Round(state.OffsetUnits),
                SlopeScaledDepthBias = state.OffsetFactor,
                DepthClipEnable = !state.DepthClamp
            },
            DepthStencilState = new DepthStencilDescription(state.DepthTest, state.DepthTest && state.DepthWrite && !writesNothing ? DepthWriteMask.All : DepthWriteMask.Zero,
                (ComparisonFunction)((int)state.DepthFunc - 0x200 + 1)),
            PrimitiveTopologyType = key.Topology,
            IndexBufferStripCutValue = key.StripCut,
            RenderTargetFormats = Enumerable.Range(0, key.ColorCount).Select(i => key.Colors[i]).ToArray(),
            DepthStencilFormat = key.Depth,
            SampleDescription = new SampleDescription(1, 0)
        };
        for (var i = 0; i < program.Stages.Length; i++)
            switch (program.Stages[i])
            {
                case ShaderType.Vertex: description.VertexShader = program.Bytecode[i]; break;
                case ShaderType.Fragment: description.PixelShader = program.Bytecode[i]; break;
                case ShaderType.Geometry: description.GeometryShader = program.Bytecode[i]; break;
                case ShaderType.TessControl: description.HullShader = program.Bytecode[i]; break;
                case ShaderType.TessEvaluation: description.DomainShader = program.Bytecode[i]; break;
            }
        return Device.CreateGraphicsPipelineState(description);
    }

    private ID3D12PipelineState ComputePipeline(D3D12Program program)
    {
        if (computePipelines.TryGetValue(program, out var pipeline))
            return pipeline;
        StatPipelines++;
        var description = new ComputePipelineStateDescription { RootSignature = program.RootSignature, ComputeShader = program.Bytecode[0] };
        return computePipelines[program] = Device.CreateComputePipelineState(description);
    }

    // ---- Command list state ----

    private ID3D12RootSignature? boundGraphicsSignature, boundComputeSignature;
    private ID3D12PipelineState? boundPipeline;
    private Vortice.Direct3D.PrimitiveTopology boundTopology;
    private (int X, int Y, int Width, int Height) boundViewport = (-1, -1, -1, -1), boundScissor = (-1, -1, -1, -1);
    private ulong boundIndexAddress;
    private Format boundIndexFormat;
    private int boundVertexCount = -1;
    private readonly VertexBufferView[] boundVertexBuffers = new VertexBufferView[16];
    /// <summary>What each root parameter of the bound graphics and compute signatures holds (constant buffer address, table
    /// handle or packed constants), so unchanged arguments are not set again; <see cref="Unset"/> before the first.</summary>
    private readonly ulong[] graphicsRoot = new ulong[64], computeRoot = new ulong[64];
    private const ulong Unset = ulong.MaxValue;

    /// <summary>Binds a graphics root signature; a new one forgets every root argument.</summary>
    internal void BindGraphicsSignature(ID3D12RootSignature signature)
    {
        if (ReferenceEquals(boundGraphicsSignature, signature))
            return;
        Commands.SetGraphicsRootSignature(signature);
        boundGraphicsSignature = signature;
        Array.Fill(graphicsRoot, Unset);
    }

    private void BindComputeSignature(ID3D12RootSignature signature)
    {
        if (ReferenceEquals(boundComputeSignature, signature))
            return;
        Commands.SetComputeRootSignature(signature);
        boundComputeSignature = signature;
        Array.Fill(computeRoot, Unset);
    }

    private void ResetDrawCaches()
    {
        boundGraphicsSignature = boundComputeSignature = null;
        boundPipeline = null;
        boundTopology = Vortice.Direct3D.PrimitiveTopology.Undefined;
        boundViewport = boundScissor = (-1, -1, -1, -1);
        boundIndexAddress = 0;
        boundVertexCount = -1;
        activeTarget = null;
    }

    // ---- Descriptor tables ----

    private ulong[] tableKey = new ulong[64];
    private ulong[] samplerKey = new ulong[32];
    private D3D12Program? programForResources;

    /// <summary>
    /// Puts the program's resources in the states they are used in and finds (or writes) descriptor tables holding them:
    /// tables are cached per program by what they hold, until the ring comes round to them. Returns the tables' ring
    /// positions (-1: none).
    /// </summary>
    private (long Views, long Samplers) BindTables(D3D12Program program, bool compute)
    {
        programForResources = program;
        var bindings = program.Bindings;
        var keyLength = 0;
        var samplerLength = 0;
        foreach (var binding in bindings)
        {
            keyLength += binding.Count * 2;
            if (binding.Kind == SpirvResourceKind.Sampler)
                samplerLength += binding.Count;
        }
        if (tableKey.Length < keyLength)
            tableKey = new ulong[keyLength * 2];
        if (samplerKey.Length < samplerLength)
            samplerKey = new ulong[samplerLength * 2];
        var key = tableKey.AsSpan(0, keyLength);
        var samplersKey = samplerKey.AsSpan(0, samplerLength);
        int at = 0, samplerAt = 0;
        for (var b = 0; b < bindings.Length; b++)
        {
            var binding = bindings[b];
            if (program.TableOffset[b] < 0)
                continue;
            for (var element = 0; element < binding.Count; element++)
            {
                switch (binding.Kind)
                {
                    case SpirvResourceKind.Sampler:
                    {
                        var texture = SamplerTexture(binding, element);
                        if (texture != null)
                            Require(texture, ResourceStates.AllShaderResource);
                        key[at++] = (ulong)(texture?.ResourceId ?? 0);
                        key[at++] = 0;
                        samplersKey[samplerAt++] = (ulong)(texture != null ? SamplerId(texture, binding.Depth) : DefaultSamplerId(binding.Depth));
                        break;
                    }
                    case SpirvResourceKind.TexelBuffer:
                    {
                        var (texture, buffer) = TexelBuffer(binding, element);
                        if (buffer != null)
                            Require(buffer, ResourceStates.GenericRead);
                        key[at++] = (ulong)(buffer?.ResourceId ?? 0);
                        key[at++] = buffer == null ? 0 : (ulong)texture!.BufferFormat << 40 | (ulong)buffer.Size;
                        break;
                    }
                    case SpirvResourceKind.StorageBuffer or SpirvResourceKind.UniformBuffer:
                    {
                        var (buffer, offset, size) = BufferBinding(binding, element);
                        if (buffer != null)
                        {
                            if (binding.Kind == SpirvResourceKind.UniformBuffer)
                                Require(buffer, ResourceStates.GenericRead);
                            else
                            {
                                Require(buffer, ResourceStates.UnorderedAccess);
                                if (binding.Writable)
                                    MarkWritten(buffer);
                            }
                        }
                        key[at++] = (ulong)(buffer?.ResourceId ?? 0);
                        key[at++] = (ulong)offset << 32 ^ (ulong)size;
                        break;
                    }
                    case SpirvResourceKind.StorageImage:
                    {
                        var (texture, level, layer, layered) = StorageImage(binding, element);
                        if (texture != null)
                        {
                            Require(texture, ResourceStates.UnorderedAccess, level, layered ? -1 : layer);
                            texture.DefinedLevels = Math.Max(texture.DefinedLevels, level + 1);
                        }
                        key[at++] = (ulong)(texture?.ResourceId ?? 0);
                        key[at++] = (uint)level | (ulong)(uint)layer << 16 | (layered ? 1UL << 40 : 0);
                        break;
                    }
                    default:
                        key[at++] = 0;
                        key[at++] = 0;
                        break;
                }
            }
        }
        var views = -1L;
        if (program.ViewTableSize > 0)
        {
            if (program.LastViews >= 0 && viewRing.Intact(program.LastViews) && key[..at].SequenceEqual(program.LastViewKey))
                views = program.LastViews;
            else
            {
                program.ViewTables ??= new(VulkanGpu.DescriptorKeyComparer.Instance);
                var lookup = program.ViewTables.GetAlternateLookup<ReadOnlySpan<ulong>>();
                if (!lookup.TryGetValue(key[..at], out views) || !viewRing.Intact(views))
                {
                    StatTables++;
                    views = AllocateDescriptors(viewRing, program.ViewTableSize);
                    WriteViewTable(program, views);
                    lookup[key[..at]] = views;
                }
                Remember(ref program.LastViewKey, key[..at]);
                program.LastViews = views;
            }
        }
        var samplers = -1L;
        if (program.SamplerTableSize > 0)
        {
            if (program.LastSamplers >= 0 && samplerRing.Intact(program.LastSamplers) && samplersKey[..samplerAt].SequenceEqual(program.LastSamplerKey))
                samplers = program.LastSamplers;
            else
            {
                program.SamplerTables ??= new(VulkanGpu.DescriptorKeyComparer.Instance);
                var lookup = program.SamplerTables.GetAlternateLookup<ReadOnlySpan<ulong>>();
                if (!lookup.TryGetValue(samplersKey[..samplerAt], out samplers) || !samplerRing.Intact(samplers))
                {
                    samplers = AllocateDescriptors(samplerRing, program.SamplerTableSize);
                    WriteSamplerTable(program, samplers);
                    lookup[samplersKey[..samplerAt]] = samplers;
                }
                Remember(ref program.LastSamplerKey, samplersKey[..samplerAt]);
                program.LastSamplers = samplers;
            }
        }
        return (views, samplers);
    }

    private static void Remember(ref ulong[] remembered, ReadOnlySpan<ulong> key)
    {
        if (remembered.Length != key.Length)
            remembered = new ulong[key.Length];
        key.CopyTo(remembered);
    }

    private void WriteViewTable(D3D12Program program, long position)
    {
        var bindings = program.Bindings;
        for (var b = 0; b < bindings.Length; b++)
        {
            var binding = bindings[b];
            if (program.TableOffset[b] < 0)
                continue;
            for (var element = 0; element < binding.Count; element++)
            {
                var at = viewRing.Cpu(position + program.TableOffset[b] + element);
                switch (binding.Kind)
                {
                    case SpirvResourceKind.Sampler:
                        WriteSampleView(SamplerTexture(binding, element) ?? (binding.Depth ? dummyDepth : null), binding.Dim, binding.Arrayed, NullFormat(binding.SampledType), at);
                        break;
                    case SpirvResourceKind.TexelBuffer:
                    {
                        var (texture, buffer) = TexelBuffer(binding, element);
                        var format = buffer != null ? Info(texture!.BufferFormat).View : NullFormat(binding.SampledType, true);
                        var texel = buffer != null ? TextureConversion.TexelSize(Info(texture!.BufferFormat).Conversion) : 16;
                        var description = new ShaderResourceViewDescription
                        {
                            Format = format, ViewDimension = ShaderResourceViewDimension.Buffer, Shader4ComponentMapping = IdentityMapping
                        };
                        description.Buffer.NumElements = (uint)Math.Max(1, (buffer?.Size ?? 16) / texel);
                        Device.CreateShaderResourceView(buffer?.Resource, description, at);
                        break;
                    }
                    case SpirvResourceKind.StorageBuffer:
                    {
                        var (buffer, offset, size) = BufferBinding(binding, element);
                        var description = new UnorderedAccessViewDescription { Format = Format.R32_Typeless, ViewDimension = UnorderedAccessViewDimension.Buffer };
                        description.Buffer.FirstElement = (ulong)offset / 4;
                        description.Buffer.NumElements = (uint)Math.Max(1, size / 4);
                        description.Buffer.Flags = BufferUnorderedAccessViewFlags.Raw;
                        Device.CreateUnorderedAccessView(buffer?.Resource, null, description, at);
                        break;
                    }
                    case SpirvResourceKind.UniformBuffer:
                    {
                        var (buffer, offset, size) = BufferBinding(binding, element);
                        var address = buffer != null ? buffer.GpuAddress + (ulong)offset : zeroConstants.GpuAddress;
                        var description = new ConstantBufferViewDescription(address, (uint)((Math.Min(size, 65536) + 255) & ~255));
                        Device.CreateConstantBufferView(description, at);
                        break;
                    }
                    case SpirvResourceKind.StorageImage:
                    {
                        var (texture, level, layer, layered) = StorageImage(binding, element);
                        WriteStorageView(texture, level, layer, layered, binding.Dim, binding.Arrayed, NullFormat(binding.SampledType), at);
                        break;
                    }
                    default:
                    {
                        var description = new UnorderedAccessViewDescription { Format = NullFormat(binding.SampledType, true), ViewDimension = UnorderedAccessViewDimension.Buffer };
                        description.Buffer.NumElements = 1;
                        Device.CreateUnorderedAccessView(null, null, description, at);
                        break;
                    }
                }
            }
        }
    }

    private void WriteSamplerTable(D3D12Program program, long position)
    {
        var bindings = program.Bindings;
        for (var b = 0; b < bindings.Length; b++)
        {
            var binding = bindings[b];
            if (program.SamplerOffset[b] < 0)
                continue;
            for (var element = 0; element < binding.Count; element++)
            {
                var texture = SamplerTexture(binding, element);
                WriteSampler(texture != null ? Sampler(texture, binding.Depth) : DefaultSampler(binding.Depth), samplerRing.Cpu(position + program.SamplerOffset[b] + element));
            }
        }
    }

    private readonly int[] defaultSamplerIds = new int[2];

    private int DefaultSamplerId(bool compare)
    {
        ref var id = ref defaultSamplerIds[compare ? 1 : 0];
        if (id == 0)
            id = SamplerId(DefaultSampler(compare));
        return id;
    }

    private static SamplerKey DefaultSampler(bool compare) => new(compare ? (Filter)0x80 : Filter.MinMagMipPoint, TextureAddressMode.Clamp, TextureAddressMode.Clamp,
        TextureAddressMode.Clamp, compare ? ComparisonFunction.LessEqual : ComparisonFunction.Never, 0, 0, 0, 1);

    private static Format NullFormat(UniformScalar scalar, bool buffer = false) => scalar switch
    {
        UniformScalar.UInt => Format.R32_UInt,
        UniformScalar.Int => Format.R32_SInt,
        _ => buffer ? Format.R32G32B32A32_Float : Format.R8G8B8A8_UNorm
    };

    /// <summary>The texture a sampler element reads (by the texture unit its uniform names), or null for none.</summary>
    private D3D12Texture? SamplerTexture(ProgramObject.Binding binding, int element)
    {
        var units = programForResources!.SamplerUnits;
        var index = binding.FirstUnit + element;
        var unit = Math.Clamp(index < units.Length ? units[index] : 0, 0, TextureUnits - 1);
        var slot = binding.Dim switch
        {
            SpirvDim.Cube => 1,
            SpirvDim.Dim3D => 3,
            _ => binding.Arrayed ? 2 : 0
        };
        // A shadow sampler needs a depth texture; other samplers read any texture (depth ones as their depth).
        if (Textures[UnitTextures[unit, slot]] is { HasImage: true } texture && (!binding.Depth || texture.IsDepth))
        {
            texture.LastUse = RecordingSerial;
            return texture;
        }
        return null;
    }

    private (D3D12Texture? Texture, D3D12Buffer? Buffer) TexelBuffer(ProgramObject.Binding binding, int element)
    {
        var unit = Math.Clamp(programForResources!.SamplerUnits[binding.FirstUnit + element], 0, TextureUnits - 1);
        if (Textures[UnitTextures[unit, 4]] is { } texture && Buffers[texture.Buffer] is { HasStorage: true } buffer)
        {
            buffer.LastUse = RecordingSerial;
            return (texture, buffer);
        }
        return (null, null);
    }

    private (D3D12Buffer? Buffer, long Offset, long Size) BufferBinding(ProgramObject.Binding binding, int element)
    {
        var table = binding.Kind == SpirvResourceKind.UniformBuffer ? UniformBindings : StorageBindings;
        var index = binding.GlBinding + element;
        var (id, offset, size) = index < table.Length ? table[index] : default;
        if (Buffers[id] is not { HasStorage: true, Cached: false } buffer || offset >= buffer.Size)
            return (null, 0, 256);
        buffer.LastUse = RecordingSerial;
        var range = size < 0 ? buffer.Size - offset : Math.Min(size, buffer.Size - offset);
        return (buffer, offset, Math.Max(4, range));
    }

    private (D3D12Texture? Texture, int Level, int Layer, bool Layered) StorageImage(ProgramObject.Binding binding, int element)
    {
        var unit = binding.GlBinding + element;
        if (unit < ImageUnits && ImageBindings[unit] is { Texture: not 0 } image && Textures[image.Texture] is { HasImage: true, HasStorageUsage: true } texture)
        {
            texture.LastUse = RecordingSerial;
            return (texture, image.Level, image.Layer, image.Layered);
        }
        return (null, 0, 0, false);
    }

    /// <summary>Uploads the program's changed loose uniforms; returns each constant buffer binding's address.</summary>
    private void ConstantAddresses(D3D12Program program, Span<ulong> addresses)
    {
        var bindings = program.Bindings;
        for (var b = 0; b < bindings.Length; b++)
        {
            if (program.RootIndex[b] < 0)
                continue;
            var binding = bindings[b];
            if (binding.Kind == SpirvResourceKind.DefaultUniforms)
            {
                var block = program.Blocks[binding.Block];
                if (block.Dirty || block.UploadedSerial != RecordingSerial || block.D3D12Address == 0)
                {
                    var upload = Transient(block.Data.Length);
                    // Only what the stage reads: the rest of the copy is never read.
                    foreach (var (offset, length) in block.Ranges)
                    {
                        block.Data.AsSpan(offset, length).CopyTo(new Span<byte>(upload.Mapped + offset, length));
                        StatConstantBytes += length;
                    }
                    block.D3D12Address = upload.GpuAddress;
                    block.UploadedSerial = RecordingSerial;
                    block.Dirty = false;
                }
                addresses[b] = block.D3D12Address;
            }
            else
            {
                var (buffer, offset, _) = BufferBinding(binding, 0);
                if (buffer != null)
                    Require(buffer, ResourceStates.GenericRead);
                addresses[b] = buffer != null ? buffer.GpuAddress + (ulong)offset : zeroConstants.GpuAddress;
            }
        }
    }

    // ---- Draws ----

    /// <summary>The draw's vertex bindings: each program input's slot and offset inside it, and each slot's view.</summary>
    private readonly int[] inputBinding = new int[16], inputOffset = new int[16];
    private readonly VertexBufferView[] planViews = new VertexBufferView[16];
    private int planBindings;

    /// <summary>Groups the program's inputs into vertex buffer slots: attributes interleaved in one buffer (same buffer,
    /// stride and rate) share a slot, with their offsets in the input layout.</summary>
    private void PlanVertexInputs(D3D12Program program)
    {
        var count = Math.Min(16, program.Inputs.Length);
        var vertexArray = VertexArrays[CurrentVertexArray];
        Span<uint> bufferIds = stackalloc uint[16];
        Span<int> strides = stackalloc int[16];
        Span<uint> divisors = stackalloc uint[16];
        Span<long> bases = stackalloc long[16];
        var bindings = 0;
        var constant = -1;
        for (var i = 0; i < count; i++)
        {
            var location = program.Inputs[i].Location;
            if (location < 16 && vertexArray?.Attributes[location] is { Enabled: true } attribute && Buffers[attribute.Buffer] is { HasStorage: true } buffer)
            {
                buffer.LastUse = RecordingSerial;
                Require(buffer, ResourceStates.GenericRead);
                var binding = -1;
                for (var j = 0; j < bindings && binding < 0; j++)
                    if (bufferIds[j] == attribute.Buffer && strides[j] == attribute.Stride && divisors[j] == attribute.Divisor
                        && attribute.Offset >= bases[j] && attribute.Offset - bases[j] <= 2047)
                        binding = j;
                if (binding < 0)
                {
                    binding = bindings++;
                    (bufferIds[binding], strides[binding], divisors[binding], bases[binding]) = (attribute.Buffer, attribute.Stride, attribute.Divisor, attribute.Offset);
                    planViews[binding] = new VertexBufferView(buffer.GpuAddress + (ulong)attribute.Offset,
                        (uint)Math.Max(0, Math.Min(buffer.Capacity - attribute.Offset, uint.MaxValue)), (uint)attribute.Stride);
                }
                inputBinding[i] = binding;
                inputOffset[i] = (int)(attribute.Offset - bases[binding]);
            }
            else
            {
                if (constant < 0)
                {
                    constant = bindings++;
                    (bufferIds[constant], strides[constant]) = (uint.MaxValue, -1);
                    planViews[constant] = new VertexBufferView(constantAttribute.GpuAddress, 16, 0);
                }
                inputBinding[i] = constant;
                inputOffset[i] = 0;
            }
        }
        planBindings = bindings;
    }

    /// <summary>Sets everything a draw needs; null when the current program cannot draw.</summary>
    private D3D12Program? PrepareDraw(Topology topology, bool indexed = false, IndexType indexType = IndexType.UInt, int baseVertex = 0, int firstInstance = 0)
    {
        if (Programs[CurrentProgramId] is not { Linked: true, IsCompute: false } program)
            return null;
        // Tables first: writing them may send the recording (a full ring), which starts a new command list.
        var (views, samplers) = BindTables(program, false);
        Span<ulong> constants = stackalloc ulong[program.Bindings.Length];
        ConstantAddresses(program, constants);
        PlanVertexInputs(program);
        var target = BindTarget();
        var (topologyType, primitiveTopology) = Topologies(topology);
        var pipeline = GraphicsPipeline(program, topologyType, target, indexed, indexType);
        FlushBarriers();
        var commands = Commands;
        BindGraphicsSignature(program.RootSignature!);
        if (!ReferenceEquals(boundPipeline, pipeline))
        {
            commands.SetPipelineState(pipeline);
            boundPipeline = pipeline;
        }
        if (boundTopology != primitiveTopology)
        {
            commands.IASetPrimitiveTopology(primitiveTopology);
            boundTopology = primitiveTopology;
        }
        var root = graphicsRoot;
        for (var b = 0; b < program.Bindings.Length; b++)
        {
            var index = program.RootIndex[b];
            if (index >= 0 && root[index] != constants[b])
            {
                commands.SetGraphicsRootConstantBufferView((uint)index, constants[b]);
                root[index] = constants[b];
            }
        }
        if (views >= 0 && viewRing.Gpu(views) is var viewTable && root[program.ViewTableIndex] != viewTable.Ptr)
        {
            commands.SetGraphicsRootDescriptorTable((uint)program.ViewTableIndex, viewTable);
            root[program.ViewTableIndex] = viewTable.Ptr;
        }
        if (samplers >= 0 && samplerRing.Gpu(samplers) is var samplerTable && root[program.SamplerTableIndex] != samplerTable.Ptr)
        {
            commands.SetGraphicsRootDescriptorTable((uint)program.SamplerTableIndex, samplerTable);
            root[program.SamplerTableIndex] = samplerTable.Ptr;
        }
        if (program.VertexInfoIndex >= 0 && root[program.VertexInfoIndex] != ((ulong)(uint)baseVertex | (ulong)(uint)firstInstance << 32))
        {
            var info = stackalloc int[2] { baseVertex, firstInstance };
            commands.SetGraphicsRoot32BitConstants((uint)program.VertexInfoIndex, 2, info, 0);
            root[program.VertexInfoIndex] = (ulong)(uint)baseVertex | (ulong)(uint)firstInstance << 32;
        }
        var viewport = ViewportRect;
        if (viewport != boundViewport)
        {
            commands.RSSetViewport(viewport.X, viewport.Y, Math.Max(1, viewport.Width), Math.Max(1, viewport.Height), 0, 1);
            boundViewport = viewport;
        }
        (int X, int Y, int Width, int Height) scissor = State.ScissorTest ? ClampRect(ScissorRect, target) : (0, 0, target.Width, target.Height);
        if (scissor != boundScissor)
        {
            commands.RSSetScissorRect(new Vortice.RawRect(scissor.X, scissor.Y, scissor.X + Math.Max(0, scissor.Width), scissor.Y + Math.Max(0, scissor.Height)));
            boundScissor = scissor;
        }
        BindVertexBuffers();
        if (program.FragmentWritesStorage)
            storageWritten = true;
        StatDraws++;
        return program;
    }

    private void BindVertexBuffers()
    {
        var count = planBindings;
        if (count == 0)
            return;
        if (count <= boundVertexCount)
        {
            var same = true;
            for (var i = 0; i < count && same; i++)
                same = planViews[i].BufferLocation == boundVertexBuffers[i].BufferLocation && planViews[i].StrideInBytes == boundVertexBuffers[i].StrideInBytes
                    && planViews[i].SizeInBytes == boundVertexBuffers[i].SizeInBytes;
            if (same)
                return;
        }
        Array.Copy(planViews, boundVertexBuffers, count);
        boundVertexCount = Math.Max(boundVertexCount, count);
        fixed (VertexBufferView* views = planViews)
            Commands.IASetVertexBuffers(0, (uint)count, views);
    }

    public override void Draw(Topology topology, int vertexCount, int instanceCount, int firstVertex, int firstInstance)
    {
        if (vertexCount <= 0 || instanceCount <= 0)
            return;
        if (topology == Topology.TriangleFan)
        {
            // Direct3D has no fans: draw the same triangles as a list through generated indices.
            if (vertexCount < 3)
                return;
            var indices = Transient((vertexCount - 2) * 3 * 4L, 16);
            var at = (uint*)indices.Mapped;
            for (var i = 1; i < vertexCount - 1; i++)
            {
                *at++ = (uint)firstVertex;
                *at++ = (uint)(firstVertex + i);
                *at++ = (uint)(firstVertex + i + 1);
            }
            if (PrepareDraw(Topology.Triangles, true, IndexType.UInt, 0, firstInstance) == null)
                return;
            SetIndexBuffer(indices.GpuAddress, (uint)indices.Size, Format.R32_UInt);
            Commands.DrawIndexedInstanced((uint)((vertexCount - 2) * 3), (uint)instanceCount, 0, 0, (uint)firstInstance);
            return;
        }
        if (PrepareDraw(topology, false, IndexType.UInt, firstVertex, firstInstance) == null)
            return;
        Commands.DrawInstanced((uint)vertexCount, (uint)instanceCount, (uint)firstVertex, (uint)firstInstance);
    }

    private void SetIndexBuffer(ulong address, uint size, Format format)
    {
        if (address == boundIndexAddress && format == boundIndexFormat)
            return;
        var view = new IndexBufferView(address, size, format);
        Commands.IASetIndexBuffer(&view);
        (boundIndexAddress, boundIndexFormat) = (address, format);
    }

    /// <summary>The vertex array's index buffer, in the index state; null when it has none (or 8-bit indices).</summary>
    private D3D12Buffer? IndexBuffer(IndexType type)
    {
        if (type == IndexType.UByte || Buffers[VertexArrays[CurrentVertexArray]?.IndexBuffer ?? 0] is not { HasStorage: true, Cached: false } indices)
            return null;
        indices.LastUse = RecordingSerial;
        Require(indices, ResourceStates.GenericRead);
        return indices;
    }

    private void BindIndices(D3D12Buffer indices, IndexType type)
        => SetIndexBuffer(indices.GpuAddress, (uint)Math.Min(indices.Capacity, uint.MaxValue), type == IndexType.UShort ? Format.R16_UInt : Format.R32_UInt);

    public override void DrawIndexed(Topology topology, IndexType type, int indexCount, int instanceCount, int indexByteOffset, int baseVertex, int firstInstance)
    {
        if (indexCount <= 0 || instanceCount <= 0 || topology == Topology.TriangleFan || IndexBuffer(type) is not { } indices
            || PrepareDraw(topology, true, type, baseVertex, firstInstance) == null)
            return;
        BindIndices(indices, type);
        Commands.DrawIndexedInstanced((uint)indexCount, (uint)instanceCount, (uint)(indexByteOffset / (type == IndexType.UShort ? 2 : 4)), baseVertex, (uint)firstInstance);
    }

    private readonly Dictionary<(bool Indexed, int Stride), ID3D12CommandSignature> commandSignatures = [];

    private ID3D12CommandSignature CommandSignature(bool indexed, int stride)
    {
        if (commandSignatures.TryGetValue((indexed, stride), out var signature))
            return signature;
        var argument = new IndirectArgumentDescription { Type = indexed ? IndirectArgumentType.DrawIndexed : IndirectArgumentType.Draw };
        var description = new CommandSignatureDescription(stride, [argument]);
        return commandSignatures[(indexed, stride)] = Device.CreateCommandSignature<ID3D12CommandSignature>(description, null!);
    }

    public override void MultiDrawIndexedIndirect(Topology topology, IndexType type, nint byteOffset, int drawCount, int stride)
    {
        if (drawCount <= 0 || Bound(BufferTarget.DrawIndirect) is not { HasStorage: true, Cached: false } indirect || IndexBuffer(type) is not { } indices)
            return;
        indirect.LastUse = RecordingSerial;
        Require(indirect, ResourceStates.GenericRead);
        if (PrepareDraw(topology, true, type) == null)
            return;
        BindIndices(indices, type);
        stride = stride == 0 ? 20 : stride;
        Commands.ExecuteIndirect(CommandSignature(true, stride), (uint)drawCount, indirect.Resource, (ulong)byteOffset, null, 0);
    }

    public override void MultiDrawIndirect(Topology topology, nint byteOffset, int drawCount, int stride)
    {
        if (drawCount <= 0 || Bound(BufferTarget.DrawIndirect) is not { HasStorage: true, Cached: false } indirect)
            return;
        indirect.LastUse = RecordingSerial;
        Require(indirect, ResourceStates.GenericRead);
        if (PrepareDraw(topology) == null)
            return;
        stride = stride == 0 ? 16 : stride;
        Commands.ExecuteIndirect(CommandSignature(false, stride), (uint)drawCount, indirect.Resource, (ulong)byteOffset, null, 0);
    }

    public override void DispatchCompute(uint groupsX, uint groupsY, uint groupsZ)
    {
        if (Programs[CurrentProgramId] is not { Linked: true, IsCompute: true } program || groupsX == 0 || groupsY == 0 || groupsZ == 0)
            return;
        var (views, samplers) = BindTables(program, true);
        Span<ulong> constants = stackalloc ulong[program.Bindings.Length];
        ConstantAddresses(program, constants);
        var pipeline = ComputePipeline(program);
        FlushBarriers();
        var commands = Commands;
        BindComputeSignature(program.RootSignature!);
        if (!ReferenceEquals(boundPipeline, pipeline))
        {
            commands.SetPipelineState(pipeline);
            boundPipeline = pipeline;
        }
        var root = computeRoot;
        for (var b = 0; b < program.Bindings.Length; b++)
        {
            var index = program.RootIndex[b];
            if (index >= 0 && root[index] != constants[b])
            {
                commands.SetComputeRootConstantBufferView((uint)index, constants[b]);
                root[index] = constants[b];
            }
        }
        if (views >= 0 && viewRing.Gpu(views) is var viewTable && root[program.ViewTableIndex] != viewTable.Ptr)
        {
            commands.SetComputeRootDescriptorTable((uint)program.ViewTableIndex, viewTable);
            root[program.ViewTableIndex] = viewTable.Ptr;
        }
        if (samplers >= 0 && samplerRing.Gpu(samplers) is var samplerTable && root[program.SamplerTableIndex] != samplerTable.Ptr)
        {
            commands.SetComputeRootDescriptorTable((uint)program.SamplerTableIndex, samplerTable);
            root[program.SamplerTableIndex] = samplerTable.Ptr;
        }
        if (program.WorkgroupsIndex >= 0)
        {
            var counts = stackalloc uint[3] { groupsX, groupsY, groupsZ };
            commands.SetComputeRoot32BitConstants((uint)program.WorkgroupsIndex, 3, counts, 0);
        }
        commands.Dispatch(groupsX, groupsY, groupsZ);
        // What the dispatch wrote is made visible before the next command reads it.
        storageWritten = true;
    }

    public override void MemoryBarrier(MemoryBarrierMask mask) => storageWritten = true;

    // ---- Defaults: what a draw reads where nothing is bound (OpenGL reads zeros) ----

    private D3D12Texture dummyDepth = null!;
    private Allocation constantAttribute, zeroConstants;
    private UploadChunk defaultsChunk = null!;

    private void InitializeDefaults()
    {
        // Upload memory kept for the device's life: (0, 0, 0, 1) for disabled vertex attributes, zeros for unbound constants.
        defaultsChunk = CreateUploadChunk(65536 + 256);
        new Span<byte>(defaultsChunk.Mapped, 65536 + 256).Clear();
        zeroConstants = new Allocation(defaultsChunk, 0, 65536);
        constantAttribute = new Allocation(defaultsChunk, 65536, 16);
        *(Brutal.Numerics.float4*)constantAttribute.Mapped = new Brutal.Numerics.float4(0, 0, 0, 1);
        // Shadow samplers with nothing bound compare against a depth of 1.
        dummyDepth = new D3D12Texture { Target = TextureTarget.Texture2D, MinFilter = TextureFilterMode.Nearest, MagFilter = TextureFilterMode.Nearest };
        EnsureImage(dummyDepth, GpuFormat.Depth32F, 1, 1, 1, 1);
        dummyDepth.DefinedLevels = 1;
        Require(dummyDepth, ResourceStates.DepthWrite);
        FlushBarriers();
        Commands.ClearDepthStencilView(TargetView(dummyDepth, 0, 0), ClearFlags.Depth, 1, 0);
    }

    private void DisposeDefaults()
    {
        dummyDepth?.Destroy(this);
        defaultsChunk?.Resource.Dispose();
    }

    private void DisposeDraw()
    {
        foreach (var pipeline in pipelines.Values.Concat(computePipelines.Values))
            pipeline.Dispose();
        pipelines.Clear();
        computePipelines.Clear();
        foreach (var signature in rootSignatures.Values)
            signature.Dispose();
        rootSignatures.Clear();
        foreach (var signature in commandSignatures.Values)
            signature.Dispose();
        commandSignatures.Clear();
        DisposeBlits();
    }
}
