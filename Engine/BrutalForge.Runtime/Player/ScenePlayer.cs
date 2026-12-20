using Brutal.Numerics;
using BrutalForge.Runtime.Assets;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Brutal.ImGuiApi;
using BrutalForge.Runtime.Projects;
using BrutalForge.Runtime.Scenes;
using BrutalForge.Runtime.Rendering;
using BrutalForge.Runtime.DependencyInjection;
using BrutalForge.Runtime.Input;
using BrutalForge.Runtime.Audio;
using Microsoft.Extensions.DependencyInjection;
using static BrutalForge.Graphics.Gpu;
using BrutalForge.Graphics;
namespace BrutalForge.Runtime.Player;

/// <summary>Scene Player.</summary>
/// <remarks>Full reference: <seealso href="https://deviousdevs.co.nz/brutalforge/docs/api/BrutalForge.Runtime.Player.ScenePlayer.html">Open in Script Reference</seealso>.</remarks>
public static class ScenePlayer
{
    public static void Run(string[] args, IGameModule game, string projectFile)
        => Run(args,game,projectFile,showFramesPerSecond:false);

    public static void Run(string[] args, IGameModule game, string projectFile, bool showFramesPerSecond)
    {
        var project = new GameProject(projectFile);
        var index = Array.IndexOf(args, "--scene");
        var path = index >= 0 && index + 1 < args.Length ? args[index + 1] : project.Startup.Path;
        bool GeneratedBackrooms(SceneDocument scene) => scene.Name.StartsWith("Backrooms ", StringComparison.Ordinal)
            || Path.GetFileName(path).StartsWith("Backrooms-", StringComparison.OrdinalIgnoreCase);
        Plugins.PluginRuntime.Load(project.Root);
        void RegisterAssets(IServiceCollection collection)
        {
            if (!collection.Any(service => service.ServiceType == typeof(GameAssetCatalog)) &&
                File.Exists(Documents.AssetDocument.ResolvePath(GameAssetCatalog.CatalogFilePath(project.AssetRoot))))
                collection.AddSingleton(new GameAssetCatalog(project.AssetRoot));
        }
        SceneDocument LoadScene()
        {
            var scene = SceneDocument.Load(path);
            if (scene.Materials == null && File.Exists(Documents.AssetDocument.ResolvePath(GameAssetCatalog.CatalogFilePath(project.AssetRoot))))
                scene.Materials = new(project.AssetRoot);
            scene.BakedOcclusionOnly = !args.Contains("--runtime-ao") && !GeneratedBackrooms(scene);
            return scene;
        }
        void EnsureAcousticBake(SceneDocument scene)
        {
            if (!GeneratedBackrooms(scene) || AcousticScene.Settings(scene) is not { } settings ||
                string.IsNullOrWhiteSpace(settings.BakedData) || AudioAcoustics.Factory is not { } provider) return;
            var destination = AcousticScene.DataPath(project.AssetRoot, settings.BakedData);
            var signature = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(scene.Root.ToJson())));
            var signaturePath = destination + ".scene.sha256";
            if (!File.Exists(destination) || !File.Exists(signaturePath) ||
                !string.Equals(File.ReadAllText(signaturePath), signature, StringComparison.Ordinal))
            {
                Console.WriteLine($"Baking Steam Audio: {settings.BakedData}");
                provider.Bake(AcousticScene.Export(scene, catalog: new GameAssetCatalog(project.AssetRoot)), destination);
                var pending = signaturePath + ".pending-" + Guid.NewGuid().ToString("N");
                try { File.WriteAllText(pending, signature); File.Move(pending, signaturePath, true); }
                finally { if (File.Exists(pending)) File.Delete(pending); }
            }
            if (!File.Exists(destination))
                throw new FileNotFoundException("Steam Audio bake did not create its output file.", destination);
        }
        if (args.Contains("--scene-test"))
        {
            using var testInput = new InputManager();
            using var testServices = new GameServices(collection => { game.ConfigureServices(collection); collection.AddSingleton(testInput); collection.AddSingleton(new AudioEvents()); RegisterAssets(collection); });
            var testRegistry = new ComponentRegistry();
            game.Register(testRegistry);
            using var testWorld = new SceneWorld(LoadScene(), testRegistry, testServices);
            testWorld.Step(.1f);
            if (args.Contains("--backrooms-verify"))
            {
                var parts = SceneGeometryExtensions.GetParts(testWorld.Scene);
                var bake = AcousticScene.Export(testWorld.Scene, catalog: new GameAssetCatalog(project.AssetRoot));
                Console.WriteLine($"Generated CSG: {parts.Length} parts; acoustics: {bake.Triangles.Length} triangles, {bake.Probes.Length} probes.");
            }
            Console.WriteLine($"Scene loaded: {testWorld.Scene.Name}; {testWorld.Scene.Entities.Count()} entities; game module {game.GetType().Name}.");
            return;
        }
        using var host = PlayerHost.Open(projectFile, args);
        if (host == null)
            return;
        using var input = new InputManager();
        using var audio = new AudioEngine(saveSettings: false);
        var audioEvents = new AudioEvents();
        var window = host.Window;
        var connection = host.Connection;
        input.CapturePointer(window, false);
        using var services = new GameServices(collection =>
        {
            game.ConfigureServices(collection);
            collection.AddSingleton(input);
            collection.AddSingleton(audio);
            collection.AddSingleton(audioEvents);
            // As PlayerApplication: scene scripts inject the window, for example to close it from a Quit button.
            collection.AddSingleton(window);
            RegisterAssets(collection);
        });
        var registry = new ComponentRegistry();
        game.Register(registry);
        using var world = new SceneWorld(LoadScene(), registry, services);
        EnsureAcousticBake(world.Scene);
        audio.ConfigureAcoustics(world.Scene, project.AssetRoot);
        using var ui = new UiContext(window);
        Platform.DiscordServices.SetState(world.Scene.Name);
        var statistics = new FrameStatistics();
        var frames = 0;
        var localCapture = false;
        Span<byte> fpsLabelBuffer=stackalloc byte[64];
        while (!window.ShouldClose && !connection.StopRequested)
        {
            host.PollEvents();
            var dt = (float)statistics.BeginFrame();
            var forwardedInput = connection.InputSnapshot;
            ui.Begin(forwardedInput, suppressMouseInput: input.PointerCaptured);
            var focused = (host.Focused || args.Contains("--smoke-test")) && !Plugins.PlatformServices.OverlayActive;
            if (forwardedInput is { } remote)
            {
                if (remote.Gamepad is { } gamepad) input.Gamepad.Capture(gamepad);
                else input.Gamepad.Poll();
                input.CaptureFrame(remote.Controls.Span, remote.MousePosition, remote.MouseDelta, remote.Scroll, focused);
            }
            else
            {
                if (localCapture != input.PointerCaptured)
                {
                    localCapture = input.PointerCaptured;
                    input.CapturePointer(window, localCapture);
                }
                input.Poll(window, ImGui.GetIO().MouseWheel, focused);
            }
            world.UpdateFrame(dt);
            connection.SetPointerCaptureRequested(input.PointerCaptured);
            var advancing = (focused || args.Contains("--background-simulation")) && connection.Advance();
            if (advancing)
            {
                world.Step(dt);
                input.EndSimulationStep();
            }
            var size = window.FramebufferSize;
            Viewport(0, 0, size.X, size.Y);
            ClearColor(new float4(.04f, .05f, .08f, 1));
            Clear(BrutalForge.Graphics.ClearMask.Color | BrutalForge.Graphics.ClearMask.Depth);
            ImGui.SetNextWindowPos(new float2(0));
            ImGui.SetNextWindowSize(ImGui.GetIO().DisplaySize);
            ImGui.Begin("Game"u8, ImGuiWindowFlags.NoDecoration | ImGuiWindowFlags.NoSavedSettings | ImGuiWindowFlags.NoMove);
            var camera = world.Scene.Entities.Where(e => e.AncestorsAndSelf("entity").All(a => (bool?)a.Property("active") != false)).FirstOrDefault(e => e.Children("component").Any(c => (string?)c.Property("type") == "Engine.Camera" && (bool?)c.Property("enabled") != false));
            float3 eye = camera == null ? new float3(5, 4, 8) : SceneDocument.World(camera).Translation;
            float3 forward = camera == null ? float3.Normalize(-eye) : float3.Normalize(float3.TransformNormal(-float3.UnitZ, SceneDocument.World(camera)));
            audio.Update(audioEvents, eye, forward, !advancing);
            var cameraSettings = camera == null ? new Camera() : ComponentDocument.Load<Camera>(camera.Children("component").First(c => (string?)c.Property("type") == "Engine.Camera"));
            if (camera == null)
                ImGui.Text("No enabled Camera in scene."u8);
            else
                ScenePresentation.Draw(world.Scene, ImGui.GetCursorScreenPos(), ImGui.GetContentRegionAvail(), eye, forward, cameraSettings.FieldOfView, false, true,
                    orthographicHeight: cameraSettings.OrthographicHeight, nearPlane: cameraSettings.NearPlane, farPlane: cameraSettings.FarPlane, camera: cameraSettings);
            world.Draw(float2.Zero, ImGui.GetIO().DisplaySize);
            connection.ApplyInspectionEdits(edit => edit.Apply(world.Scene.Root));
            connection.ApplyInspectionCalls(world.Invoke);
            connection.PublishInspection(id => { var snapshot = SceneInspectionSnapshot.Capture(world.Scene.Root, id); world.AddInspectionMethods(snapshot.Selection); return snapshot; });
            if (showFramesPerSecond)
            {
                var draw=ImGui.GetWindowDrawList();
                var position=ImGui.GetWindowPos()+new float2(14,14);
                var label=new Brutal.Strings.ValueStringBuilder<byte>(fpsLabelBuffer);
                if (statistics.FramesPerSecond>0) label.Append($"{statistics.FramesPerSecond:0} FPS  {statistics.FrameMilliseconds:0.0} ms");
                else label.Append("FPS: measuring..."u8);
                var dimensions=ImGui.CalcTextSize(label.WrittenSpan);
                draw.AddRectFilled(position-new float2(6,4),position+dimensions+new float2(6,4),new ImColor8(0,0,0,190),3);
                draw.AddText(position,new ImColor8(255,255,255),label.WrittenSpan);
            }
            ImGui.End();
            RuntimeCredits.Draw();
            ui.Render();
            host.Present();
            statistics.EndFrame();
            if (args.Contains("--smoke-test") && ++frames >= 60)
                break;
        }
    }
}
