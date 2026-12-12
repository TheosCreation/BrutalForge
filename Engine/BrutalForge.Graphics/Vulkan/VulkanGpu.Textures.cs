using Brutal;
using Brutal.VulkanApi;

namespace BrutalForge.Graphics.Vulkan;

/// <summary>An OpenGL-style texture (or renderbuffer): its Vulkan image, views and sampling parameters.</summary>
internal sealed class TextureObject
{
    public TextureTarget Target;
    public GpuFormat Format;
    public VkFormat VkFormat;
    public VkImageAspectFlags Aspect;
    public bool IsDepth, IsRenderbuffer;
    /// <summary>The texture is bound as a storage image (<see cref="VulkanGpu.BindImageTexture"/>); only then does its image get
    /// storage usage, which on tile-based GPUs (Mali) turns off framebuffer compression.</summary>
    public bool WantsStorage, HasStorageUsage;
    /// <summary>Nothing needs this image's current contents: the next render pass into it does not load them.</summary>
    public bool ContentsUndefined;
    public int Width, Height, Depth = 1, Layers = 1, Levels;
    public int DefinedLevels;
    public VkImage Image;
    public Allocation Memory;
    /// <summary>Bumped when the image is replaced, so cached framebuffers and views are not reused.</summary>
    public int Version;
    public ulong LastUse;
    public VkImageView SampleView;
    public readonly Dictionary<(int Level, int Layer), VkImageView> AttachmentViews = [];
    public readonly Dictionary<(int Level, int Layer, bool Layered), VkImageView> StorageViews = [];
    // Sampling parameters.
    public TextureFilterMode MinFilter = TextureFilterMode.NearestMipmapLinear, MagFilter = TextureFilterMode.Linear;
    public TextureWrap WrapS = TextureWrap.Repeat, WrapT = TextureWrap.Repeat, WrapR = TextureWrap.Repeat;
    public TextureCompareMode CompareMode;
    public CompareFunc CompareFunc = CompareFunc.LessEqual;
    public int BaseLevel, MaxLevel = 1000;
    public float MinLod = -1000, MaxLod = 1000, LodBias, Anisotropy = 1;
    public TextureSwizzle[] Swizzle = [TextureSwizzle.Red, TextureSwizzle.Green, TextureSwizzle.Blue, TextureSwizzle.Alpha];
    /// <summary>Bumped when a sampling parameter changes, so <see cref="VulkanGpu.Sampler"/> finds the sampler again.</summary>
    public int ParameterVersion;
    /// <summary>The sampler last found for these parameters, levels and format (draws look it up per texture they read).</summary>
    public VkSampler CachedSampler;
    public int CachedSamplerVersion = -1, CachedSamplerLevels;
    public VkFormat CachedSamplerFormat;
    // Texture buffers.
    public uint Buffer;
    public GpuFormat BufferFormat;

    public bool IsCube => Target == TextureTarget.CubeMap;
    public bool HasImage => !Image.IsNull();

    public void Destroy(VulkanGpu gpu)
    {
        var device = gpu.Device;
        var views = AttachmentViews.Values.Concat(StorageViews.Values).Append(SampleView).Where(view => !view.IsNull()).ToArray();
        var image = Image;
        var memory = Memory;
        AttachmentViews.Clear();
        StorageViews.Clear();
        SampleView = default;
        Image = default;
        Memory = default;
        if (!image.IsNull())
            gpu.AttachmentGeneration++;
        gpu.Defer(() =>
        {
            foreach (var view in views)
                device.DestroyImageView(view, null);
            if (views.Length > 0)
                gpu.DescriptorGeneration++;
            if (!image.IsNull())
                device.DestroyImage(image, null);
        });
        gpu.FreeLater(memory);
        Version++;
    }
}

/// <summary>A sampler object (<see cref="Gpu.BindSampler"/>); none are created through the API today, so unbinding is all
/// that is supported.</summary>
internal sealed class SamplerObject;

internal sealed unsafe partial class VulkanGpu
{
    private readonly Dictionary<VkFormat, VkFormatProperties> formatProperties = [];
    private VkFormat depthFormat, depthStencilFormat;

    private VkFormatProperties FormatProperties(VkFormat format)
    {
        if (!formatProperties.TryGetValue(format, out var properties))
            formatProperties[format] = properties = Physical.GetFormatProperties(format);
        return properties;
    }

    private bool Supports(VkFormat format, VkFormatFeatureFlags features) => (FormatProperties(format).OptimalTilingFeatures & features) == features;

    private void InitializeFormats()
    {
        const VkFormatFeatureFlags depth = VkFormatFeatureFlags.DepthStencilAttachmentBit | VkFormatFeatureFlags.SampledImageBit;
        depthFormat = Supports(VkFormat.D24UNormS8UInt, depth) ? VkFormat.D24UNormS8UInt
            : Supports(VkFormat.X8D24UNormPack32, depth) ? VkFormat.X8D24UNormPack32 : VkFormat.D32SFloat;
        depthStencilFormat = Supports(VkFormat.D24UNormS8UInt, depth) ? VkFormat.D24UNormS8UInt : VkFormat.D32SFloatS8UInt;
    }

    internal bool CompressedSupported(GpuFormat format) => format switch
    {
        >= GpuFormat.Bc1Rgb and <= GpuFormat.Bc3Rgba or >= GpuFormat.Bc1SrgbRgb and <= GpuFormat.Bc3Srgb or GpuFormat.Bc4 or GpuFormat.Bc5 or GpuFormat.Bc7 or GpuFormat.Bc7Srgb
            => Features.TextureCompressionBC,
        GpuFormat.Etc2Rgb8 or GpuFormat.Etc2Rgba8 => Features.TextureCompressionETC2,
        _ => false
    };

    internal VkFormat VulkanFormat(GpuFormat format) => format switch
    {
        GpuFormat.Rgba or GpuFormat.Rgba8 or GpuFormat.Rgb or GpuFormat.Rgb8 => VkFormat.R8G8B8A8UNorm,
        GpuFormat.Srgb8Alpha8 => VkFormat.R8G8B8A8SRGB,
        GpuFormat.Rgb10A2 => VkFormat.A2B10G10R10UNormPack32,
        GpuFormat.R11G11B10F => VkFormat.B10G11R11UfloatPack32,
        GpuFormat.Red or GpuFormat.R8 => VkFormat.R8UNorm,
        GpuFormat.Rg or GpuFormat.Rg8 => VkFormat.R8G8UNorm,
        GpuFormat.R16F => VkFormat.R16SFloat,
        GpuFormat.R32F => VkFormat.R32SFloat,
        GpuFormat.Rg16F => VkFormat.R16G16SFloat,
        GpuFormat.Rg32F => VkFormat.R32G32SFloat,
        GpuFormat.R32I => VkFormat.R32SInt,
        GpuFormat.R32UI => VkFormat.R32UInt,
        GpuFormat.Rg32UI => VkFormat.R32G32UInt,
        GpuFormat.Rgba8UI => VkFormat.R8G8B8A8UInt,
        GpuFormat.Rgba32UI => VkFormat.R32G32B32A32UInt,
        GpuFormat.Rgba16F or GpuFormat.Rgb16F => VkFormat.R16G16B16A16SFloat,
        GpuFormat.Rgba32F or GpuFormat.Rgb32F => VkFormat.R32G32B32A32SFloat,
        GpuFormat.Depth16 => VkFormat.D16UNorm,
        GpuFormat.Depth24 or GpuFormat.DepthComponent => depthFormat,
        GpuFormat.Depth32F => VkFormat.D32SFloat,
        GpuFormat.Depth24Stencil8 or GpuFormat.DepthStencil => depthStencilFormat,
        GpuFormat.Depth32FStencil8 => VkFormat.D32SFloatS8UInt,
        GpuFormat.Bc1Rgb => VkFormat.Bc1RGBUNormBlock,
        GpuFormat.Bc1Rgba => VkFormat.Bc1RGBAUNormBlock,
        GpuFormat.Bc2Rgba => VkFormat.Bc2UNormBlock,
        GpuFormat.Bc3Rgba => VkFormat.Bc3UNormBlock,
        GpuFormat.Bc1SrgbRgb => VkFormat.Bc1RGBSRGBBlock,
        GpuFormat.Bc1SrgbRgba => VkFormat.Bc1RGBASRGBBlock,
        GpuFormat.Bc2Srgb => VkFormat.Bc2SRGBBlock,
        GpuFormat.Bc3Srgb => VkFormat.Bc3SRGBBlock,
        GpuFormat.Bc4 => VkFormat.Bc4UNormBlock,
        GpuFormat.Bc5 => VkFormat.Bc5UNormBlock,
        GpuFormat.Bc7 => VkFormat.Bc7UNormBlock,
        GpuFormat.Bc7Srgb => VkFormat.Bc7SRGBBlock,
        GpuFormat.Etc2Rgb8 => VkFormat.Etc2R8G8B8UNormBlock,
        GpuFormat.Etc2Rgba8 => VkFormat.Etc2R8G8B8A8UNormBlock,
        _ => VkFormat.R8G8B8A8UNorm
    };

    internal static bool IsDepthFormat(VkFormat format) => format is VkFormat.D16UNorm or VkFormat.D24UNormS8UInt or VkFormat.X8D24UNormPack32
        or VkFormat.D32SFloat or VkFormat.D32SFloatS8UInt or VkFormat.D16UNormS8UInt;
    internal static bool HasStencil(VkFormat format) => format is VkFormat.D24UNormS8UInt or VkFormat.D32SFloatS8UInt or VkFormat.D16UNormS8UInt;

    internal static bool IsCompressed(VkFormat format) => format is >= VkFormat.Bc1RGBUNormBlock and <= VkFormat.Bc7SRGBBlock
        or >= VkFormat.Etc2R8G8B8UNormBlock and <= VkFormat.EacR11G11SNormBlock;

    // ---- Objects ----

    public override GpuTexture GenTexture() => new(Textures.Add(new TextureObject()));

    public override void DeleteTexture(GpuTexture texture)
    {
        if (Textures[texture.Id] is not { } item)
            return;
        item.Destroy(this);
        Textures.Remove(texture.Id);
        for (var unit = 0; unit < TextureUnits; unit++)
            for (var slot = 0; slot < 5; slot++)
                if (UnitTextures[unit, slot] == texture.Id)
                    UnitTextures[unit, slot] = 0;
        ForgetFramebuffersOf(item);
    }

    /// <summary>
    /// Makes <paramref name="texture"/>'s image hold <paramref name="levels"/> levels of this size and format, keeping its
    /// contents when only levels are added.
    /// </summary>
    internal void EnsureImage(TextureObject texture, GpuFormat format, int width, int height, int depthOrLayers, int levels)
    {
        width = Math.Max(1, width);
        height = Math.Max(1, height);
        var vkFormat = VulkanFormat(format);
        var cube = texture.Target == TextureTarget.CubeMap;
        var volume = texture.Target == TextureTarget.Texture3D;
        var layers = cube ? 6 : volume ? 1 : Math.Max(1, depthOrLayers);
        var depth = volume ? Math.Max(1, depthOrLayers) : 1;
        if (!texture.Image.IsNull() && texture.VkFormat == vkFormat && texture.Width == width && texture.Height == height
            && texture.Layers == layers && texture.Depth == depth && texture.Levels >= levels && (texture.HasStorageUsage || !texture.WantsStorage))
            return;
        levels = Math.Max(levels, texture.VkFormat == vkFormat && texture.Width == width && texture.Height == height ? texture.Levels : 0);
        var keep = !texture.Image.IsNull() && texture.VkFormat == vkFormat && texture.Width == width && texture.Height == height
            && texture.Layers == layers && texture.Depth == depth ? texture : null;
        (VkImage Image, Allocation Memory, VkImageView[] Views, int Levels)? old = keep == null ? null : (Image: texture.Image, Memory: texture.Memory, Views: texture.AttachmentViews.Values.Concat(texture.StorageViews.Values).Append(texture.SampleView).ToArray(), Levels: texture.Levels);
        if (keep == null)
            texture.Destroy(this);
        else
        {
            texture.AttachmentViews.Clear();
            texture.StorageViews.Clear();
            texture.SampleView = default;
            texture.Version++;
        }
        var isDepth = IsDepthFormat(vkFormat);
        var usage = VkImageUsageFlags.TransferSrcBit | VkImageUsageFlags.TransferDstBit | VkImageUsageFlags.SampledBit;
        if (isDepth)
            usage |= VkImageUsageFlags.DepthStencilAttachmentBit;
        else if (!IsCompressed(vkFormat))
        {
            if (Supports(vkFormat, VkFormatFeatureFlags.ColorAttachmentBit))
                usage |= VkImageUsageFlags.ColorAttachmentBit;
            if (texture.WantsStorage && Supports(vkFormat, VkFormatFeatureFlags.StorageImageBit))
                usage |= VkImageUsageFlags.StorageBit;
        }
        var info = new VkImageCreateInfo
        {
            Flags = cube ? VkImageCreateFlags.CubeCompatibleBit : 0,
            ImageType = volume ? VkImageType._3D : VkImageType._2D,
            Format = vkFormat,
            Extent = new VkExtent3D(width, height, depth),
            MipLevels = levels,
            ArrayLayers = layers,
            Samples = VkSampleCountFlags._1Bit,
            Tiling = VkImageTiling.Optimal,
            Usage = usage,
            SharingMode = VkSharingMode.Exclusive,
            InitialLayout = VkImageLayout.Undefined
        };
        var image = Device.CreateImage(in info, null);
        var memory = AllocateImage(Device.GetImageMemoryRequirements(image));
        Device.BindImageMemory(image, memory.Block!.Memory, new ByteSize64((ulong)memory.Offset));
        texture.Image = image;
        texture.Memory = memory;
        texture.Format = format;
        texture.VkFormat = vkFormat;
        texture.IsDepth = isDepth;
        texture.HasStorageUsage = (usage & VkImageUsageFlags.StorageBit) != 0;
        texture.Aspect = isDepth ? VkImageAspectFlags.DepthBit | (HasStencil(vkFormat) ? VkImageAspectFlags.StencilBit : 0) : VkImageAspectFlags.ColorBit;
        texture.Width = width;
        texture.Height = height;
        texture.Depth = depth;
        texture.Layers = layers;
        texture.Levels = levels;
        texture.Version++;
        AttachmentGeneration++;
        // Images live in the general layout. A new image is used first by this submission, so the upload buffer can do it.
        var barrier = ImageBarrier(texture, VkImageLayout.Undefined, VkImageLayout.General);
        var upload = old == null && texture.LastUse != RecordingSerial;
        var target = upload ? UploadCommands : OutsidePass();
        target.PipelineBarrier(VkPipelineStageFlags.AllCommandsBit, VkPipelineStageFlags.AllCommandsBit, 0, [], [], new ReadOnlySpan<VkImageMemoryBarrier>(&barrier, 1));
        if (old is { } previous)
        {
            // Copy the levels that existed into the new image, in order with what drew into them.
            var copyTarget = OutsidePass();
            var copies = Math.Min(previous.Levels, levels);
            var regions = stackalloc VkImageCopy[copies];
            for (var level = 0; level < copies; level++)
            {
                var layersPerLevel = new VkImageSubresourceLayers { AspectMask = texture.Aspect, MipLevel = level, LayerCount = layers };
                regions[level] = new VkImageCopy
                {
                    SrcSubresource = layersPerLevel,
                    DstSubresource = layersPerLevel,
                    Extent = new VkExtent3D(Math.Max(1, width >> level), Math.Max(1, height >> level), Math.Max(1, depth >> level))
                };
            }
            copyTarget.CopyImage(previous.Image, VkImageLayout.General, image, VkImageLayout.General, new ReadOnlySpan<VkImageCopy>(regions, copies));
            FullBarrier(copyTarget);
            var device = Device;
            Defer(() =>
            {
                foreach (var view in previous.Views.Where(view => !view.IsNull()))
                    device.DestroyImageView(view, null);
                DescriptorGeneration++;
                device.DestroyImage(previous.Image, null);
            });
            FreeLater(previous.Memory);
        }
        if (!upload)
            texture.LastUse = RecordingSerial;
        ForgetFramebuffersOf(texture);
    }

    internal static VkImageMemoryBarrier ImageBarrier(TextureObject texture, VkImageLayout from, VkImageLayout to) => new()
    {
        SrcAccessMask = VkAccessFlags.MemoryWriteBit,
        DstAccessMask = VkAccessFlags.MemoryReadBit | VkAccessFlags.MemoryWriteBit,
        OldLayout = from,
        NewLayout = to,
        SrcQueueFamilyIndex = -1,
        DstQueueFamilyIndex = -1,
        Image = texture.Image,
        SubresourceRange = new VkImageSubresourceRange { AspectMask = texture.Aspect, LevelCount = texture.Levels, LayerCount = texture.Layers }
    };

    private static int FullChain(int width, int height, int depth = 1) => 1 + (int)Math.Floor(Math.Log2(Math.Max(Math.Max(width, height), depth)));

    private static int Layer(TextureTarget target) => target is >= TextureTarget.CubeMapPositiveX and <= TextureTarget.CubeMapNegativeZ
        ? (int)(target - TextureTarget.CubeMapPositiveX) : 0;

    /// <summary>Starts a copy into <paramref name="texture"/>, in recording order when the texture was already used.</summary>
    private Brutal.VulkanApi.CommandBuffer CopyCommands(TextureObject texture)
        => texture.LastUse == RecordingSerial ? OutsidePass() : UploadCommands;

    private void AfterCopy(TextureObject texture, Brutal.VulkanApi.CommandBuffer commandBuffer)
    {
        if (!Current.UploadBegun || commandBuffer.Handle.VkHandle != Current.Upload.Handle.VkHandle)
            FullBarrier(commandBuffer);
        texture.LastUse = RecordingSerial;
    }

    // ---- Uploads ----

    public override void TexImage2D(TextureTarget target, int level, GpuFormat internalFormat, int width, int height, PixelLayout format, PixelType type, void* pixels)
    {
        if (BoundTexture(target) is not { } texture)
            return;
        if (texture.Target == 0)
            texture.Target = target;
        var data = UnpackSource(pixels);
        if (level == 0)
        {
            // Uploaded textures get a full mip chain up front (they are usually mipmapped); render targets one level until
            // GenerateMipmap asks for more.
            var levels = data != null ? FullChain(width, height) : 1;
            if (texture.Image.IsNull() || texture.Width != width || texture.Height != height || texture.VkFormat != VulkanFormat(internalFormat))
            {
                EnsureImage(texture, internalFormat, width, height, 1, Math.Max(levels, texture.IsCube && !texture.Image.IsNull() ? texture.Levels : 1));
                texture.DefinedLevels = 1;
            }
        }
        else if (texture.Image.IsNull())
            return;
        else if (level >= texture.Levels)
            EnsureImage(texture, texture.Format, texture.Width, texture.Height, texture.IsCube ? 6 : texture.Layers, FullChain(texture.Width, texture.Height));
        texture.DefinedLevels = Math.Max(texture.DefinedLevels, level + 1);
        if (data != null)
            Upload(texture, level, Layer(target), 0, 0, 0, width, height, 1, format, type, data);
    }

    public override void TexImage3D(TextureTarget target, int level, GpuFormat internalFormat, int width, int height, int depth, PixelLayout format, PixelType type, void* pixels)
    {
        if (BoundTexture(target) is not { } texture)
            return;
        if (texture.Target == 0)
            texture.Target = target;
        var data = UnpackSource(pixels);
        if (level == 0)
            EnsureImage(texture, internalFormat, width, height, depth, Math.Max(1, data != null && target == TextureTarget.Texture3D ? FullChain(width, height, depth) : 1));
        else if (level >= texture.Levels)
            EnsureImage(texture, texture.Format, texture.Width, texture.Height, target == TextureTarget.Texture3D ? texture.Depth : texture.Layers, FullChain(texture.Width, texture.Height));
        texture.DefinedLevels = Math.Max(texture.DefinedLevels, level + 1);
        if (data == null)
            return;
        if (target == TextureTarget.Texture3D)
            Upload(texture, level, 0, 0, 0, 0, width, height, depth, format, type, data);
        else
            for (var layer = 0; layer < depth; layer++)
                Upload(texture, level, layer, 0, 0, 0, width, height, 1, format, type, data + (long)layer * UnpackImageSize(width, height, format, type));
    }

    public override void TexSubImage2D(TextureTarget target, int level, int x, int y, int width, int height, PixelLayout format, PixelType type, void* pixels)
    {
        if (BoundTexture(target) is not { } texture || texture.Image.IsNull())
            return;
        var data = UnpackSource(pixels);
        if (data != null)
            Upload(texture, level, Layer(target), x, y, 0, width, height, 1, format, type, data);
    }

    public override void TexSubImage3D(TextureTarget target, int level, int x, int y, int z, int width, int height, int depth, PixelLayout format, PixelType type, void* pixels)
    {
        if (BoundTexture(target) is not { } texture || texture.Image.IsNull())
            return;
        var data = UnpackSource(pixels);
        if (data == null)
            return;
        if (target == TextureTarget.Texture3D)
            Upload(texture, level, 0, x, y, z, width, height, depth, format, type, data);
        else
            for (var layer = 0; layer < depth; layer++)
                Upload(texture, level, z + layer, x, y, 0, width, height, 1, format, type, data + (long)layer * UnpackImageSize(width, height, format, type));
    }

    public override void TexStorage2D(TextureTarget target, int levels, GpuFormat format, int width, int height)
    {
        if (BoundTexture(target) is not { } texture)
            return;
        if (texture.Target == 0)
            texture.Target = target;
        EnsureImage(texture, format, width, height, 1, Math.Max(1, levels));
        texture.DefinedLevels = levels;
    }

    public override void CompressedTexImage2D(TextureTarget target, int level, GpuFormat format, int width, int height, int imageSize, void* data)
    {
        if (BoundTexture(target) is not { } texture)
            return;
        if (texture.Target == 0)
            texture.Target = target;
        var bytes = UnpackSource(data);
        if (!CompressedSupported(format))
        {
            // No compressed storage on this GPU (BC formats on phones): decode to RGBA8.
            var decoded = bytes == null ? null : Gpu.CompressedDecoder?.Invoke(format, width, height, new ReadOnlySpan<byte>(bytes, imageSize).ToArray());
            fixed (byte* pointer = decoded)
                TexImage2DRgba(texture, target, level, width, height, pointer);
            return;
        }
        if (level == 0 && (texture.Image.IsNull() || texture.Width != width || texture.Height != height || texture.VkFormat != VulkanFormat(format)))
        {
            EnsureImage(texture, format, width, height, 1, FullChain(width, height));
            texture.DefinedLevels = 1;
        }
        else if (level >= texture.Levels)
            EnsureImage(texture, texture.Format, texture.Width, texture.Height, texture.Layers, FullChain(texture.Width, texture.Height));
        texture.DefinedLevels = Math.Max(texture.DefinedLevels, level + 1);
        if (bytes == null)
            return;
        var staging = Transient(imageSize);
        Buffer.MemoryCopy(bytes, staging.Mapped, imageSize, imageSize);
        CopyToImage(texture, staging, level, Layer(target), 0, 0, 0, width, height, 1);
    }

    private void TexImage2DRgba(TextureObject texture, TextureTarget target, int level, int width, int height, byte* pixels)
    {
        if (level == 0 && (texture.Image.IsNull() || texture.Width != width || texture.Height != height || texture.VkFormat != VkFormat.R8G8B8A8UNorm))
        {
            EnsureImage(texture, GpuFormat.Rgba8, width, height, 1, FullChain(width, height));
            texture.DefinedLevels = 1;
        }
        else if (level >= texture.Levels)
            EnsureImage(texture, texture.Format, texture.Width, texture.Height, texture.Layers, FullChain(texture.Width, texture.Height));
        texture.DefinedLevels = Math.Max(texture.DefinedLevels, level + 1);
        if (pixels != null)
        {
            var saved = UnpackAlignment;
            UnpackAlignment = 1;
            Upload(texture, level, Layer(target), 0, 0, 0, width, height, 1, PixelLayout.Rgba, PixelType.UnsignedByte, pixels);
            UnpackAlignment = saved;
        }
    }

    /// <summary>The upload source: client memory, or an offset into the buffer bound to <see cref="BufferTarget.PixelUnpack"/>.</summary>
    private byte* UnpackSource(void* pixels)
    {
        if (Bound(BufferTarget.PixelUnpack) is { } unpack && !unpack.Storage.IsNull)
        {
            WaitForBuffer(unpack);
            return unpack.Storage.Mapped + (long)pixels;
        }
        return (byte*)pixels;
    }

    private long UnpackImageSize(int width, int height, PixelLayout format, PixelType type)
    {
        var rowPixels = UnpackRowLength > 0 ? UnpackRowLength : width;
        var row = (rowPixels * TextureConversion.SourceTexelSize(format, type) + UnpackAlignment - 1) / UnpackAlignment * UnpackAlignment;
        return (long)row * height;
    }

    private void Upload(TextureObject texture, int level, int layer, int x, int y, int z, int width, int height, int depth, PixelLayout format, PixelType type, byte* pixels)
    {
        if (texture.Image.IsNull() || width <= 0 || height <= 0)
            return;
        var texel = TextureConversion.TexelSize(texture.VkFormat);
        var size = (long)width * height * depth * texel;
        var staging = Transient(size);
        var rowPixels = UnpackRowLength > 0 ? UnpackRowLength : width;
        var sourceTexel = TextureConversion.SourceTexelSize(format, type);
        var sourceRow = (rowPixels * sourceTexel + UnpackAlignment - 1) / UnpackAlignment * UnpackAlignment;
        var source = pixels + (long)UnpackSkipRows * sourceRow + (long)UnpackSkipPixels * sourceTexel;
        for (var slice = 0; slice < depth; slice++)
            TextureConversion.ToImage(source + (long)slice * sourceRow * height, sourceRow, format, type,
                staging.Mapped + (long)slice * width * height * texel, width, height, texture.VkFormat);
        CopyToImage(texture, staging, level, layer, x, y, z, width, height, depth);
    }

    private void CopyToImage(TextureObject texture, Allocation staging, int level, int layer, int x, int y, int z, int width, int height, int depth)
    {
        var commandBuffer = CopyCommands(texture);
        var region = new VkBufferImageCopy
        {
            BufferOffset = new ByteSize64((ulong)staging.Offset),
            ImageSubresource = new VkImageSubresourceLayers { AspectMask = texture.IsDepth ? VkImageAspectFlags.DepthBit : VkImageAspectFlags.ColorBit, MipLevel = level, BaseArrayLayer = layer, LayerCount = 1 },
            ImageOffset = new VkOffset3D(x, y, z),
            ImageExtent = new VkExtent3D(width, height, depth)
        };
        commandBuffer.CopyBufferToImage(staging.Buffer, texture.Image, VkImageLayout.General, new ReadOnlySpan<VkBufferImageCopy>(&region, 1));
        AfterCopy(texture, commandBuffer);
    }

    // ---- Parameters ----

    public override void TexParameter(TextureTarget target, TextureParameter parameter, int value)
    {
        if (BoundTexture(target) is not { } texture)
            return;
        texture.ParameterVersion++;
        switch (parameter)
        {
            case TextureParameter.MinFilter: texture.MinFilter = (TextureFilterMode)value; break;
            case TextureParameter.MagFilter: texture.MagFilter = (TextureFilterMode)value; break;
            case TextureParameter.WrapS: texture.WrapS = (TextureWrap)value; break;
            case TextureParameter.WrapT: texture.WrapT = (TextureWrap)value; break;
            case TextureParameter.WrapR: texture.WrapR = (TextureWrap)value; break;
            case TextureParameter.BaseLevel: texture.BaseLevel = value; break;
            case TextureParameter.MaxLevel: texture.MaxLevel = value; break;
            case TextureParameter.CompareMode: texture.CompareMode = (TextureCompareMode)value; break;
            case TextureParameter.CompareFunc: texture.CompareFunc = (CompareFunc)value; break;
            case >= TextureParameter.SwizzleR and <= TextureParameter.SwizzleA:
                texture.Swizzle[parameter - TextureParameter.SwizzleR] = (TextureSwizzle)value;
                texture.SampleView = DestroyLater(texture.SampleView);
                break;
            default: TexParameter(target, parameter, (float)value); break;
        }
    }

    public override void TexParameter(TextureTarget target, TextureParameter parameter, float value)
    {
        if (BoundTexture(target) is not { } texture)
            return;
        texture.ParameterVersion++;
        switch (parameter)
        {
            case TextureParameter.MinLod: texture.MinLod = value; break;
            case TextureParameter.MaxLod: texture.MaxLod = value; break;
            case TextureParameter.LodBias: texture.LodBias = value; break;
            case TextureParameter.MaxAnisotropy: texture.Anisotropy = value; break;
            case TextureParameter.MinFilter or TextureParameter.MagFilter or TextureParameter.WrapS or TextureParameter.WrapT or TextureParameter.WrapR
                or TextureParameter.BaseLevel or TextureParameter.MaxLevel or TextureParameter.CompareMode or TextureParameter.CompareFunc:
                TexParameter(target, parameter, (int)value);
                break;
        }
    }

    public override void TexParameter(TextureTarget target, TextureParameter parameter, ReadOnlySpan<float> values)
    {
        if (values.Length > 0 && parameter != TextureParameter.BorderColor)
            TexParameter(target, parameter, values[0]);
    }

    private VkImageView DestroyLater(VkImageView view)
    {
        if (!view.IsNull())
        {
            var device = Device;
            Defer(() =>
            {
                device.DestroyImageView(view, null);
                DescriptorGeneration++;
            });
        }
        return default;
    }

    // ---- Views and samplers ----

    /// <summary>The view shaders sample (all levels; depth only for depth formats).</summary>
    internal VkImageView SampleView(TextureObject texture)
    {
        if (!texture.SampleView.IsNull())
            return texture.SampleView;
        static VkComponentSwizzle Swizzle(TextureSwizzle swizzle) => swizzle switch
        {
            TextureSwizzle.Zero => VkComponentSwizzle.Zero,
            TextureSwizzle.One => VkComponentSwizzle.One,
            TextureSwizzle.Red => VkComponentSwizzle.R,
            TextureSwizzle.Green => VkComponentSwizzle.G,
            TextureSwizzle.Blue => VkComponentSwizzle.B,
            _ => VkComponentSwizzle.A
        };
        var info = new VkImageViewCreateInfo
        {
            Image = texture.Image,
            ViewType = texture.Target switch
            {
                TextureTarget.CubeMap => VkImageViewType.Cube,
                TextureTarget.Texture2DArray => VkImageViewType._2DArray,
                TextureTarget.Texture3D => VkImageViewType._3D,
                _ => VkImageViewType._2D
            },
            Format = texture.VkFormat,
            Components = new VkComponentMapping
            {
                R = Swizzle(texture.Swizzle[0]), G = Swizzle(texture.Swizzle[1]), B = Swizzle(texture.Swizzle[2]), A = Swizzle(texture.Swizzle[3])
            },
            SubresourceRange = new VkImageSubresourceRange
            {
                AspectMask = texture.IsDepth ? VkImageAspectFlags.DepthBit : VkImageAspectFlags.ColorBit,
                LevelCount = texture.Levels,
                LayerCount = texture.Target is TextureTarget.Texture2DArray or TextureTarget.CubeMap ? texture.Layers : 1
            }
        };
        return texture.SampleView = Device.CreateImageView(in info, null);
    }

    /// <summary>A single level and layer of the image, for drawing into.</summary>
    internal VkImageView AttachmentView(TextureObject texture, int level, int layer)
    {
        if (texture.AttachmentViews.TryGetValue((level, layer), out var view))
            return view;
        var info = new VkImageViewCreateInfo
        {
            Image = texture.Image,
            ViewType = VkImageViewType._2D,
            Format = texture.VkFormat,
            SubresourceRange = new VkImageSubresourceRange { AspectMask = texture.Aspect, BaseMipLevel = level, LevelCount = 1, BaseArrayLayer = layer, LayerCount = 1 }
        };
        return texture.AttachmentViews[(level, layer)] = Device.CreateImageView(in info, null);
    }

    /// <summary>A view for image load/store.</summary>
    internal VkImageView StorageView(TextureObject texture, int level, int layer, bool layered)
    {
        if (texture.StorageViews.TryGetValue((level, layer, layered), out var view))
            return view;
        var info = new VkImageViewCreateInfo
        {
            Image = texture.Image,
            ViewType = layered && texture.Target == TextureTarget.Texture3D ? VkImageViewType._3D : layered && texture.Layers > 1 ? VkImageViewType._2DArray : VkImageViewType._2D,
            Format = texture.VkFormat,
            SubresourceRange = new VkImageSubresourceRange
            {
                AspectMask = VkImageAspectFlags.ColorBit, BaseMipLevel = level, LevelCount = 1,
                BaseArrayLayer = layered ? 0 : layer, LayerCount = layered ? texture.Layers : 1
            }
        };
        return texture.StorageViews[(level, layer, layered)] = Device.CreateImageView(in info, null);
    }

    private readonly record struct SamplerKey(VkFilter Min, VkFilter Mag, VkSamplerMipmapMode Mip, VkSamplerAddressMode U, VkSamplerAddressMode V,
        VkSamplerAddressMode W, bool Compare, VkCompareOp CompareOp, float MinLod, float MaxLod, float LodBias, float Anisotropy);
    private readonly Dictionary<SamplerKey, VkSampler> samplers = [];

    /// <summary>The sampler for a texture's parameters.</summary>
    internal VkSampler Sampler(TextureObject texture)
    {
        if (texture.CachedSamplerVersion == texture.ParameterVersion && texture.CachedSamplerLevels == texture.DefinedLevels
            && texture.CachedSamplerFormat == texture.VkFormat && !texture.CachedSampler.IsNull())
            return texture.CachedSampler;
        var sampler = FindSampler(texture);
        (texture.CachedSampler, texture.CachedSamplerVersion, texture.CachedSamplerLevels, texture.CachedSamplerFormat)
            = (sampler, texture.ParameterVersion, texture.DefinedLevels, texture.VkFormat);
        return sampler;
    }

    private VkSampler FindSampler(TextureObject texture)
    {
        static VkSamplerAddressMode Address(TextureWrap wrap) => wrap switch
        {
            TextureWrap.ClampToEdge => VkSamplerAddressMode.ClampToEdge,
            TextureWrap.MirroredRepeat => VkSamplerAddressMode.MirroredRepeat,
            TextureWrap.ClampToBorder => VkSamplerAddressMode.ClampToBorder,
            _ => VkSamplerAddressMode.Repeat
        };
        var mipmapped = texture.MinFilter is not (TextureFilterMode.Nearest or TextureFilterMode.Linear);
        var linearMin = texture.MinFilter is TextureFilterMode.Linear or TextureFilterMode.LinearMipmapNearest or TextureFilterMode.LinearMipmapLinear;
        var linearMip = texture.MinFilter is TextureFilterMode.NearestMipmapLinear or TextureFilterMode.LinearMipmapLinear;
        var linearMag = texture.MagFilter == TextureFilterMode.Linear;
        // Formats without linear filtering (some depth and float formats on phones) are sampled nearest.
        if (!Supports(texture.VkFormat, VkFormatFeatureFlags.SampledImageFilterLinearBit))
            linearMin = linearMag = linearMip = false;
        var topLevel = Math.Max(0, Math.Min(texture.MaxLevel, Math.Max(texture.DefinedLevels, 1) - 1) - texture.BaseLevel);
        var maxLod = mipmapped ? Math.Min(texture.MaxLod, texture.BaseLevel + topLevel) : texture.BaseLevel;
        var key = new SamplerKey(linearMin ? VkFilter.Linear : VkFilter.Nearest, linearMag ? VkFilter.Linear : VkFilter.Nearest,
            linearMip ? VkSamplerMipmapMode.Linear : VkSamplerMipmapMode.Nearest, Address(texture.WrapS), Address(texture.WrapT), Address(texture.WrapR),
            texture.CompareMode == TextureCompareMode.CompareRefToTexture, (VkCompareOp)((int)texture.CompareFunc - 0x200),
            Math.Max(texture.MinLod, texture.BaseLevel), Math.Max(maxLod, texture.BaseLevel), texture.LodBias,
            Features.SamplerAnisotropy ? Math.Clamp(texture.Anisotropy, 1, Properties.Limits.MaxSamplerAnisotropy) : 1);
        if (samplers.TryGetValue(key, out var sampler))
            return sampler;
        var info = new VkSamplerCreateInfo
        {
            MinFilter = key.Min, MagFilter = key.Mag, MipmapMode = key.Mip,
            AddressModeU = key.U, AddressModeV = key.V, AddressModeW = key.W,
            CompareEnable = key.Compare, CompareOp = key.CompareOp,
            MinLod = key.MinLod, MaxLod = key.MaxLod, MipLodBias = key.LodBias,
            AnisotropyEnable = key.Anisotropy > 1, MaxAnisotropy = key.Anisotropy,
            BorderColor = VkBorderColor.FloatTransparentBlack
        };
        return samplers[key] = Device.CreateSampler(in info, null);
    }

    // ---- Mipmaps and reads ----

    public override void GenerateMipmap(TextureTarget target)
    {
        if (BoundTexture(target) is not { } texture || texture.Image.IsNull())
            return;
        var levels = FullChain(texture.Width, texture.Height, texture.Depth);
        if (texture.Levels < levels)
            EnsureImage(texture, texture.Format, texture.Width, texture.Height, texture.Target == TextureTarget.Texture3D ? texture.Depth : texture.Layers, levels);
        var commandBuffer = OutsidePass();
        var filter = Supports(texture.VkFormat, VkFormatFeatureFlags.SampledImageFilterLinearBit | VkFormatFeatureFlags.BlitSrcBit | VkFormatFeatureFlags.BlitDstBit)
            ? VkFilter.Linear : VkFilter.Nearest;
        for (var level = 1; level < texture.Levels; level++)
        {
            var region = new VkImageBlit
            {
                SrcSubresource = new VkImageSubresourceLayers { AspectMask = texture.Aspect, MipLevel = level - 1, LayerCount = texture.Layers },
                DstSubresource = new VkImageSubresourceLayers { AspectMask = texture.Aspect, MipLevel = level, LayerCount = texture.Layers }
            };
            region.SrcOffsets[1] = new VkOffset3D(Math.Max(1, texture.Width >> (level - 1)), Math.Max(1, texture.Height >> (level - 1)), Math.Max(1, texture.Depth >> (level - 1)));
            region.DstOffsets[1] = new VkOffset3D(Math.Max(1, texture.Width >> level), Math.Max(1, texture.Height >> level), Math.Max(1, texture.Depth >> level));
            commandBuffer.BlitImage(texture.Image, VkImageLayout.General, texture.Image, VkImageLayout.General, new ReadOnlySpan<VkImageBlit>(&region, 1), filter);
            FullBarrier(commandBuffer);
        }
        texture.DefinedLevels = texture.Levels;
        texture.LastUse = RecordingSerial;
    }

    public override void GetTexImage(TextureTarget target, int level, PixelLayout format, PixelType type, void* pixels)
    {
        if (BoundTexture(target) is not { } texture || texture.Image.IsNull())
            return;
        int width = Math.Max(1, texture.Width >> level), height = Math.Max(1, texture.Height >> level);
        ReadImage(texture, level, Layer(target), 0, 0, width, height, format, type, (byte*)pixels);
    }

    /// <summary>Copies a region of an image back and converts it to the requested pixel layout (waits for the GPU).</summary>
    internal void ReadImage(TextureObject texture, int level, int layer, int x, int y, int width, int height, PixelLayout format, PixelType type, byte* destination)
    {
        if (width <= 0 || height <= 0)
            return;
        var texel = TextureConversion.TexelSize(texture.VkFormat);
        var staging = AllocateBuffer((long)width * height * texel, BufferMemory.Cached);
        var commandBuffer = OutsidePass();
        var region = new VkBufferImageCopy
        {
            BufferOffset = new ByteSize64((ulong)staging.Offset),
            ImageSubresource = new VkImageSubresourceLayers { AspectMask = texture.IsDepth ? VkImageAspectFlags.DepthBit : VkImageAspectFlags.ColorBit, MipLevel = level, BaseArrayLayer = layer, LayerCount = 1 },
            ImageOffset = new VkOffset3D(x, y, 0),
            ImageExtent = new VkExtent3D(width, height, 1)
        };
        commandBuffer.CopyImageToBuffer(texture.Image, VkImageLayout.General, staging.Buffer, new ReadOnlySpan<VkBufferImageCopy>(&region, 1));
        FullBarrier(commandBuffer);
        texture.LastUse = RecordingSerial;
        var clock = System.Diagnostics.Stopwatch.StartNew();
        WaitFor(RecordingSerial);
        var waited = clock.Elapsed.TotalMilliseconds;
        WritePacked(staging.Mapped, texture.VkFormat, width, height, format, type, destination);
        Free(staging);
        if (Stats)
            Console.Error.WriteLine($"[vk stats] read {width}x{height} {texture.VkFormat} as {format}/{type}: wait {waited:0.0} ms, convert {clock.Elapsed.TotalMilliseconds - waited:0.0} ms");
    }

    /// <summary>Converts tightly packed image texels into client memory with the pack parameters.</summary>
    private void WritePacked(byte* source, VkFormat sourceFormat, int width, int height, PixelLayout format, PixelType type, byte* destination)
    {
        var rowPixels = PackRowLength > 0 ? PackRowLength : width;
        var texel = TextureConversion.SourceTexelSize(format, type);
        var row = (rowPixels * texel + PackAlignment - 1) / PackAlignment * PackAlignment;
        destination += (long)PackSkipRows * row + (long)PackSkipPixels * texel;
        TextureConversion.FromImage(source, width, height, sourceFormat, destination, row, format, type);
    }

    // ---- Texture buffers and images ----

    public override void TexBuffer(GpuFormat format, GpuBuffer buffer)
    {
        if (BoundTexture(TextureTarget.TextureBuffer) is not { } texture)
            return;
        texture.Target = TextureTarget.TextureBuffer;
        texture.Buffer = buffer.Id;
        texture.BufferFormat = format;
    }

    public override void BindImageTexture(uint unit, GpuTexture texture, int level, bool layered, int layer, ImageAccess access, GpuFormat format)
    {
        if (unit >= ImageUnits)
            return;
        ImageBindings[unit] = (texture.Id, level, layered, layer, format);
        // The first storage binding gives the image storage usage (a new image holding the same contents).
        if (Textures[texture.Id] is { WantsStorage: false } item)
        {
            item.WantsStorage = true;
            if (item.HasImage)
                EnsureImage(item, item.Format, item.Width, item.Height, item.Target == TextureTarget.Texture3D ? item.Depth : item.Layers, item.Levels);
        }
    }

    // ---- Renderbuffers (images that are only drawn into) ----

    public override GpuRenderbuffer GenRenderbuffer() => new(Renderbuffers.Add(new TextureObject { IsRenderbuffer = true, Target = TextureTarget.Texture2D }));
    public override void DeleteRenderbuffer(GpuRenderbuffer renderbuffer)
    {
        if (Renderbuffers[renderbuffer.Id] is { } item)
        {
            item.Destroy(this);
            ForgetFramebuffersOf(item);
        }
        Renderbuffers.Remove(renderbuffer.Id);
    }
    public override void BindRenderbuffer(GpuRenderbuffer renderbuffer) => CurrentRenderbuffer = renderbuffer.Id;
    public override void RenderbufferStorage(GpuFormat format, int width, int height)
    {
        if (Renderbuffers[CurrentRenderbuffer] is { } renderbuffer)
        {
            EnsureImage(renderbuffer, format, width, height, 1, 1);
            renderbuffer.DefinedLevels = 1;
        }
    }
}
