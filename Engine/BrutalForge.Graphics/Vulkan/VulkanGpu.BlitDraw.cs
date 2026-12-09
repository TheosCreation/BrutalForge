using Brutal;
using Brutal.VulkanApi;

namespace BrutalForge.Graphics.Vulkan;

/// <summary>
/// Colour blits into a framebuffer drawn as one textured triangle inside its render pass, instead of a transfer. Scaling a
/// low-resolution frame up to the window then shares the window's pass with the overlays drawn after it: on tile-based
/// GPUs (phones) a transfer blit is a pass of its own, and the next pass has to load what it wrote.
/// </summary>
internal sealed unsafe partial class VulkanGpu
{
    private const string BlitVertexSource = """
        #version 450
        layout(push_constant) uniform Rect { vec4 source; } rect;
        layout(location = 0) out vec2 uv;
        void main()
        {
            vec2 corner = vec2((gl_VertexIndex << 1) & 2, gl_VertexIndex & 2);
            gl_Position = vec4(corner * 2.0 - 1.0, 0.0, 1.0);
            uv = rect.source.xy + corner * rect.source.zw;
        }
        """;

    private const string BlitFragmentSource = """
        #version 450
        layout(location = 0) in vec2 uv;
        layout(location = 0) out vec4 color;
        layout(binding = 0) uniform sampler2D picture;
        void main() { color = texture(picture, uv); }
        """;

    /// <summary>BRUTALFORGE_VULKAN_TRANSFER_BLIT=1 keeps every blit a transfer (for comparisons).</summary>
    private static readonly bool TransferBlitsOnly = Environment.GetEnvironmentVariable("BRUTALFORGE_VULKAN_TRANSFER_BLIT") == "1";
    private VkDescriptorSetLayout blitSetLayout;
    private VkPipelineLayout blitLayout;
    private VkSampler blitNearest, blitLinear;
    private VkShaderModule blitVertex, blitFragment;
    private readonly Dictionary<nint, VkPipeline> blitPipelines = [];
    private readonly Dictionary<(ulong View, bool Linear), VkDescriptorSet> blitSets = [];

    /// <summary>Draws a colour blit when it can: one colour target, a plain 2D source that is not the target, rectangles
    /// that do not mirror the destination.</summary>
    private bool TryBlitDraw(PassTarget destination, TextureObject source, int sourceLevel, int sourceLayer,
        int srcX0, int srcY0, int srcX1, int srcY1, int dstX0, int dstY0, int dstX1, int dstY1, bool linear)
    {
        if (TransferBlitsOnly || destination.ColorCount != 1 || destination.Colors[0] is not { } color || source.Image.IsNull() || color.Image.IsNull()
            || source.IsDepth || ReferenceEquals(source, color) || sourceLevel != 0 || sourceLayer != 0
            || source.Target != TextureTarget.Texture2D || source.Layers != 1
            || dstX1 <= dstX0 || dstY1 <= dstY0 || srcX1 == srcX0 || srcY1 == srcY0
            || !Supports(source.VkFormat, VkFormatFeatureFlags.SampledImageBit)
            // Blits copy texels as stored; a sampled view applies the texture's swizzle.
            || source.Swizzle is not [TextureSwizzle.Red, TextureSwizzle.Green, TextureSwizzle.Blue, TextureSwizzle.Alpha])
            return false;
        EnsurePass();
        if (!passActive)
            return false;
        var filtered = linear && Supports(source.VkFormat, VkFormatFeatureFlags.SampledImageFilterLinearBit);
        var pipeline = BlitPipeline(activePass);
        commands.BindPipeline(VkPipelineBindPoint.Graphics, pipeline);
        boundPipeline = pipeline;
        var viewport = new VkViewport { X = dstX0, Y = dstY0, Width = dstX1 - dstX0, Height = dstY1 - dstY0, MinDepth = 0, MaxDepth = 1 };
        commands.SetViewport(0, new ReadOnlySpan<VkViewport>(&viewport, 1));
        var scissor = new VkRect2D { Extent = new VkExtent2D(activeTarget!.Width, activeTarget.Height) };
        commands.SetScissor(0, new ReadOnlySpan<VkRect2D>(&scissor, 1));
        passViewport = passScissor = (-1, -1, -1, -1);
        // Rows stay in OpenGL's order in both images, so the source rectangle maps straight onto the destination's.
        float width = Math.Max(1, source.Width), height = Math.Max(1, source.Height);
        var rect = stackalloc float[4] { srcX0 / width, srcY0 / height, (srcX1 - srcX0) / width, (srcY1 - srcY0) / height };
        Device.PInvoke.vkCmdPushConstants.Invoke(commands.Handle, blitLayout, VkShaderStageFlags.VertexBit, 0, 16, rect);
        var set = BlitSet(source, filtered);
        commands.BindDescriptorSets(VkPipelineBindPoint.Graphics, blitLayout, 0, new ReadOnlySpan<VkDescriptorSet>(&set, 1), []);
        boundGraphicsSet = default;
        boundGraphicsLayout = default;
        commands.Draw(3, 1, 0, 0);
        StatDraws++;
        source.LastUse = color.LastUse = RecordingSerial;
        return true;
    }

    private void EnsureBlitShared()
    {
        if (!blitLayout.IsNull())
            return;
        var binding = new VkDescriptorSetLayoutBinding
        {
            Binding = 0, DescriptorType = VkDescriptorType.CombinedImageSampler, DescriptorCount = 1, StageFlags = VkShaderStageFlags.FragmentBit
        };
        var setInfo = new VkDescriptorSetLayoutCreateInfo { BindingCount = 1, Bindings = &binding };
        blitSetLayout = Device.CreateDescriptorSetLayout(in setInfo, null);
        var setLayout = blitSetLayout;
        var range = new VkPushConstantRange { StageFlags = VkShaderStageFlags.VertexBit, Offset = new ByteSize32(0), Size = new ByteSize32(16) };
        var layoutInfo = new VkPipelineLayoutCreateInfo { SetLayoutCount = 1, SetLayouts = &setLayout, PushConstantRangeCount = 1, PushConstantRanges = &range };
        blitLayout = Device.CreatePipelineLayout(in layoutInfo, null);
        VkSampler CreateSampler(VkFilter filter)
        {
            var info = new VkSamplerCreateInfo
            {
                MinFilter = filter, MagFilter = filter, MipmapMode = VkSamplerMipmapMode.Nearest,
                AddressModeU = VkSamplerAddressMode.ClampToEdge, AddressModeV = VkSamplerAddressMode.ClampToEdge, AddressModeW = VkSamplerAddressMode.ClampToEdge,
                MaxLod = 0
            };
            return Device.CreateSampler(in info, null);
        }
        blitNearest = CreateSampler(VkFilter.Nearest);
        blitLinear = CreateSampler(VkFilter.Linear);
        var spirv = SpirvCompiler.Compile([(ShaderType.Vertex, BlitVertexSource), (ShaderType.Fragment, BlitFragmentSource)]);
        VkShaderModule Module(uint[] words)
        {
            fixed (uint* code = words)
            {
                var info = new VkShaderModuleCreateInfo { CodeSize = new ByteSize64((ulong)words.Length * 4), Code = (int*)code };
                return Device.CreateShaderModule(in info, null);
            }
        }
        blitVertex = Module(spirv[0]);
        blitFragment = Module(spirv[1]);
    }

    private VkPipeline BlitPipeline(VkRenderPass pass)
    {
        if (blitPipelines.TryGetValue(pass.VkHandle, out var pipeline))
            return pipeline;
        EnsureBlitShared();
        var entry = "main\0"u8;
        fixed (byte* name = entry)
        {
            var stages = stackalloc VkPipelineShaderStageCreateInfo[2];
            stages[0] = new VkPipelineShaderStageCreateInfo { Stage = VkShaderStageFlags.VertexBit, Module = blitVertex, Name = name };
            stages[1] = new VkPipelineShaderStageCreateInfo { Stage = VkShaderStageFlags.FragmentBit, Module = blitFragment, Name = name };
            var vertexInput = new VkPipelineVertexInputStateCreateInfo();
            var assembly = new VkPipelineInputAssemblyStateCreateInfo { Topology = VkPrimitiveTopology.TriangleList };
            var viewport = new VkPipelineViewportStateCreateInfo { ViewportCount = 1, ScissorCount = 1 };
            var raster = new VkPipelineRasterizationStateCreateInfo { PolygonMode = VkPolygonMode.Fill, CullMode = VkCullModeFlags.None, LineWidth = 1 };
            var multisample = new VkPipelineMultisampleStateCreateInfo { RasterizationSamples = VkSampleCountFlags._1Bit };
            var depth = new VkPipelineDepthStencilStateCreateInfo();
            var attachment = new VkPipelineColorBlendAttachmentState
            {
                ColorWriteMask = VkColorComponentFlags.RBit | VkColorComponentFlags.GBit | VkColorComponentFlags.BBit | VkColorComponentFlags.ABit
            };
            var blend = new VkPipelineColorBlendStateCreateInfo { AttachmentCount = 1, Attachments = &attachment };
            var dynamicStates = stackalloc VkDynamicState[2] { VkDynamicState.Viewport, VkDynamicState.Scissor };
            var dynamic = new VkPipelineDynamicStateCreateInfo { DynamicStateCount = 2, DynamicStates = dynamicStates };
            var info = new VkGraphicsPipelineCreateInfo
            {
                StageCount = 2, Stages = stages,
                VertexInputState = &vertexInput, InputAssemblyState = &assembly, ViewportState = &viewport,
                RasterizationState = &raster, MultisampleState = &multisample, DepthStencilState = &depth,
                ColorBlendState = &blend, DynamicState = &dynamic,
                Layout = blitLayout, RenderPass = pass, Subpass = 0, BasePipelineIndex = -1
            };
            Span<VkPipeline> created = stackalloc VkPipeline[1];
            var result = Device.CreateGraphicsPipelines(pipelineCache, new ReadOnlySpan<VkGraphicsPipelineCreateInfo>(&info, 1), null, created);
            if (result != VkResult.Success)
                throw new InvalidOperationException($"The Vulkan blit pipeline could not be created ({result}).");
            return blitPipelines[pass.VkHandle] = created[0];
        }
    }

    private VkDescriptorSet BlitSet(TextureObject source, bool linear)
    {
        var view = SampleView(source);
        if (descriptorCacheGeneration != DescriptorGeneration || cachedDescriptorSets >= MaxCachedDescriptorSets)
            FlushDescriptorSets();
        if (blitSets.TryGetValue(((ulong)view.VkHandle, linear), out var set))
            return set;
        set = AllocateDescriptorSet(blitSetLayout);
        var image = new VkDescriptorImageInfo { Sampler = linear ? blitLinear : blitNearest, ImageView = view, ImageLayout = VkImageLayout.General };
        var write = new VkWriteDescriptorSet { DstSet = set, DstBinding = 0, DescriptorCount = 1, DescriptorType = VkDescriptorType.CombinedImageSampler, ImageInfo = &image };
        Device.UpdateDescriptorSets(new ReadOnlySpan<VkWriteDescriptorSet>(&write, 1), []);
        return blitSets[((ulong)view.VkHandle, linear)] = set;
    }

    private void DisposeBlitDraw()
    {
        foreach (var pipeline in blitPipelines.Values)
            Device.DestroyPipeline(pipeline, null);
        blitPipelines.Clear();
        if (blitLayout.IsNull())
            return;
        Device.DestroyShaderModule(blitVertex, null);
        Device.DestroyShaderModule(blitFragment, null);
        Device.DestroySampler(blitNearest, null);
        Device.DestroySampler(blitLinear, null);
        Device.DestroyPipelineLayout(blitLayout, null);
        Device.DestroyDescriptorSetLayout(blitSetLayout, null);
        blitLayout = default;
    }
}
