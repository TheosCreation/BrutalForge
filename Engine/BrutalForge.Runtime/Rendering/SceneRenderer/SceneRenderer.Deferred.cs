using BrutalForge.Runtime.Text;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Brutal.Numerics;
using Brutal.TextureApi;
using BrutalForge.Runtime.Assets;
using BrutalForge.Runtime.Diagnostics;
using BrutalForge.Runtime.Documents;
using BrutalForge.Runtime.Physics;
using BrutalForge.Runtime.Scenes;
using Brutal.GlfwApi;
using BrutalForge.Graphics;
using BrutalForge.Runtime.Logging;
using BrutalForge.Runtime.Rendering;
using static BrutalForge.Graphics.Gpu;
namespace BrutalForge.Runtime.Rendering;

/// <summary>
/// Deferred shading (https://learnopengl.com/Advanced-Lighting/Deferred-Shading). With <see cref="DeferredShading"/> on,
/// the main view draws opaque level geometry into a G-buffer (base colour, normal, emission, world position, baked
/// light) and lights it in one full-screen pass, then copies the depth back so the forward passes that follow (vertex
/// opacity overlays, actors, transparency, particles, weather, viewmodel) draw over it as before. The lighting pass runs
/// the same shadeWorld function as forward shading, so both paths look the same; materials whose colour is not plain
/// lighting (views into textures, cubemap rooms, unlit, games' surface modes) are finished in the G-buffer pass and copied
/// through. Offscreen and probe views (<c>ScenePass</c>) stay forward.
/// </summary>
public sealed partial class SceneRenderer
{
    /// <summary>The active render pipeline uses deferred shading for the main view. Devices that cannot write all
    /// <see cref="GBuffer.Attachments"/> colour targets at once (OpenGL ES on Mali GPUs allows 4) render forward, and so do
    /// <see cref="DeviceTier.Low"/> devices: their tile-based GPUs spend more writing and reading the G-buffer than they save.</summary>
    public bool DeferredShading => Pipeline.RenderingPath == RenderingPath.Deferred
        && (!ShaderSourceLoader.IsEs || GlesShaderTranslator.MaxDrawBuffers >= GBuffer.Attachments)
        && DeviceClass.Tier != DeviceTier.Low;

    /// <summary>Frames lit by the deferred lighting pass (diagnostics and checks).</summary>
    internal int DeferredResolves { get; set; }
    internal GBuffer gBuffer => viewTargets[viewSlot].GBuffer;
    internal GpuVertexArray deferredVao;
    /// <summary>Target framebuffers whose depth could not take the G-buffer's depth; they render forward.</summary>
    internal readonly HashSet<uint> forwardOnlyTargets = [];
    /// <summary>Targets whose depth took the G-buffer's copy once: they are not checked again (glGetError waits for the driver).</summary>
    internal readonly HashSet<uint> deferredDepthChecked = [];
    internal const int GBufferUnit = 10;

    internal readonly record struct DeferredPass(uint Target, int X, int Y, int Width, int Height);

    /// <summary>Starts the G-buffer pass when deferred shading applies to this draw, or returns null to render forward.</summary>
    internal DeferredPass? BeginDeferredGeometry(ScenePass? pass)
    {
        if (!DeferredShading || pass != null)
            return null;
        var target = sceneTarget.Framebuffer;
        // The default framebuffer's depth format is the window's; the G-buffer's depth cannot be copied into it reliably.
        if (target == 0 || forwardOnlyTargets.Contains(target))
            return null;
        var viewport = sceneTarget.Viewport;
        var deferred = new DeferredPass(target, viewport.X, viewport.Y, viewport.Z, viewport.W);
        // Same pixel coordinates as the target, so screen-space effects (retro dither, offscreen view lookups) match forward.
        gBuffer.Resize(deferred.X + deferred.Width, deferred.Y + deferred.Height);
        gBuffer.ShareDepth(target);
        BindFramebuffer(FramebufferTarget.Framebuffer, gBuffer.Framebuffer);
        gBuffer.UseAllAttachments();
        Viewport(deferred.X, deferred.Y, deferred.Width, deferred.Height);
        Span<float> zero = [0, 0, 0, 0];
        for (var i = 0; i < GBuffer.Attachments; i++)
            // The binding types glClearBufferfv's buffer enum as a buffer handle; both are a 32-bit value.
            ClearBuffer(ClearBufferKind.Color, i, zero);
        Span<float> far = [1];
        ClearBuffer(ClearBufferKind.Depth, 0, far);
        WorldUniform(Uniform("uGBuffer"), 1);
        return deferred;
    }

    /// <summary>Lights the G-buffer into the target and copies its depth, ready for the forward passes.</summary>
    internal void ResolveDeferred(DeferredPass deferred)
    {
        WorldUniform(Uniform("uGBuffer"), 0);
        BindFramebuffer(FramebufferTarget.Framebuffer, new GpuFramebuffer(deferred.Target));
        Viewport(deferred.X, deferred.Y, deferred.Width, deferred.Height);
        Disable(Capability.DepthTest);
        Disable(Capability.Blend);
        Disable(Capability.CullFace);
        DepthMask(false);
        string[] samplers = ["uGBase", "uGNormal", "uGEmission", "uGPosition", "uGBaked"];
        for (var i = 0; i < GBuffer.Attachments; i++)
        {
            ActiveTexture((uint)(GBufferUnit + i));
            BindTexture(TextureTarget.Texture2D, gBuffer.Textures[i]);
            WorldUniform(Uniform(samplers[i]), GBufferUnit + i);
        }
        ActiveTexture(0);
        WorldUniform(Uniform("uDeferredResolve"), 1);
        if (deferredVao.Id == 0)
            deferredVao = GenVertexArray();
        // The full-screen triangle comes from gl_VertexID; no vertex buffers are read.
        deferredVao.Bind();
        DrawArrays(Topology.Triangles, 3);
        WorldUniform(Uniform("uDeferredResolve"), 0);
        DeferredResolves++;
        DepthMask(true);
        Enable(Capability.DepthTest);
        // Forward passes after this test against (and blend over) the opaque surfaces, so they need their exact depth. With
        // the target's own depth attached to the G-buffer it is already there; otherwise it is copied.
        if (gBuffer.SharesDepthWith(deferred.Target))
        {
            BindFramebuffer(FramebufferTarget.Framebuffer, new GpuFramebuffer(deferred.Target));
            return;
        }
        BindFramebuffer(FramebufferTarget.Read, gBuffer.Framebuffer);
        BindFramebuffer(FramebufferTarget.Draw, new GpuFramebuffer(deferred.Target));
        BlitFramebuffer(deferred.X, deferred.Y, deferred.X + deferred.Width, deferred.Y + deferred.Height,
            deferred.X, deferred.Y, deferred.X + deferred.Width, deferred.Y + deferred.Height, ClearMask.Depth, TextureFilterMode.Nearest);
        if (deferredDepthChecked.Add(deferred.Target) && GetError() != GpuError.None)
        {
            // An incompatible depth format: this target renders forward from the next frame.
            forwardOnlyTargets.Add(deferred.Target);
            DebugConsole.Renderer.Warning($"Deferred shading: framebuffer {deferred.Target} cannot take the G-buffer depth; it renders forward.");
        }
        BindFramebuffer(FramebufferTarget.Framebuffer, new GpuFramebuffer(deferred.Target));
    }

    /// <summary>The deferred shading G-buffer: five colour targets and a depth buffer matching the scene targets' format.</summary>
    internal sealed class GBuffer : IDisposable
    {
        internal const int Attachments = 5;
        // Base colour, normal, emission + flags, world position, baked light + retro steps. Base colour (which carries
        // ambient occlusion gradients), normals and positions keep full precision so lighting (and its retro
        // quantisation) matches forward shading exactly.
        internal static readonly GpuFormat[] Formats = [GpuFormat.Rgba32F, GpuFormat.Rgba32F, GpuFormat.Rgba16F, GpuFormat.Rgba32F, GpuFormat.Rgba16F];
        internal GpuFramebuffer Framebuffer { get; set; }
        internal readonly uint[] Textures = new uint[Attachments];
        internal GpuRenderbuffer depth;
        internal int width, height;
        // The target framebuffer whose depth buffer is attached in place of the G-buffer's own (0: its own).
        private uint sharedTarget, sharedDepth;
        private bool sharingFailed;
        private const uint AttachmentObjectType = 0x8CD0, AttachmentObjectName = 0x8CD1, TextureObject = 0x1702, RenderbufferObject = 0x8D41;

        internal bool SharesDepthWith(uint target) => sharedTarget != 0 && sharedTarget == target;

        /// <summary>
        /// Attaches <paramref name="target"/>'s depth buffer to the G-buffer, so the geometry pass writes the depth the forward
        /// passes test against directly. Copying it afterwards (glBlitFramebuffer) fails on some drivers: Mali (Mali-G68,
        /// r38) reports "failed to allocate CPU memory", the depth stays cleared and the sky then covers the whole world.
        /// Falls back to the G-buffer's own depth (and the copy) when the target's depth cannot be shared.
        /// </summary>
        internal void ShareDepth(uint target)
        {
            if (sharingFailed)
                return;
            Span<int> type = stackalloc int[1], name = stackalloc int[1];
            BindFramebuffer(FramebufferTarget.Framebuffer, new GpuFramebuffer(target));
            GetFramebufferAttachmentParameteriv(FramebufferTarget.Framebuffer, Attachment.Depth, FramebufferAttachmentParameter.ObjectType, type);
            if (type[0] is not ((int)TextureObject or (int)RenderbufferObject))
            {
                UseOwnDepth();
                return;
            }
            GetFramebufferAttachmentParameteriv(FramebufferTarget.Framebuffer, Attachment.Depth, FramebufferAttachmentParameter.ObjectName, name);
            if (sharedTarget == target && sharedDepth == (uint)name[0])
                return;
            BindFramebuffer(FramebufferTarget.Framebuffer, Framebuffer);
            if (type[0] == (int)TextureObject)
                FramebufferTexture2D(FramebufferTarget.Framebuffer, Attachment.Depth, TextureTarget.Texture2D, (uint)name[0], 0);
            else
                FramebufferRenderbuffer(FramebufferTarget.Framebuffer, Attachment.Depth, RenderbufferTarget.Renderbuffer, new GpuRenderbuffer((uint)name[0]));
            if (CheckFramebufferStatus(FramebufferTarget.Framebuffer) != FramebufferStatus.Complete)
            {
                sharingFailed = true;
                DebugConsole.Renderer.Warning($"Deferred shading: the G-buffer cannot use framebuffer {target}'s depth; it is copied instead.");
                UseOwnDepth();
                return;
            }
            sharedTarget = target;
            sharedDepth = (uint)name[0];
        }

        private void UseOwnDepth()
        {
            if (sharedTarget == 0)
                return;
            BindFramebuffer(FramebufferTarget.Framebuffer, Framebuffer);
            FramebufferRenderbuffer(FramebufferTarget.Framebuffer, Attachment.Depth, RenderbufferTarget.Renderbuffer, depth);
            sharedTarget = sharedDepth = 0;
        }

        internal unsafe void Resize(int newWidth, int newHeight)
        {
            if (newWidth == width && newHeight == height)
                return;
            if (Framebuffer.Id == 0)
            {
                Span<GpuFramebuffer> f = stackalloc GpuFramebuffer[1];
                GenFramebuffers(f);
                Framebuffer = f[0];
                Span<GpuTexture> t = stackalloc GpuTexture[Attachments];
                GenTextures(t);
                for (var i = 0; i < Attachments; i++)
                    Textures[i] = t[i].Id;
                Span<GpuRenderbuffer> d = stackalloc GpuRenderbuffer[1];
                GenRenderbuffers(d);
                depth = d[0];
            }
            BindFramebuffer(FramebufferTarget.Framebuffer, Framebuffer);
            for (var i = 0; i < Attachments; i++)
            {
                BindTexture(TextureTarget.Texture2D, Textures[i]);
                TexImage2D(TextureTarget.Texture2D, 0, (int)Formats[i], newWidth, newHeight, 0, PixelLayout.Rgba, PixelType.Float, null);
                TexParameter(TextureTarget.Texture2D, TextureParameter.MinFilter, TextureFilterMode.Nearest);
                TexParameter(TextureTarget.Texture2D, TextureParameter.MagFilter, TextureFilterMode.Nearest);
                FramebufferTexture2D(FramebufferTarget.Framebuffer, Attachment.Color0 + (uint)i, TextureTarget.Texture2D, Textures[i], 0);
            }
            BindRenderbuffer(RenderbufferTarget.Renderbuffer, depth);
            // The scene targets use 24-bit depth; matching formats lets the depth be copied bit for bit.
            RenderbufferStorage(RenderbufferTarget.Renderbuffer, GpuFormat.Depth24, newWidth, newHeight);
            FramebufferRenderbuffer(FramebufferTarget.Framebuffer, Attachment.Depth, RenderbufferTarget.Renderbuffer, depth);
            sharedTarget = sharedDepth = 0;
            UseAllAttachments();
            if (CheckFramebufferStatus(FramebufferTarget.Framebuffer) != FramebufferStatus.Complete)
                throw new InvalidOperationException("The deferred shading G-buffer is incomplete.");
            BindTexture(TextureTarget.Texture2D, 0);
            width = newWidth;
            height = newHeight;
        }

        internal unsafe void UseAllAttachments()
        {
            Span<Attachment> buffers = stackalloc Attachment[Attachments];
            for (var i = 0; i < Attachments; i++)
                buffers[i] = Attachment.Color0 + (uint)i;
            DrawBuffers(buffers);
        }

        public void Dispose()
        {
            HiZPyramid.ForgetBoundDepth();
            if (Framebuffer.Id != 0)
                DeleteFramebuffers([Framebuffer]);
            if (depth.Id != 0)
                DeleteRenderbuffers([depth]);
            foreach (var texture in Textures.Where(t => t != 0))
                DeleteTextures([new GpuTexture(texture)]);
        }
    }
}
