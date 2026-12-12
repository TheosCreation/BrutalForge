using System.Runtime.Versioning;
using Brutal.VulkanApi;
using BrutalForge.Graphics.Vulkan;
using Vortice;
using Vortice.Direct3D12;
using Vortice.Mathematics;
using Vortice.DXGI;

namespace BrutalForge.Graphics.D3D12;

/// <summary>How a <see cref="GpuFormat"/> is stored: the resource's format, the formats its views read and draw with, the
/// Vulkan format of the same texel layout (for <see cref="TextureConversion"/>), and its block size when compressed.</summary>
[SupportedOSPlatform("windows")]
internal readonly record struct FormatInfo(Format Resource, Format View, Format Target, VkFormat Conversion, bool Depth, bool Stencil, int BlockBytes)
{
    public bool Compressed => BlockBytes > 0;
}

/// <summary>An OpenGL-style texture (or renderbuffer): its resource, the state of each subresource and its sampling parameters.</summary>
[SupportedOSPlatform("windows")]
internal sealed class D3D12Texture
{
    public TextureTarget Target;
    public GpuFormat Format;
    public FormatInfo Info;
    public bool IsDepth => Info.Depth;
    public bool IsRenderbuffer;
    /// <summary>The texture is bound as a storage image (<see cref="D3D12Gpu.BindImageTexture"/>); only then is its resource
    /// made with unordered access.</summary>
    public bool WantsStorage, HasStorageUsage;
    public int Width, Height, Depth = 1, Layers = 1, Levels;
    public int DefinedLevels;
    public ID3D12Resource? Resource;
    /// <summary>State of each subresource (level + layer * Levels, then the stencil plane's).</summary>
    public ResourceStates[] States = [];
    /// <summary>Identifies <see cref="Resource"/> (and the view parameters) in cached descriptor tables.</summary>
    public long ResourceId;
    public ulong LastUse;
    public readonly Dictionary<(int Level, int Layer), CpuDescriptorHandle> TargetViews = [];
    // Sampling parameters.
    public TextureFilterMode MinFilter = TextureFilterMode.NearestMipmapLinear, MagFilter = TextureFilterMode.Linear;
    public TextureWrap WrapS = TextureWrap.Repeat, WrapT = TextureWrap.Repeat, WrapR = TextureWrap.Repeat;
    public TextureCompareMode CompareMode;
    public CompareFunc CompareFunc = CompareFunc.LessEqual;
    public int BaseLevel, MaxLevel = 1000;
    public float MinLod = -1000, MaxLod = 1000, LodBias, Anisotropy = 1;
    /// <summary>Changes with any sampling parameter: with <see cref="DefinedLevels"/> and the format, it says whether
    /// <see cref="SamplerIds"/> still holds.</summary>
    public int ParameterVersion;
    /// <summary>The sampler id last worked out (index 1 for shadow samplers) and what it was worked out from.</summary>
    public readonly (int Version, int DefinedLevels, Format Format, int Id)[] SamplerIds = [(-1, 0, default, 0), (-1, 0, default, 0)];
    public TextureSwizzle[] Swizzle = [TextureSwizzle.Red, TextureSwizzle.Green, TextureSwizzle.Blue, TextureSwizzle.Alpha];
    // Texture buffers.
    public uint Buffer;
    public GpuFormat BufferFormat;

    public bool HasImage => Resource != null;

    public void Destroy(D3D12Gpu gpu)
    {
        ReleaseViews(gpu);
        gpu.DisposeLater(Resource);
        Resource = null;
        States = [];
        ResourceId = 0;
    }

    /// <summary>Frees the render target views once the work recorded so far has finished.</summary>
    public void ReleaseViews(D3D12Gpu gpu)
    {
        if (TargetViews.Count == 0)
            return;
        var pool = IsDepth ? gpu.DepthViews : gpu.RenderTargetViews;
        var views = TargetViews.Values.ToArray();
        TargetViews.Clear();
        gpu.Defer(() =>
        {
            foreach (var view in views)
                pool.Free(view);
        });
    }
}

[SupportedOSPlatform("windows")]
internal sealed unsafe partial class D3D12Gpu
{
    internal static FormatInfo Info(GpuFormat format) => format switch
    {
        GpuFormat.Rgba or GpuFormat.Rgba8 or GpuFormat.Rgb or GpuFormat.Rgb8 => Color(Format.R8G8B8A8_UNorm, VkFormat.R8G8B8A8UNorm),
        GpuFormat.Srgb8Alpha8 => Color(Format.R8G8B8A8_UNorm_SRgb, VkFormat.R8G8B8A8SRGB),
        GpuFormat.Rgb10A2 => Color(Format.R10G10B10A2_UNorm, VkFormat.A2B10G10R10UNormPack32),
        GpuFormat.R11G11B10F => Color(Format.R11G11B10_Float, VkFormat.B10G11R11UfloatPack32),
        GpuFormat.Red or GpuFormat.R8 => Color(Format.R8_UNorm, VkFormat.R8UNorm),
        GpuFormat.Rg or GpuFormat.Rg8 => Color(Format.R8G8_UNorm, VkFormat.R8G8UNorm),
        GpuFormat.R16F => Color(Format.R16_Float, VkFormat.R16SFloat),
        GpuFormat.R32F => Color(Format.R32_Float, VkFormat.R32SFloat),
        GpuFormat.Rg16F => Color(Format.R16G16_Float, VkFormat.R16G16SFloat),
        GpuFormat.Rg32F => Color(Format.R32G32_Float, VkFormat.R32G32SFloat),
        GpuFormat.R32I => Color(Format.R32_SInt, VkFormat.R32SInt),
        GpuFormat.R32UI => Color(Format.R32_UInt, VkFormat.R32UInt),
        GpuFormat.Rg32UI => Color(Format.R32G32_UInt, VkFormat.R32G32UInt),
        GpuFormat.Rgba8UI => Color(Format.R8G8B8A8_UInt, VkFormat.R8G8B8A8UInt),
        GpuFormat.Rgba32UI => Color(Format.R32G32B32A32_UInt, VkFormat.R32G32B32A32UInt),
        GpuFormat.Rgba16F or GpuFormat.Rgb16F => Color(Format.R16G16B16A16_Float, VkFormat.R16G16B16A16SFloat),
        GpuFormat.Rgba32F or GpuFormat.Rgb32F => Color(Format.R32G32B32A32_Float, VkFormat.R32G32B32A32SFloat),
        GpuFormat.Depth16 => new FormatInfo(Format.R16_Typeless, Format.R16_UNorm, Format.D16_UNorm, VkFormat.D16UNorm, true, false, 0),
        GpuFormat.Depth32F => new FormatInfo(Format.R32_Typeless, Format.R32_Float, Format.D32_Float, VkFormat.D32SFloat, true, false, 0),
        GpuFormat.Depth32FStencil8 => new FormatInfo(Format.R32G8X24_Typeless, Format.R32_Float_X8X24_Typeless, Format.D32_Float_S8X24_UInt, VkFormat.D32SFloatS8UInt, true, true, 0),
        GpuFormat.Depth24 or GpuFormat.DepthComponent or GpuFormat.Depth24Stencil8 or GpuFormat.DepthStencil
            => new FormatInfo(Format.R24G8_Typeless, Format.R24_UNorm_X8_Typeless, Format.D24_UNorm_S8_UInt, VkFormat.D24UNormS8UInt, true, true, 0),
        GpuFormat.Bc1Rgb or GpuFormat.Bc1Rgba => Block(Format.BC1_UNorm, 8),
        GpuFormat.Bc1SrgbRgb or GpuFormat.Bc1SrgbRgba => Block(Format.BC1_UNorm_SRgb, 8),
        GpuFormat.Bc2Rgba => Block(Format.BC2_UNorm, 16),
        GpuFormat.Bc2Srgb => Block(Format.BC2_UNorm_SRgb, 16),
        GpuFormat.Bc3Rgba => Block(Format.BC3_UNorm, 16),
        GpuFormat.Bc3Srgb => Block(Format.BC3_UNorm_SRgb, 16),
        GpuFormat.Bc4 => Block(Format.BC4_UNorm, 8),
        GpuFormat.Bc5 => Block(Format.BC5_UNorm, 16),
        GpuFormat.Bc7 => Block(Format.BC7_UNorm, 16),
        GpuFormat.Bc7Srgb => Block(Format.BC7_UNorm_SRgb, 16),
        _ => Color(Format.R8G8B8A8_UNorm, VkFormat.R8G8B8A8UNorm)
    };

    private static FormatInfo Color(Format format, VkFormat conversion) => new(format, format, format, conversion, false, false, 0);
    private static FormatInfo Block(Format format, int bytes) => new(format, format, format, VkFormat.Undefined, false, false, bytes);

    /// <summary>BC formats (every Direct3D 12 GPU has them) whose top level is whole blocks; others are decoded to RGBA8.</summary>
    internal static bool CompressedSupported(GpuFormat format, int width, int height)
        => Info(format).Compressed && width % 4 == 0 && height % 4 == 0;

    // ---- Objects ----

    public override GpuTexture GenTexture() => new(Textures.Add(new D3D12Texture()));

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
        ForgetTargetsOf(item);
    }

    /// <summary>
    /// Makes <paramref name="texture"/>'s resource hold <paramref name="levels"/> levels of this size and format, keeping
    /// its contents when only levels are added (or storage use).
    /// </summary>
    internal void EnsureImage(D3D12Texture texture, GpuFormat format, int width, int height, int depthOrLayers, int levels)
    {
        width = Math.Max(1, width);
        height = Math.Max(1, height);
        var info = Info(format);
        var cube = texture.Target == TextureTarget.CubeMap;
        var volume = texture.Target == TextureTarget.Texture3D;
        var layers = cube ? 6 : volume ? 1 : Math.Max(1, depthOrLayers);
        var depth = volume ? Math.Max(1, depthOrLayers) : 1;
        var sameShape = texture.Resource != null && texture.Info.Resource == info.Resource && texture.Width == width && texture.Height == height
            && texture.Layers == layers && texture.Depth == depth;
        if (sameShape && texture.Levels >= levels && (texture.HasStorageUsage || !texture.WantsStorage))
            return;
        levels = Math.Max(levels, sameShape ? texture.Levels : 0);
        var flags = ResourceFlags.None;
        if (info.Depth)
            flags |= ResourceFlags.AllowDepthStencil;
        else if (!info.Compressed)
        {
            flags |= ResourceFlags.AllowRenderTarget;
            if (texture.WantsStorage)
                flags |= ResourceFlags.AllowUnorderedAccess;
        }
        var description = volume
            ? ResourceDescription.Texture3D(info.Resource, (uint)width, (uint)height, (ushort)depth, (ushort)levels, flags)
            : ResourceDescription.Texture2D(info.Resource, (uint)width, (uint)height, (ushort)layers, (ushort)levels, 1, 0, flags);
        ClearValue? clear = info.Depth ? new ClearValue(info.Target, 1f, 0) : null;
        var resource = Device.CreateCommittedResource(HeapType.Default, HeapFlags.None, description, ResourceStates.Common, clear);
        var old = sameShape ? (Resource: texture.Resource!, States: texture.States, Levels: texture.Levels) : default;
        if (sameShape)
        {
            texture.ReleaseViews(this);
            ForgetTargetsOf(texture);
        }
        else
        {
            texture.Destroy(this);
            ForgetTargetsOf(texture);
        }
        texture.Resource = resource;
        texture.Format = format;
        texture.Info = info;
        texture.HasStorageUsage = (flags & ResourceFlags.AllowUnorderedAccess) != 0;
        texture.Width = width;
        texture.Height = height;
        texture.Depth = depth;
        texture.Layers = layers;
        texture.Levels = levels;
        texture.States = new ResourceStates[levels * layers * (info.Stencil ? 2 : 1)];
        texture.ResourceId = NewResourceId();
        if (old.Resource != null)
        {
            // Copy the levels that existed into the new resource, in order with what drew into them.
            var copies = Math.Min(old.Levels, levels);
            var planes = info.Stencil ? 2 : 1;
            var previous = new D3D12Texture { Resource = old.Resource, States = old.States, Levels = old.Levels, Layers = layers, Info = info };
            for (var level = 0; level < copies; level++)
            {
                Require(previous, ResourceStates.CopySource, level);
                Require(texture, ResourceStates.CopyDest, level);
            }
            FlushBarriers();
            for (var plane = 0; plane < planes; plane++)
                for (var layer = 0; layer < layers; layer++)
                    for (var level = 0; level < copies; level++)
                        Commands.CopyTextureRegion(new TextureCopyLocation(resource, (uint)(level + layer * levels + plane * levels * layers)), 0, 0, 0,
                            new TextureCopyLocation(old.Resource, (uint)(level + layer * old.Levels + plane * old.Levels * layers)));
            DisposeLater(old.Resource);
            texture.LastUse = RecordingSerial;
        }
    }

    private static int FullChain(int width, int height, int depth = 1) => 1 + (int)Math.Floor(Math.Log2(Math.Max(Math.Max(width, height), depth)));

    private static int Layer(TextureTarget target) => target is >= TextureTarget.CubeMapPositiveX and <= TextureTarget.CubeMapNegativeZ
        ? (int)(target - TextureTarget.CubeMapPositiveX) : 0;

    // ---- Uploads ----

    public override void TexImage2D(TextureTarget target, int level, GpuFormat internalFormat, int width, int height, PixelLayout format, PixelType type, void* pixels)
    {
        if (BoundTexture(target) is not { } texture)
            return;
        if (texture.Target == 0)
            texture.Target = target;
        var data = UnpackSource(pixels, out var unpackStaging);
        if (level == 0)
        {
            // Uploaded textures get a full mip chain up front (they are usually mipmapped); render targets one level until
            // GenerateMipmap asks for more.
            var levels = data != null ? FullChain(width, height) : 1;
            if (texture.Resource == null || texture.Width != width || texture.Height != height || texture.Info.Resource != Info(internalFormat).Resource)
            {
                EnsureImage(texture, internalFormat, width, height, 1, Math.Max(levels, texture.Target == TextureTarget.CubeMap && texture.Resource != null ? texture.Levels : 1));
                texture.DefinedLevels = 1;
            }
        }
        else if (texture.Resource == null)
            return;
        else if (level >= texture.Levels)
            EnsureImage(texture, texture.Format, texture.Width, texture.Height, texture.Layers, FullChain(texture.Width, texture.Height));
        texture.DefinedLevels = Math.Max(texture.DefinedLevels, level + 1);
        if (data != null)
            Upload(texture, level, Layer(target), 0, 0, 0, width, height, 1, format, type, data);
        unpackStaging?.Dispose();
    }

    public override void TexImage3D(TextureTarget target, int level, GpuFormat internalFormat, int width, int height, int depth, PixelLayout format, PixelType type, void* pixels)
    {
        if (BoundTexture(target) is not { } texture)
            return;
        if (texture.Target == 0)
            texture.Target = target;
        var data = UnpackSource(pixels, out var unpackStaging);
        if (level == 0)
            EnsureImage(texture, internalFormat, width, height, depth, Math.Max(1, data != null && target == TextureTarget.Texture3D ? FullChain(width, height, depth) : 1));
        else if (level >= texture.Levels)
            EnsureImage(texture, texture.Format, texture.Width, texture.Height, target == TextureTarget.Texture3D ? texture.Depth : texture.Layers, FullChain(texture.Width, texture.Height));
        texture.DefinedLevels = Math.Max(texture.DefinedLevels, level + 1);
        if (data != null)
        {
            if (target == TextureTarget.Texture3D)
                Upload(texture, level, 0, 0, 0, 0, width, height, depth, format, type, data);
            else
                for (var layer = 0; layer < depth; layer++)
                    Upload(texture, level, layer, 0, 0, 0, width, height, 1, format, type, data + (long)layer * UnpackImageSize(width, height, format, type));
        }
        unpackStaging?.Dispose();
    }

    public override void TexSubImage2D(TextureTarget target, int level, int x, int y, int width, int height, PixelLayout format, PixelType type, void* pixels)
    {
        if (BoundTexture(target) is not { HasImage: true } texture)
            return;
        var data = UnpackSource(pixels, out var unpackStaging);
        if (data != null)
            Upload(texture, level, Layer(target), x, y, 0, width, height, 1, format, type, data);
        unpackStaging?.Dispose();
    }

    public override void TexSubImage3D(TextureTarget target, int level, int x, int y, int z, int width, int height, int depth, PixelLayout format, PixelType type, void* pixels)
    {
        if (BoundTexture(target) is not { HasImage: true } texture)
            return;
        var data = UnpackSource(pixels, out var unpackStaging);
        if (data != null)
        {
            if (target == TextureTarget.Texture3D)
                Upload(texture, level, 0, x, y, z, width, height, depth, format, type, data);
            else
                for (var layer = 0; layer < depth; layer++)
                    Upload(texture, level, z + layer, x, y, 0, width, height, 1, format, type, data + (long)layer * UnpackImageSize(width, height, format, type));
        }
        unpackStaging?.Dispose();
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
        var bytes = UnpackSource(data, out var unpackStaging);
        try
        {
            var topWidth = level == 0 ? width : texture.Width;
            var topHeight = level == 0 ? height : texture.Height;
            if (!CompressedSupported(format, topWidth, topHeight))
            {
                // Not whole blocks at the top level (Direct3D needs them) or not a BC format: decode to RGBA8.
                var decoded = bytes == null ? null : Gpu.CompressedDecoder?.Invoke(format, width, height, new ReadOnlySpan<byte>(bytes, imageSize).ToArray());
                fixed (byte* pointer = decoded)
                    TexImage2DRgba(texture, target, level, width, height, pointer);
                return;
            }
            if (level == 0 && (texture.Resource == null || texture.Width != width || texture.Height != height || texture.Info.Resource != Info(format).Resource))
            {
                EnsureImage(texture, format, width, height, 1, FullChain(width, height));
                texture.DefinedLevels = 1;
            }
            else if (level >= texture.Levels)
                EnsureImage(texture, texture.Format, texture.Width, texture.Height, texture.Layers, FullChain(texture.Width, texture.Height));
            texture.DefinedLevels = Math.Max(texture.DefinedLevels, level + 1);
            if (bytes != null)
                UploadBlocks(texture, level, Layer(target), width, height, bytes, imageSize);
        }
        finally
        {
            unpackStaging?.Dispose();
        }
    }

    private void TexImage2DRgba(D3D12Texture texture, TextureTarget target, int level, int width, int height, byte* pixels)
    {
        if (level == 0 && (texture.Resource == null || texture.Width != width || texture.Height != height || texture.Info.Resource != Format.R8G8B8A8_UNorm))
        {
            EnsureImage(texture, GpuFormat.Rgba8, width, height, 1, FullChain(width, height));
            texture.DefinedLevels = 1;
        }
        else if (level >= texture.Levels)
            EnsureImage(texture, texture.Format, texture.Width, texture.Height, texture.Layers, FullChain(texture.Width, texture.Height));
        texture.DefinedLevels = Math.Max(texture.DefinedLevels, level + 1);
        if (pixels == null)
            return;
        var saved = (UnpackAlignment, UnpackRowLength, UnpackSkipRows, UnpackSkipPixels);
        (UnpackAlignment, UnpackRowLength, UnpackSkipRows, UnpackSkipPixels) = (1, 0, 0, 0);
        Upload(texture, level, Layer(target), 0, 0, 0, width, height, 1, PixelLayout.Rgba, PixelType.UnsignedByte, pixels);
        (UnpackAlignment, UnpackRowLength, UnpackSkipRows, UnpackSkipPixels) = saved;
    }

    /// <summary>A copy of the pixel data a call reads: client memory, or what the buffer bound to
    /// <see cref="BufferTarget.PixelUnpack"/> holds at offset <paramref name="pixels"/> (read back into <paramref name="staging"/>).</summary>
    private byte* UnpackSource(void* pixels, out PinnedBytes? staging)
    {
        staging = null;
        if (Bound(BufferTarget.PixelUnpack) is not { HasStorage: true } unpack)
            return (byte*)pixels;
        var offset = (long)pixels;
        var length = unpack.Size - offset;
        if (length <= 0)
            return null;
        if (unpack.Cached)
        {
            if (unpack.LastUse > completedSerial)
                WaitFor(unpack.LastUse);
            return unpack.Mapped + offset;
        }
        staging = new PinnedBytes(length);
        WantShadow(unpack);
        if (unpack.Shadow != null && !unpack.GpuWritten)
            unpack.Shadow.AsSpan((int)offset, (int)length).CopyTo(staging.Data);
        else
            ReadStorage(unpack, offset, length, staging.Pointer);
        return staging.Pointer;
    }

    /// <summary>Pinned managed memory, unpinned when disposed.</summary>
    internal sealed class PinnedBytes(long length) : IDisposable
    {
        public readonly byte[] Data = new byte[length];
        private System.Runtime.InteropServices.GCHandle pin;
        public byte* Pointer
        {
            get
            {
                if (!pin.IsAllocated)
                    pin = System.Runtime.InteropServices.GCHandle.Alloc(Data, System.Runtime.InteropServices.GCHandleType.Pinned);
                return (byte*)pin.AddrOfPinnedObject();
            }
        }
        public void Dispose()
        {
            if (pin.IsAllocated)
                pin.Free();
        }
    }

    private long UnpackImageSize(int width, int height, PixelLayout format, PixelType type)
    {
        var rowPixels = UnpackRowLength > 0 ? UnpackRowLength : width;
        var row = (rowPixels * TextureConversion.SourceTexelSize(format, type) + UnpackAlignment - 1) / UnpackAlignment * UnpackAlignment;
        return (long)row * height;
    }

    private const int PitchAlignment = 256, PlacementAlignment = 512;

    private void Upload(D3D12Texture texture, int level, int layer, int x, int y, int z, int width, int height, int depth, PixelLayout format, PixelType type, byte* pixels)
    {
        if (texture.Resource == null || width <= 0 || height <= 0 || texture.Info.Compressed)
            return;
        // Depth resources are copied whole.
        if (texture.IsDepth && (x != 0 || y != 0 || width != Math.Max(1, texture.Width >> level) || height != Math.Max(1, texture.Height >> level)))
            return;
        var texel = TextureConversion.TexelSize(texture.Info.Conversion);
        var pitch = (width * texel + PitchAlignment - 1) / PitchAlignment * PitchAlignment;
        var staging = Transient((long)pitch * height * depth, PlacementAlignment);
        var rowPixels = UnpackRowLength > 0 ? UnpackRowLength : width;
        var sourceTexel = TextureConversion.SourceTexelSize(format, type);
        var sourceRow = (rowPixels * sourceTexel + UnpackAlignment - 1) / UnpackAlignment * UnpackAlignment;
        var source = pixels + (long)UnpackSkipRows * sourceRow + (long)UnpackSkipPixels * sourceTexel;
        for (var slice = 0; slice < depth; slice++)
            for (var row = 0; row < height; row++)
                TextureConversion.ToImage(source + ((long)slice * height + row) * sourceRow, sourceRow, format, type,
                    staging.Mapped + ((long)slice * height + row) * pitch, width, 1, texture.Info.Conversion);
        var footprint = new PlacedSubresourceFootPrint
        {
            Offset = (ulong)staging.Offset,
            Footprint = new SubresourceFootPrint(texture.IsDepth ? texture.Info.View : texture.Info.Resource, (uint)width, (uint)height, (uint)depth, (uint)pitch)
        };
        CopyInto(texture, level, layer, x, y, z, staging, footprint);
    }

    /// <summary>Copies compressed blocks (rows of blocks, tightly packed in <paramref name="data"/>) into a level.</summary>
    private void UploadBlocks(D3D12Texture texture, int level, int layer, int width, int height, byte* data, int size)
    {
        var blocksWide = (width + 3) / 4;
        var blocksHigh = (height + 3) / 4;
        var rowBytes = blocksWide * texture.Info.BlockBytes;
        if ((long)rowBytes * blocksHigh > size)
            return;
        var pitch = (rowBytes + PitchAlignment - 1) / PitchAlignment * PitchAlignment;
        var staging = Transient((long)pitch * blocksHigh, PlacementAlignment);
        for (var row = 0; row < blocksHigh; row++)
            Buffer.MemoryCopy(data + (long)row * rowBytes, staging.Mapped + (long)row * pitch, rowBytes, rowBytes);
        var footprint = new PlacedSubresourceFootPrint
        {
            Offset = (ulong)staging.Offset,
            Footprint = new SubresourceFootPrint(texture.Info.Resource, (uint)(blocksWide * 4), (uint)(blocksHigh * 4), 1, (uint)pitch)
        };
        CopyInto(texture, level, layer, 0, 0, 0, staging, footprint);
    }

    private void CopyInto(D3D12Texture texture, int level, int layer, int x, int y, int z, Allocation staging, PlacedSubresourceFootPrint footprint)
    {
        Require(texture, ResourceStates.CopyDest, level, layer);
        FlushBarriers();
        Commands.CopyTextureRegion(new TextureCopyLocation(texture.Resource!, (uint)(level + layer * texture.Levels)), (uint)x, (uint)y, (uint)z,
            new TextureCopyLocation(staging.Resource, footprint));
        StatCopies++;
        texture.LastUse = RecordingSerial;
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
                // Views made with the old swizzle are not found again.
                texture.ResourceId = NewResourceId();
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

    // ---- Views ----

    private static uint Mapping(TextureSwizzle[] swizzle)
    {
        static uint Component(TextureSwizzle value) => value switch
        {
            TextureSwizzle.Red => 0, TextureSwizzle.Green => 1, TextureSwizzle.Blue => 2, TextureSwizzle.Alpha => 3,
            TextureSwizzle.Zero => 4, _ => 5
        };
        return Component(swizzle[0]) | Component(swizzle[1]) << 3 | Component(swizzle[2]) << 6 | Component(swizzle[3]) << 9 | 1u << 12;
    }

    private const uint IdentityMapping = 0 | 1 << 3 | 2 << 6 | 3 << 9 | 1 << 12;

    /// <summary>Writes the view a shader samples <paramref name="texture"/> through (as <paramref name="dim"/>), or a null view
    /// reading zeros.</summary>
    internal void WriteSampleView(D3D12Texture? texture, SpirvDim dim, bool arrayed, Format nullFormat, CpuDescriptorHandle at)
    {
        var description = new ShaderResourceViewDescription
        {
            Format = texture?.Info.View ?? nullFormat,
            Shader4ComponentMapping = texture != null ? Mapping(texture.Swizzle) : IdentityMapping
        };
        var levels = (uint)(texture?.Levels ?? 1);
        var layers = (uint)(texture?.Layers ?? 1);
        switch (dim)
        {
            case SpirvDim.Cube:
                description.ViewDimension = ShaderResourceViewDimension.TextureCube;
                description.TextureCube.MipLevels = levels;
                break;
            case SpirvDim.Dim3D:
                description.ViewDimension = ShaderResourceViewDimension.Texture3D;
                description.Texture3D.MipLevels = levels;
                break;
            default:
                if (arrayed)
                {
                    description.ViewDimension = ShaderResourceViewDimension.Texture2DArray;
                    description.Texture2DArray.MipLevels = levels;
                    description.Texture2DArray.ArraySize = layers;
                }
                else
                {
                    description.ViewDimension = ShaderResourceViewDimension.Texture2D;
                    description.Texture2D.MipLevels = levels;
                }
                break;
        }
        Device.CreateShaderResourceView(texture?.Resource, description, at);
    }

    /// <summary>Writes a load/store view of one level of <paramref name="texture"/> (all layers when <paramref name="layered"/>).</summary>
    internal void WriteStorageView(D3D12Texture? texture, int level, int layer, bool layered, SpirvDim dim, bool arrayed, Format nullFormat, CpuDescriptorHandle at)
    {
        var description = new UnorderedAccessViewDescription { Format = texture?.Info.View ?? nullFormat };
        if (dim == SpirvDim.Dim3D)
        {
            description.ViewDimension = UnorderedAccessViewDimension.Texture3D;
            description.Texture3D.MipSlice = (uint)level;
            description.Texture3D.FirstWSlice = layered ? 0u : (uint)layer;
            description.Texture3D.WSize = layered ? uint.MaxValue : 1u;
        }
        else if (arrayed || dim == SpirvDim.Cube)
        {
            description.ViewDimension = UnorderedAccessViewDimension.Texture2DArray;
            description.Texture2DArray.MipSlice = (uint)level;
            description.Texture2DArray.FirstArraySlice = layered ? 0u : (uint)layer;
            description.Texture2DArray.ArraySize = layered ? (uint)(texture?.Layers ?? 1) : 1u;
        }
        else if (texture is { Layers: > 1 })
        {
            // A 2D image of one layer of an array or cube texture.
            description.ViewDimension = UnorderedAccessViewDimension.Texture2DArray;
            description.Texture2DArray.MipSlice = (uint)level;
            description.Texture2DArray.FirstArraySlice = (uint)layer;
            description.Texture2DArray.ArraySize = 1;
        }
        else
        {
            description.ViewDimension = UnorderedAccessViewDimension.Texture2D;
            description.Texture2D.MipSlice = (uint)level;
        }
        Device.CreateUnorderedAccessView(texture?.Resource, null, description, at);
    }

    /// <summary>The render target (or depth) view of one level and layer, made once.</summary>
    internal CpuDescriptorHandle TargetView(D3D12Texture texture, int level, int layer)
    {
        if (texture.TargetViews.TryGetValue((level, layer), out var view))
            return view;
        if (texture.IsDepth)
        {
            view = DepthViews.Allocate();
            var description = new DepthStencilViewDescription { Format = texture.Info.Target };
            if (texture.Layers > 1)
            {
                description.ViewDimension = DepthStencilViewDimension.Texture2DArray;
                description.Texture2DArray.MipSlice = (uint)level;
                description.Texture2DArray.FirstArraySlice = (uint)layer;
                description.Texture2DArray.ArraySize = 1;
            }
            else
            {
                description.ViewDimension = DepthStencilViewDimension.Texture2D;
                description.Texture2D.MipSlice = (uint)level;
            }
            Device.CreateDepthStencilView(texture.Resource, description, view);
        }
        else
        {
            view = RenderTargetViews.Allocate();
            var description = new RenderTargetViewDescription { Format = texture.Info.Target };
            if (texture.Target == TextureTarget.Texture3D)
            {
                description.ViewDimension = RenderTargetViewDimension.Texture3D;
                description.Texture3D.MipSlice = (uint)level;
                description.Texture3D.FirstWSlice = (uint)layer;
                description.Texture3D.WSize = 1;
            }
            else if (texture.Layers > 1)
            {
                description.ViewDimension = RenderTargetViewDimension.Texture2DArray;
                description.Texture2DArray.MipSlice = (uint)level;
                description.Texture2DArray.FirstArraySlice = (uint)layer;
                description.Texture2DArray.ArraySize = 1;
            }
            else
            {
                description.ViewDimension = RenderTargetViewDimension.Texture2D;
                description.Texture2D.MipSlice = (uint)level;
            }
            Device.CreateRenderTargetView(texture.Resource, description, view);
        }
        return texture.TargetViews[(level, layer)] = view;
    }

    /// <summary>Sampler state, compared by value: what a sampler descriptor is made from.</summary>
    internal readonly record struct SamplerKey(Filter Filter, TextureAddressMode U, TextureAddressMode V, TextureAddressMode W, ComparisonFunction Compare,
        float MinLod, float MaxLod, float LodBias, uint Anisotropy);
    private readonly Dictionary<SamplerKey, int> samplerIds = [];

    /// <summary>The sampler state for a texture's parameters; <paramref name="compare"/> for shadow samplers.</summary>
    internal SamplerKey Sampler(D3D12Texture texture, bool compare)
    {
        static TextureAddressMode Address(TextureWrap wrap) => wrap switch
        {
            TextureWrap.ClampToEdge => TextureAddressMode.Clamp,
            TextureWrap.MirroredRepeat => TextureAddressMode.Mirror,
            TextureWrap.ClampToBorder => TextureAddressMode.Border,
            _ => TextureAddressMode.Wrap
        };
        var mipmapped = texture.MinFilter is not (TextureFilterMode.Nearest or TextureFilterMode.Linear);
        var linearMin = texture.MinFilter is TextureFilterMode.Linear or TextureFilterMode.LinearMipmapNearest or TextureFilterMode.LinearMipmapLinear;
        var linearMip = texture.MinFilter is TextureFilterMode.NearestMipmapLinear or TextureFilterMode.LinearMipmapLinear;
        var linearMag = texture.MagFilter == TextureFilterMode.Linear;
        // Integer formats cannot be filtered.
        if (texture.Info.Resource is Format.R32_UInt or Format.R32_SInt or Format.R32G32_UInt or Format.R8G8B8A8_UInt or Format.R32G32B32A32_UInt)
            linearMin = linearMag = linearMip = false;
        var anisotropy = (uint)Math.Clamp(texture.Anisotropy, 1, 16);
        var filter = anisotropy > 1 && linearMin && linearMag ? Filter.Anisotropic
            : (Filter)((linearMip ? 1 : 0) | (linearMag ? 4 : 0) | (linearMin ? 16 : 0));
        if (compare)
            filter |= (Filter)0x80;
        var topLevel = Math.Max(0, Math.Min(texture.MaxLevel, Math.Max(texture.DefinedLevels, 1) - 1) - texture.BaseLevel);
        var maxLod = mipmapped ? Math.Min(texture.MaxLod, texture.BaseLevel + topLevel) : texture.BaseLevel;
        return new SamplerKey(filter, Address(texture.WrapS), Address(texture.WrapT), Address(texture.WrapR),
            compare ? (ComparisonFunction)((int)texture.CompareFunc - 0x200 + 1) : ComparisonFunction.Never,
            Math.Max(texture.MinLod, texture.BaseLevel), Math.Max(maxLod, texture.BaseLevel), texture.LodBias, filter is Filter.Anisotropic or (Filter)0xD5 ? anisotropy : 1);
    }

    /// <summary>The id of the sampler state <paramref name="texture"/> is sampled with, worked out again only when its
    /// parameters, defined levels or format changed.</summary>
    internal int SamplerId(D3D12Texture texture, bool compare)
    {
        ref var cached = ref texture.SamplerIds[compare ? 1 : 0];
        if (cached.Version != texture.ParameterVersion || cached.DefinedLevels != texture.DefinedLevels || cached.Format != texture.Info.Resource)
            cached = (texture.ParameterVersion, texture.DefinedLevels, texture.Info.Resource, SamplerId(Sampler(texture, compare)));
        return cached.Id;
    }

    /// <summary>A small number naming <paramref name="key"/>, for descriptor table keys.</summary>
    internal int SamplerId(SamplerKey key)
    {
        if (!samplerIds.TryGetValue(key, out var id))
            samplerIds[key] = id = samplerIds.Count + 1;
        return id;
    }

    internal void WriteSampler(SamplerKey key, CpuDescriptorHandle at)
    {
        var description = new SamplerDescription
        {
            Filter = key.Filter, AddressU = key.U, AddressV = key.V, AddressW = key.W, MipLODBias = key.LodBias,
            MaxAnisotropy = key.Anisotropy, ComparisonFunction = key.Compare, MinLOD = key.MinLod, MaxLOD = key.MaxLod
        };
        Device.CreateSampler(ref description, at);
    }

    // ---- Mipmaps and reads ----

    public override void GenerateMipmap(TextureTarget target)
    {
        if (BoundTexture(target) is not { HasImage: true } texture)
            return;
        var levels = FullChain(texture.Width, texture.Height, texture.Depth);
        if (texture.Levels < levels)
            EnsureImage(texture, texture.Format, texture.Width, texture.Height, texture.Target == TextureTarget.Texture3D ? texture.Depth : texture.Layers, levels);
        DownsampleLevels(texture);
        texture.DefinedLevels = texture.Levels;
        texture.LastUse = RecordingSerial;
    }

    public override void GetTexImage(TextureTarget target, int level, PixelLayout format, PixelType type, void* pixels)
    {
        if (BoundTexture(target) is not { HasImage: true } texture)
            return;
        int width = Math.Max(1, texture.Width >> level), height = Math.Max(1, texture.Height >> level);
        ReadImage(texture, level, Layer(target), 0, 0, width, height, format, type, (byte*)pixels);
    }

    /// <summary>Copies a region of an image back and converts it to the requested pixel layout (waits for the GPU).</summary>
    internal void ReadImage(D3D12Texture texture, int level, int layer, int x, int y, int width, int height, PixelLayout format, PixelType type, byte* destination)
    {
        if (width <= 0 || height <= 0 || texture.Resource == null || texture.Info.Compressed)
            return;
        var levelWidth = Math.Max(1, texture.Width >> level);
        var levelHeight = Math.Max(1, texture.Height >> level);
        // Depth resources are copied whole; the region is picked out on the CPU.
        var (copyX, copyY, copyWidth, copyHeight) = texture.IsDepth ? (0, 0, levelWidth, levelHeight) : (x, y, width, height);
        var texel = TextureConversion.TexelSize(texture.Info.Conversion);
        var pitch = (copyWidth * texel + PitchAlignment - 1) / PitchAlignment * PitchAlignment;
        var (readback, mapped) = Readback((long)pitch * copyHeight);
        var footprint = new PlacedSubresourceFootPrint
        {
            Footprint = new SubresourceFootPrint(texture.IsDepth ? DepthCopyFormat(texture) : texture.Info.Resource, (uint)copyWidth, (uint)copyHeight, 1, (uint)pitch)
        };
        Require(texture, ResourceStates.CopySource, level, layer);
        FlushBarriers();
        var box = texture.IsDepth ? (Box?)null : new Box(copyX, copyY, 0, copyX + copyWidth, copyY + copyHeight, 1);
        Commands.CopyTextureRegion(new TextureCopyLocation(readback, footprint), 0, 0, 0, new TextureCopyLocation(texture.Resource, (uint)(level + layer * texture.Levels)), box);
        texture.LastUse = RecordingSerial;
        WaitFor(RecordingSerial);
        var rowPixels = PackRowLength > 0 ? PackRowLength : width;
        var outTexel = TextureConversion.SourceTexelSize(format, type);
        var outRow = (rowPixels * outTexel + PackAlignment - 1) / PackAlignment * PackAlignment;
        destination += (long)PackSkipRows * outRow + (long)PackSkipPixels * outTexel;
        var (fromX, fromY) = texture.IsDepth ? (x, y) : (0, 0);
        for (var row = 0; row < height; row++)
            TextureConversion.FromImage((byte*)mapped + (long)(fromY + row) * pitch + (long)fromX * texel, width, 1, texture.Info.Conversion,
                destination + (long)row * outRow, outRow, format, type);
    }

    /// <summary>The format the depth plane of a depth resource copies as.</summary>
    private static Format DepthCopyFormat(D3D12Texture texture) => texture.Info.Resource switch
    {
        Format.R24G8_Typeless => Format.R24_UNorm_X8_Typeless,
        Format.R32G8X24_Typeless => Format.R32_Float_X8X24_Typeless,
        Format.R16_Typeless => Format.R16_Typeless,
        _ => Format.R32_Typeless
    };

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
        // The first storage binding remakes the resource with unordered access, keeping its contents.
        if (Textures[texture.Id] is { WantsStorage: false } item)
        {
            item.WantsStorage = true;
            if (item.HasImage)
                EnsureImage(item, item.Format, item.Width, item.Height, item.Target == TextureTarget.Texture3D ? item.Depth : item.Layers, item.Levels);
        }
    }

    // ---- Renderbuffers (images that are only drawn into) ----

    public override GpuRenderbuffer GenRenderbuffer() => new(Renderbuffers.Add(new D3D12Texture { IsRenderbuffer = true, Target = TextureTarget.Texture2D }));
    public override void DeleteRenderbuffer(GpuRenderbuffer renderbuffer)
    {
        if (Renderbuffers[renderbuffer.Id] is { } item)
        {
            item.Destroy(this);
            ForgetTargetsOf(item);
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
