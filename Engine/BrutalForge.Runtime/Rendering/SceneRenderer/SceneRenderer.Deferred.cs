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
using Brutal.OpenGlApi;
using BrutalForge.Runtime.Logging;
using BrutalForge.Runtime.Rendering;
using static Brutal.OpenGlApi.OpenGl;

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
    internal readonly GBuffer gBuffer = new();
    internal GlVertexArray deferredVao;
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
        BindFramebuffer(GL_FRAMEBUFFER, gBuffer.Framebuffer);
        gBuffer.UseAllAttachments();
        Viewport(deferred.X, deferred.Y, deferred.Width, deferred.Height);
        Span<float> zero = [0, 0, 0, 0];
        for (var i = 0; i < GBuffer.Attachments; i++)
            // The binding types glClearBufferfv's buffer enum as a buffer handle; both are a 32-bit value.
            ClearBufferfv(new GlBuffer(GL_COLOR), i, zero);
        Span<float> far = [1];
        ClearBufferfv(new GlBuffer(GL_DEPTH), 0, far);
        WorldUniform(Uniform("uGBuffer"), 1);
        return deferred;
    }

    /// <summary>Lights the G-buffer into the target and copies its depth, ready for the forward passes.</summary>
    internal void ResolveDeferred(DeferredPass deferred)
    {
        WorldUniform(Uniform("uGBuffer"), 0);
        BindFramebuffer(GL_FRAMEBUFFER, new GlFramebuffer(deferred.Target));
        Viewport(deferred.X, deferred.Y, deferred.Width, deferred.Height);
        Disable(GlCapability.DepthTest);
        Disable(GlCapability.Blend);
        Disable(GlCapability.CullFace);
        DepthMask(false);
        string[] samplers = ["uGBase", "uGNormal", "uGEmission", "uGPosition", "uGBaked"];
        for (var i = 0; i < GBuffer.Attachments; i++)
        {
            ActiveTexture(GL_TEXTURE0 + (uint)(GBufferUnit + i));
            BindTexture(GL_TEXTURE_2D, gBuffer.Textures[i]);
            WorldUniform(Uniform(samplers[i]), GBufferUnit + i);
        }
        ActiveTexture(GL_TEXTURE0);
        WorldUniform(Uniform("uDeferredResolve"), 1);
        if (deferredVao.Id == 0)
            deferredVao = GenVertexArray();
        // The full-screen triangle comes from gl_VertexID; no vertex buffers are read.
        deferredVao.Bind();
        DrawArrays(GlTopology.Triangles, 3);
        WorldUniform(Uniform("uDeferredResolve"), 0);
        DeferredResolves++;
        DepthMask(true);
        Enable(GlCapability.DepthTest);
        // Forward passes after this test against (and blend over) the opaque surfaces, so they need their exact depth.
        BindFramebuffer(GL_READ_FRAMEBUFFER, gBuffer.Framebuffer);
        BindFramebuffer(GL_DRAW_FRAMEBUFFER, new GlFramebuffer(deferred.Target));
        BlitFramebuffer(deferred.X, deferred.Y, deferred.X + deferred.Width, deferred.Y + deferred.Height,
            deferred.X, deferred.Y, deferred.X + deferred.Width, deferred.Y + deferred.Height, GL_DEPTH_BUFFER_BIT, GL_NEAREST);
        if (deferredDepthChecked.Add(deferred.Target) && GetError() != GL_NO_ERROR)
        {
            // An incompatible depth format: this target renders forward from the next frame.
            forwardOnlyTargets.Add(deferred.Target);
            DebugConsole.Renderer.Warning($"Deferred shading: framebuffer {deferred.Target} cannot take the G-buffer depth; it renders forward.");
        }
        BindFramebuffer(GL_FRAMEBUFFER, new GlFramebuffer(deferred.Target));
    }

    /// <summary>The deferred shading G-buffer: five colour targets and a depth buffer matching the scene targets' format.</summary>
    internal sealed class GBuffer : IDisposable
    {
        internal const int Attachments = 5;
        // Base colour, normal, emission + flags, world position, baked light + retro steps. Base colour (which carries
        // ambient occlusion gradients), normals and positions keep full precision so lighting (and its retro
        // quantisation) matches forward shading exactly.
        internal static readonly uint[] Formats = [GL_RGBA32F, GL_RGBA32F, GL_RGBA16F, GL_RGBA32F, GL_RGBA16F];
        internal GlFramebuffer Framebuffer { get; set; }
        internal readonly uint[] Textures = new uint[Attachments];
        internal GlRenderbuffer depth;
        internal int width, height;

        internal unsafe void Resize(int newWidth, int newHeight)
        {
            if (newWidth == width && newHeight == height)
                return;
            if (Framebuffer.Id == 0)
            {
                Span<GlFramebuffer> f = stackalloc GlFramebuffer[1];
                GenFramebuffers(f);
                Framebuffer = f[0];
                Span<GlTexture> t = stackalloc GlTexture[Attachments];
                GenTextures(t);
                for (var i = 0; i < Attachments; i++)
                    Textures[i] = t[i].Id;
                Span<GlRenderbuffer> d = stackalloc GlRenderbuffer[1];
                GenRenderbuffers(d);
                depth = d[0];
            }
            BindFramebuffer(GL_FRAMEBUFFER, Framebuffer);
            for (var i = 0; i < Attachments; i++)
            {
                BindTexture(GL_TEXTURE_2D, Textures[i]);
                TexImage2D(GL_TEXTURE_2D, 0, (int)Formats[i], newWidth, newHeight, 0, GL_RGBA, GL_FLOAT, null);
                TexParameterFloat(GL_TEXTURE_2D, GL_TEXTURE_MIN_FILTER, (int)GL_NEAREST);
                TexParameterFloat(GL_TEXTURE_2D, GL_TEXTURE_MAG_FILTER, (int)GL_NEAREST);
                FramebufferTexture2D(GL_FRAMEBUFFER, GL_COLOR_ATTACHMENT0 + (uint)i, GL_TEXTURE_2D, Textures[i], 0);
            }
            BindRenderbuffer(GL_RENDERBUFFER, depth);
            // The scene targets use 24-bit depth; matching formats lets the depth be copied bit for bit.
            RenderbufferStorage(GL_RENDERBUFFER, GL_DEPTH_COMPONENT24, newWidth, newHeight);
            FramebufferRenderbuffer(GL_FRAMEBUFFER, GL_DEPTH_ATTACHMENT, GL_RENDERBUFFER, depth);
            UseAllAttachments();
            if (CheckFramebufferStatus(GL_FRAMEBUFFER) != GL_FRAMEBUFFER_COMPLETE)
                throw new InvalidOperationException("The deferred shading G-buffer is incomplete.");
            BindTexture(GL_TEXTURE_2D, 0);
            width = newWidth;
            height = newHeight;
        }

        // glDrawBuffers (core since OpenGL 2.0); the bindings only expose the 4.5 named-framebuffer form.
        internal static unsafe delegate* unmanaged<int, uint*, void> drawBuffers;
        internal unsafe void UseAllAttachments()
        {
            if (drawBuffers == null)
            {
                drawBuffers = (delegate* unmanaged<int, uint*, void>)Glfw.GetProcAddress("glDrawBuffers\0"u8);
                if (drawBuffers == null)
                    throw new PlatformNotSupportedException("glDrawBuffers is unavailable; deferred shading needs multiple render targets.");
            }
            uint* buffers = stackalloc uint[Attachments];
            for (var i = 0; i < Attachments; i++)
                buffers[i] = GL_COLOR_ATTACHMENT0 + (uint)i;
            drawBuffers(Attachments, buffers);
        }

        public void Dispose()
        {
            HiZPyramid.ForgetBoundDepth();
            if (Framebuffer.Id != 0)
                DeleteFramebuffers([Framebuffer]);
            if (depth.Id != 0)
                DeleteRenderbuffers([depth]);
            foreach (var texture in Textures.Where(t => t != 0))
                DeleteTextures([new GlTexture(texture)]);
        }
    }
}
