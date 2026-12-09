using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Brutal.TextureApi;
using BrutalForge.Runtime.Diagnostics;
using BrutalForge.Runtime.Documents;
using BrutalForge.Runtime.Logging;
using BrutalForge.Runtime.Physics;
using BrutalForge.Runtime.Scenes;
using BrutalForge.Runtime.Text;
using Brutal.GlfwApi;
using Brutal.Numerics;
using BrutalForge.Runtime.Assets;
using BrutalForge.Runtime.Rendering;
using BrutalForge.Graphics;
using static BrutalForge.Graphics.Gpu;
namespace BrutalForge.Runtime.Rendering;

/// <summary>
/// Real-time sun shadows (https://learnopengl.com/Advanced-Lighting/Shadows/Shadow-Mapping), cascaded
/// (https://learnopengl.com/Guest-Articles/2021/CSM): the view up to the shadow distance is split into depth slices, and
/// the scene's casters are drawn from the sun's direction into one depth map per slice, each an orthographic box around
/// its slice, packed in a 2x2 atlas. Near cascades cover little ground at full resolution, far ones a lot, so shadow
/// detail falls off with distance instead of stopping. The world shader uses the sharpest cascade containing a
/// fragment (blending into the next near its edge), compares depths with bias and PCF, and fades shadows out towards
/// the shadow distance. Each view into a texture (portal, mirror) renders its own cascades, so the player's body shadows appear there.
/// </summary>
public sealed partial class SceneRenderer
{
    internal const int ShadowTextureUnit = 8;
    internal const int MaxShadowCascades = RenderPipelineAsset.MaxShadowCascades;
    /// <summary>
    /// A view slot's shadow atlas and the cascades drawn into it. The main or Game view and an editor Scene view keep their
    /// own (<see cref="viewSlot"/>), so drawing both each frame lets each reuse its far cascades instead of redrawing all of
    /// them for the other's camera.
    /// </summary>
    internal sealed class ShadowAtlas
    {
        public GpuFramebuffer Framebuffer;
        public GpuTexture Texture;
        /// <summary>One cascade's map size; the atlas is this many texels per tile.</summary>
        public int Size;
        /// <summary>Atlas tiles per side: 1 for a single cascade, else 2.</summary>
        public int Tiles;
        public readonly float4x4[] Cascades = new float4x4[MaxShadowCascades];
        public readonly float4[] CascadeParams = new float4[MaxShadowCascades];
        public readonly float3[] DrawnCenter = new float3[MaxShadowCascades];
        public readonly bool[] Drawn = new bool[MaxShadowCascades];
        public (float3 Sun, ShadowSettings Settings, SceneGeometry? Map) DrawnFor;
        public int Frame;
    }

    private readonly ShadowAtlas[] shadowAtlases = [new(), new()];
    private ShadowAtlas CurrentShadowAtlas => shadowAtlases[viewSlot];
    internal ref GpuFramebuffer shadowFramebuffer => ref CurrentShadowAtlas.Framebuffer;
    internal ref GpuTexture shadowTexture => ref CurrentShadowAtlas.Texture;
    /// <summary>One cascade's map size; the atlas is this many texels per tile.</summary>
    internal ref int shadowSize => ref CurrentShadowAtlas.Size;
    /// <summary>Atlas tiles per side: 1 for a single cascade, else 2.</summary>
    internal ref int shadowAtlasTiles => ref CurrentShadowAtlas.Tiles;
    internal float4x4[] shadowCascades => CurrentShadowAtlas.Cascades;
    internal float4[] shadowCascadeParams => CurrentShadowAtlas.CascadeParams;
    /// <summary>
    /// Far cascades are reused between frames: cascade 2 is redrawn every <see cref="FarCascadePeriods"/>[2] main-view frames,
    /// cascade 3 every [3], each keeping its own matrix meanwhile, so shadows stay exactly as sharp. A cascade is redrawn at
    /// once when the sun, the settings or the map change, or when the view's slice has moved more than
    /// <see cref="FarCascadeDrift"/> of its radius since it was drawn. Only moving objects' far shadows can lag, by a few frames.
    /// </summary>
    internal static readonly int[] FarCascadePeriods = [1, 1, 2, 4];
    internal const float FarCascadeDrift = .05f;
    /// <summary>
    /// Cascades that draw game casters (enemies, pickups, the player): the near ones, redrawn every frame. Far cascades are
    /// reused for several frames, so a moving caster's shadow there would lag anyway, and every caster costs a draw per
    /// cascade. BRUTALFORGE_DYNAMIC_SHADOW_CASCADES overrides it (4 draws them into every cascade).
    /// </summary>
    internal static readonly int DynamicShadowCascades = int.TryParse(Environment.GetEnvironmentVariable("BRUTALFORGE_DYNAMIC_SHADOW_CASCADES"), out var cascades)
        ? Math.Clamp(cascades, 0, MaxShadowCascades) : 2;
    private float3[] cascadeDrawnCenter => CurrentShadowAtlas.DrawnCenter;
    private bool[] cascadeDrawn => CurrentShadowAtlas.Drawn;
    private ref (float3 Sun, ShadowSettings Settings, SceneGeometry? Map) cascadeDrawnFor => ref CurrentShadowAtlas.DrawnFor;
    private ref int shadowFrame => ref CurrentShadowAtlas.Frame;
    /// <summary>Redraw every cascade next frame (tests and editor edits that change static casters can call it).</summary>
    internal void InvalidateShadowCascades()
    {
        foreach (var atlas in shadowAtlases)
            Array.Clear(atlas.Drawn);
    }

    /// <summary>
    /// Renders the sun's shadow map for this view and binds it for the world shader; turns shadows off when the level has
    /// no sun or shadows are disabled. Casters are drawn with the world shader in its depth-only mode, so level geometry,
    /// sprites (by their alpha), enemies, physics props and editor previews cast the silhouettes they draw. The player's
    /// own body and weapon cast only where that view draws them (views into textures, a detached editor camera), not
    /// in the first-person view. Leaves the world program in use with the camera's view-projection and clip plane.
    /// </summary>
    internal void RenderSunShadows(IRenderWorld world, float alpha, float3 eye, float3 forward, float4x4 view, float4x4 projection, float4 clip, int2 size)
    {
        if (!Pipeline.Shadows || Graphics.Shadows == GraphicsLevel.Off || !Lighting || Sun(world) is not { } sun)
        {
            WorldUniform(Uniform("uShadows"), 0);
            return;
        }
        var settings = ShadowSettings.From(Pipeline, Graphics.Shadows);
        if (settings.Strength <= 0)
        {
            WorldUniform(Uniform("uShadows"), 0);
            return;
        }
        // Restored afterwards: the scene draw's target as its caller set it (not queried; see sceneTarget).
        var target = sceneTarget;
        Span<int> binding = [(int)target.Framebuffer];
        Span<int> viewport = [target.Viewport.X, target.Viewport.Y, target.Viewport.Z, target.Viewport.W];
        var cull = target.CullFace;
        var scissor = target.Scissor;
        var scissorBox = target.ScissorBox;
        // Views into textures (portals, mirrors) draw one cascade over the whole shadow distance: each re-renders the casters,
        // and a full cascade set per opening (three openings in view = four times the main view's shadow work) halved
        // the frame rate. Their images are smaller than the screen, so they need less shadow detail. The atlas keeps
        // the main view's size so switching between views never reallocates it.
        var cascades = offscreenOrigin != null ? 1 : settings.Cascades;
        EnsureShadowMap(settings.Resolution, settings.Cascades);
        var towards = float3.Normalize(sun.Direction);
        var up = MathF.Abs(towards.Y) > .99f ? float3.UnitZ : float3.UnitY;
        var lightRotation = float4x4.CreateLookAt(float3.Zero, -towards, up);
        float4x4.Invert(lightRotation, out var inverseLightRotation);
        float4x4.Invert(view, out var inverseView);
        var pcf = settings.Softness;
        // Which cascades this view draws (see FarCascadePeriods); views into textures draw their one cascade every time.
        var mainView = offscreenOrigin == null;
        if (mainView && cascadeDrawnFor != (towards, settings, world.Scene))
        {
            cascadeDrawnFor = (towards, settings, world.Scene);
            InvalidateShadowCascades();
        }
        if (mainView)
            shadowFrame++;
        Span<bool> draw = stackalloc bool[MaxShadowCascades];
        for (var i = 0; i < cascades; i++)
        {
            var (center, radius) = CascadeSphere(inverseView, projection,
                ShadowCascadeSplit(i, cascades, settings.Distance, settings.Split), ShadowCascadeSplit(i + 1, cascades, settings.Distance, settings.Split));
            var period = mainView ? FarCascadePeriods[i] : 1;
            draw[i] = period <= 1 || !cascadeDrawn[i] || (shadowFrame + i) % period == 0
                || float3.Distance(center, cascadeDrawnCenter[i]) > radius * FarCascadeDrift;
            if (!draw[i])
                continue;
            if (mainView)
            {
                cascadeDrawn[i] = true;
                cascadeDrawnCenter[i] = center;
            }
            // Casters up to this far behind the box towards the sun (tall walls, cliffs) still shadow it.
            var depthReach = radius + 200;
            // Move the box in whole shadow-map texels so shadow edges do not shimmer as the camera moves.
            var texel = radius * 2 / shadowSize;
            var local = float3.Transform(center, lightRotation);
            local = new(MathF.Floor(local.X / texel) * texel, MathF.Floor(local.Y / texel) * texel, local.Z);
            center = float3.Transform(local, inverseLightRotation);
            var lightView = float4x4.CreateLookAt(center + towards * depthReach, center, up);
            shadowCascades[i] = lightView * float4x4.CreateOrthographicOffCenter(-radius, radius, -radius, radius, 0, depthReach + radius);
            // Normal offset in world units of this cascade's texels, a small constant depth bias (depth spans the box's
            // length), the edge margin the PCF kernel needs to stay inside the cascade's tile, and the atlas's tiles per
            // side (offscreen views draw one cascade into the main view's 2x2 atlas).
            shadowCascadeParams[i] = new(settings.Bias * texel, .5f * texel / (depthReach + radius), (pcf + 1.5f) / shadowSize, shadowAtlasTiles);
        }

        // The map is the render target now: nothing may sample it during the pass.
        ActiveTexture(ShadowTextureUnit);
        BindTexture(TextureTarget.Texture2D, 0);
        ActiveTexture(0);
        BindFramebuffer(FramebufferTarget.Framebuffer, shadowFramebuffer);
        // An offscreen view's scissor belongs to the color target's viewport, not the shadow atlas.
        Disable(Capability.ScissorTest);
        Enable(Capability.DepthTest);
        Disable(Capability.Blend);
        DepthMask(true);
        // Each drawn cascade clears only its own tile: the others keep the far cascades reused from earlier frames.
        // Shadow work is not part of the view: keep it out of the frame's draw and upload statistics.
        var (viewDrawCalls, viewUniformUploads) = (drawCalls, UniformUploads);
        renderingShadowMap = true;
        try
        {
            for (var i = 0; i < cascades; i++)
            {
                if (!draw[i])
                    continue;
                Viewport(i % 2 * shadowSize, i / 2 * shadowSize, shadowSize, shadowSize);
                Enable(Capability.ScissorTest);
                Scissor(i % 2 * shadowSize, i / 2 * shadowSize, shadowSize, shadowSize);
                Clear(ClearMask.Depth);
                Disable(Capability.ScissorTest);
                DrawShadowCasters(world, alpha, eye, forward, shadowCascades[i], size, gameCasters: !mainView || i < DynamicShadowCascades);
                // A view into a texture draws its cascade into tile 0: the main view's cascade 0 is redrawn every frame anyway.
                if (!mainView)
                    cascadeDrawn[i] = false;
            }
        }
        finally
        {
            renderingShadowMap = false;
            WorldUniform(Uniform("uShadowCaster"), 0);
            // Draw modes casters may leave set; the view sets the rest of its uniforms after this.
            WorldUniform(Uniform("uBlendMode"), 0);
            WorldUniform(Uniform("uParticleMode"), 0);
            WorldUniform(Uniform("uParticlePairedTextures"), 0);
            WorldUniform(Uniform("uRigidPartBatch"), 0);
            WorldUniform(Uniform("uRigidInstances"), 0);
            WorldUniform(Uniform("uTrail"), 0);
            WorldUniform(Uniform("uUnlit"), 0);
            WorldUniform(Uniform("uWeatherParticles"), 0);
            WorldUniform(Uniform("uHologram"), 0f);
            WorldUniform(Uniform("uViewmodel"), 0);
            WorldUniform(Uniform("uTint"), float3.One);
            WorldUniform(Uniform("uClipPlane"), clip);
            Matrix("uViewProjection", view * projection);
            Matrix("uModel", float4x4.Identity);
            DepthMask(true);
            Disable(Capability.Blend);
            if (cull)
                Enable(Capability.CullFace);
            else
                Disable(Capability.CullFace);
            BindFramebuffer(FramebufferTarget.Framebuffer, new GpuFramebuffer((uint)binding[0]));
            Viewport(viewport[0], viewport[1], viewport[2], viewport[3]);
            // The cascade tiles moved the scissor box: an offscreen view (a portal) clips to its own rectangle again.
            Scissor(scissorBox.X, scissorBox.Y, scissorBox.Z, scissorBox.W);
            if (scissor)
                Enable(Capability.ScissorTest);
            (drawCalls, UniformUploads) = (viewDrawCalls, viewUniformUploads);
        }
        worldProgram.Use();
        ActiveTexture(ShadowTextureUnit);
        BindTexture(TextureTarget.Texture2D, shadowTexture.Id);
        ActiveTexture(0);
        WorldUniform(Uniform("uShadowMap"), ShadowTextureUnit);
        WorldUniform(Uniform("uShadows"), 1);
        WorldUniform(Uniform("uShadowCascades"), cascades);
        for (var i = 0; i < cascades; i++)
        {
            Matrix(LightSpaceNames[i], shadowCascades[i]);
            WorldUniform(Uniform(CascadeParamNames[i]), shadowCascadeParams[i]);
        }
        // PCF radius, one atlas texel in uv, and where shadows start fading out before the shadow distance.
        WorldUniform(Uniform("uShadowParams"), new float4(pcf, 1f / (shadowSize * shadowAtlasTiles), settings.Distance * .8f, settings.Distance));
        WorldUniform(Uniform("uShadowStrength"), settings.Strength);
    }

    internal static readonly string[] LightSpaceNames = Enumerable.Range(0, MaxShadowCascades).Select(i => $"uLightSpace[{i}]").ToArray();
    internal static readonly string[] CascadeParamNames = Enumerable.Range(0, MaxShadowCascades).Select(i => $"uShadowCascadeParams[{i}]").ToArray();

    /// <summary>
    /// The pipeline's shadow settings, clamped to what the renderer supports (pipeline assets are hand-editable) and capped
    /// by the player's shadow <paramref name="level"/> (see <see cref="GraphicsSettings.Shadows"/>).
    /// </summary>
    internal readonly record struct ShadowSettings(int Cascades, float Distance, float Split, int Resolution, float Bias, int Softness, float Strength)
    {
        internal static ShadowSettings From(RenderPipelineAsset pipeline, GraphicsLevel level = GraphicsLevel.High)
        {
            static float Safe(float v, float fallback, float lo, float hi) => float.IsFinite(v) ? Math.Clamp(v, lo, hi) : fallback;
            var (cascades, distance, resolution, softness) = (Math.Clamp(pipeline.ShadowCascades, 1, MaxShadowCascades), Safe(pipeline.ShadowDistance, 200, 5, 1000),
                pipeline.ShadowResolution switch { <= 512 => 512, <= 1024 => 1024, <= 2048 => 2048, _ => 4096 }, Math.Clamp(pipeline.ShadowSoftness, 0, 2));
            (cascades, distance, resolution, softness) = level switch
            {
                GraphicsLevel.Low => (1, Math.Min(distance, 60), Math.Min(resolution, 1024), 0),
                GraphicsLevel.Medium => (Math.Min(cascades, 2), Math.Min(distance, 120), Math.Min(resolution, 2048), Math.Min(softness, 1)),
                _ => (cascades, distance, resolution, softness)
            };
            return new(cascades, distance, Safe(pipeline.ShadowCascadeSplit, .9f, 0, 1), resolution,
                Safe(pipeline.ShadowBias, 1.5f, 0, 8), softness, Safe(pipeline.ShadowStrength, 1, 0, 1));
        }
    }

    /// <summary>
    /// Where cascade <paramref name="index"/> of <paramref name="count"/> starts, in view depth (index = count is the shadow
    /// distance). <paramref name="logarithmic"/> (0–1, <see cref="RenderPipelineAsset.ShadowCascadeSplit"/>) blends an even
    /// split with a logarithmic one, where each cascade covers a similar share of the screen.
    /// </summary>
    internal static float ShadowCascadeSplit(int index, int count, float distance, float logarithmic)
    {
        const float near = 1;
        if (index <= 0)
            return 0;
        var t = (float)index / count;
        return logarithmic * near * MathF.Pow(MathF.Max(distance, near) / near, t) + (1 - logarithmic) * distance * t;
    }

    /// <summary>
    /// A sphere around the view's slice between two view depths. Its size depends only on the projection and the depths,
    /// never on where the camera faces, so a cascade's texels keep their size (no shimmering) while the camera turns.
    /// </summary>
    internal static (float3 Center, float Radius) CascadeSphere(float4x4 inverseView, float4x4 projection, float near, float far)
    {
        float depth, radius;
        if (projection.M44 == 0)
        {
            // Lateral reach per unit of depth (off-centre projections included). The smallest sphere through both corner
            // rings has its centre on the view axis, at most at the far depth.
            var x = (1 + MathF.Abs(projection.M31)) / projection.M11;
            var y = (1 + MathF.Abs(projection.M32)) / projection.M22;
            var spread = x * x + y * y;
            depth = MathF.Min((near + far) * (1 + spread) * .5f, far);
            radius = MathF.Sqrt((far - depth) * (far - depth) + far * far * spread);
        }
        else
        {
            var x = (1 + MathF.Abs(projection.M41)) / projection.M11;
            var y = (1 + MathF.Abs(projection.M42)) / projection.M22;
            depth = (near + far) * .5f;
            radius = MathF.Sqrt((far - near) * (far - near) * .25f + x * x + y * y);
        }
        // Rounded up so tiny projection changes do not resize the cascade every frame.
        radius = MathF.Ceiling(radius * 4) / 4;
        // View space looks down -Z.
        return (float3.Transform(new float3(0, 0, -depth), inverseView), radius);
    }

    /// <summary>
    /// Draws everything that casts a sun shadow with the light's view-projection. Billboards keep facing the camera and
    /// distance culling stays the camera's, so shadows match what this view shows.
    /// </summary>
    internal void DrawShadowCasters(IRenderWorld world, float alpha, float3 eye, float3 forward, float4x4 lightSpace, int2 size, bool gameCasters = true)
    {
        worldProgram.Use();
        Matrix("uViewProjection", lightSpace);
        WorldUniform(Uniform("uShadowCaster"), 1);
        // The camera's eye keeps vertex snapping identical to the view's, so shadows line up with what is drawn.
        WorldUniform(Uniform("uEye"), (eye));
        WorldUniform(Uniform("uRevealProgress"), 1f);
        WorldUniform(Uniform("uTint"), float3.One);
        Matrix("uModel", float4x4.Identity);
        // Offscreen views clip what lies behind their plane; casters there still shade what the view sees.
        WorldUniform(Uniform("uClipPlane"), float4.Zero);
        var frustum = new ViewFrustum(lightSpace);
        WorldUniform(Uniform("uBlendMode"), 0);
        // Shadow maps draw both faces, so no cluster is skipped for facing away from the light.
        DrawOpaqueMapMeshes(world, alpha, eye, eye, forward, frustum, lightSpace, size, cones: false, mainView: false, shadowPass: true);
        // Alpha-blended surfaces (sprites, cut-outs) cast where mostly opaque (world.glsl); additive glows and painted
        // overlays never do.
        WorldUniform(Uniform("uBlendMode"), 1);
        DrawBlendedShadowCasters(world, alpha, eye, forward, frustum);
        WorldUniform(Uniform("uBlendMode"), 0);
        if (gameCasters)
            DrawGameShadowCasters(world, eye, forward, alpha, lightSpace, size, frustum);
        Matrix("uViewProjection", lightSpace);
        DepthMask(true);
        Disable(Capability.Blend);
    }

    internal void EnsureShadowMap(int size, int cascades)
    {
        var tiles = cascades > 1 ? 2 : 1;
        if (shadowSize == size && shadowAtlasTiles == tiles && shadowTexture.Id != 0)
            return;
        if (shadowFramebuffer.Id == 0)
        {
            Span<GpuFramebuffer> f = stackalloc GpuFramebuffer[1];
            GenFramebuffers(f);
            shadowFramebuffer = f[0];
            Span<GpuTexture> t = stackalloc GpuTexture[1];
            GenTextures(t);
            shadowTexture = t[0];
        }
        unsafe
        {
            ActiveTexture(0);
            BindTexture(TextureTarget.Texture2D, shadowTexture.Id);
            TexImage2D(TextureTarget.Texture2D, 0, GpuFormat.Depth24, size * tiles, size * tiles, 0, PixelLayout.Depth, PixelType.Float, null);
        }
        TexParameter(TextureTarget.Texture2D, TextureParameter.MinFilter, TextureFilterMode.Nearest);
        TexParameter(TextureTarget.Texture2D, TextureParameter.MagFilter, TextureFilterMode.Nearest);
        // Outside the map counts as lit: the shader also checks the range, this covers filtering at the edge.
        TexParameter(TextureTarget.Texture2D, TextureParameter.WrapS, TextureWrap.ClampToEdge);
        TexParameter(TextureTarget.Texture2D, TextureParameter.WrapT, TextureWrap.ClampToEdge);
        BindTexture(TextureTarget.Texture2D, 0);
        BindFramebuffer(FramebufferTarget.Framebuffer, shadowFramebuffer);
        FramebufferTexture2D(FramebufferTarget.Framebuffer, Attachment.Depth, TextureTarget.Texture2D, shadowTexture.Id, 0);
        DisableColorBuffers();
        if (CheckFramebufferStatus(FramebufferTarget.Framebuffer) != FramebufferStatus.Complete)
            throw new InvalidOperationException("The sun shadow map framebuffer is incomplete.");
        BindFramebuffer(FramebufferTarget.Framebuffer, default);
        shadowSize = size;
        shadowAtlasTiles = tiles;
        InvalidateShadowCascades();
    }

    // glDrawBuffer/glReadBuffer(GL_NONE): a depth-only framebuffer. Taken from the loaded functions, not looked up again,
    // so OpenGL ES gets GlesCompatibility's glDrawBuffer (OpenGL ES only has glDrawBuffers).
    internal static unsafe void DisableColorBuffers()
    {
        DrawBuffer(Attachment.None);
        ReadBuffer(Attachment.None);
    }

    internal void DisposeShadows()
    {
        foreach (var atlas in shadowAtlases)
        {
            if (atlas.Framebuffer.Id != 0)
                DeleteFramebuffers([atlas.Framebuffer]);
            if (atlas.Texture.Id != 0)
                DeleteTextures([atlas.Texture]);
            atlas.Framebuffer = default;
            atlas.Texture = default;
            atlas.Size = atlas.Tiles = 0;
        }
    }
}
