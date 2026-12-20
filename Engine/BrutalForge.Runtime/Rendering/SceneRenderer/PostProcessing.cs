using System.Diagnostics;
using System.Runtime.InteropServices;
using Brutal.GlfwApi;
using Brutal.TextureApi;
using BrutalForge.Runtime.Assets;
using BrutalForge.Runtime.Diagnostics;
using BrutalForge.Runtime.Documents;
using BrutalForge.Runtime.Logging;
using BrutalForge.Runtime.Physics;
using BrutalForge.Runtime.Scenes;
using Brutal.Numerics;
using System.Runtime.CompilerServices;
using BrutalForge.Graphics;
using BrutalForge.Runtime.Rendering;
using BrutalForge.Runtime.Text;
using static BrutalForge.Graphics.Gpu;
namespace BrutalForge.Runtime.Rendering;

public sealed partial class SceneRenderer
{
    /// <summary>
    /// Targets sized to one world view. The main or Game view and the editor's Scene view of the same renderer keep their own
    /// set (<see cref="viewSlot"/>), so drawing both every frame does not reallocate them at each other's size.
    /// </summary>
    internal sealed class ViewTargets : IDisposable
    {
        // Low-end GPUs draw the world into 8-bit colour: half the memory traffic of half floats, at the cost of clipping light
        // above 1 before tone mapping (and bloom, which only sees light above its threshold).
        internal readonly RenderTarget WorldPost = new() { Hdr = DeviceClass.Tier != DeviceTier.Low, SampleDepth = true };
        // Half-resolution ping-pong pair: bright pass into [0], then alternating blur passes.
        internal readonly RenderTarget[] Bloom = [new() { Hdr = true }, new() { Hdr = true }];
        internal readonly GBuffer GBuffer = new();

        public void Dispose()
        {
            WorldPost.Dispose();
            foreach (var target in Bloom)
                target.Dispose();
            GBuffer.Dispose();
        }
    }

    /// <summary>Number of world views with their own <see cref="ViewTargets"/> and billboard poses: main or Game, and Scene.</summary>
    internal const int ViewSlots = 2;
    internal readonly ViewTargets[] viewTargets = [new(), new()];
    /// <summary>The view being drawn: 0 for the main or Game view, 1 for an editor Scene view (see <see cref="RenderWorldView"/>).</summary>
    internal int viewSlot;
    internal RenderTarget worldPostTarget => viewTargets[viewSlot].WorldPost;
    internal GpuProgram postProgram;
    internal GpuVertexArray postVao;
    public PostProcessingSettings PostProcessing { get; } = PostProcessingSettings.Load();
    internal bool renderingPostWorld, postHistoryValid;
    internal float4x4 previousPostView;
    internal float3 previousPostEye;
    internal int2 previousPostSize;
    internal double previousPostTime;
    /// <summary>
    /// Tells motion blur the camera cut (a teleport, such as through a portal): the next frame is not blurred from the
    /// previous camera, which would smear the whole image across the jump.
    /// </summary>
    public void ResetMotionHistory() => postHistoryValid = false;
    internal readonly Dictionary<string, int> postUniforms = [];
    internal RenderTarget[] bloomTargets => viewTargets[viewSlot].Bloom;
    internal GpuProgram bloomProgram;
    internal int bloomMode, bloomDirection, bloomThreshold, bloomKnee;
    /// <summary>Extracts the HDR colour above the bloom threshold from <paramref name="source"/> and blurs it;
    /// returns the blurred texture, which the post pass adds before tone mapping.</summary>
    internal GpuTexture RenderBloom(RenderTarget source, int2 size, PostProcessingSettings settings)
    {
        if (bloomProgram.Id == 0)
        {
            bloomProgram = Compile("bloom");
            bloomMode = bloomProgram.GetUniformLocation("uMode"u8);
            bloomDirection = bloomProgram.GetUniformLocation("uDirection"u8);
            bloomThreshold = bloomProgram.GetUniformLocation("uThreshold"u8);
            bloomKnee = bloomProgram.GetUniformLocation("uKnee"u8);
        }
        var half = new int2(Math.Max(1, size.X / 2), Math.Max(1, size.Y / 2));
        foreach (var target in bloomTargets)
            target.Resize(half.X, half.Y);
        Viewport(0, 0, half.X, half.Y);
        Disable(Capability.DepthTest);
        Disable(Capability.CullFace);
        Disable(Capability.Blend);
        DepthMask(false);
        bloomProgram.Use();
        bloomProgram.Uniform(bloomProgram.GetUniformLocation("uSource"u8), 0);
        bloomProgram.Uniform(bloomThreshold, settings.BloomThreshold);
        bloomProgram.Uniform(bloomKnee, Math.Max(.0001f, settings.BloomThreshold * settings.BloomSoftKnee));
        postVao.Bind();
        ActiveTexture(0);
        BindFramebuffer(FramebufferTarget.Framebuffer, bloomTargets[0].Framebuffer);
        BindTexture(TextureTarget.Texture2D, source.Texture.Id);
        bloomProgram.Uniform(bloomMode, 0);
        bloomProgram.Uniform(bloomDirection, new float2(1f / size.X, 1f / size.Y));
        DrawArrays(Topology.Triangles, 3);
        bloomProgram.Uniform(bloomMode, 1);
        var texel = new float2(1f / half.X, 1f / half.Y) * settings.BloomSpread;
        for (var pass = 0; pass < settings.BloomPasses * 2; pass++)
        {
            var horizontal = pass % 2 == 0;
            BindFramebuffer(FramebufferTarget.Framebuffer, bloomTargets[horizontal ? 1 : 0].Framebuffer);
            BindTexture(TextureTarget.Texture2D, bloomTargets[horizontal ? 0 : 1].Texture.Id);
            bloomProgram.Uniform(bloomDirection, horizontal ? new float2(texel.X, 0) : new float2(0, texel.Y));
            DrawArrays(Topology.Triangles, 3);
        }
        // An even number of passes always ends with the vertical blur written to [0].
        return bloomTargets[0].Texture;
    }
    internal void ApplyPostProcessing(RenderTarget source, GpuFramebuffer destination, int2 size, float4x4 view, float3 eye, bool history)
    {
        if (postProgram.Id == 0)
            postProgram = Compile("post");
        if (postVao.Id == 0)
            postVao = GenVertexArray();
        var now = visualClock.Elapsed.TotalSeconds;
        var dt = now - previousPostTime;
        var valid = history && postHistoryValid && size == previousPostSize && dt > 0 && dt < .15 && view != previousPostView && float3.Distance(eye, previousPostEye) < 10 &&
            float3.Dot(new(view.M13, view.M23, view.M33), new(previousPostView.M13, previousPostView.M23, previousPostView.M33)) > .5f;
        var settings = PostProcessing;
        settings.Validate();
        var bloom = settings.Enabled && settings.Bloom && settings.BloomIntensity > 0 ? RenderBloom(source, size, settings) : default;
        BindFramebuffer(FramebufferTarget.Framebuffer, destination);
        Viewport(0, 0, size.X, size.Y);
        Disable(Capability.DepthTest);
        Disable(Capability.CullFace);
        Disable(Capability.Blend);
        DepthMask(false);
        postProgram.Use();
        int U(string name)
        {
            if (!postUniforms.TryGetValue(name, out var location))
                postUniforms[name] = location = postProgram.GetUniformLocation(U8.Get(name, stackalloc byte[256]));
            return location;
        }
        postProgram.Uniform(U("uColor"), 0);
        postProgram.Uniform(U("uDepth"), 1);
        ActiveTexture(0);
        BindTexture(TextureTarget.Texture2D, source.Texture.Id);
        ActiveTexture(1);
        BindTexture(TextureTarget.Texture2D, source.DepthTexture.Id);
        postProgram.Uniform(U("uBloom"), 2);
        ActiveTexture(2);
        BindTexture(TextureTarget.Texture2D, bloom.Id);
        postProgram.Uniform(U("uBloomIntensity"), bloom.Id != 0 ? settings.BloomIntensity : 0);
        float4x4.Invert(view, out float4x4 inverse);
        postProgram.Uniform(U("uInverse"), (inverse));
        postProgram.Uniform(U("uPrevious"), (valid ? previousPostView : view));
        postProgram.Uniform(U("uTexel"), new float2(1f / size.X, 1f / size.Y));
        postProgram.Uniform(U("uMotion"), settings.Enabled && valid ? Math.Clamp(MotionBlurAmount, 0, 1) * settings.MotionScale * Math.Clamp(1f / (60 * (float)dt), 0, 2) : 0);
        postProgram.Uniform(U("uChromatic"), settings.Enabled ? Math.Clamp(ChromaticAmount, 0, 1) * settings.ChromaticScale : 0);
        // Soft and depth-of-field blur read the image five times per tap: too slow for a low-end GPU, which skips them.
        var blur = settings.Enabled && DeviceClass.Tier != DeviceTier.Low;
        postProgram.Uniform(U("uBlur"), blur ? settings.SoftBlur : 0);
        postProgram.Uniform(U("uStart"), settings.FocusStart);
        postProgram.Uniform(U("uEnd"), settings.FocusEnd);
        postProgram.Uniform(U("uRadius"), blur ? settings.FocusRadius : 0);
        postProgram.Uniform(U("uExposure"), settings.ToneMapping == 0 ? Exposure * settings.Exposure / 1.25f : settings.Exposure);
        postProgram.Uniform(U("uTone"), settings.ToneMapping);
        postProgram.Uniform(U("uRetro"), RetroEffects ? 1 : 0);
        foreach (var feature in features)
            feature.ApplyPostProcessing(postProgram, U);
        // The shader uses gl_VertexID; HUD attributes can point at an empty streaming buffer.
        postVao.Bind();
        DrawArrays(Topology.Triangles, 3);
        DepthMask(true);
        ActiveTexture(2);
        BindTexture(TextureTarget.Texture2D, 0);
        ActiveTexture(0);
        worldProgram.Use();
        WorldUniform(Uniform("uPostProcessHdr"), 0);
        // Preserve world depth for guidance and editor selections drawn after the composite. On OpenGL ES and Vulkan it is
        // drawn: a transfer blit would end the render pass (tile-based GPUs then store and reload the whole target).
        // Direct3D 12 copies depth only between whole resources of one size, so it draws too.
        if (ShaderSourceLoader.IsEs || Gpu.Backend != GraphicsBackend.OpenGl)
            CopyDepth(source, destination);
        else
        {
            BindFramebuffer(FramebufferTarget.Read, source.Framebuffer);
            BindFramebuffer(FramebufferTarget.Draw, destination);
            BlitFramebuffer(0, 0, size.X, size.Y, 0, 0, size.X, size.Y, ClearMask.Depth, TextureFilterMode.Nearest);
        }
        BindFramebuffer(FramebufferTarget.Framebuffer, destination);
        Enable(Capability.DepthTest);
        if (history)
        {
            previousPostView = view;
            previousPostEye = eye;
            previousPostSize = size;
            previousPostTime = now;
            postHistoryValid = true;
        }
    }
    private GpuProgram depthCopyProgram;

    /// <summary>
    /// Copies the world depth into <paramref name="destination"/> by drawing it (gl_FragDepth) instead of blitting.
    /// OpenGL ES only blits depth between identical formats, and the window's depth buffer (EGL's depth-stencil) differs
    /// from the render target's; the failed blit left guidance arrows drawn over everything.
    /// </summary>
    private void CopyDepth(RenderTarget source, GpuFramebuffer destination)
    {
        if (depthCopyProgram.Id == 0)
        {
            using var vertex = CreateShader(ShaderType.Vertex);
            ShaderSourceLoader.CompileSource(vertex, """
                #version 330 core
                out vec2 uv;
                void main()
                {
                    vec2 corner = vec2(float((gl_VertexID << 1) & 2), float(gl_VertexID & 2));
                    uv = corner;
                    gl_Position = vec4(corner * 2.0 - 1.0, 0.0, 1.0);
                }
                """, ShaderStage.Vertex);
            using var fragment = CreateShader(ShaderType.Fragment);
            ShaderSourceLoader.CompileSource(fragment, """
                #version 330 core
                uniform sampler2D uDepth;
                in vec2 uv;
                layout(location = 0) out vec4 color;
                void main()
                {
                    gl_FragDepth = texture(uDepth, uv).r;
                    color = vec4(0.0);
                }
                """, ShaderStage.Fragment);
            depthCopyProgram = CreateProgram().Attach(vertex).Attach(fragment).Link();
        }
        BindFramebuffer(FramebufferTarget.Framebuffer, destination);
        ColorMask(false, false, false, false);
        DepthMask(true);
        Enable(Capability.DepthTest);
        DepthFunc(CompareFunc.Always);
        depthCopyProgram.Use();
        ActiveTexture(0);
        BindTexture(TextureTarget.Texture2D, source.DepthTexture.Id);
        postVao.Bind();
        DrawArrays(Topology.Triangles, 3);
        DepthFunc(CompareFunc.Less);
        ColorMask(true, true, true, true);
        BindTexture(TextureTarget.Texture2D, 0);
        worldProgram.Use();
    }

    /// <summary>The player's motion blur and chromatic aberration amounts (0 to 1); games read them from their options.</summary>
    /// <summary>Player preferences, 0 to 1.</summary>
    internal float MotionBlurAmount { get; set; }
    internal float ChromaticAmount { get; set; }
}
