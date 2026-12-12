using Brutal;
using Brutal.VulkanApi;

namespace BrutalForge.Graphics.Vulkan;

/// <summary>An OpenGL-style framebuffer object: what is attached where, and which attachments draws write.</summary>
internal sealed class FramebufferObject
{
    public struct AttachmentPoint
    {
        public uint Texture;
        public bool Renderbuffer;
        public int Level, Layer;
    }
    public readonly AttachmentPoint[] Colors = new AttachmentPoint[8];
    public AttachmentPoint Depth;
    public Attachment[] DrawBuffers = [Attachment.Color0];
    public Attachment ReadBuffer = Attachment.Color0;
    public int Version;

    public void Destroy(VulkanGpu gpu) => Version++;
}

/// <summary>The images a render pass draws into, resolved from a framebuffer (or a window) when the pass begins.</summary>
internal sealed class PassTarget
{
    public readonly TextureObject?[] Colors = new TextureObject?[8];
    public readonly int[] ColorLevels = new int[8], ColorLayers = new int[8];
    public int ColorCount;
    public TextureObject? Depth;
    public int DepthLevel, DepthLayer;
    public int Width, Height;
    /// <summary>Identity: the framebuffer (or window) and its version, for telling whether a pass can continue.</summary>
    public object? Owner;
    public int OwnerVersion;
    public readonly int[] TextureVersions = new int[9];

    public bool SameAs(PassTarget? other)
    {
        if (other == null || !ReferenceEquals(Owner, other.Owner) || OwnerVersion != other.OwnerVersion || ColorCount != other.ColorCount)
            return false;
        for (var i = 0; i < ColorCount; i++)
            if (!ReferenceEquals(Colors[i], other.Colors[i]) || ColorLevels[i] != other.ColorLevels[i] || ColorLayers[i] != other.ColorLayers[i]
                || TextureVersions[i] != other.TextureVersions[i])
                return false;
        return ReferenceEquals(Depth, other.Depth) && DepthLevel == other.DepthLevel && DepthLayer == other.DepthLayer && TextureVersions[8] == other.TextureVersions[8];
    }

    public bool Uses(TextureObject texture) => ReferenceEquals(Depth, texture) || Array.IndexOf(Colors, texture) >= 0;

    public void Reset()
    {
        Array.Clear(Colors);
        Array.Clear(ColorLevels);
        Array.Clear(ColorLayers);
        Array.Clear(TextureVersions);
        ColorCount = DepthLevel = DepthLayer = Width = Height = OwnerVersion = 0;
        Depth = null;
        Owner = null;
    }
}

internal sealed unsafe partial class VulkanGpu
{
    public override GpuFramebuffer GenFramebuffer() => new(Framebuffers.Add(new FramebufferObject()));

    public override void DeleteFramebuffer(GpuFramebuffer framebuffer)
    {
        if (Framebuffers[framebuffer.Id] is { } item)
            item.Destroy(this);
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
        var point = new FramebufferObject.AttachmentPoint
        {
            Texture = texture,
            Level = level,
            Layer = textureTarget is >= TextureTarget.CubeMapPositiveX and <= TextureTarget.CubeMapNegativeZ ? (int)(textureTarget - TextureTarget.CubeMapPositiveX) : layer
        };
        Attach(framebuffer, attachment, point);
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

    private TextureObject? Resolve(FramebufferObject.AttachmentPoint point)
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
            if (Resolve(point) is not { } texture || texture.Image.IsNull())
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
            FramebufferAttachmentParameter.DepthSize => texture == null ? 0 : texture.VkFormat is VkFormat.D32SFloat or VkFormat.D32SFloatS8UInt ? 32 : texture.VkFormat == VkFormat.D16UNorm ? 16 : 24,
            FramebufferAttachmentParameter.ComponentType => texture?.VkFormat is VkFormat.D32SFloat or VkFormat.D32SFloatS8UInt or VkFormat.R16G16B16A16SFloat or VkFormat.R32G32B32A32SFloat ? 0x1406 : 0x8C17,
            _ => 0
        };
    }

    /// <summary>The images the draw framebuffer (or the window) draws into now.</summary>
    /// <summary>What a draw now draws into: filled into <paramref name="into"/> when given (reused, so the check every draw
    /// makes allocates nothing), else a new target.</summary>
    internal PassTarget DrawTarget(PassTarget? into = null)
    {
        var target = into ?? new PassTarget();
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
            target.Width = window.Color!.Width;
            target.Height = window.Color.Height;
        }
        else
        {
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
                target.TextureVersions[slot] = texture.Version;
                width = Math.Min(width, Math.Max(1, texture.Width >> point.Level));
                height = Math.Min(height, Math.Max(1, texture.Height >> point.Level));
            }
            if (Resolve(framebuffer.Depth) is { HasImage: true } depth)
            {
                target.Depth = depth;
                target.DepthLevel = framebuffer.Depth.Level;
                target.DepthLayer = framebuffer.Depth.Layer;
                target.TextureVersions[8] = depth.Version;
                width = Math.Min(width, Math.Max(1, depth.Width >> framebuffer.Depth.Level));
                height = Math.Min(height, Math.Max(1, depth.Height >> framebuffer.Depth.Level));
            }
            target.Width = width == int.MaxValue ? 1 : width;
            target.Height = height == int.MaxValue ? 1 : height;
        }
        return target;
    }

    /// <summary>The image a read from the read framebuffer (ReadPixels, blits) reads, with its level and layer.</summary>
    private (TextureObject? Texture, int Level, int Layer) ReadTarget(bool depth = false)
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

    // ---- Render passes and framebuffers ----

    private readonly record struct RenderPassKey(VkFormat C0, VkFormat C1, VkFormat C2, VkFormat C3, VkFormat C4, VkFormat C5, VkFormat C6, VkFormat C7,
        int ColorCount, VkFormat Depth, int ClearMask);
    private readonly Dictionary<RenderPassKey, VkRenderPass> renderPasses = [];

    private static RenderPassKey PassKey(PassTarget target, int clearMask)
    {
        VkFormat Format(int i) => i < target.ColorCount && target.Colors[i] is { } color ? color.VkFormat : VkFormat.Undefined;
        return new RenderPassKey(Format(0), Format(1), Format(2), Format(3), Format(4), Format(5), Format(6), Format(7),
            target.ColorCount, target.Depth?.VkFormat ?? VkFormat.Undefined, clearMask);
    }

    /// <summary>ClearMask bit 16 + i: colour slot i holds nothing worth loading (<see cref="TextureObject.ContentsUndefined"/>).</summary>
    private const int DiscardColor = 1 << 16;
    /// <summary>ClearMask bit 24: the depth and stencil image holds nothing worth loading.</summary>
    private const int DiscardDepth = 1 << 24;

    /// <summary>A render pass for <paramref name="key"/>; bit i of ClearMask clears colour slot i, bit 8 depth and stencil,
    /// and the discard bits skip loading (tile-based GPUs then read nothing from memory).</summary>
    private VkRenderPass RenderPass(RenderPassKey key)
    {
        if (renderPasses.TryGetValue(key, out var pass))
            return pass;
        Span<VkFormat> colors = [key.C0, key.C1, key.C2, key.C3, key.C4, key.C5, key.C6, key.C7];
        var attachments = stackalloc VkAttachmentDescription[9];
        var references = stackalloc VkAttachmentReference[9];
        var count = 0;
        for (var i = 0; i < key.ColorCount; i++)
        {
            if (colors[i] == VkFormat.Undefined)
            {
                references[i] = new VkAttachmentReference { Attachment = -1, Layout = VkImageLayout.Undefined };
                continue;
            }
            attachments[count] = new VkAttachmentDescription
            {
                Format = colors[i],
                Samples = VkSampleCountFlags._1Bit,
                LoadOp = (key.ClearMask & (1 << i)) != 0 ? VkAttachmentLoadOp.Clear
                    : (key.ClearMask & (DiscardColor << i)) != 0 ? VkAttachmentLoadOp.DontCare : VkAttachmentLoadOp.Load,
                StoreOp = VkAttachmentStoreOp.Store,
                StencilLoadOp = VkAttachmentLoadOp.DontCare,
                StencilStoreOp = VkAttachmentStoreOp.DontCare,
                InitialLayout = VkImageLayout.General,
                FinalLayout = VkImageLayout.General
            };
            references[i] = new VkAttachmentReference { Attachment = count++, Layout = VkImageLayout.General };
        }
        VkAttachmentReference depthReference = default;
        if (key.Depth != VkFormat.Undefined)
        {
            var clear = (key.ClearMask & 0x100) != 0;
            var load = clear ? VkAttachmentLoadOp.Clear : (key.ClearMask & DiscardDepth) != 0 ? VkAttachmentLoadOp.DontCare : VkAttachmentLoadOp.Load;
            attachments[count] = new VkAttachmentDescription
            {
                Format = key.Depth,
                Samples = VkSampleCountFlags._1Bit,
                LoadOp = load,
                StoreOp = VkAttachmentStoreOp.Store,
                StencilLoadOp = load,
                StencilStoreOp = VkAttachmentStoreOp.Store,
                InitialLayout = VkImageLayout.General,
                FinalLayout = VkImageLayout.General
            };
            depthReference = new VkAttachmentReference { Attachment = count++, Layout = VkImageLayout.General };
        }
        var subpass = new VkSubpassDescription
        {
            PipelineBindPoint = VkPipelineBindPoint.Graphics,
            ColorAttachmentCount = key.ColorCount,
            ColorAttachments = references,
            DepthStencilAttachment = key.Depth != VkFormat.Undefined ? &depthReference : null
        };
        var info = new VkRenderPassCreateInfo { AttachmentCount = count, Attachments = attachments, SubpassCount = 1, Subpasses = &subpass };
        return renderPasses[key] = Device.CreateRenderPass(in info, null);
    }

    // The pass by handle: Vulkan handle structs have no IEquatable, so comparing them would box on every lookup.
    private readonly record struct FramebufferKey(nint Pass, int Width, int Height, ulong V0, ulong V1, ulong V2, ulong V3, ulong V4, ulong V5, ulong V6, ulong V7, ulong V8);
    private readonly Dictionary<FramebufferKey, VkFramebuffer> framebufferObjects = [];
    private readonly Dictionary<TextureObject, List<FramebufferKey>> framebufferUses = [];

    private VkFramebuffer FramebufferFor(PassTarget target, VkRenderPass pass)
    {
        var views = stackalloc VkImageView[9];
        var count = 0;
        Span<ulong> handles = stackalloc ulong[9];
        for (var i = 0; i < target.ColorCount; i++)
            if (target.Colors[i] is { } color)
                handles[count] = (ulong)(views[count++] = AttachmentView(color, target.ColorLevels[i], target.ColorLayers[i])).VkHandle;
        if (target.Depth is { } depth)
            handles[count] = (ulong)(views[count++] = AttachmentView(depth, target.DepthLevel, target.DepthLayer)).VkHandle;
        var key = new FramebufferKey(pass.VkHandle, target.Width, target.Height, handles[0], handles[1], handles[2], handles[3], handles[4], handles[5], handles[6], handles[7], handles[8]);
        if (framebufferObjects.TryGetValue(key, out var framebuffer))
            return framebuffer;
        var info = new VkFramebufferCreateInfo { RenderPass = pass, AttachmentCount = count, Attachments = views, Width = target.Width, Height = target.Height, Layers = 1 };
        framebuffer = framebufferObjects[key] = Device.CreateFramebuffer(in info, null);
        for (var i = 0; i < target.ColorCount; i++)
            if (target.Colors[i] is { } color)
                Use(color, key);
        if (target.Depth is { } depthTexture)
            Use(depthTexture, key);
        return framebuffer;

        void Use(TextureObject texture, FramebufferKey used)
        {
            if (!framebufferUses.TryGetValue(texture, out var list))
                framebufferUses[texture] = list = [];
            list.Add(used);
        }
    }

    /// <summary>Drops the Vulkan framebuffers that use <paramref name="texture"/>'s current views (it is being replaced).</summary>
    internal void ForgetFramebuffersOf(TextureObject texture)
    {
        if (activeTarget != null && activeTarget.Uses(texture))
            EndPass();
        if (pendingClear?.Target.Uses(texture) == true)
            FlushPendingClear();
        if (!framebufferUses.Remove(texture, out var keys))
            return;
        foreach (var key in keys)
            if (framebufferObjects.Remove(key, out var framebuffer))
            {
                var device = Device;
                Defer(() => device.DestroyFramebuffer(framebuffer, null));
            }
    }

    // ---- Pass state ----

    private bool passActive;
    private PassTarget? activeTarget;
    private VkRenderPass activePass;
    private (int X, int Y, int Width, int Height) passViewport = (-1, -1, -1, -1), passScissor = (-1, -1, -1, -1);
    private (float Factor, float Units) passDepthBias = (float.NaN, float.NaN);

    /// <summary>A clear waiting to become the next pass's load operation.</summary>
    private sealed record PendingClear(PassTarget Target, int Mask, Brutal.Numerics.float4[] Colors, float Depth);
    private PendingClear? pendingClear;

    /// <summary>Ends the render pass (if any), so the next command can run outside one.</summary>
    /// <summary>A draw in the active pass wrote storage from its fragment stage: the pass ends with a full barrier.</summary>
    internal bool passWroteStorage;
    /// <summary>Value of <see cref="FullBarrierSerial"/> after the last <see cref="PassEndBarrier"/>; while no full barrier
    /// follows it, vertex shaders must not read what that pass wrote.</summary>
    private long vertexHazardAt = -1;

    /// <summary>
    /// Ends a pass whose writes are only attachments: later fragment, compute and transfer work waits for them, but vertex
    /// work does not, so tile-based GPUs overlap the next pass's vertex shading with this pass's fragments. A draw whose
    /// vertex stage reads images or storage gets a full barrier first (<see cref="ResolveVertexHazard"/>).
    /// </summary>
    private void PassEndBarrier(Brutal.VulkanApi.CommandBuffer buffer)
    {
        var barrier = new VkMemoryBarrier
        {
            SrcAccessMask = VkAccessFlags.MemoryWriteBit,
            DstAccessMask = VkAccessFlags.MemoryReadBit | VkAccessFlags.MemoryWriteBit
        };
        const VkPipelineStageFlags after = VkPipelineStageFlags.FragmentShaderBit | VkPipelineStageFlags.EarlyFragmentTestsBit
            | VkPipelineStageFlags.LateFragmentTestsBit | VkPipelineStageFlags.ColorAttachmentOutputBit
            | VkPipelineStageFlags.ComputeShaderBit | VkPipelineStageFlags.TransferBit | VkPipelineStageFlags.HostBit;
        buffer.PipelineBarrier(VkPipelineStageFlags.AllCommandsBit, after, 0, new ReadOnlySpan<VkMemoryBarrier>(&barrier, 1), [], []);
        vertexHazardAt = FullBarrierSerial;
    }

    /// <summary>Before a draw whose vertex stage reads resources: a full barrier when a pass ended without one.</summary>
    private void ResolveVertexHazard(ProgramObject program)
    {
        if (!program.VertexReadsResources || vertexHazardAt != FullBarrierSerial)
            return;
        if (passActive)
        {
            // The pass that may hold the hazard ended before this one began: end this one too and wait.
            EndPass();
        }
        FullBarrier(commands);
        vertexHazardAt = -1;
    }

    internal void EndPass()
    {
        if (passActive)
        {
            EndQueriesForPass();
            commands.EndRenderPass();
            if (passWroteStorage)
                FullBarrier(commands);
            else
                PassEndBarrier(commands);
            passWroteStorage = false;
            passActive = false;
            var ended = activeTarget;
            activeTarget = null;
            // Nothing else holds the ended pass's target: the next pass check fills it again.
            if (!Trace)
                scratchTarget = ended;
            boundPipeline = default;
            if (Trace && ended != null)
            {
                var value = stackalloc float[4];
                for (var i = 0; i < ended.ColorCount; i++)
                    if (ended.Colors[i] is { } color)
                    {
                        var saved = (PackAlignment, PackRowLength, PackSkipPixels, PackSkipRows);
                        (PackAlignment, PackRowLength, PackSkipPixels, PackSkipRows) = (4, 0, 0, 0);
                        ReadImage(color, ended.ColorLevels[i], ended.ColorLayers[i], ended.Width / 2 + 30, ended.Height / 2 + 30, 1, 1, PixelLayout.Rgba, PixelType.Float, (byte*)value);
                        (PackAlignment, PackRowLength, PackSkipPixels, PackSkipRows) = saved;
                        Console.Error.WriteLine($"[vk]   end: color {i} centre {value[0]:0.###} {value[1]:0.###} {value[2]:0.###} {value[3]:0.###}");
                    }
            }
        }
    }

    /// <summary>The main command buffer, outside any render pass, with pending clears done.</summary>
    internal Brutal.VulkanApi.CommandBuffer OutsidePass()
    {
        EndPass();
        FlushPendingClear();
        return commands;
    }

    private void FlushPendingClear()
    {
        if (pendingClear is not { } clear)
            return;
        pendingClear = null;
        BeginPass(clear.Target, clear);
        EndPass();
    }

    /// <summary>Begins (or continues) the render pass that draws into the current draw framebuffer.</summary>
    private PassTarget? scratchTarget;
    private uint activeDrawFramebuffer;
    private int activeAttachmentGeneration;
    internal int AttachmentGeneration;

    internal void EnsurePass()
    {
        if (passActive && !Trace && DrawFramebuffer != 0 && DrawFramebuffer == activeDrawFramebuffer &&
            activeAttachmentGeneration == AttachmentGeneration &&
            Framebuffers[DrawFramebuffer] is { } framebuffer && ReferenceEquals(framebuffer, activeTarget!.Owner) &&
            framebuffer.Version == activeTarget.OwnerVersion)
            return;
        var target = DrawTarget(scratchTarget ??= new PassTarget());
        if (passActive && target.SameAs(activeTarget))
            return;
        // The pass (or a pending clear) keeps this one.
        scratchTarget = null;
        EndPass();
        PendingClear? clear = null;
        if (pendingClear is { } pending)
        {
            if (pending.Target.SameAs(target))
            {
                clear = pending;
                pendingClear = null;
            }
            else
                FlushPendingClear();
        }
        BeginPass(target, clear);
    }

    private void BeginPass(PassTarget target, PendingClear? clear)
    {
        ReleasePresent();
        var mask = clear?.Mask ?? 0;
        // Attachments whose contents are undefined (the window's images after a present, as EGL destroys them on swap)
        // are not loaded. Drawing defines them again.
        for (var i = 0; i < target.ColorCount; i++)
            if (target.Colors[i] is { ContentsUndefined: true } color)
            {
                if ((mask & (1 << i)) == 0)
                    mask |= DiscardColor << i;
                color.ContentsUndefined = false;
            }
        if (target.Depth is { ContentsUndefined: true } depthImage)
        {
            if ((mask & 0x100) == 0)
                mask |= DiscardDepth;
            depthImage.ContentsUndefined = false;
        }
        var pass = RenderPass(PassKey(target, mask));
        var compatible = mask == 0 ? pass : RenderPass(PassKey(target, 0));
        var framebuffer = FramebufferFor(target, compatible);
        var values = stackalloc VkClearValue[9];
        var count = 0;
        for (var i = 0; i < target.ColorCount; i++)
            if (target.Colors[i] != null)
                values[count++].Color.Float32 = clear != null ? clear.Colors[i] : default;
        if (target.Depth != null)
            values[count++].DepthStencil = new VkClearDepthStencilValue { Depth = clear?.Depth ?? 1 };
        var begin = new VkRenderPassBeginInfo
        {
            RenderPass = pass,
            Framebuffer = framebuffer,
            RenderArea = new VkRect2D(target.Width, target.Height),
            ClearValueCount = count,
            ClearValues = values
        };
        if (Trace)
            Console.Error.WriteLine($"[vk] pass {target.Width}x{target.Height} owner {target.Owner?.GetType().Name} colors {target.ColorCount} ({string.Join(",", target.Colors.Take(target.ColorCount).Select(c => c?.VkFormat.ToString() ?? "-"))}) depth {target.Depth?.VkFormat} clear 0x{mask:X} {(clear != null ? clear.Colors[0].ToString() : "")}");
        // Producers already publish their writes at pass end, after copies and dispatches, or at submission start.
        StatPasses++;
        if (Profile)
            ProfileMark($"pass {target.Width}x{target.Height} {target.Owner?.GetType().Name} {target.ColorCount}c{(target.Depth != null ? "+d" : "")} clear {mask:X}");
        commands.BeginRenderPass(in begin, VkSubpassContents.Inline);
        passActive = true;
        activeTarget = target;
        activeDrawFramebuffer = DrawFramebuffer;
        activeAttachmentGeneration = AttachmentGeneration;
        activePass = compatible;
        passViewport = passScissor = (-1, -1, -1, -1);
        passDepthBias = (float.NaN, float.NaN);
        boundPipeline = default;
        for (var i = 0; i < target.ColorCount; i++)
            if (target.Colors[i] is { } color)
                color.LastUse = RecordingSerial;
        if (target.Depth != null)
            target.Depth.LastUse = RecordingSerial;
        BeginQueriesForPass();
    }

    // ---- Clears ----

    public override void Clear(ClearMask mask)
    {
        var target = DrawTarget();
        var colors = (mask & ClearMask.Color) != 0 && State.ColorMask != 0;
        var depth = (mask & ClearMask.Depth) != 0 && State.DepthWrite && target.Depth != null;
        if (!colors && !depth)
            return;
        var rect = State.ScissorTest ? ClampRect(ScissorRect, target) : (0, 0, target.Width, target.Height);
        var full = rect == (0, 0, target.Width, target.Height);
        var clearMask = 0;
        var values = new Brutal.Numerics.float4[8];
        if (colors)
            for (var i = 0; i < target.ColorCount; i++)
                if (target.Colors[i] != null)
                {
                    clearMask |= 1 << i;
                    values[i] = ClearColorValue;
                }
        if (depth)
            clearMask |= 0x100;
        if (full && !(passActive && target.SameAs(activeTarget)))
        {
            // At the start of a pass: the pass's load operation clears (cheap on tiled GPUs).
            if (pendingClear is { } pending && pending.Target.SameAs(target))
            {
                for (var i = 0; i < 8; i++)
                    if ((clearMask & (1 << i)) != 0)
                        pending.Colors[i] = values[i];
                pendingClear = pending with { Mask = pending.Mask | clearMask, Depth = depth ? ClearDepthValue : pending.Depth };
                return;
            }
            EndPass();
            FlushPendingClear();
            pendingClear = new PendingClear(target, clearMask, values, ClearDepthValue);
            return;
        }
        EnsurePass();
        ClearAttachments(clearMask, values, ClearDepthValue, rect);
    }

    private static (int X, int Y, int Width, int Height) ClampRect((int X, int Y, int Width, int Height) rect, PassTarget target)
    {
        var x0 = Math.Clamp(rect.X, 0, target.Width);
        var y0 = Math.Clamp(rect.Y, 0, target.Height);
        var x1 = Math.Clamp(rect.X + rect.Width, 0, target.Width);
        var y1 = Math.Clamp(rect.Y + rect.Height, 0, target.Height);
        return (x0, y0, x1 - x0, y1 - y0);
    }

    private void ClearAttachments(int mask, Brutal.Numerics.float4[] colors, float depth, (int X, int Y, int Width, int Height) rect)
    {
        if (rect.Width <= 0 || rect.Height <= 0 || activeTarget == null)
            return;
        var clears = stackalloc VkClearAttachment[9];
        var count = 0;
        for (var i = 0; i < activeTarget.ColorCount; i++)
            if ((mask & (1 << i)) != 0 && activeTarget.Colors[i] != null)
            {
                clears[count] = new VkClearAttachment { AspectMask = VkImageAspectFlags.ColorBit, ColorAttachment = i };
                clears[count++].ClearValue.Color.Float32 = colors[i];
            }
        if ((mask & 0x100) != 0 && activeTarget.Depth is { } depthTexture)
        {
            clears[count] = new VkClearAttachment { AspectMask = depthTexture.Aspect };
            clears[count++].ClearValue.DepthStencil = new VkClearDepthStencilValue { Depth = depth };
        }
        if (count == 0)
            return;
        var clearRect = new VkClearRect { Rect = new VkRect2D { Offset = new VkOffset2D(rect.X, rect.Y), Extent = new VkExtent2D(rect.Width, rect.Height) }, LayerCount = 1 };
        commands.ClearAttachments(new ReadOnlySpan<VkClearAttachment>(clears, count), new ReadOnlySpan<VkClearRect>(&clearRect, 1));
    }

    public override void ClearBuffer(ClearBufferKind buffer, int drawBuffer, ReadOnlySpan<float> value)
    {
        var target = DrawTarget();
        var rect = State.ScissorTest ? ClampRect(ScissorRect, target) : (0, 0, target.Width, target.Height);
        var colors = new Brutal.Numerics.float4[8];
        int mask;
        var depth = 1f;
        if (buffer == ClearBufferKind.Color)
        {
            if (drawBuffer >= 8)
                return;
            colors[drawBuffer] = new Brutal.Numerics.float4(value[0], value[1], value[2], value[3]);
            mask = 1 << drawBuffer;
        }
        else
        {
            depth = value[0];
            mask = 0x100;
        }
        if (rect == (0, 0, target.Width, target.Height) && !(passActive && target.SameAs(activeTarget)))
        {
            if (pendingClear is { } pending && pending.Target.SameAs(target))
            {
                if (buffer == ClearBufferKind.Color)
                    pending.Colors[drawBuffer] = colors[drawBuffer];
                pendingClear = pending with { Mask = pending.Mask | mask, Depth = buffer == ClearBufferKind.Color ? pending.Depth : depth };
                return;
            }
            EndPass();
            FlushPendingClear();
            pendingClear = new PendingClear(target, mask, colors, depth);
            return;
        }
        EnsurePass();
        ClearAttachments(mask, colors, depth, rect);
    }

    // ---- Copies between framebuffers, and reads ----

    public override void BlitFramebuffer(int srcX0, int srcY0, int srcX1, int srcY1, int dstX0, int dstY0, int dstX1, int dstY1, ClearMask mask, TextureFilterMode filter)
    {
        var destination = DrawTarget();
        // A colour-only blit is drawn inside the destination's pass where it can be (see TryBlitDraw).
        if (mask == ClearMask.Color && ReadTarget() is { Texture: { } drawn } drawnRead
            && TryBlitDraw(destination, drawn, drawnRead.Level, drawnRead.Layer, srcX0, srcY0, srcX1, srcY1, dstX0, dstY0, dstX1, dstY1,
                filter == TextureFilterMode.Linear))
            return;
        var commandBuffer = OutsidePass();
        if ((mask & ClearMask.Color) != 0 && ReadTarget() is { Texture: { } source } read)
            for (var i = 0; i < destination.ColorCount; i++)
                if (destination.Colors[i] is { } color)
                    Blit(commandBuffer, source, read.Level, read.Layer, color, destination.ColorLevels[i], destination.ColorLayers[i],
                        srcX0, srcY0, srcX1, srcY1, dstX0, dstY0, dstX1, dstY1, filter == TextureFilterMode.Linear);
        if ((mask & ClearMask.Depth) != 0 && ReadTarget(depth: true) is { Texture: { } sourceDepth } readDepth && destination.Depth is { } depthTarget)
            Blit(commandBuffer, sourceDepth, readDepth.Level, readDepth.Layer, depthTarget, destination.DepthLevel, destination.DepthLayer,
                srcX0, srcY0, srcX1, srcY1, dstX0, dstY0, dstX1, dstY1, false);
    }

    private void Blit(Brutal.VulkanApi.CommandBuffer commandBuffer, TextureObject source, int sourceLevel, int sourceLayer, TextureObject destination, int level, int layer,
        int srcX0, int srcY0, int srcX1, int srcY1, int dstX0, int dstY0, int dstX1, int dstY1, bool linear)
    {
        if (source.Image.IsNull() || destination.Image.IsNull())
            return;
        if (Profile)
            ProfileMark($"blit {srcX1 - srcX0}x{srcY1 - srcY0} -> {dstX1 - dstX0}x{dstY1 - dstY0}{(destination.IsDepth ? " depth" : "")}");
        var sourceLayers = new VkImageSubresourceLayers { AspectMask = source.IsDepth ? VkImageAspectFlags.DepthBit : VkImageAspectFlags.ColorBit, MipLevel = sourceLevel, BaseArrayLayer = sourceLayer, LayerCount = 1 };
        var destinationLayers = new VkImageSubresourceLayers { AspectMask = destination.IsDepth ? VkImageAspectFlags.DepthBit : VkImageAspectFlags.ColorBit, MipLevel = level, BaseArrayLayer = layer, LayerCount = 1 };
        var sameSize = srcX1 - srcX0 == dstX1 - dstX0 && srcY1 - srcY0 == dstY1 - dstY0 && srcX1 > srcX0 && srcY1 > srcY0;
        if (sameSize && source.VkFormat == destination.VkFormat)
        {
            // A plain copy: depth formats can rarely be blitted.
            var x = Math.Max(0, Math.Min(srcX0, dstX0) < 0 ? -Math.Min(srcX0, dstX0) : 0);
            var width = Math.Min(srcX1 - srcX0, Math.Min(Math.Max(1, source.Width >> sourceLevel) - srcX0, Math.Max(1, destination.Width >> level) - dstX0));
            var height = Math.Min(srcY1 - srcY0, Math.Min(Math.Max(1, source.Height >> sourceLevel) - srcY0, Math.Max(1, destination.Height >> level) - dstY0));
            if (width <= 0 || height <= 0 || srcX0 < 0 || srcY0 < 0 || dstX0 < 0 || dstY0 < 0)
                return;
            var copy = new VkImageCopy
            {
                SrcSubresource = sourceLayers, DstSubresource = destinationLayers,
                SrcOffset = new VkOffset3D(srcX0, srcY0, 0), DstOffset = new VkOffset3D(dstX0, dstY0, 0),
                Extent = new VkExtent3D(width, height, 1)
            };
            commandBuffer.CopyImage(source.Image, VkImageLayout.General, destination.Image, VkImageLayout.General, new ReadOnlySpan<VkImageCopy>(&copy, 1));
        }
        else
        {
            if (source.IsDepth || destination.IsDepth)
                return;
            var region = new VkImageBlit { SrcSubresource = sourceLayers, DstSubresource = destinationLayers };
            region.SrcOffsets[0] = new VkOffset3D(srcX0, srcY0, 0);
            region.SrcOffsets[1] = new VkOffset3D(srcX1, srcY1, 1);
            region.DstOffsets[0] = new VkOffset3D(dstX0, dstY0, 0);
            region.DstOffsets[1] = new VkOffset3D(dstX1, dstY1, 1);
            commandBuffer.BlitImage(source.Image, VkImageLayout.General, destination.Image, VkImageLayout.General, new ReadOnlySpan<VkImageBlit>(&region, 1),
                linear && Supports(source.VkFormat, VkFormatFeatureFlags.SampledImageFilterLinearBit) ? VkFilter.Linear : VkFilter.Nearest);
        }
        FullBarrier(commandBuffer);
        source.LastUse = destination.LastUse = RecordingSerial;
        destination.ContentsUndefined = false;
    }

    public override void ReadPixels(int x, int y, int width, int height, PixelLayout format, PixelType type, void* pixels)
    {
        var (texture, level, layer) = ReadTarget(format is PixelLayout.Depth or PixelLayout.DepthStencil);
        if (texture == null || texture.Image.IsNull() || width <= 0 || height <= 0)
            return;
        OutsidePass();
        // Clamp to the image, as reading outside a framebuffer leaves those pixels undefined anyway.
        var imageWidth = Math.Max(1, texture.Width >> level);
        var imageHeight = Math.Max(1, texture.Height >> level);
        if (x < 0 || y < 0 || x + width > imageWidth || y + height > imageHeight)
        {
            var clampedX = Math.Max(0, x);
            var clampedY = Math.Max(0, y);
            width = Math.Min(x + width, imageWidth) - clampedX;
            height = Math.Min(y + height, imageHeight) - clampedY;
            x = clampedX;
            y = clampedY;
            if (width <= 0 || height <= 0)
                return;
        }
        if (Bound(BufferTarget.PixelPack) is { } pack && !pack.Storage.IsNull)
        {
            // Into a pixel pack buffer: a GPU copy when the layouts match, so the CPU need not wait.
            if (TextureConversion.TexelSize(texture.VkFormat) == TextureConversion.SourceTexelSize(format, type)
                && (format, type, texture.VkFormat) is (PixelLayout.Rgba, PixelType.UnsignedByte, VkFormat.R8G8B8A8UNorm) or (PixelLayout.Rgba, PixelType.Float, VkFormat.R32G32B32A32SFloat)
                && PackRowLength == 0 && PackSkipPixels == 0 && PackSkipRows == 0)
            {
                var region = new VkBufferImageCopy
                {
                    BufferOffset = new ByteSize64((ulong)(pack.Storage.Offset + (long)pixels)),
                    ImageSubresource = new VkImageSubresourceLayers { AspectMask = VkImageAspectFlags.ColorBit, MipLevel = level, BaseArrayLayer = layer, LayerCount = 1 },
                    ImageOffset = new VkOffset3D(x, y, 0),
                    ImageExtent = new VkExtent3D(width, height, 1)
                };
                commands.CopyImageToBuffer(texture.Image, VkImageLayout.General, pack.Storage.Buffer, new ReadOnlySpan<VkBufferImageCopy>(&region, 1));
                FullBarrier(commands);
                MarkWritten(pack);
                texture.LastUse = RecordingSerial;
                return;
            }
            ReadImage(texture, level, layer, x, y, width, height, format, type, pack.Storage.Mapped + (long)pixels);
            return;
        }
        ReadImage(texture, level, layer, x, y, width, height, format, type, (byte*)pixels);
    }
}
