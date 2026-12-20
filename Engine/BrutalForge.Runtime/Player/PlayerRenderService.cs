using System.Diagnostics;
using Brutal.ImGuiApi;
using Brutal.Numerics;
using BrutalForge.Runtime.Assets;
using BrutalForge.Runtime.Diagnostics;
using BrutalForge.Runtime.Documents;
using BrutalForge.Runtime.Physics;
using BrutalForge.Runtime.Rendering;
using BrutalForge.Runtime.Scenes;

namespace BrutalForge.Runtime.Player;

/// <summary>Where the game is seen from. Without one the player looks through the scene's first enabled Camera.</summary>
public interface IPlayerView
{
    /// <summary>The level is being loaded: show the loading background while there is nothing to draw.</summary>
    bool Loading => false;
    /// <summary>This frame's camera, or null when there is none.</summary>
    RenderCamera? GetCamera(PlayerFrame frame);
    /// <summary>The editor's Scene view is about to be drawn from its own camera.</summary>
    void BeginSceneView()
    {
    }
}

/// <summary>Looks through the scene's first enabled Camera component, wherever the running scene has moved it.</summary>
public sealed class SceneCameraView(SceneSimulation world) : IPlayerView
{
    private SceneGeometry? scene;
    private AssetNode? entity;
    private float fieldOfView, orthographicHeight;

    public RenderCamera? GetCamera(PlayerFrame frame)
    {
        if (!ReferenceEquals(scene, world.Map))
        {
            scene = world.Map;
            entity = scene?.GameData?.Descendants("entity").FirstOrDefault(e => GameComponentData.Find(e, "Engine.Camera") is { } camera
                && camera.Boolean("m_Enabled", true) && e.AncestorsAndSelf("entity").All(a => (bool?)a.Property("active") != false));
            fieldOfView = GameComponentData.Find(entity, "Engine.Camera")?.Number("field of view", 80) ?? 80;
            // Native Camera components carry the projection; imported ones read as perspective.
            orthographicHeight = 0;
            if (entity?.Children("component").FirstOrDefault(c => (string?)c.Property("type") == "Engine.Camera") is { } component)
            {
                var settings = ComponentDocument.Load<Camera>(component);
                if (component.Children().Any(f => (string?)f.Property("name") == "fov"))
                    fieldOfView = settings.FieldOfView;
                orthographicHeight = settings.OrthographicHeight;
            }
        }
        if (entity == null)
            return null;
        var pose = scene?.RuntimeState is { } state && (string?)entity.Property("id") is { } id ? state.RuntimeWorld(id) : SceneRuntimeState.NativeWorld(entity);
        return new(pose.Translation, float3.Normalize(float3.TransformNormal(-float3.UnitZ, pose)), float3.Normalize(float3.TransformNormal(float3.UnitY, pose)), fieldOfView, orthographicHeight);
    }
}

/// <summary>
/// Draws the game each frame through its <see cref="IPlayerView"/>, and the editor's Scene view of the running game when the
/// editor asks for it. Games supply a view and renderer hooks, not a render loop.
/// </summary>
public sealed class PlayerRenderService(PlayerHost host, SceneRenderer renderer, SceneSimulation world, IPlayerView view,
    PlayerFrameEndService frameEnd, PlayerApplicationOptions options) : IPlayerRenderService, IPlayerFrameEndService, IDisposable
{
    private readonly GpuFrameReadback sceneReadback = new();
    private long nextSceneFrame;
    private bool drawn, traced;

    public void RenderFrame(PlayerFrame frame)
    {
        drawn = false;
        var size = host.Window.FramebufferSize;
        if (size.X <= 0 || size.Y <= 0)
            return;
        var timer = options.StartupTrace != null && !traced ? Stopwatch.StartNew() : null;
        traced = true;
        renderer.BeginDrawFrame();
        var alpha = (float)frame.Interpolation;
        DebugGizmos.Enabled = renderer.AuthoringCamera != null || host.Connection.DebugGizmosEnabled;
        // A load spread over frames can hold a world whose scene the renderer has not prepared yet.
        if (view.Loading && (world.Map == null || !ReferenceEquals(renderer.PreparedScene, world.Map)))
        {
            renderer.DrawLoadingFrame(size);
            drawn = true;
            return;
        }
        if (view.GetCamera(frame) is { } camera)
        {
            renderer.DrawFrame(world, camera, size, alpha);
            drawn = true;
        }
        else
        {
            renderer.DrawLoadingFrame(size);
            ImGui.GetBackgroundDrawList().AddText(new float2(12, 12), new ImColor8(255, 255, 255), "No enabled Camera in scene."u8);
        }
        frameEnd.DrawCalls = renderer.DrawCalls;
        if (timer != null)
            options.StartupTrace!($"first game draw ({timer.ElapsedMilliseconds} ms)");
        if (host.Connection.SceneCamera is not { } scene)
        {
            sceneReadback.DiscardPending();
            return;
        }
        if (sceneReadback.TryReadLatest(out var width, out var height, out var pixels))
            host.Connection.PublishSceneFrame(width, height, pixels!);
        var now = Stopwatch.GetTimestamp();
        if (now < nextSceneFrame)
            return;
        view.BeginSceneView();
        renderer.SceneViewMode = scene.ViewMode;
        renderer.RenderView(world, new(scene.Eye, scene.Forward, scene.Up, scene.Fov, scene.OrthographicHeight), scene.Width, scene.Height, size,
            alpha, game: false, grid: scene.Grid, queuedReadback: sceneReadback);
        nextSceneFrame = PlayerConnection.NextCaptureTime(now, 30);
    }

    public void EndFrame(PlayerFrame frame)
    {
        if (drawn && options.VerifyLastFrame && frame.FrameIndex == options.FrameLimit - 1)
            renderer.VerifyFrame(host.Window.FramebufferSize);
    }

    public void Dispose() => sceneReadback.Dispose();
}
