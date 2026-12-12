using System.Runtime.Versioning;
using BrutalForge.Graphics.Vulkan;
using Vortice;
using Vortice.Direct3D12;
using Vortice.DXGI;
using Vortice.Mathematics;

namespace BrutalForge.Graphics.D3D12;

/// <summary>The textures draws go into, resolved from a framebuffer (or a window).</summary>
[SupportedOSPlatform("windows")]
internal sealed class D3D12Target
{
    public readonly D3D12Texture?[] Colors = new D3D12Texture?[8];
    public readonly int[] ColorLevels = new int[8], ColorLayers = new int[8];
    public int ColorCount;
    public D3D12Texture? Depth;
    public int DepthLevel, DepthLayer;
    public int Width, Height;
    /// <summary>Identity: the framebuffer (or window) and its version, and the resources attached.</summary>
    public object? Owner;
    public int OwnerVersion;
    public readonly long[] ResourceIds = new long[9];

    public bool SameAs(D3D12Target? other)
    {
        if (other == null || !ReferenceEquals(Owner, other.Owner) || OwnerVersion != other.OwnerVersion || ColorCount != other.ColorCount)
            return false;
        for (var i = 0; i < ColorCount; i++)
            if (!ReferenceEquals(Colors[i], other.Colors[i]) || ColorLevels[i] != other.ColorLevels[i] || ColorLayers[i] != other.ColorLayers[i]
                || ResourceIds[i] != other.ResourceIds[i])
                return false;
        return ReferenceEquals(Depth, other.Depth) && DepthLevel == other.DepthLevel && DepthLayer == other.DepthLayer && ResourceIds[8] == other.ResourceIds[8];
    }

    public bool Uses(D3D12Texture texture) => ReferenceEquals(Depth, texture) || Array.IndexOf(Colors, texture) >= 0;

    public void Reset()
    {
        Array.Clear(Colors);
        Array.Clear(ColorLevels);
        Array.Clear(ColorLayers);
        Array.Clear(ResourceIds);
        ColorCount = DepthLevel = DepthLayer = Width = Height = OwnerVersion = 0;
        Depth = null;
        Owner = null;
    }
}

[SupportedOSPlatform("windows")]
internal sealed unsafe partial class D3D12Gpu
{
    public override GpuFramebuffer GenFramebuffer() => new(Framebuffers.Add(new FramebufferObject()));

    public override void DeleteFramebuffer(GpuFramebuffer framebuffer)
    {
        if (Framebuffers[framebuffer.Id] is { } item)
            item.Version++;
        Framebuffers.Remove(framebuffer.Id);
        if (DrawFramebuffer == framebuffer.Id)
            DrawFramebuffer = 0;
        if (ReadFramebuffer == framebuffer.Id)
            ReadFramebuffer = 0;
    }

    public override void BindFramebuffer(FramebufferTarget target, GpuFramebuffer framebuffer)
    {
        if (target is FramebufferTarget.Framebuffer or FramebufferTarget.Draw)
            DrawFramebuffer = framebuffer.Id;
        if (target is FramebufferTarget.Framebuffer or FramebufferTarget.Read)
            ReadFramebuffer = framebuffer.Id;
    }

    private FramebufferObject? Bound(FramebufferTarget target)
        => Framebuffers[target == FramebufferTarget.Read ? ReadFramebuffer : DrawFramebuffer];

    public override void FramebufferTexture(FramebufferTarget target, Attachment attachment, TextureTarget textureTarget, uint texture, int level, int layer)
    {
        if (Bound(target) is not { } framebuffer)
            return;
        if (texture != 0 && Textures[texture] is { } item && item.Target == 0)
            item.Target = textureTarget is >= TextureTarget.CubeMapPositiveX and <= TextureTarget.CubeMapNegativeZ ? TextureTarget.CubeMap : textureTarget;
        Attach(framebuffer, attachment, new FramebufferObject.AttachmentPoint
        {
            Texture = texture,
            Level = level,
            Layer = textureTarget is >= TextureTarget.CubeMapPositiveX and <= TextureTarget.CubeMapNegativeZ ? (int)(textureTarget - TextureTarget.CubeMapPositiveX) : layer
        });
    }

    public override void FramebufferRenderbuffer(FramebufferTarget target, Attachment attachment, GpuRenderbuffer renderbuffer)
    {
        if (Bound(target) is { } framebuffer)
            Attach(framebuffer, attachment, new FramebufferObject.AttachmentPoint { Texture = renderbuffer.Id, Renderbuffer = true });
    }

    private static void Attach(FramebufferObject framebuffer, Attachment attachment, FramebufferObject.AttachmentPoint point)
    {
        if (attachment is Attachment.Depth or Attachment.DepthStencil)
            framebuffer.Depth = point;
        else if (attachment is >= Attachment.Color0 and <= Attachment.Color7)
            framebuffer.Colors[attachment - Attachment.Color0] = point;
        framebuffer.Version++;
    }

    private D3D12Texture? Resolve(FramebufferObject.AttachmentPoint point)
        => point.Texture == 0 ? null : point.Renderbuffer ? Renderbuffers[point.Texture] : Textures[point.Texture];

    public override FramebufferStatus CheckFramebufferStatus(FramebufferTarget target)
    {
        if (Bound(target) is not { } framebuffer)
            return FramebufferStatus.Complete;
        var any = false;
        foreach (var point in framebuffer.Colors.Append(framebuffer.Depth))
        {
            if (point.Texture == 0)
                continue;
            if (Resolve(point) is not { HasImage: true })
                return FramebufferStatus.IncompleteAttachment;
            any = true;
        }
        return any ? FramebufferStatus.Complete : FramebufferStatus.MissingAttachment;
    }

    public override void DrawBuffers(ReadOnlySpan<Attachment> buffers)
    {
        if (Framebuffers[DrawFramebuffer] is { } framebuffer)
        {
            framebuffer.DrawBuffers = buffers.ToArray();
            framebuffer.Version++;
        }
    }

    public override void ReadBuffer(Attachment buffer)
    {
        if (Framebuffers[ReadFramebuffer] is { } framebuffer)
            framebuffer.ReadBuffer = buffer;
        else
            ReadAttachment = buffer;
    }

    public override int GetFramebufferAttachmentParameter(FramebufferTarget target, Attachment attachment, FramebufferAttachmentParameter parameter)
    {
        var framebuffer = Bound(target);
        if (framebuffer == null)
            return parameter switch
            {
                FramebufferAttachmentParameter.ObjectType => 0x8218, // GL_FRAMEBUFFER_DEFAULT
                FramebufferAttachmentParameter.DepthSize => 24,
                _ => 0
            };
        var point = attachment is Attachment.Depth or Attachment.DepthStencil ? framebuffer.Depth
            : attachment is >= Attachment.Color0 and <= Attachment.Color7 ? framebuffer.Colors[attachment - Attachment.Color0] : default;
        var texture = Resolve(point);
        return parameter switch
        {
            FramebufferAttachmentParameter.ObjectType => point.Texture == 0 ? 0 : point.Renderbuffer ? 0x8D41 : 0x1702,
            FramebufferAttachmentParameter.ObjectName => (int)point.Texture,
            FramebufferAttachmentParameter.TextureLevel => point.Level,
            FramebufferAttachmentParameter.DepthSize => texture == null ? 0 : texture.Info.Target is Format.D32_Float or Format.D32_Float_S8X24_UInt ? 32 : texture.Info.Target == Format.D16_UNorm ? 16 : 24,
            FramebufferAttachmentParameter.ComponentType => texture?.Info.View is Format.R32_Float or Format.R32_Float_X8X24_Typeless or Format.R16G16B16A16_Float or Format.R32G32B32A32_Float ? 0x1406 : 0x8C17,
            _ => 0
        };
    }

    /// <summary>What a draw now draws into: filled into <paramref name="into"/> when given, else a new target.</summary>
    internal D3D12Target DrawTarget(D3D12Target? into = null)
    {
        var target = into ?? new D3D12Target();
        into?.Reset();
        if (Framebuffers[DrawFramebuffer] is not { } framebuffer)
        {
            var window = CurrentWindow ?? throw new InvalidOperationException("Nothing to draw into: no framebuffer is bound and no window is current.");
            window.EnsureTargets();
            target.Colors[0] = window.Color;
            target.ColorCount = 1;
            target.Depth = window.Depth;
            target.Owner = window;
            target.OwnerVersion = window.TargetVersion;
            target.ResourceIds[0] = window.Color!.ResourceId;
            target.ResourceIds[8] = window.Depth!.ResourceId;
            target.Width = window.Color.Width;
            target.Height = window.Color.Height;
            return target;
        }
        target.Owner = framebuffer;
        target.OwnerVersion = framebuffer.Version;
        int width = int.MaxValue, height = int.MaxValue;
        for (var slot = 0; slot < framebuffer.DrawBuffers.Length && slot < 8; slot++)
        {
            var buffer = framebuffer.DrawBuffers[slot];
            if (buffer is < Attachment.Color0 or > Attachment.Color7)
                continue;
            var point = framebuffer.Colors[buffer - Attachment.Color0];
            if (Resolve(point) is not { HasImage: true } texture)
                continue;
            target.Colors[slot] = texture;
            target.ColorLevels[slot] = point.Level;
            target.ColorLayers[slot] = point.Layer;
            target.ColorCount = slot + 1;
            target.ResourceIds[slot] = texture.ResourceId;
            width = Math.Min(width, Math.Max(1, texture.Width >> point.Level));
            height = Math.Min(height, Math.Max(1, texture.Height >> point.Level));
        }
        if (Resolve(framebuffer.Depth) is { HasImage: true } depth)
        {
            target.Depth = depth;
            target.DepthLevel = framebuffer.Depth.Level;
            target.DepthLayer = framebuffer.Depth.Layer;
            target.ResourceIds[8] = depth.ResourceId;
            width = Math.Min(width, Math.Max(1, depth.Width >> framebuffer.Depth.Level));
            height = Math.Min(height, Math.Max(1, depth.Height >> framebuffer.Depth.Level));
        }
        target.Width = width == int.MaxValue ? 1 : width;
        target.Height = height == int.MaxValue ? 1 : height;
        return target;
    }

    /// <summary>The image a read from the read framebuffer (ReadPixels, blits) reads, with its level and layer.</summary>
    private (D3D12Texture? Texture, int Level, int Layer) ReadTarget(bool depth = false)
    {
        if (Framebuffers[ReadFramebuffer] is not { } framebuffer)
        {
            var window = CurrentWindow;
            window?.EnsureTargets();
            return (depth ? window?.Depth : window?.Color, 0, 0);
        }
        if (depth)
            return (Resolve(framebuffer.Depth), framebuffer.Depth.Level, framebuffer.Depth.Layer);
        if (framebuffer.ReadBuffer is < Attachment.Color0 or > Attachment.Color7)
            return (null, 0, 0);
        var point = framebuffer.Colors[framebuffer.ReadBuffer - Attachment.Color0];
        return (Resolve(point), point.Level, point.Layer);
    }

    // ---- The bound render targets ----

    /// <summary>The target bound in the command list (null: none, or unknown after a submission).</summary>
    private D3D12Target? activeTarget;
    private D3D12Target? scratchTarget;
    private uint activeDrawFramebuffer;
    private int activeTargetVersion;
    /// <summary>Bumped when a texture that may be attached is replaced, so the bound target is resolved again.</summary>
    internal int TargetGeneration;

    /// <summary>A texture was replaced or deleted: targets naming it are resolved again.</summary>
    internal void ForgetTargetsOf(D3D12Texture texture)
    {
        TargetGeneration++;
        if (activeTarget != null && activeTarget.Uses(texture))
            activeTarget = null;
    }

    /// <summary>The draw target, its textures in the render target and depth states and bound in the command list.</summary>
    internal D3D12Target BindTarget()
    {
        if (activeTarget != null && DrawFramebuffer != 0 && DrawFramebuffer == activeDrawFramebuffer && activeTargetVersion == TargetGeneration
            && Framebuffers[DrawFramebuffer] is { } framebuffer && ReferenceEquals(framebuffer, activeTarget.Owner) && framebuffer.Version == activeTarget.OwnerVersion)
        {
            RequireTargetStates(activeTarget);
            return activeTarget;
        }
        var target = DrawTarget(scratchTarget ??= new D3D12Target());
        if (target.SameAs(activeTarget))
        {
            RequireTargetStates(activeTarget!);
            return activeTarget!;
        }
        scratchTarget = activeTarget;
        activeTarget = target;
        activeDrawFramebuffer = DrawFramebuffer;
        activeTargetVersion = TargetGeneration;
        RequireTargetStates(target);
        Span<CpuDescriptorHandle> colors = stackalloc CpuDescriptorHandle[8];
        var count = 0;
        // Slots without a texture get a null view, so later slots keep their numbers.
        for (var i = 0; i < target.ColorCount; i++)
            colors[count++] = target.Colors[i] is { } color ? TargetView(color, target.ColorLevels[i], target.ColorLayers[i]) : NullTargetView;
        CpuDescriptorHandle? depth = target.Depth is { } depthTexture ? TargetView(depthTexture, target.DepthLevel, target.DepthLayer) : null;
        Commands.OMSetRenderTargets(colors[..count], depth);
        boundViewport = boundScissor = (-1, -1, -1, -1);
        return target;
    }

    private void RequireTargetStates(D3D12Target target)
    {
        for (var i = 0; i < target.ColorCount; i++)
            if (target.Colors[i] is { } color)
            {
                Require(color, ResourceStates.RenderTarget, target.ColorLevels[i], target.ColorLayers[i]);
                color.LastUse = RecordingSerial;
            }
        if (target.Depth is { } depth)
        {
            Require(depth, ResourceStates.DepthWrite, target.DepthLevel, target.DepthLayer);
            depth.LastUse = RecordingSerial;
        }
    }

    // ---- Clears ----

    public override void Clear(ClearMask mask)
    {
        var colors = (mask & ClearMask.Color) != 0 && State.ColorMask != 0;
        var depth = (mask & ClearMask.Depth) != 0 && State.DepthWrite;
        if (!colors && !depth)
            return;
        var target = BindTarget();
        var rect = ClearRect(target);
        if (rect == null)
            return;
        FlushBarriers();
        if (colors)
            for (var i = 0; i < target.ColorCount; i++)
                if (target.Colors[i] is { } color)
                    Commands.ClearRenderTargetView(TargetView(color, target.ColorLevels[i], target.ColorLayers[i]),
                        new Color4(ClearColorValue.X, ClearColorValue.Y, ClearColorValue.Z, ClearColorValue.W), [rect.Value]);
        if (depth && target.Depth is { } depthTexture)
            Commands.ClearDepthStencilView(TargetView(depthTexture, target.DepthLevel, target.DepthLayer),
                ClearFlags.Depth | (depthTexture.Info.Stencil ? ClearFlags.Stencil : 0), ClearDepthValue, 0, [rect.Value]);
    }

    /// <summary>The area a clear covers (the scissor box when the test is on), or null when it is empty.</summary>
    private RawRect? ClearRect(D3D12Target target)
    {
        var (x, y, width, height) = State.ScissorTest ? ClampRect(ScissorRect, target) : (0, 0, target.Width, target.Height);
        return width <= 0 || height <= 0 ? null : new RawRect(x, y, x + width, y + height);
    }

    private static (int X, int Y, int Width, int Height) ClampRect((int X, int Y, int Width, int Height) rect, D3D12Target target)
    {
        var x0 = Math.Clamp(rect.X, 0, target.Width);
        var y0 = Math.Clamp(rect.Y, 0, target.Height);
        var x1 = Math.Clamp(rect.X + rect.Width, 0, target.Width);
        var y1 = Math.Clamp(rect.Y + rect.Height, 0, target.Height);
        return (x0, y0, x1 - x0, y1 - y0);
    }

    public override void ClearBuffer(ClearBufferKind buffer, int drawBuffer, ReadOnlySpan<float> value)
    {
        var target = BindTarget();
        var rect = ClearRect(target);
        if (rect == null)
            return;
        FlushBarriers();
        if (buffer == ClearBufferKind.Color)
        {
            if (drawBuffer < target.ColorCount && target.Colors[drawBuffer] is { } color)
                Commands.ClearRenderTargetView(TargetView(color, target.ColorLevels[drawBuffer], target.ColorLayers[drawBuffer]),
                    new Color4(value[0], value[1], value[2], value[3]), [rect.Value]);
        }
        else if (target.Depth is { } depth)
            Commands.ClearDepthStencilView(TargetView(depth, target.DepthLevel, target.DepthLayer), ClearFlags.Depth, value[0], 0, [rect.Value]);
    }

    // ---- Copies between framebuffers, and reads ----

    public override void BlitFramebuffer(int srcX0, int srcY0, int srcX1, int srcY1, int dstX0, int dstY0, int dstX1, int dstY1, ClearMask mask, TextureFilterMode filter)
    {
        var destination = DrawTarget();
        if ((mask & ClearMask.Color) != 0 && ReadTarget() is { Texture: { HasImage: true } source } read)
            for (var i = 0; i < destination.ColorCount; i++)
                if (destination.Colors[i] is { } color)
                    BlitColor(source, read.Level, read.Layer, color, destination.ColorLevels[i], destination.ColorLayers[i],
                        srcX0, srcY0, srcX1, srcY1, dstX0, dstY0, dstX1, dstY1, filter == TextureFilterMode.Linear);
        if ((mask & ClearMask.Depth) != 0 && ReadTarget(depth: true) is { Texture: { HasImage: true } sourceDepth } readDepth && destination.Depth is { } depthTarget)
            BlitDepth(sourceDepth, readDepth.Level, readDepth.Layer, depthTarget, destination.DepthLevel, destination.DepthLayer,
                srcX0, srcY0, srcX1, srcY1, dstX0, dstY0, dstX1, dstY1);
    }

    private void BlitColor(D3D12Texture source, int sourceLevel, int sourceLayer, D3D12Texture destination, int level, int layer,
        int srcX0, int srcY0, int srcX1, int srcY1, int dstX0, int dstY0, int dstX1, int dstY1, bool linear)
    {
        var sameSize = srcX1 - srcX0 == dstX1 - dstX0 && srcY1 - srcY0 == dstY1 - dstY0 && srcX1 > srcX0 && srcY1 > srcY0;
        if (sameSize && source.Info.Resource == destination.Info.Resource && !ReferenceEquals(source, destination)
            && srcX0 >= 0 && srcY0 >= 0 && dstX0 >= 0 && dstY0 >= 0)
        {
            // A plain copy, clamped to both images.
            var width = Math.Min(srcX1 - srcX0, Math.Min(Math.Max(1, source.Width >> sourceLevel) - srcX0, Math.Max(1, destination.Width >> level) - dstX0));
            var height = Math.Min(srcY1 - srcY0, Math.Min(Math.Max(1, source.Height >> sourceLevel) - srcY0, Math.Max(1, destination.Height >> level) - dstY0));
            if (width <= 0 || height <= 0)
                return;
            Require(source, ResourceStates.CopySource, sourceLevel, sourceLayer);
            Require(destination, ResourceStates.CopyDest, level, layer);
            FlushBarriers();
            Commands.CopyTextureRegion(new TextureCopyLocation(destination.Resource!, (uint)(level + layer * destination.Levels)), (uint)dstX0, (uint)dstY0, 0,
                new TextureCopyLocation(source.Resource!, (uint)(sourceLevel + sourceLayer * source.Levels)), new Box(srcX0, srcY0, 0, srcX0 + width, srcY0 + height, 1));
            source.LastUse = destination.LastUse = RecordingSerial;
            return;
        }
        if (destination.Info.Compressed || source.Info.Compressed)
            return;
        DrawBlit(source, sourceLevel, sourceLayer, destination, level, layer, srcX0, srcY0, srcX1, srcY1, dstX0, dstY0, dstX1, dstY1, linear);
    }

    /// <summary>Depth copies (Direct3D copies depth resources whole): same size and format only.</summary>
    private void BlitDepth(D3D12Texture source, int sourceLevel, int sourceLayer, D3D12Texture destination, int level, int layer,
        int srcX0, int srcY0, int srcX1, int srcY1, int dstX0, int dstY0, int dstX1, int dstY1)
    {
        int width = Math.Max(1, source.Width >> sourceLevel), height = Math.Max(1, source.Height >> sourceLevel);
        if (source.Info.Resource != destination.Info.Resource || ReferenceEquals(source, destination)
            || width != Math.Max(1, destination.Width >> level) || height != Math.Max(1, destination.Height >> level)
            || (srcX0, srcY0, srcX1, srcY1) != (0, 0, width, height) || (dstX0, dstY0, dstX1, dstY1) != (0, 0, width, height))
            return;
        Require(source, ResourceStates.CopySource, sourceLevel, sourceLayer);
        Require(destination, ResourceStates.CopyDest, level, layer);
        FlushBarriers();
        var planes = source.Info.Stencil ? 2 : 1;
        for (var plane = 0; plane < planes; plane++)
            Commands.CopyTextureRegion(
                new TextureCopyLocation(destination.Resource!, (uint)(level + layer * destination.Levels + plane * destination.Levels * destination.Layers)), 0, 0, 0,
                new TextureCopyLocation(source.Resource!, (uint)(sourceLevel + sourceLayer * source.Levels + plane * source.Levels * source.Layers)));
        source.LastUse = destination.LastUse = RecordingSerial;
    }

    public override void ReadPixels(int x, int y, int width, int height, PixelLayout format, PixelType type, void* pixels)
    {
        var (texture, level, layer) = ReadTarget(format is PixelLayout.Depth or PixelLayout.DepthStencil);
        if (texture is not { HasImage: true } || width <= 0 || height <= 0)
            return;
        // Clamp to the image, as reading outside a framebuffer leaves those pixels undefined anyway.
        var imageWidth = Math.Max(1, texture.Width >> level);
        var imageHeight = Math.Max(1, texture.Height >> level);
        var clampedX = Math.Max(0, x);
        var clampedY = Math.Max(0, y);
        width = Math.Min(x + width, imageWidth) - clampedX;
        height = Math.Min(y + height, imageHeight) - clampedY;
        if (width <= 0 || height <= 0)
            return;
        if (Bound(BufferTarget.PixelPack) is { HasStorage: true } pack)
        {
            // Into a pixel pack buffer (CPU memory): read now, as the next use of the pack buffer reads it on the CPU.
            if (pack.Cached)
            {
                ReadImage(texture, level, layer, clampedX, clampedY, width, height, format, type, pack.Mapped + (long)pixels);
                MarkWritten(pack);
                return;
            }
            var staging = new PinnedBytes(pack.Size - (long)pixels);
            ReadImage(texture, level, layer, clampedX, clampedY, width, height, format, type, staging.Pointer);
            WriteStorage(pack, (long)pixels, staging.Data);
            MarkWritten(pack);
            staging.Dispose();
            return;
        }
        ReadImage(texture, level, layer, clampedX, clampedY, width, height, format, type, (byte*)pixels);
    }
}
