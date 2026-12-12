using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Brutal;
using Brutal.VulkanApi;

namespace BrutalForge.Graphics.Vulkan;

internal sealed unsafe partial class VulkanGpu
{
    internal Brutal.VulkanApi.CommandBuffer commands;
    private VkPipeline boundPipeline;
    private VkPipeline boundComputePipeline;

    // ---- Pipelines ----

    [InlineArray(16)]
    private struct VertexLayout
    {
        private ulong element;
    }

    /// <summary>Everything a graphics pipeline is made from.</summary>
    private struct PipelineKey : IEquatable<PipelineKey>
    {
        public ProgramObject Program;
        public int ProgramVersion;
        public VkPrimitiveTopology Topology;
        public RenderState State;
        public VkRenderPass Pass;
        public int InputCount;
        public VertexLayout Inputs;

        public readonly bool Equals(PipelineKey other)
        {
            if (!ReferenceEquals(Program, other.Program) || ProgramVersion != other.ProgramVersion || Topology != other.Topology || Pass.VkHandle != other.Pass.VkHandle
                || InputCount != other.InputCount || !StateEquals(State, other.State))
                return false;
            for (var i = 0; i < InputCount; i++)
                if (Inputs[i] != other.Inputs[i])
                    return false;
            return true;
        }

        private static bool StateEquals(RenderState a, RenderState b)
            => MemoryMarshal.AsBytes(new ReadOnlySpan<RenderState>(in a)).SequenceEqual(MemoryMarshal.AsBytes(new ReadOnlySpan<RenderState>(in b)));

        public override readonly bool Equals(object? obj) => obj is PipelineKey other && Equals(other);

        public override readonly int GetHashCode()
        {
            var hash = new HashCode();
            hash.Add(RuntimeHelpers.GetHashCode(Program));
            hash.Add(ProgramVersion);
            hash.Add(Topology);
            hash.Add(Pass.VkHandle);
            hash.AddBytes(MemoryMarshal.AsBytes(new ReadOnlySpan<RenderState>(in State)));
            for (var i = 0; i < InputCount; i++)
                hash.Add(Inputs[i]);
            return hash.ToHashCode();
        }
    }

    private readonly Dictionary<PipelineKey, VkPipeline> pipelines = [];
    private readonly Dictionary<ProgramObject, VkPipeline> computePipelines = [];
    private PipelineKey lastGraphicsKey;
    private VkPipeline lastGraphicsPipeline;

    internal void ForgetPipelines(ProgramObject program)
    {
        if (ReferenceEquals(lastGraphicsKey.Program, program))
        {
            lastGraphicsKey = default;
            lastGraphicsPipeline = default;
        }
        var device = Device;
        foreach (var key in pipelines.Keys.Where(key => ReferenceEquals(key.Program, program)).ToArray())
        {
            var pipeline = pipelines[key];
            pipelines.Remove(key);
            Defer(() => device.DestroyPipeline(pipeline, null));
        }
        if (computePipelines.Remove(program, out var compute))
            Defer(() => device.DestroyPipeline(compute, null));
    }

    private static VkPrimitiveTopology VulkanTopology(Topology topology) => topology switch
    {
        Topology.Points => VkPrimitiveTopology.PointList,
        Topology.Lines => VkPrimitiveTopology.LineList,
        Topology.LineStrip or Topology.LineLoop => VkPrimitiveTopology.LineStrip,
        Topology.TriangleStrip => VkPrimitiveTopology.TriangleStrip,
        Topology.TriangleFan => VkPrimitiveTopology.TriangleFan,
        _ => VkPrimitiveTopology.TriangleList
    };

    private static VkFormat AttributeFormat(int count, PixelType type, AttributeScaling scaling)
    {
        count = Math.Clamp(count, 1, 4);
        if (scaling == AttributeScaling.Integer)
            return (type, count) switch
            {
                (PixelType.UnsignedByte, _) => count switch { 1 => VkFormat.R8UInt, 2 => VkFormat.R8G8UInt, _ => VkFormat.R8G8B8A8UInt },
                (PixelType.Byte, _) => count switch { 1 => VkFormat.R8SInt, 2 => VkFormat.R8G8SInt, _ => VkFormat.R8G8B8A8SInt },
                (PixelType.UnsignedShort, _) => count switch { 1 => VkFormat.R16UInt, 2 => VkFormat.R16G16UInt, _ => VkFormat.R16G16B16A16UInt },
                (PixelType.Short, _) => count switch { 1 => VkFormat.R16SInt, 2 => VkFormat.R16G16SInt, _ => VkFormat.R16G16B16A16SInt },
                (PixelType.Int, _) => count switch { 1 => VkFormat.R32SInt, 2 => VkFormat.R32G32SInt, 3 => VkFormat.R32G32B32SInt, _ => VkFormat.R32G32B32A32SInt },
                _ => count switch { 1 => VkFormat.R32UInt, 2 => VkFormat.R32G32UInt, 3 => VkFormat.R32G32B32UInt, _ => VkFormat.R32G32B32A32UInt }
            };
        var normalized = scaling == AttributeScaling.Normalized;
        return type switch
        {
            PixelType.UnsignedByte => count switch
            {
                1 => normalized ? VkFormat.R8UNorm : VkFormat.R8UScaled,
                2 => normalized ? VkFormat.R8G8UNorm : VkFormat.R8G8UScaled,
                _ => normalized ? VkFormat.R8G8B8A8UNorm : VkFormat.R8G8B8A8UScaled
            },
            PixelType.Byte => count switch
            {
                1 => normalized ? VkFormat.R8SNorm : VkFormat.R8SScaled,
                2 => normalized ? VkFormat.R8G8SNorm : VkFormat.R8G8SScaled,
                _ => normalized ? VkFormat.R8G8B8A8SNorm : VkFormat.R8G8B8A8SScaled
            },
            PixelType.UnsignedShort => count switch
            {
                1 => normalized ? VkFormat.R16UNorm : VkFormat.R16UScaled,
                2 => normalized ? VkFormat.R16G16UNorm : VkFormat.R16G16UScaled,
                _ => normalized ? VkFormat.R16G16B16A16UNorm : VkFormat.R16G16B16A16UScaled
            },
            PixelType.Short => count switch
            {
                1 => normalized ? VkFormat.R16SNorm : VkFormat.R16SScaled,
                2 => normalized ? VkFormat.R16G16SNorm : VkFormat.R16G16SScaled,
                _ => normalized ? VkFormat.R16G16B16A16SNorm : VkFormat.R16G16B16A16SScaled
            },
            PixelType.HalfFloat => count switch { 1 => VkFormat.R16SFloat, 2 => VkFormat.R16G16SFloat, _ => VkFormat.R16G16B16A16SFloat },
            PixelType.UnsignedInt => count switch { 1 => VkFormat.R32UInt, 2 => VkFormat.R32G32UInt, 3 => VkFormat.R32G32B32UInt, _ => VkFormat.R32G32B32A32UInt },
            PixelType.Int => count switch { 1 => VkFormat.R32SInt, 2 => VkFormat.R32G32SInt, 3 => VkFormat.R32G32B32SInt, _ => VkFormat.R32G32B32A32SInt },
            _ => count switch { 1 => VkFormat.R32SFloat, 2 => VkFormat.R32G32SFloat, 3 => VkFormat.R32G32B32SFloat, _ => VkFormat.R32G32B32A32SFloat }
        };
    }

    private static VkFormat ConstantFormat(UniformScalar scalar) => scalar switch
    {
        UniformScalar.Int => VkFormat.R32G32B32A32SInt,
        UniformScalar.UInt or UniformScalar.Bool => VkFormat.R32G32B32A32UInt,
        _ => VkFormat.R32G32B32A32SFloat
    };

    // Packed vertex input: format (bits 0-23), stride (24-47), per instance (48).
    /// <summary>An input's pipeline description: format (bits 0-23), stride (24-47), per instance (48), the vertex binding it
    /// reads (49-52) and its offset inside that binding's elements (53-63).</summary>
    private static ulong PackInput(VkFormat format, int stride, bool instance, int binding, int offset)
        => (ulong)(uint)format | (ulong)(uint)stride << 24 | (instance ? 1UL << 48 : 0) | (ulong)binding << 49 | (ulong)offset << 53;

    private static VkBlendFactor Factor(BlendFactor factor) => factor switch
    {
        BlendFactor.Zero => VkBlendFactor.Zero,
        BlendFactor.One => VkBlendFactor.One,
        BlendFactor.SrcColor => VkBlendFactor.SrcColor,
        BlendFactor.OneMinusSrcColor => VkBlendFactor.OneMinusSrcColor,
        BlendFactor.SrcAlpha => VkBlendFactor.SrcAlpha,
        BlendFactor.OneMinusSrcAlpha => VkBlendFactor.OneMinusSrcAlpha,
        BlendFactor.DstAlpha => VkBlendFactor.DstAlpha,
        BlendFactor.OneMinusDstAlpha => VkBlendFactor.OneMinusDstAlpha,
        BlendFactor.DstColor => VkBlendFactor.DstColor,
        BlendFactor.OneMinusDstColor => VkBlendFactor.OneMinusDstColor,
        BlendFactor.SrcAlphaSaturate => VkBlendFactor.SrcAlphaSaturate,
        BlendFactor.ConstantColor => VkBlendFactor.ConstantColor,
        BlendFactor.OneMinusConstantColor => VkBlendFactor.OneMinusConstantColor,
        BlendFactor.ConstantAlpha => VkBlendFactor.ConstantAlpha,
        _ => VkBlendFactor.OneMinusConstantAlpha
    };

    private static VkBlendOp Op(BlendOp op) => op switch
    {
        BlendOp.Subtract => VkBlendOp.Subtract,
        BlendOp.ReverseSubtract => VkBlendOp.ReverseSubtract,
        BlendOp.Min => VkBlendOp.Min,
        BlendOp.Max => VkBlendOp.Max,
        _ => VkBlendOp.Add
    };

    private VkPipeline GraphicsPipeline(ProgramObject program, Topology topology)
    {
        var key = new PipelineKey { Program = program, ProgramVersion = program.Version, Topology = VulkanTopology(topology), Pass = activePass, State = State };
        // State that does not change the pipeline is normalised, so it does not make new ones.
        if (!key.State.Blend)
        {
            key.State.SrcColor = key.State.DstColor = key.State.SrcAlpha = key.State.DstAlpha = default;
            key.State.ColorOp = key.State.AlphaOp = default;
        }
        if (!key.State.CullFace)
            key.State.CullFaceMode = default;
        key.State.ScissorTest = false;
        key.State.OffsetFactor = key.State.OffsetUnits = 0;
        if (!key.State.DepthTest)
            key.State.DepthFunc = CompareFunc.Always;
        var vertexArray = VertexArrays[CurrentVertexArray];
        key.InputCount = Math.Min(16, program.Inputs.Length);
        for (var i = 0; i < key.InputCount; i++)
        {
            var input = program.Inputs[i];
            if (input.Location < 16 && vertexArray?.Attributes[input.Location] is { Enabled: true } attribute && Buffers[attribute.Buffer] is { HasStorage: true })
                key.Inputs[i] = PackInput(AttributeFormat(attribute.Count, attribute.Type, attribute.Scaling), attribute.Stride, attribute.Divisor > 0,
                    inputBinding[i], inputOffset[i]);
            else
                key.Inputs[i] = PackInput(ConstantFormat(input.Scalar), 0, false, inputBinding[i], 0);
        }
        if (!lastGraphicsPipeline.IsNull() && key.Equals(lastGraphicsKey))
            return lastGraphicsPipeline;
        if (!pipelines.TryGetValue(key, out var pipeline))
        {
            StatPipelines++;
            pipelines[key] = pipeline = CreateGraphicsPipeline(program, key);
        }
        lastGraphicsKey = key;
        return lastGraphicsPipeline = pipeline;
    }

    private VkPipeline CreateGraphicsPipeline(ProgramObject program, PipelineKey key)
    {
        var entry = "main\0"u8;
        fixed (byte* name = entry)
        {
            var stages = stackalloc VkPipelineShaderStageCreateInfo[program.Modules.Length];
            for (var i = 0; i < program.Modules.Length; i++)
                stages[i] = new VkPipelineShaderStageCreateInfo
                {
                    Stage = program.Stages[i] switch
                    {
                        ShaderType.Vertex => VkShaderStageFlags.VertexBit,
                        ShaderType.Fragment => VkShaderStageFlags.FragmentBit,
                        ShaderType.Geometry => VkShaderStageFlags.GeometryBit,
                        ShaderType.TessControl => VkShaderStageFlags.TessellationControlBit,
                        _ => VkShaderStageFlags.TessellationEvaluationBit
                    },
                    Module = program.Modules[i],
                    Name = name
                };
            var bindings = stackalloc VkVertexInputBindingDescription[Math.Max(1, key.InputCount)];
            var attributes = stackalloc VkVertexInputAttributeDescription[Math.Max(1, key.InputCount)];
            var bindingCount = 0;
            for (var i = 0; i < key.InputCount; i++)
            {
                var packed = key.Inputs[i];
                var binding = (int)(packed >> 49 & 0xF);
                // Inputs sharing a binding share its stride and rate.
                bindings[binding] = new VkVertexInputBindingDescription
                {
                    Binding = binding,
                    Stride = new ByteSize32((uint)((packed >> 24) & 0xFFFFFF)),
                    InputRate = (packed >> 48 & 1) != 0 ? VkVertexInputRate.Instance : VkVertexInputRate.Vertex
                };
                bindingCount = Math.Max(bindingCount, binding + 1);
                attributes[i] = new VkVertexInputAttributeDescription
                {
                    Location = program.Inputs[i].Location, Binding = binding, Format = (VkFormat)(packed & 0xFFFFFF), Offset = new ByteSize32((uint)(packed >> 53))
                };
            }
            var vertexInput = new VkPipelineVertexInputStateCreateInfo
            {
                VertexBindingDescriptionCount = bindingCount, VertexBindingDescriptions = bindings,
                VertexAttributeDescriptionCount = key.InputCount, VertexAttributeDescriptions = attributes
            };
            var restart = key.State.PrimitiveRestart && key.Topology is VkPrimitiveTopology.TriangleStrip or VkPrimitiveTopology.LineStrip or VkPrimitiveTopology.TriangleFan;
            var assembly = new VkPipelineInputAssemblyStateCreateInfo { Topology = key.Topology, PrimitiveRestartEnable = restart };
            var viewport = new VkPipelineViewportStateCreateInfo { ViewportCount = 1, ScissorCount = 1 };
            var state = key.State;
            // Images keep OpenGL's row order (no flipped viewport), which mirrors the winding: front faces swap.
            var raster = new VkPipelineRasterizationStateCreateInfo
            {
                DepthClampEnable = state.DepthClamp,
                RasterizerDiscardEnable = state.RasterizerDiscard,
                PolygonMode = state.PolygonMode switch { PolygonFill.Line => VkPolygonMode.Line, PolygonFill.Point => VkPolygonMode.Point, _ => VkPolygonMode.Fill },
                CullMode = !state.CullFace ? VkCullModeFlags.None : state.CullFaceMode switch
                {
                    PolygonFace.Front => VkCullModeFlags.FrontBit,
                    PolygonFace.FrontAndBack => VkCullModeFlags.FrontAndBack,
                    _ => VkCullModeFlags.BackBit
                },
                FrontFace = state.FrontFace == FrontFaceMode.CounterClockwise ? VkFrontFace.Clockwise : VkFrontFace.CounterClockwise,
                DepthBiasEnable = state.PolygonOffsetFill,
                LineWidth = 1
            };
            var multisample = new VkPipelineMultisampleStateCreateInfo { RasterizationSamples = VkSampleCountFlags._1Bit };
            var depth = new VkPipelineDepthStencilStateCreateInfo
            {
                DepthTestEnable = state.DepthTest,
                DepthWriteEnable = state.DepthTest && state.DepthWrite,
                DepthCompareOp = (VkCompareOp)((int)state.DepthFunc - 0x200)
            };
            var colorCount = activeTarget?.ColorCount ?? 0;
            var blends = stackalloc VkPipelineColorBlendAttachmentState[Math.Max(1, colorCount)];
            for (var i = 0; i < colorCount; i++)
                blends[i] = new VkPipelineColorBlendAttachmentState
                {
                    BlendEnable = state.Blend,
                    SrcColorBlendFactor = Factor(state.SrcColor),
                    DstColorBlendFactor = Factor(state.DstColor),
                    ColorBlendOp = Op(state.ColorOp),
                    SrcAlphaBlendFactor = Factor(state.SrcAlpha),
                    DstAlphaBlendFactor = Factor(state.DstAlpha),
                    AlphaBlendOp = Op(state.AlphaOp),
                    ColorWriteMask = (VkColorComponentFlags)state.ColorMask
                };
            var blend = new VkPipelineColorBlendStateCreateInfo { AttachmentCount = colorCount, Attachments = blends };
            var dynamicStates = stackalloc VkDynamicState[3] { VkDynamicState.Viewport, VkDynamicState.Scissor, VkDynamicState.DepthBias };
            var dynamic = new VkPipelineDynamicStateCreateInfo { DynamicStateCount = 3, DynamicStates = dynamicStates };
            var info = new VkGraphicsPipelineCreateInfo
            {
                StageCount = program.Modules.Length, Stages = stages,
                VertexInputState = &vertexInput, InputAssemblyState = &assembly, ViewportState = &viewport,
                RasterizationState = &raster, MultisampleState = &multisample, DepthStencilState = &depth,
                ColorBlendState = &blend, DynamicState = &dynamic,
                Layout = program.Layout, RenderPass = key.Pass, Subpass = 0, BasePipelineIndex = -1
            };
            Span<VkPipeline> created = stackalloc VkPipeline[1];
            var result = Device.CreateGraphicsPipelines(pipelineCache, new ReadOnlySpan<VkGraphicsPipelineCreateInfo>(&info, 1), null, created);
            if (result != VkResult.Success)
                throw new InvalidOperationException($"A Vulkan pipeline could not be created ({result}).");
            return created[0];
        }
    }

    private VkPipeline ComputePipeline(ProgramObject program)
    {
        if (computePipelines.TryGetValue(program, out var pipeline))
            return pipeline;
        var entry = "main\0"u8;
        fixed (byte* name = entry)
        {
            var info = new VkComputePipelineCreateInfo
            {
                Stage = new VkPipelineShaderStageCreateInfo { Stage = VkShaderStageFlags.ComputeBit, Module = program.Modules[0], Name = name },
                Layout = program.Layout,
                BasePipelineIndex = -1
            };
            Span<VkPipeline> created = stackalloc VkPipeline[1];
            var result = Device.CreateComputePipelines(pipelineCache, new ReadOnlySpan<VkComputePipelineCreateInfo>(&info, 1), null, created);
            if (result != VkResult.Success)
                throw new InvalidOperationException($"A Vulkan compute pipeline could not be created ({result}).");
            return computePipelines[program] = created[0];
        }
    }

    // ---- Descriptors ----

    private ulong[] descriptorKey = new ulong[64];
    /// <summary>The graphics descriptor set bound in the command buffer, with its layout and dynamic offsets.</summary>
    private VkDescriptorSet boundGraphicsSet;
    private VkPipelineLayout boundGraphicsLayout;
    private readonly uint[] boundGraphicsOffsets = new uint[8];

    /// <summary>Descriptor set keys: the resources a set holds, compared by value (looked up as spans, without copying).</summary>
    internal sealed class DescriptorKeyComparer : IEqualityComparer<ulong[]>, IAlternateEqualityComparer<ReadOnlySpan<ulong>, ulong[]>
    {
        public static readonly DescriptorKeyComparer Instance = new();
        public bool Equals(ulong[]? x, ulong[]? y) => x.AsSpan().SequenceEqual(y);
        public int GetHashCode(ulong[] key) => Hash(key);
        public bool Equals(ReadOnlySpan<ulong> alternate, ulong[] other) => alternate.SequenceEqual(other);
        public int GetHashCode(ReadOnlySpan<ulong> alternate) => Hash(alternate);
        public ulong[] Create(ReadOnlySpan<ulong> alternate) => alternate.ToArray();

        private static int Hash(ReadOnlySpan<ulong> key)
        {
            var hash = new HashCode();
            hash.AddBytes(MemoryMarshal.AsBytes(key));
            return hash.ToHashCode();
        }
    }

    private void ResetDrawCaches()
    {
        boundComputePipeline = default;
        boundGraphicsSet = default;
        boundGraphicsLayout = default;
        boundIndexBuffer = default;
        boundVertexCount = -1;
    }

    /// <summary>Uploads changed uniform blocks and binds a descriptor set holding the program's resources as bound now.</summary>
    private void BindResources(ProgramObject program, VkPipelineBindPoint point)
    {
        var offsets = stackalloc ByteSize32[Math.Max(1, program.Blocks.Length)];
        var keyLength = 0;
        foreach (var binding in program.Bindings)
            keyLength += binding.Count * 2;
        if (descriptorKey.Length < keyLength)
            descriptorKey = new ulong[keyLength * 2];
        var key = descriptorKey.AsSpan(0, keyLength);
        var at = 0;
        foreach (var binding in program.Bindings)
        {
            switch (binding.Kind)
            {
                case SpirvResourceKind.DefaultUniforms:
                {
                    var block = program.Blocks[binding.Block];
                    if (block.Dirty || block.UploadedSerial != RecordingSerial || block.Uploaded.IsNull)
                    {
                        block.Uploaded = Transient(block.Data.Length);
                        // Only what the stage reads: the rest of the copy is never read.
                        foreach (var (offset, length) in block.Ranges)
                            block.Data.AsSpan(offset, length).CopyTo(new Span<byte>(block.Uploaded.Mapped + offset, length));
                        block.UploadedSerial = RecordingSerial;
                        block.Dirty = false;
                    }
                    offsets[binding.Block] = new ByteSize32((uint)block.Uploaded.Offset);
                    key[at++] = (ulong)block.Uploaded.Buffer.VkHandle;
                    key[at++] = (ulong)block.Data.Length;
                    break;
                }
                case SpirvResourceKind.UniformBuffer or SpirvResourceKind.StorageBuffer:
                {
                    var (buffer, offset, size) = BufferBinding(binding);
                    key[at++] = (ulong)buffer.VkHandle;
                    key[at++] = (ulong)offset << 32 | (ulong)size;
                    break;
                }
                default:
                    for (var element = 0; element < binding.Count; element++)
                    {
                        var (first, second) = ImageBinding(binding, element);
                        key[at++] = first;
                        key[at++] = second;
                    }
                    break;
            }
        }
        // Sets are kept between frames, by the resources they hold: most draws find theirs.
        if (descriptorCacheGeneration != DescriptorGeneration || cachedDescriptorSets >= MaxCachedDescriptorSets)
            FlushDescriptorSets();
        if (program.LastSetFlush == descriptorFlushes && program.LastSetKey.AsSpan().SequenceEqual(key))
        {
            BindSet(program, program.LastSet, point, offsets);
            return;
        }
        if (program.DescriptorSets == null)
            program.DescriptorSets = new(DescriptorKeyComparer.Instance);
        if (program.DescriptorSets.Count == 0)
            programsWithSets.Add(program);
        var lookup = program.DescriptorSets.GetAlternateLookup<ReadOnlySpan<ulong>>();
        if (!lookup.TryGetValue(key, out var set))
        {
            StatSets++;
            set = AllocateDescriptorSet(program.SetLayout);
            WriteDescriptors(program, set);
            lookup[key] = set;
        }
        if (program.LastSetKey.Length != key.Length)
            program.LastSetKey = new ulong[key.Length];
        key.CopyTo(program.LastSetKey);
        (program.LastSet, program.LastSetFlush) = (set, descriptorFlushes);
        BindSet(program, set, point, offsets);
    }

    private void BindSet(ProgramObject program, VkDescriptorSet set, VkPipelineBindPoint point, ByteSize32* offsets)
    {
        var count = program.Blocks.Length;
        if (point == VkPipelineBindPoint.Graphics)
        {
            // The same set with the same uniform data offsets is still bound (binding pipelines with this layout keeps it).
            if (set.VkHandle == boundGraphicsSet.VkHandle && program.Layout.VkHandle == boundGraphicsLayout.VkHandle && count <= boundGraphicsOffsets.Length)
            {
                var same = true;
                for (var i = 0; i < count && same; i++)
                    same = offsets[i].Value == boundGraphicsOffsets[i];
                if (same)
                    return;
            }
            boundGraphicsSet = set;
            boundGraphicsLayout = program.Layout;
            for (var i = 0; i < count && i < boundGraphicsOffsets.Length; i++)
                boundGraphicsOffsets[i] = offsets[i].Value;
        }
        StatSetBinds++;
        commands.BindDescriptorSets(point, program.Layout, 0, new ReadOnlySpan<VkDescriptorSet>(&set, 1), new Span<ByteSize32>(offsets, count));
    }

    private (VkBuffer Buffer, long Offset, long Size) BufferBinding(ProgramObject.Binding binding)
    {
        var table = binding.Kind == SpirvResourceKind.UniformBuffer ? UniformBindings : StorageBindings;
        var (id, offset, size) = binding.GlBinding < table.Length ? table[binding.GlBinding] : default;
        if (Buffers[id] is not { HasStorage: true } buffer)
            return (dummyBuffer.Buffer, dummyBuffer.Offset, dummyBuffer.Size);
        if (binding.Writable)
            MarkWritten(buffer);
        else
            buffer.LastUse = RecordingSerial;
        var range = size < 0 ? buffer.Size - offset : Math.Min(size, buffer.Size - offset);
        if (binding.Kind == SpirvResourceKind.UniformBuffer)
            range = Math.Min(range, Properties.Limits.MaxUniformBufferRange);
        return (buffer.Storage.Buffer, buffer.Storage.Offset + offset, Math.Max(4, range));
    }

    /// <summary>A sampler, image or texel buffer element: (view or buffer view, sampler or extra) as two words of the key.</summary>
    private (ulong, ulong) ImageBinding(ProgramObject.Binding binding, int element)
    {
        switch (binding.Kind)
        {
            case SpirvResourceKind.Sampler:
            {
                var texture = SamplerTexture(binding, element);
                return ((ulong)SampleView(texture).VkHandle, (ulong)Sampler(texture).VkHandle);
            }
            case SpirvResourceKind.TexelBuffer:
                return ((ulong)TexelBufferView(binding, element).VkHandle, 0);
            case SpirvResourceKind.StorageImage:
            {
                var (view, _) = StorageImage(binding, element);
                return ((ulong)view.VkHandle, 0);
            }
            default:
                return ((ulong)dummyTexelView.VkHandle, 0);
        }
    }

    private TextureObject SamplerTexture(ProgramObject.Binding binding, int element)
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
        // A shadow sampler needs a depth image; other samplers read any image (depth ones as their depth).
        if (Textures[UnitTextures[unit, slot]] is { HasImage: true } texture && (!binding.Depth || texture.IsDepth))
        {
            texture.LastUse = RecordingSerial;
            return texture;
        }
        return DummyTexture(binding);
    }


    private VkBufferView TexelBufferView(ProgramObject.Binding binding, int element)
    {
        var unit = Math.Clamp(programForResources!.SamplerUnits[binding.FirstUnit + element], 0, TextureUnits - 1);
        if (Textures[UnitTextures[unit, 4]] is { } texture && Buffers[texture.Buffer] is { HasStorage: true } buffer)
        {
            buffer.LastUse = RecordingSerial;
            return TexelView(buffer, VulkanFormat(texture.BufferFormat));
        }
        return binding.SampledType switch
        {
            UniformScalar.UInt => dummyTexelViewUInt,
            UniformScalar.Int => dummyTexelViewInt,
            _ => dummyTexelView
        };
    }

    private (VkImageView View, TextureObject? Texture) StorageImage(ProgramObject.Binding binding, int element)
    {
        var unit = binding.GlBinding + element;
        if (unit < ImageUnits && ImageBindings[unit] is { Texture: not 0 } image && Textures[image.Texture] is { HasImage: true } texture)
        {
            texture.LastUse = RecordingSerial;
            return (StorageView(texture, image.Level, image.Layer, image.Layered), texture);
        }
        return (SampleView(dummy2D), null);
    }

    private ProgramObject? programForResources;
    private int traceReads;

    private void WriteDescriptors(ProgramObject program, VkDescriptorSet set)
    {
        var total = 0;
        foreach (var binding in program.Bindings)
            total += binding.Count;
        var writes = stackalloc VkWriteDescriptorSet[program.Bindings.Length];
        var images = stackalloc VkDescriptorImageInfo[Math.Max(1, total)];
        var buffers = stackalloc VkDescriptorBufferInfo[Math.Max(1, program.Bindings.Length)];
        var views = stackalloc VkBufferView[Math.Max(1, total)];
        var imageAt = 0;
        var viewAt = 0;
        for (var i = 0; i < program.Bindings.Length; i++)
        {
            var binding = program.Bindings[i];
            writes[i] = new VkWriteDescriptorSet { DstSet = set, DstBinding = binding.Index, DescriptorCount = binding.Count, DescriptorType = DescriptorType(binding.Kind) };
            switch (binding.Kind)
            {
                case SpirvResourceKind.DefaultUniforms:
                {
                    var block = program.Blocks[binding.Block];
                    // Dynamic offsets select the block's data per draw; the descriptor points at the start of its buffer.
                    buffers[i] = new VkDescriptorBufferInfo { Buffer = block.Uploaded.Buffer, Offset = new ByteSize64(0), Range = new ByteSize64((ulong)block.Data.Length) };
                    writes[i].BufferInfo = &buffers[i];
                    break;
                }
                case SpirvResourceKind.UniformBuffer or SpirvResourceKind.StorageBuffer:
                {
                    var (buffer, offset, size) = BufferBinding(binding);
                    buffers[i] = new VkDescriptorBufferInfo { Buffer = buffer, Offset = new ByteSize64((ulong)offset), Range = new ByteSize64((ulong)size) };
                    writes[i].BufferInfo = &buffers[i];
                    break;
                }
                case SpirvResourceKind.TexelBuffer or SpirvResourceKind.StorageTexelBuffer:
                    writes[i].TexelBufferView = &views[viewAt];
                    for (var element = 0; element < binding.Count; element++)
                        views[viewAt++] = binding.Kind == SpirvResourceKind.TexelBuffer ? TexelBufferView(binding, element) : dummyTexelView;
                    break;
                case SpirvResourceKind.StorageImage:
                    writes[i].ImageInfo = &images[imageAt];
                    for (var element = 0; element < binding.Count; element++)
                        images[imageAt++] = new VkDescriptorImageInfo { ImageView = StorageImage(binding, element).View, ImageLayout = VkImageLayout.General };
                    break;
                default:
                    writes[i].ImageInfo = &images[imageAt];
                    for (var element = 0; element < binding.Count; element++)
                    {
                        var texture = SamplerTexture(binding, element);
                        images[imageAt++] = new VkDescriptorImageInfo { Sampler = Sampler(texture), ImageView = SampleView(texture), ImageLayout = VkImageLayout.General };
                    }
                    break;
            }
        }
        Device.UpdateDescriptorSets(new ReadOnlySpan<VkWriteDescriptorSet>(writes, program.Bindings.Length), []);
    }

    // ---- Draws ----

    private VkBuffer boundIndexBuffer;
    private long boundIndexOffset;
    private VkIndexType boundIndexType;
    /// <summary>Vertex buffers bound in the command buffer (count -1: none known).</summary>
    private int boundVertexCount = -1;
    private readonly VkBuffer[] boundVertexBuffers = new VkBuffer[16];
    private readonly ulong[] boundVertexOffsets = new ulong[16];

    /// <summary>Begins the pass, binds the pipeline, dynamic state, vertex buffers and resources for a draw.</summary>
    private ProgramObject? PrepareDraw(Topology topology)
    {
        if (Programs[CurrentProgramId] is not { Linked: true, IsCompute: false } program)
            return null;
        ResolveVertexHazard(program);
        EnsurePass();
        if (program.FragmentWritesStorage)
            passWroteStorage = true;
        PlanVertexInputs(program);
        var pipeline = GraphicsPipeline(program, topology);
        if (pipeline.VkHandle != boundPipeline.VkHandle)
        {
            commands.BindPipeline(VkPipelineBindPoint.Graphics, pipeline);
            boundPipeline = pipeline;
            StatPipelineBinds++;
        }
        var viewport = ViewportRect;
        if (viewport != passViewport)
        {
            var vk = new VkViewport { X = viewport.X, Y = viewport.Y, Width = Math.Max(1, viewport.Width), Height = Math.Max(1, viewport.Height), MinDepth = 0, MaxDepth = 1 };
            commands.SetViewport(0, new ReadOnlySpan<VkViewport>(&vk, 1));
            passViewport = viewport;
        }
        (int X, int Y, int Width, int Height) scissor = State.ScissorTest ? ClampRect(ScissorRect, activeTarget!) : (0, 0, activeTarget!.Width, activeTarget.Height);
        if (scissor != passScissor)
        {
            var rect = new VkRect2D { Offset = new VkOffset2D(scissor.X, scissor.Y), Extent = new VkExtent2D(Math.Max(0, scissor.Width), Math.Max(0, scissor.Height)) };
            commands.SetScissor(0, new ReadOnlySpan<VkRect2D>(&rect, 1));
            passScissor = scissor;
        }
        var bias = State.PolygonOffsetFill ? (State.OffsetFactor, State.OffsetUnits) : (0f, 0f);
        if (bias != passDepthBias)
        {
            // OpenGL's units scale the minimum resolvable depth difference; Vulkan's constant factor does the same.
            commands.SetDepthBias(bias.Item2, 0, bias.Item1);
            passDepthBias = bias;
        }
        programForResources = program;
        StatDraws++;
        if (Trace)
            TraceDraw(program);
        BindVertexBuffers(program);
        BindResources(program, VkPipelineBindPoint.Graphics);
        return program;
    }

    // Separate methods: the lambdas' closure would otherwise be allocated on every draw and dispatch, traced or not.
    private void TraceDraw(ProgramObject program)
        => Console.Error.WriteLine($"[vk] draw program {CurrentProgramId} vp {ViewportRect} depth {State.DepthTest}/{State.DepthWrite}/{State.DepthFunc} cull {State.CullFace}/{State.FrontFace} blend {State.Blend} mask {State.ColorMask:X} inputs [{string.Join(" ", program.Inputs.Select(i => i.Location))}] bindings [{string.Join(" ", program.Bindings.Select(b => $"{b.Kind}:{b.GlBinding}{(b.Kind == SpirvResourceKind.Sampler ? "u" + program.SamplerUnits[b.FirstUnit] : "")}"))}]");

    private void TraceDispatch(ProgramObject program, uint groupsX, uint groupsY, uint groupsZ)
        => Console.Error.WriteLine($"[vk] dispatch program {CurrentProgramId} groups {groupsX}x{groupsY}x{groupsZ} bindings [{string.Join(" ", program.Bindings.Select(b => $"{b.Kind}:{b.GlBinding}{(b.Writable ? "w" : "")}"))}] storage [{string.Join(" ", StorageBindings.Take(4).Select(b => $"{b.Buffer}/{Buffers[b.Buffer]?.Size}"))}]");

    /// <summary>The draw's vertex bindings (<see cref="PlanVertexInputs"/>): each program input's binding and offset inside
    /// it, and each binding's buffer and offset.</summary>
    private readonly int[] inputBinding = new int[16], inputOffset = new int[16];
    private readonly VkBuffer[] planBuffers = new VkBuffer[16];
    private readonly ulong[] planOffsets = new ulong[16];
    private int planBindings;

    /// <summary>
    /// Groups the program's inputs into vertex bindings: attributes interleaved in one buffer (same buffer, stride and
    /// rate) share a binding, with their offsets in the pipeline, as OpenGL drivers do with a vertex array. Fewer bindings
    /// mean fewer buffer records for the GPU's vertex fetch (Mali) and a shorter vkCmdBindVertexBuffers.
    /// </summary>
    private void PlanVertexInputs(ProgramObject program)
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
                var binding = -1;
                for (var j = 0; j < bindings && binding < 0; j++)
                    if (bufferIds[j] == attribute.Buffer && strides[j] == attribute.Stride && divisors[j] == attribute.Divisor
                        && attribute.Offset >= bases[j] && attribute.Offset - bases[j] <= MaxGroupedAttributeOffset)
                        binding = j;
                if (binding < 0)
                {
                    binding = bindings++;
                    (bufferIds[binding], strides[binding], divisors[binding], bases[binding]) = (attribute.Buffer, attribute.Stride, attribute.Divisor, attribute.Offset);
                    planBuffers[binding] = buffer.Storage.Buffer;
                    planOffsets[binding] = (ulong)(buffer.Storage.Offset + attribute.Offset);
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
                    planBuffers[constant] = constantAttribute.Buffer;
                    planOffsets[constant] = (ulong)constantAttribute.Offset;
                }
                inputBinding[i] = constant;
                inputOffset[i] = 0;
            }
        }
        planBindings = bindings;
    }

    /// <summary>Largest attribute offset inside a shared binding (Vulkan guarantees at least 2047).</summary>
    private const int MaxGroupedAttributeOffset = 2047;

    private void BindVertexBuffers(ProgramObject program)
    {
        var count = planBindings;
        if (count == 0)
            return;
        if (count <= boundVertexCount)
        {
            var same = true;
            for (var i = 0; i < count && same; i++)
                same = planBuffers[i].VkHandle == boundVertexBuffers[i].VkHandle && planOffsets[i] == boundVertexOffsets[i];
            if (same)
                return;
        }
        var offsets = stackalloc ByteSize64[count];
        for (var i = 0; i < count; i++)
        {
            boundVertexBuffers[i] = planBuffers[i];
            boundVertexOffsets[i] = planOffsets[i];
            offsets[i] = new ByteSize64(planOffsets[i]);
        }
        boundVertexCount = Math.Max(boundVertexCount, count);
        StatVertexBinds++;
        commands.BindVertexBuffers(0, new ReadOnlySpan<VkBuffer>(planBuffers, 0, count), new ReadOnlySpan<ByteSize64>(offsets, count));
    }

    public override void Draw(Topology topology, int vertexCount, int instanceCount, int firstVertex, int firstInstance)
    {
        if (vertexCount <= 0 || instanceCount <= 0 || PrepareDraw(topology) == null)
            return;
        commands.Draw(vertexCount, instanceCount, firstVertex, firstInstance);
    }

    private bool BindIndices(IndexType type)
    {
        if (type == IndexType.UByte || Buffers[VertexArrays[CurrentVertexArray]?.IndexBuffer ?? 0] is not { HasStorage: true } indices)
            return false;
        indices.LastUse = RecordingSerial;
        var vkType = type == IndexType.UShort ? VkIndexType.UInt16 : VkIndexType.UInt32;
        if (indices.Storage.Buffer.VkHandle != boundIndexBuffer.VkHandle || indices.Storage.Offset != boundIndexOffset || vkType != boundIndexType)
        {
            commands.BindIndexBuffer(indices.Storage.Buffer, new ByteSize64((ulong)indices.Storage.Offset), vkType);
            (boundIndexBuffer, boundIndexOffset, boundIndexType) = (indices.Storage.Buffer, indices.Storage.Offset, vkType);
        }
        return true;
    }

    public override void DrawIndexed(Topology topology, IndexType type, int indexCount, int instanceCount, int indexByteOffset, int baseVertex, int firstInstance)
    {
        if (indexCount <= 0 || instanceCount <= 0 || PrepareDraw(topology) == null || !BindIndices(type))
            return;
        commands.DrawIndexed(indexCount, instanceCount, indexByteOffset / (type == IndexType.UShort ? 2 : 4), baseVertex, firstInstance);
    }

    public override void MultiDrawIndexedIndirect(Topology topology, IndexType type, nint byteOffset, int drawCount, int stride)
    {
        if (drawCount <= 0 || Bound(BufferTarget.DrawIndirect) is not { HasStorage: true } indirect || PrepareDraw(topology) == null || !BindIndices(type))
            return;
        indirect.LastUse = RecordingSerial;
        var offset = indirect.Storage.Offset + byteOffset;
        if (Trace)
            Console.Error.WriteLine($"[vk] indirect {drawCount} draws at {byteOffset} from buffer {BoundBuffer(BufferTarget.DrawIndirect)} ({indirect.Size} bytes, gpu written {indirect.GpuWritten}) index buffer {VertexArrays[CurrentVertexArray]?.IndexBuffer}");
        if (Features.MultiDrawIndirect)
            commands.DrawIndexedIndirect(indirect.Storage.Buffer, new ByteSize64((ulong)offset), drawCount, new ByteSize32((uint)(stride == 0 ? 20 : stride)));
        else
            for (var i = 0; i < drawCount; i++)
                commands.DrawIndexedIndirect(indirect.Storage.Buffer, new ByteSize64((ulong)(offset + i * (stride == 0 ? 20 : stride))), 1, new ByteSize32(20));
    }

    public override void MultiDrawIndirect(Topology topology, nint byteOffset, int drawCount, int stride)
    {
        if (drawCount <= 0 || Bound(BufferTarget.DrawIndirect) is not { HasStorage: true } indirect || PrepareDraw(topology) == null)
            return;
        indirect.LastUse = RecordingSerial;
        var offset = indirect.Storage.Offset + byteOffset;
        if (Features.MultiDrawIndirect)
            commands.DrawIndirect(indirect.Storage.Buffer, new ByteSize64((ulong)offset), drawCount, new ByteSize32((uint)(stride == 0 ? 16 : stride)));
        else
            for (var i = 0; i < drawCount; i++)
                commands.DrawIndirect(indirect.Storage.Buffer, new ByteSize64((ulong)(offset + i * (stride == 0 ? 16 : stride))), 1, new ByteSize32(16));
    }

    public override void DispatchCompute(uint groupsX, uint groupsY, uint groupsZ)
    {
        if (Programs[CurrentProgramId] is not { Linked: true, IsCompute: true } program || groupsX == 0 || groupsY == 0 || groupsZ == 0)
            return;
        OutsidePass();
        if (Profile)
            ProfileMark($"dispatch p{CurrentProgramId}");
        var pipeline = ComputePipeline(program);
        if (pipeline.VkHandle != boundComputePipeline.VkHandle)
        {
            commands.BindPipeline(VkPipelineBindPoint.Compute, pipeline);
            boundComputePipeline = pipeline;
            StatPipelineBinds++;
        }
        programForResources = program;
        if (Trace)
            TraceDispatch(program, groupsX, groupsY, groupsZ);
        BindResources(program, VkPipelineBindPoint.Compute);
        commands.Dispatch((int)groupsX, (int)groupsY, (int)groupsZ);
        FullBarrier(commands);
        if (Trace && traceReads++ < 6)
            foreach (var binding in program.Bindings.Where(b => b.Kind == SpirvResourceKind.StorageBuffer && b.Writable))
                if (Buffers[StorageBindings[binding.GlBinding].Buffer] is { HasStorage: true } written)
                {
                    WaitFor(RecordingSerial);
                    var words = new ReadOnlySpan<uint>(written.Storage.Mapped, (int)Math.Min(written.Size / 4, 20)).ToArray();
                    Console.Error.WriteLine($"[vk]   storage {binding.GlBinding}: {string.Join(" ", words)}");
                }
    }

    public override void MemoryBarrier(MemoryBarrierMask mask)
    {
        // Passes, transfers and dispatches are already separated by full barriers; inside a pass, end it.
        if (passActive)
            EndPass();
    }

    // ---- Defaults: what a draw reads where nothing is bound (OpenGL reads zeros) ----

    private TextureObject dummy2D = null!, dummyCube = null!, dummyArray = null!, dummy3D = null!, dummyDepth = null!, dummyUInt = null!, dummyInt = null!;
    private Allocation dummyBuffer, constantAttribute;
    private VkBufferView dummyTexelView, dummyTexelViewUInt, dummyTexelViewInt;

    private void InitializeDefaults()
    {
        dummyBuffer = AllocateBuffer(256);
        new Span<byte>(dummyBuffer.Mapped, 256).Clear();
        constantAttribute = AllocateBuffer(16);
        *(Brutal.Numerics.float4*)constantAttribute.Mapped = new Brutal.Numerics.float4(0, 0, 0, 1);
        dummy2D = Dummy(TextureTarget.Texture2D, GpuFormat.Rgba8, 1);
        dummyCube = Dummy(TextureTarget.CubeMap, GpuFormat.Rgba8, 6);
        dummyArray = Dummy(TextureTarget.Texture2DArray, GpuFormat.Rgba8, 1);
        dummy3D = Dummy(TextureTarget.Texture3D, GpuFormat.Rgba8, 1);
        dummyDepth = Dummy(TextureTarget.Texture2D, GpuFormat.Depth32F, 1);
        dummyUInt = Dummy(TextureTarget.Texture2D, GpuFormat.R32UI, 1);
        dummyInt = Dummy(TextureTarget.Texture2D, GpuFormat.R32I, 1);
        dummyTexelView = View(VkFormat.R32G32B32A32SFloat);
        dummyTexelViewUInt = View(VkFormat.R32UInt);
        dummyTexelViewInt = View(VkFormat.R32SInt);

        VkBufferView View(VkFormat format)
        {
            var info = new VkBufferViewCreateInfo { Buffer = dummyBuffer.Buffer, Format = format, Offset = new ByteSize64((ulong)dummyBuffer.Offset), Range = new ByteSize64(256) };
            return Device.CreateBufferView(in info, null);
        }
    }

    private TextureObject Dummy(TextureTarget target, GpuFormat format, int layers)
    {
        var texture = new TextureObject { Target = target, MinFilter = TextureFilterMode.Nearest, MagFilter = TextureFilterMode.Nearest };
        EnsureImage(texture, format, 1, 1, layers, 1);
        texture.DefinedLevels = 1;
        // Zeros everywhere.
        var commandBuffer = UploadCommands;
        var range = new VkImageSubresourceRange { AspectMask = texture.Aspect, LevelCount = 1, LayerCount = texture.Layers };
        if (texture.IsDepth)
        {
            var value = new VkClearDepthStencilValue { Depth = 1 };
            commandBuffer.ClearDepthStencilImage(texture.Image, VkImageLayout.General, &value, new ReadOnlySpan<VkImageSubresourceRange>(&range, 1));
        }
        else
        {
            var value = new VkClearColorValue();
            commandBuffer.ClearColorImage(texture.Image, VkImageLayout.General, &value, new ReadOnlySpan<VkImageSubresourceRange>(&range, 1));
        }
        return texture;
    }

    private TextureObject DummyTexture(ProgramObject.Binding binding)
    {
        if (binding.Depth)
            return dummyDepth;
        if (binding.SampledType == UniformScalar.UInt)
            return dummyUInt;
        if (binding.SampledType == UniformScalar.Int)
            return dummyInt;
        return binding.Dim switch
        {
            SpirvDim.Cube => dummyCube,
            SpirvDim.Dim3D => dummy3D,
            _ => binding.Arrayed ? dummyArray : dummy2D
        };
    }

    private void DisposeDefaults()
    {
        foreach (var texture in new[] { dummy2D, dummyCube, dummyArray, dummy3D, dummyDepth, dummyUInt, dummyInt })
            texture?.Destroy(this);
        foreach (var view in new[] { dummyTexelView, dummyTexelViewUInt, dummyTexelViewInt })
            if (!view.IsNull())
                Device.DestroyBufferView(view, null);
    }

    private void DisposeDraw()
    {
        foreach (var pipeline in pipelines.Values.Concat(computePipelines.Values))
            Device.DestroyPipeline(pipeline, null);
        pipelines.Clear();
        computePipelines.Clear();
        foreach (var framebuffer in framebufferObjects.Values)
            Device.DestroyFramebuffer(framebuffer, null);
        framebufferObjects.Clear();
        foreach (var pass in renderPasses.Values)
            Device.DestroyRenderPass(pass, null);
        renderPasses.Clear();
        foreach (var sampler in samplers.Values)
            Device.DestroySampler(sampler, null);
        samplers.Clear();
    }
}
