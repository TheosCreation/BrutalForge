using BrutalForge.Graphics;
using Brutal.Numerics;
using static BrutalForge.Graphics.Gpu;
namespace BrutalForge.Runtime.Rendering;

public sealed partial class SceneRenderer
{
    internal static readonly float4 ViewClearColor = new(0.035f, 0.045f, 0.065f, 1);
    /// <summary>
    /// Where the current scene draw renders: its framebuffer, viewport, scissor (on, and its box) and face culling, set by
    /// whoever starts the draw. Passes that change and restore this state (shadow maps, the deferred G-buffer) read it here:
    /// asking OpenGL (glGetIntegerv, glIsEnabled) makes threaded drivers wait for all queued work.
    /// </summary>
    internal (uint Framebuffer, int4 Viewport, bool Scissor, int4 ScissorBox, bool CullFace) sceneTarget;
    private bool renderingWorldView;

    /// <summary>A perspective (or orthographic, when <paramref name="orthographicHeight"/> is positive) projection with OpenGL's [-1,1] clip depth.</summary>
    internal static float4x4 ViewProjection(float fov, float orthographicHeight, int2 size)
    {
        var projection = orthographicHeight > 0
            ? float4x4.CreateOrthographic(orthographicHeight * size.X / size.Y, orthographicHeight, .04f, 3000)
            : float4x4.CreatePerspectiveFieldOfView(fov * MathF.PI / 180, (float)size.X / size.Y, .04f, 3000);
        // Convert System.Numerics' [0,1] clip depth to OpenGL [-1,1].
        projection.M33 = 2 * projection.M33 - projection.M34;
        projection.M43 = 2 * projection.M43 - projection.M44;
        return projection;
    }

    /// <summary>
    /// Renders the world from one camera into <paramref name="output"/>: settles ambient occlusion and reflection probes,
    /// draws the render features' views into textures (<paramref name="viewKey"/> picks their target set, see
    /// <see cref="SceneRenderFeature.RenderViews"/>), the scene and post-processing.
    /// <paramref name="beforePost"/> draws extra world geometry that post-processing should treat as part of the world.
    /// The caller has set up GL state and cleared <paramref name="output"/>; overlays are drawn by the caller afterwards.
    /// </summary>
    private int checkedFrames;

    /// <summary>
    /// On OpenGL ES, checks the first frames for problems that otherwise only show as missing geometry on some phones: a
    /// world shader that did not build, an incomplete scene target or a rejected GL call. Each one is reported to the
    /// player (<see cref="Platform.ProblemReports"/>), since a phone's log is out of reach.
    /// </summary>
    private void CheckFirstFrames()
    {
        if (!ShaderSourceLoader.IsEs || checkedFrames >= 3)
            return;
        checkedFrames++;
        if (worldProgram.Id == 0)
            Platform.ProblemReports.Report("The world shader is missing", $"{ShaderStatus}\n{GlesCompatibility.DeviceDescription}");
        var status = CheckFramebufferStatus(FramebufferTarget.Framebuffer);
        if (status != FramebufferStatus.Complete)
            Platform.ProblemReports.Report("The scene target is incomplete", $"glCheckFramebufferStatus {status}\n{GlesCompatibility.DeviceDescription}");
        var error = GetError();
        if (error != GpuError.None)
            Platform.ProblemReports.Report("A frame had an OpenGL error", $"glGetError {error} after drawing the world (frame {checkedFrames})\n{GlesCompatibility.DeviceDescription}");
    }

    internal void RenderWorldView(IRenderWorld world, float3 eye, float3 forward, float3 up, float4x4 projection, int2 size,
        GpuFramebuffer output, float alpha, int viewKey, bool grid, bool history, Action? beforePost = null)
    {
        // The editor's Scene view (key 2) keeps its own targets and billboard poses, so drawing it beside the Game view each
        // frame does not resize or re-pose the other view's.
        var previousSlot = viewSlot;
        viewSlot = viewKey == 2 ? 1 : 0;
        try
        {
            DrawWorldView(world, eye, forward, up, projection, size, output, alpha, viewKey, grid, history, beforePost);
        }
        finally
        {
            viewSlot = previousSlot;
        }
    }

    private void DrawWorldView(IRenderWorld world, float3 eye, float3 forward, float3 up, float4x4 projection, int2 size,
        GpuFramebuffer output, float alpha, int viewKey, bool grid, bool history, Action? beforePost)
    {
        ApplyFinishedAmbientOcclusion();
        // Probes bake before an Unlit or Wireframe view turns lighting off: they are cached and shared with Lit views.
        BakeReflectionProbes(world, alpha);
        var lighting = Lighting;
        if (activeViewMode != SceneViewMode.Lit)
            Lighting = false;
        var wasRenderingWorldView = renderingWorldView;
        renderingWorldView = true;
        try
        {
            viewFrame++;
            foreach (var feature in features)
                feature.RenderViews(world, eye, forward, up, projection, size, alpha, viewKey);
            worldPostTarget.Resize(size.X, size.Y);
            BindFramebuffer(FramebufferTarget.Framebuffer, worldPostTarget.Framebuffer);
            Viewport(0, 0, size.X, size.Y);
            Disable(Capability.ScissorTest);
            Disable(Capability.Blend);
            // Draw both sides of world surfaces, including after other renderers change GL state.
            Disable(Capability.CullFace);
            Enable(Capability.DepthTest);
            DepthMask(true);
            ClearColor(ViewClearColor);
            Clear(ClearMask.Color | ClearMask.Depth);
            renderingPostWorld = true;
            sceneTarget = (worldPostTarget.Framebuffer.Id, new int4(0, 0, size.X, size.Y), false, new int4(0, 0, size.X, size.Y), false);
            DrawScene(world, eye, forward, up, projection, alpha, size, float4.Zero, grid);
            CheckFirstFrames();
            beforePost?.Invoke();
        }
        finally
        {
            renderingWorldView = wasRenderingWorldView;
            renderingPostWorld = false;
            WireframeEdges(false);
            Lighting = lighting;
        }
        ApplyPostProcessing(worldPostTarget, output, size, float4x4.CreateLookAt(eye, eye + forward, up) * projection, eye, history);
    }

    /// <summary>The resolution the world renders at for a quality setting (0: half, 1: three quarters, 2: full).</summary>
    internal static int2 RenderSize(int2 output, int quality)
    {
        var scale = Math.Clamp(quality, 0, 2) switch
        {
            0 => DeviceClass.Tier == DeviceTier.Low ? .375f : .5f,
            1 => .75f,
            _ => 1f
        };
        return new(Math.Max(1, (int)(output.X * scale)), Math.Max(1, (int)(output.Y * scale)));
    }

    /// <summary>
    /// Draws the game's frame to the window: the world from <paramref name="camera"/> at the <see cref="Quality"/> resolution,
    /// post-processing, the game's overlays, then scales it to <paramref name="outputSize"/>.
    /// </summary>
    public void DrawFrame(IRenderWorld world, RenderCamera camera, int2 outputSize, float alpha)
    {
        var size = RenderSize(outputSize, Quality);
        LastGameRenderSize = size;
        var scaled = size.X != outputSize.X || size.Y != outputSize.Y;
        if (scaled)
            qualityTarget.Resize(size.X, size.Y);
        BeginGameView(world, alpha, frame: true);
        RenderWorldView(world, camera.Eye, camera.Forward, camera.Up, ViewProjection(camera.Fov, camera.OrthographicHeight, size), size,
            scaled ? qualityTarget.Framebuffer : default, alpha, 0, grid: false, history: true, () => DrawGameFrameWorld(world, alpha));
        DrawGameFrameOverlay(world, camera, size);
        if (!scaled)
            return;
        Disable(Capability.ScissorTest);
        BindFramebuffer(FramebufferTarget.Read, qualityTarget.Framebuffer);
        BindFramebuffer(FramebufferTarget.Draw, default);
        BlitFramebuffer(0, 0, size.X, size.Y, 0, 0, outputSize.X, outputSize.Y, ClearMask.Color, TextureFilterMode.Linear);
        BindFramebuffer(FramebufferTarget.Framebuffer, default);
        Viewport(0, 0, outputSize.X, outputSize.Y);
    }

    /// <summary>
    /// Draws a view of <paramref name="world"/> to a texture of <paramref name="width"/> x <paramref name="height"/> and
    /// returns it, e.g. for a game's editor Scene view (<c>ISceneViewport.Render</c>). <paramref name="framebuffer"/> is the
    /// window's framebuffer size, restored afterwards; <paramref name="game"/> false draws it as an editor view, with the
    /// optional <paramref name="grid"/> and a selection outline around <paramref name="selectedEntity"/>.
    /// </summary>
    public uint RenderView(IRenderWorld world, RenderCamera camera, int width, int height, int2 framebuffer, float alpha, bool game,
        bool grid, string? selectedEntity)
        => RenderView(world, camera, width, height, framebuffer, alpha, game, grid, selectedEntity, null, null);

    /// <summary>
    /// Draws a view to a texture (the editor's Scene and Game views, thumbnails) and returns it; optionally reads the pixels
    /// back at once or queues the readback. Selection outlines are drawn for <paramref name="selectedEntity"/>.
    /// </summary>
    internal unsafe uint RenderView(IRenderWorld world, RenderCamera camera, int width, int height, int2 framebuffer, float alpha, bool game,
        bool grid = false, string? selectedEntity = null, byte[]? readback = null, GpuFrameReadback? queuedReadback = null)
    {
        if (width <= 0 || height <= 0 || framebuffer.X <= 0 || framebuffer.Y <= 0)
            return 0;
        var target = game ? gameViewTarget : sceneViewTarget;
        target.Resize(width, height);
        activeViewMode = game ? SceneViewMode.Lit : SceneViewMode;
        try
        {
            var size = new int2(width, height);
            var projection = ViewProjection(camera.Fov, camera.OrthographicHeight, size);
            BeginGameView(world, alpha, frame: false);
            BindFramebuffer(FramebufferTarget.Framebuffer, target.Framebuffer);
            Viewport(0, 0, width, height);
            DepthMask(true);
            ClearColor(ViewClearColor);
            Clear(ClearMask.Color | ClearMask.Depth);
            RenderWorldView(world, camera.Eye, camera.Forward, camera.Up, projection, size, target.Framebuffer, alpha, game ? 1 : 2, grid, history: false);
            if (!game && prefabPlacementPreview is { } placement)
                DrawPrefabPlacementPreview(placement.PrefabId, placement.Position);
            if (!game && !WireframeView)
                DrawFaceGrid(camera, projection, target, size);
            if (!WireframeView)
                DrawGameViewShadow(world, alpha);
            if (selectedEntity != null)
            {
                DrawSelectedMeshOutline(world, selectedEntity, camera, projection);
                DrawSelectedColliders(world, selectedEntity, camera, projection);
            }
            WireframeEdges(true);
            DrawGameViewActors(world, camera, size);
            WireframeEdges(false);
            if (readback is { } pixels && pixels.Length >= width * height * 4)
                fixed (byte* data = pixels)
                    ReadPixels(0, 0, width, height, PixelLayout.Rgba, PixelType.UnsignedByte, data);
            queuedReadback?.TryEnqueue(width, height);
            return target.Texture.Id;
        }
        finally
        {
            WireframeEdges(false);
            activeViewMode = SceneViewMode.Lit;
            BindFramebuffer(FramebufferTarget.Framebuffer, default);
            Viewport(0, 0, framebuffer.X, framebuffer.Y);
        }
    }

}
