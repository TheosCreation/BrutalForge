using Brutal;
using Brutal.VulkanApi;

namespace BrutalForge.Graphics.Vulkan;

/// <summary>
/// Copies the window's colour image into a swapchain image with one full-screen triangle. Compared with a blit, the pass
/// never loads the swapchain image (tile-based GPUs only write it) and it can turn the picture: the swapchain then takes
/// the display's own orientation, so the compositor does not rotate it (phones in landscape). OpenGL's bottom-first rows
/// are flipped here too.
/// </summary>
internal sealed unsafe class VulkanPresenter(VulkanGpu gpu) : IDisposable
{
    private const string VertexSource = """
        #version 450
        layout(location = 0) out vec2 uv;
        void main()
        {
            vec2 corner = vec2((gl_VertexIndex << 1) & 2, gl_VertexIndex & 2);
            gl_Position = vec4(corner * 2.0 - 1.0, 0.0, 1.0);
            // corner is the position in the swapchain image (0..1 over the screen, rows from the top).
        #if defined(ROTATE_90)
            uv = vec2(corner.y, corner.x);
        #elif defined(ROTATE_180)
            uv = vec2(1.0 - corner.x, corner.y);
        #elif defined(ROTATE_270)
            uv = vec2(1.0 - corner.y, 1.0 - corner.x);
        #else
            uv = vec2(corner.x, 1.0 - corner.y);
        #endif
        }
        """;

    private const string FragmentSource = """
        #version 450
        layout(location = 0) in vec2 uv;
        layout(location = 0) out vec4 color;
        layout(binding = 0) uniform sampler2D picture;
        void main() { color = texture(picture, uv); }
        """;

    private VkRenderPass pass;
    private VkFormat passFormat;
    private VkDescriptorSetLayout setLayout;
    private VkPipelineLayout layout;
    private VkDescriptorPool pool;
    private VkSampler nearest, linear;
    private readonly Dictionary<(VkFormat Format, VkSurfaceTransformFlagsKHR Transform), VkPipeline> pipelines = [];
    private readonly Dictionary<(ulong View, bool Linear), VkDescriptorSet> sets = [];
    private VkImageView[] views = [];
    private VkFramebuffer[] framebuffers = [];

    private Device Device => gpu.Device;

    /// <summary>The swapchain was (re)made: views and framebuffers for its images.</summary>
    public void SwapchainChanged(VkImage[] images, VkFormat format, VkExtent2D extent)
    {
        DestroyTargets();
        EnsureShared(format);
        views = new VkImageView[images.Length];
        framebuffers = new VkFramebuffer[images.Length];
        for (var i = 0; i < images.Length; i++)
        {
            var viewInfo = new VkImageViewCreateInfo
            {
                Image = images[i],
                ViewType = VkImageViewType._2D,
                Format = format,
                SubresourceRange = new VkImageSubresourceRange { AspectMask = VkImageAspectFlags.ColorBit, LevelCount = 1, LayerCount = 1 }
            };
            views[i] = Device.CreateImageView(in viewInfo, null);
            var view = views[i];
            var framebufferInfo = new VkFramebufferCreateInfo { RenderPass = pass, AttachmentCount = 1, Attachments = &view, Width = extent.Width, Height = extent.Height, Layers = 1 };
            framebuffers[i] = Device.CreateFramebuffer(in framebufferInfo, null);
        }
    }

    private void EnsureShared(VkFormat format)
    {
        if (!pass.IsNull() && passFormat == format)
            return;
        if (!pass.IsNull())
        {
            foreach (var pipeline in pipelines.Values)
                Device.DestroyPipeline(pipeline, null);
            pipelines.Clear();
            Device.DestroyRenderPass(pass, null);
        }
        passFormat = format;
        var attachment = new VkAttachmentDescription
        {
            Format = format,
            Samples = VkSampleCountFlags._1Bit,
            LoadOp = VkAttachmentLoadOp.DontCare,
            StoreOp = VkAttachmentStoreOp.Store,
            StencilLoadOp = VkAttachmentLoadOp.DontCare,
            StencilStoreOp = VkAttachmentStoreOp.DontCare,
            InitialLayout = VkImageLayout.Undefined,
            FinalLayout = VkImageLayout.PresentSrcKHR
        };
        var reference = new VkAttachmentReference { Attachment = 0, Layout = VkImageLayout.ColorAttachmentOptimal };
        var subpass = new VkSubpassDescription { PipelineBindPoint = VkPipelineBindPoint.Graphics, ColorAttachmentCount = 1, ColorAttachments = &reference };
        // The image is written once the acquire semaphore (waited for at colour output) says the compositor let go of it.
        var dependency = new VkSubpassDependency
        {
            SrcSubpass = -1,
            DstSubpass = 0,
            SrcStageMask = VkPipelineStageFlags.ColorAttachmentOutputBit,
            DstStageMask = VkPipelineStageFlags.ColorAttachmentOutputBit,
            SrcAccessMask = 0,
            DstAccessMask = VkAccessFlags.ColorAttachmentWriteBit
        };
        var info = new VkRenderPassCreateInfo { AttachmentCount = 1, Attachments = &attachment, SubpassCount = 1, Subpasses = &subpass, DependencyCount = 1, Dependencies = &dependency };
        pass = Device.CreateRenderPass(in info, null);
        if (!layout.IsNull())
            return;
        var binding = new VkDescriptorSetLayoutBinding
        {
            Binding = 0, DescriptorType = VkDescriptorType.CombinedImageSampler, DescriptorCount = 1, StageFlags = VkShaderStageFlags.FragmentBit
        };
        var setInfo = new VkDescriptorSetLayoutCreateInfo { BindingCount = 1, Bindings = &binding };
        setLayout = Device.CreateDescriptorSetLayout(in setInfo, null);
        var set = setLayout;
        var layoutInfo = new VkPipelineLayoutCreateInfo { SetLayoutCount = 1, SetLayouts = &set };
        layout = Device.CreatePipelineLayout(in layoutInfo, null);
        nearest = CreateSampler(VkFilter.Nearest);
        linear = CreateSampler(VkFilter.Linear);
    }

    private VkSampler CreateSampler(VkFilter filter)
    {
        var info = new VkSamplerCreateInfo
        {
            MinFilter = filter, MagFilter = filter, MipmapMode = VkSamplerMipmapMode.Nearest,
            AddressModeU = VkSamplerAddressMode.ClampToEdge, AddressModeV = VkSamplerAddressMode.ClampToEdge, AddressModeW = VkSamplerAddressMode.ClampToEdge,
            MaxLod = 0
        };
        return Device.CreateSampler(in info, null);
    }

    private VkPipeline Pipeline(VkSurfaceTransformFlagsKHR transform)
    {
        if (pipelines.TryGetValue((passFormat, transform), out var pipeline))
            return pipeline;
        var define = transform switch
        {
            VkSurfaceTransformFlagsKHR.Rotate90BitKHR => "#define ROTATE_90\n",
            VkSurfaceTransformFlagsKHR.Rotate180BitKHR => "#define ROTATE_180\n",
            VkSurfaceTransformFlagsKHR.Rotate270BitKHR => "#define ROTATE_270\n",
            _ => ""
        };
        var spirv = SpirvCompiler.Compile([(ShaderType.Vertex, VertexSource.Replace("#version 450\n", "#version 450\n" + define)), (ShaderType.Fragment, FragmentSource)]);
        var modules = new VkShaderModule[2];
        for (var i = 0; i < 2; i++)
            fixed (uint* words = spirv[i])
            {
                var moduleInfo = new VkShaderModuleCreateInfo { CodeSize = new ByteSize64((ulong)spirv[i].Length * 4), Code = (int*)words };
                modules[i] = Device.CreateShaderModule(in moduleInfo, null);
            }
        var entry = "main\0"u8;
        fixed (byte* name = entry)
        {
            var stages = stackalloc VkPipelineShaderStageCreateInfo[2];
            stages[0] = new VkPipelineShaderStageCreateInfo { Stage = VkShaderStageFlags.VertexBit, Module = modules[0], Name = name };
            stages[1] = new VkPipelineShaderStageCreateInfo { Stage = VkShaderStageFlags.FragmentBit, Module = modules[1], Name = name };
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
                Layout = layout, RenderPass = pass, Subpass = 0, BasePipelineIndex = -1
            };
            Span<VkPipeline> created = stackalloc VkPipeline[1];
            var result = Device.CreateGraphicsPipelines(default, new ReadOnlySpan<VkGraphicsPipelineCreateInfo>(&info, 1), null, created);
            foreach (var module in modules)
                Device.DestroyShaderModule(module, null);
            if (result != VkResult.Success)
                throw new InvalidOperationException($"The Vulkan present pipeline could not be created ({result}).");
            return pipelines[(passFormat, transform)] = created[0];
        }
    }

    private VkDescriptorSet Set(VkImageView view, bool filtered)
    {
        if (sets.TryGetValue(((ulong)view.VkHandle, filtered), out var set))
            return set;
        if (pool.IsNull() || sets.Count >= 16)
        {
            // Only when the window's image was remade (resizes): wait until no frame uses the old sets.
            if (!pool.IsNull())
            {
                Device.WaitIdle();
                Device.DestroyDescriptorPool(pool, null);
            }
            sets.Clear();
            var size = new VkDescriptorPoolSize { Type = VkDescriptorType.CombinedImageSampler, DescriptorCount = 16 };
            var poolInfo = new VkDescriptorPoolCreateInfo { MaxSets = 16, PoolSizeCount = 1, PoolSizes = &size };
            pool = Device.CreateDescriptorPool(in poolInfo, null);
        }
        var target = setLayout;
        var allocate = new VkDescriptorSetAllocateInfo { DescriptorPool = pool, DescriptorSetCount = 1, SetLayouts = &target };
        if (Device.PInvoke.vkAllocateDescriptorSets.Invoke(Device.Handle, &allocate, &set) != VkResult.Success)
            throw new InvalidOperationException("The Vulkan present descriptor set could not be allocated.");
        var image = new VkDescriptorImageInfo { Sampler = filtered ? linear : nearest, ImageView = view, ImageLayout = VkImageLayout.General };
        var write = new VkWriteDescriptorSet { DstSet = set, DstBinding = 0, DescriptorCount = 1, DescriptorType = VkDescriptorType.CombinedImageSampler, ImageInfo = &image };
        Device.UpdateDescriptorSets(new ReadOnlySpan<VkWriteDescriptorSet>(&write, 1), []);
        return sets[((ulong)view.VkHandle, filtered)] = set;
    }

    /// <summary>Records the copy of <paramref name="source"/> into swapchain image <paramref name="index"/>.</summary>
    public void Record(Brutal.VulkanApi.CommandBuffer commands, TextureObject source, int index, VkExtent2D extent, VkSurfaceTransformFlagsKHR transform)
    {
        var quarterTurn = transform is VkSurfaceTransformFlagsKHR.Rotate90BitKHR or VkSurfaceTransformFlagsKHR.Rotate270BitKHR;
        var (width, height) = quarterTurn ? (extent.Height, extent.Width) : (extent.Width, extent.Height);
        var filtered = source.Width != width || source.Height != height;
        var pipeline = Pipeline(transform);
        var set = Set(gpu.SampleView(source), filtered);
        var begin = new VkRenderPassBeginInfo { RenderPass = pass, Framebuffer = framebuffers[index], RenderArea = new VkRect2D(extent.Width, extent.Height) };
        commands.BeginRenderPass(in begin, VkSubpassContents.Inline);
        commands.BindPipeline(VkPipelineBindPoint.Graphics, pipeline);
        var vk = new VkViewport { Width = extent.Width, Height = extent.Height, MinDepth = 0, MaxDepth = 1 };
        commands.SetViewport(0, new ReadOnlySpan<VkViewport>(&vk, 1));
        var scissor = new VkRect2D(extent.Width, extent.Height);
        commands.SetScissor(0, new ReadOnlySpan<VkRect2D>(&scissor, 1));
        commands.BindDescriptorSets(VkPipelineBindPoint.Graphics, layout, 0, new ReadOnlySpan<VkDescriptorSet>(&set, 1), []);
        commands.Draw(3, 1, 0, 0);
        commands.EndRenderPass();
    }

    /// <summary>Destroys the views and framebuffers of the swapchain's images (before the swapchain goes).</summary>
    public void DestroyTargets()
    {
        foreach (var framebuffer in framebuffers)
            Device.DestroyFramebuffer(framebuffer, null);
        foreach (var view in views)
            Device.DestroyImageView(view, null);
        framebuffers = [];
        views = [];
    }

    public void Dispose()
    {
        DestroyTargets();
        foreach (var pipeline in pipelines.Values)
            Device.DestroyPipeline(pipeline, null);
        pipelines.Clear();
        if (!pool.IsNull())
            Device.DestroyDescriptorPool(pool, null);
        if (!pass.IsNull())
            Device.DestroyRenderPass(pass, null);
        if (!layout.IsNull())
            Device.DestroyPipelineLayout(layout, null);
        if (!setLayout.IsNull())
            Device.DestroyDescriptorSetLayout(setLayout, null);
        if (!nearest.IsNull())
            Device.DestroySampler(nearest, null);
        if (!linear.IsNull())
            Device.DestroySampler(linear, null);
        pool = default;
        pass = default;
        layout = default;
        setLayout = default;
        nearest = linear = default;
    }
}
