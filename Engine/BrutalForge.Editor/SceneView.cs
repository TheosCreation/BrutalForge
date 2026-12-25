using BrutalForge.Runtime.Text;
using Brutal.Numerics;
using System.Diagnostics;
using BrutalForge.Runtime.Documents;
using Brutal.GlfwApi;
using Brutal.ImGuiApi;
using BrutalForge.Graphics;
using BrutalForge.Runtime.Scenes;
using BrutalForge.Runtime.Rendering;
using BrutalForge.Runtime.UI;
using BrutalForge.Runtime.Player;
using BrutalForge.Editor.Contracts;
using static BrutalForge.Graphics.Gpu;
namespace BrutalForge.Editor;

public sealed partial class EditorApp
{
    private readonly BrutalForge.Runtime.Input.GamepadInput gameViewGamepad = new();
    private bool uiMode;
    private int canvasHandle = -1;
    private string? draggingRect;
    private AssetNode? rectDragStart;
    private Rect rectDragBounds;
    private RectGroupDrag[] rectGroupDrag = [];
    private sealed record RectGroupDrag(AssetNode Node, AssetNode Start, float3x2 ParentVisual);
    private float2 rectDragMouse;
    private float3x2 rectDragVisual, rectDragParentVisual;
    private bool animateUiPreview;
    private string? particlePreviewId;
    private bool particlePreviewPlaying;
    private double uiPreviewStarted;
    private double sceneSpeedPopupUntil;
    private bool sceneMouseCaptured;
    // Middle-drag panning, and the view depth (world units) whose points follow the mouse.
    private bool scenePanning;
    private float scenePanDepth;
    private float canvasZoom = 1;
    private float2 canvasPan;
    private bool canvasPanning;
    private readonly Dictionary<AssetNode, AssetNode?> uiRectDataCache = [];
    private readonly Dictionary<AssetNode, AssetNode?> uiCanvasCache = [];
    private readonly Dictionary<AssetNode, Rect> uiLayoutBoundsCache = [];
    private readonly Dictionary<AssetNode, Rect> uiPreviewParentBoundsCache = [];
    private readonly Dictionary<AssetNode, AssetNode?> uiLayoutParentCache = [];
    private readonly Dictionary<AssetNode, float3x2> uiVisualCache = [];
    private readonly Dictionary<string, AssetNode> uiNodesById = new(StringComparer.Ordinal);
    private readonly Dictionary<AssetNode, bool> uiActiveCache = [];
    private uint runtimeSceneTexture;
    private int runtimeSceneTextureWidth, runtimeSceneTextureHeight;
    private AssetNode? pausedRuntimeHierarchy;
    private string? pausedRuntimePreviewPath;
    private uint gameViewSnapshotTexture, lastGameViewTexture;
    private int gameViewSnapshotWidth, gameViewSnapshotHeight, lastGameViewWidth, lastGameViewHeight;
    private uint playerGameTexture;
    private int playerGameTextureWidth, playerGameTextureHeight;
    private readonly bool[] gameViewInputControls = new bool[357];
    private unsafe void CaptureGameViewSnapshot()
    {
        DisposeGameViewSnapshot();
        if (lastGameViewTexture == 0 || lastGameViewWidth < 1 || lastGameViewHeight < 1)
            return;
        var pixels = new byte[lastGameViewWidth * lastGameViewHeight * 4];
        BindTexture(TextureTarget.Texture2D, lastGameViewTexture);
        fixed (byte* data = pixels)
            GetTexImage(TextureTarget.Texture2D, 0, PixelLayout.Rgba, PixelType.UnsignedByte, data);
        Span<GpuTexture> textures = stackalloc GpuTexture[1];
        GenTextures(textures);
        gameViewSnapshotTexture = textures[0].Id;
        BindTexture(TextureTarget.Texture2D, gameViewSnapshotTexture);
        TexParameter(TextureTarget.Texture2D, TextureParameter.MinFilter, TextureFilterMode.Linear);
        TexParameter(TextureTarget.Texture2D, TextureParameter.MagFilter, TextureFilterMode.Linear);
        fixed (byte* data = pixels)
            TexImage2D(TextureTarget.Texture2D, 0, GpuFormat.Rgba8, lastGameViewWidth, lastGameViewHeight, 0, PixelLayout.Rgba, PixelType.UnsignedByte, data);
        gameViewSnapshotWidth = lastGameViewWidth;
        gameViewSnapshotHeight = lastGameViewHeight;
    }
    private void DisposeGameViewSnapshot()
    {
        if (gameViewSnapshotTexture != 0)
            DeleteTextures([new GpuTexture(gameViewSnapshotTexture)]);
        gameViewSnapshotTexture = 0;
        gameViewSnapshotWidth = gameViewSnapshotHeight = 0;
    }
    private unsafe void UpdateRuntimeSceneTexture(int width, int height, byte[] pixels)
    {
        // The driver reads width*height*4 bytes from the pointer; a short buffer is a native access violation.
        if (width < 1 || height < 1 || pixels.Length < (long)width * height * 4)
            return;
        if (runtimeSceneTexture == 0)
        {
            Span<GpuTexture> textures = stackalloc GpuTexture[1];
            GenTextures(textures);
            runtimeSceneTexture = textures[0].Id;
            BindTexture(TextureTarget.Texture2D, runtimeSceneTexture);
            TexParameter(TextureTarget.Texture2D, TextureParameter.MinFilter, TextureFilterMode.Linear);
            TexParameter(TextureTarget.Texture2D, TextureParameter.MagFilter, TextureFilterMode.Linear);
        }
        else
            BindTexture(TextureTarget.Texture2D, runtimeSceneTexture);
        if (runtimeSceneTextureWidth != width || runtimeSceneTextureHeight != height)
        {
            TexImage2D(TextureTarget.Texture2D, 0, GpuFormat.Rgba8, width, height, 0, PixelLayout.Rgba, PixelType.UnsignedByte, null);
            runtimeSceneTextureWidth = width;
            runtimeSceneTextureHeight = height;
        }
        fixed (byte* data = pixels)
            TexSubImage2D(TextureTarget.Texture2D, 0, 0, 0, width, height, PixelLayout.Rgba, PixelType.UnsignedByte, data);
    }
    private void UpdateRuntimeSceneFrame(ViewCamera camera, float2 size)
    {
        if (play == null)
            return;
        size.X = Math.Max(1, size.X);
        size.Y = Math.Max(1, size.Y);
        var scale = Math.Min(1, Math.Min(2048 / size.X, 2048 / size.Y));
        var width = Math.Max(1, (int)(size.X * scale));
        var height = Math.Max(1, (int)(size.Y * scale));
        play.SetSceneCamera(camera, width, height, showGrid, sceneViewMode);
        if (play.TryReadSceneFrame(out var frameWidth, out var frameHeight, out var pixels) && pixels != null)
            UpdateRuntimeSceneTexture(frameWidth, frameHeight, pixels);
    }
    private void RestoreEditorRuntimePreview()
    {
        if (pausedRuntimePreviewPath == null)
            return;
        viewport?.Load(project, document.Scene, document.Path);
        RecordViewportBaseline();
        pausedRuntimePreviewPath = null;
        pausedRuntimeHierarchy = null;
    }
    private void UpdateRuntimeScenePreview(SceneInspectionSnapshot snapshot)
    {
        var runtimeName = (string?)snapshot.Hierarchy.Property("name");
        var currentSource = project.PreviewScenePath(document.Path);
        var currentName = string.Equals(currentSource, document.Path, StringComparison.OrdinalIgnoreCase)
            ? document.Scene.Name : SceneDocument.Load(currentSource).Name;
        if (string.Equals(runtimeName, currentName, StringComparison.Ordinal))
        {
            RestoreEditorRuntimePreview();
            return;
        }
        if (string.Equals(runtimeName, "Runtime", StringComparison.Ordinal))
            return;
        var source = (string?)snapshot.Hierarchy.Property("runtimeSourcePath");
        if (string.IsNullOrWhiteSpace(source) || !File.Exists(source))
            throw new InvalidOperationException($"Cannot render the active runtime scene '{runtimeName}' because its source file is unavailable.");
        var targetPath = project.EditorDocumentPath(source);
        if (string.Equals(targetPath, pausedRuntimePreviewPath, StringComparison.OrdinalIgnoreCase))
            return;
        var target = SceneDocument.Load(targetPath);
        var targetSource = project.PreviewScenePath(targetPath);
        var targetName = string.Equals(targetSource, targetPath, StringComparison.OrdinalIgnoreCase)
            ? target.Name : SceneDocument.Load(targetSource).Name;
        if (!string.Equals(runtimeName, targetName, StringComparison.Ordinal))
            throw new InvalidOperationException($"Runtime scene '{runtimeName}' does not match preview source '{targetPath}'.");
        viewport?.Load(project, target, targetPath);
        ForgetViewportBaseline();
        pausedRuntimePreviewPath = targetPath;
        pausedRuntimeHierarchy = null;
    }
    private uint RuntimeSceneTexture(ViewCamera camera, float2 size, int2 framebuffer)
    {
        if (play is { Ready: true, IsPlayerResponsive: false } && viewport != null && play.Inspection is { } snapshot)
        {
            Try(() => UpdateRuntimeScenePreview(snapshot));
            if (!ReferenceEquals(pausedRuntimeHierarchy, snapshot.Hierarchy))
            {
                viewport.ClearRuntimeScene();
                viewport.UpdateRuntimeScene(snapshot.Hierarchy);
                pausedRuntimeHierarchy = snapshot.Hierarchy;
            }
            var scale = Math.Min(1, Math.Min(2048 / size.X, 2048 / size.Y));
            var width = Math.Max(1, (int)(size.X * scale));
            var height = Math.Max(1, (int)(size.Y * scale));
            viewport.SetViewMode(sceneViewMode);
            var rendered = viewport.Render(camera, width, height, framebuffer, showGrid);
            if (rendered != 0)
                return rendered;
        }
        else if (pausedRuntimeHierarchy != null)
        {
            viewport?.ClearRuntimeScene();
            pausedRuntimeHierarchy = null;
        }
        UpdateRuntimeSceneFrame(camera, size);
        return runtimeSceneTexture;
    }
    private void DisposeRuntimeSceneTexture()
    {
        if (runtimeSceneTexture != 0)
            DeleteTextures([new GpuTexture(runtimeSceneTexture)]);
        runtimeSceneTexture = 0;
        runtimeSceneTextureWidth = runtimeSceneTextureHeight = 0;
    }
    private unsafe void UpdatePlayerGameTexture(int width, int height, byte[] pixels)
    {
        if (width < 1 || height < 1 || pixels.Length < (long)width * height * 4)
            return;
        if (playerGameTexture == 0)
        {
            Span<GpuTexture> textures = stackalloc GpuTexture[1];
            GenTextures(textures);
            playerGameTexture = textures[0].Id;
            BindTexture(TextureTarget.Texture2D, playerGameTexture);
            TexParameter(TextureTarget.Texture2D, TextureParameter.MinFilter, TextureFilterMode.Linear);
            TexParameter(TextureTarget.Texture2D, TextureParameter.MagFilter, TextureFilterMode.Linear);
        }
        else
            BindTexture(TextureTarget.Texture2D, playerGameTexture);
        if (playerGameTextureWidth != width || playerGameTextureHeight != height)
        {
            TexImage2D(TextureTarget.Texture2D, 0, GpuFormat.Rgba8, width, height, 0, PixelLayout.Rgba, PixelType.UnsignedByte, null);
            playerGameTextureWidth = width;
            playerGameTextureHeight = height;
        }
        fixed (byte* data = pixels)
            TexSubImage2D(TextureTarget.Texture2D, 0, 0, 0, width, height, PixelLayout.Rgba, PixelType.UnsignedByte, data);
    }
    private void DisposePlayerGameTexture()
    {
        if (playerGameTexture != 0)
            DeleteTextures([new GpuTexture(playerGameTexture)]);
        playerGameTexture = 0;
        playerGameTextureWidth = playerGameTextureHeight = 0;
    }
    private void SceneView(int2 framebuffer, float dt)
    {
        var io = ImGui.GetIO();
        if (sceneMouseCaptured && (window.GetAttribute(GlfwWindowAttribute.Focused) == 0 || !io.MouseDown[1]))
            SetSceneMouseCapture(false);
        if (focusSceneView)
        {
            ImGui.SetNextWindowFocus();
            focusSceneView = false;
        }
        var sceneVisible = ImGui.Begin("Scene"u8);
        sceneVisibleForSmoke = sceneVisible;
        sceneViewVisible = sceneVisible;
        sceneDock = ImGui.GetWindowDockID();
        if (!sceneVisible)
            viewport?.PreviewPrefabPlacement(null, float3.Zero);
        if (sceneVisible)
        {
            DeleteSelectionShortcut(false);
            SceneSelectionShortcuts();
            var wasUiMode = uiMode;
            if (SceneToolbarIcon("2d", "2D view", uiMode, first: true))
            {
                uiMode = !uiMode;
                if (wasUiMode && !uiMode && viewportRefreshDeferred)
                {
                    viewportDirty = true;
                    lastEdit = DateTime.UtcNow;
                    viewportRefreshDeferred = false;
                }
            }
            if (SceneToolbarIcon("refresh", "Refresh scene"))
                Try(RefreshViewport);
            if (!uiMode)
                GizmoToolbar();
            if (!uiMode && play == null && Selected is { } selectedParticle
                && selectedParticle.Children("component").Any(c => (string?)c.Property("type") == "Engine.ParticleSystem"))
            {
                ToolbarNext(UiButtonWidth("Stop Particle"));
                if (ImGui.Button(particlePreviewPlaying && particlePreviewId == (string?)selectedParticle.Property("id") ? "Stop Particle"u8 : "Play Particle"u8))
                {
                    var id = (string)selectedParticle.Property("id")!;
                    ToggleParticlePreview(id);
                }
            }
            // Animate drives UI previews in UI mode and every Animator component in 3D scenes and prefabs.
            if (uiMode && viewport is IUiSceneViewport { HasUiPreview: true } || !uiMode && play == null && viewport != null)
            {
                ToolbarNext(UiCheckboxWidth("Animate"));
                if (ImGui.Checkbox("Animate"u8, ref animateUiPreview))
                    uiPreviewStarted = ImGui.GetTime();
            }
            SaveSceneToolbarIfChanged();
            if (!uiMode)
                UpdateSceneAnimators();
            var origin = ImGui.GetCursorScreenPos();
            var size = ImGui.GetContentRegionAvail();
            size.X = Math.Max(1, size.X);
            size.Y = Math.Max(1, size.Y);
            if (prefabMode)
            {
                prefabDropSceneOrigin = origin;
                prefabDropSceneSize = uiMode ? new float2(0) : size;
            }
            var mouse = io.MousePos;
            if (!uiMode)
                PrepareSceneViewGizmo(origin, size);
            var placementEntry = activeCrossWindowPrefabDrag is { } reference ? FindContentReference(reference) : null;
            var placementActive = sceneVisible && play == null && !uiMode && io.MouseDown[0] && placementEntry != null
                && !sceneViewGizmoOwnsMouse && IsPrefabAsset(placementEntry) && mouse.X >= origin.X && mouse.Y >= origin.Y
                && mouse.X < origin.X + size.X && mouse.Y < origin.Y + size.Y;
            viewport?.PreviewPrefabPlacement(placementActive ? placementEntry!.Id ?? placementEntry.Path : null,
                placementActive ? SceneDropWorldPosition(origin, size, mouse) : float3.Zero);
            var draw = ImGui.GetWindowDrawList();
            draw.PushClipRect(origin, origin + size, true);
            if (uiMode)
                Canvas(origin, size, framebuffer);
            else if (play != null && !uiMode || viewport != null && (document.Scene.Root.Name is "level" or "prefab" || viewport is IUiSceneViewport { HasUiPreview: true }))
            {
                viewport?.SetSelectedEntity(play == null ? selected : runtimeSelected);
                if (play == null)
                    viewport?.PreviewParticle(particlePreviewId, particlePreviewPlaying, dt);
                uint texture = 0;
                if (play != null)
                    texture = RuntimeSceneTexture(camera, size, framebuffer);
                if (texture == 0 && play == null && viewport != null)
                {
                    ApplyAnimationTimelinePreview();
                    // TrenchBroom-style grid on brush faces, at the snap step (SceneGrid.cs), while a tool's mode (CSG) asks for it.
                    viewport.SetFaceGrid(showGrid && sceneTools.Any(tool => tool.ShowsFaceGrid()) ? moveSnapStep : 0);
                    viewport.SetViewMode(sceneViewMode);
                    texture = viewport.Render(camera, (int)size.X, (int)size.Y, framebuffer, showGrid);
                }
                if (texture != 0)
                    draw.AddImage(new ImTextureRef { _TexID = new ImTextureID((nint)texture) }, origin, origin + size, new float2(0, 1), new float2(1, 0));
                else
                    draw.AddRectFilled(origin, origin + size, new ImColor8(20, 23, 28));
                if (play is { Ready: true, IsPlayerResponsive: false })
                {
                    ReadOnlySpan<byte> label = "Player is not responding; Scene updates are paused"u8;
                    var labelSize = ImGui.CalcTextSize(label);
                    var labelOrigin = origin + new float2(8, 8);
                    draw.AddRectFilled(labelOrigin, labelOrigin + labelSize + new float2(12, 8), new ImColor8(16, 18, 22));
                    draw.AddText(labelOrigin + new float2(6, 4), new ImColor8(235, 238, 244), label);
                }
            }
            else
                ScenePresentation.Draw(BuildAnimationPreviewHierarchy() is { } preview ? new SceneDocument(preview) : document.Scene, origin, size, camera.Eye, camera.Forward, camera.Fov, showGrid, expandCanvasToScreen: false, up: camera.Up, orthographicHeight: camera.Orthographic ? camera.OrthographicHeight : 0, materials: ScenePrimitiveMaterials(), viewMode: sceneViewMode);
            if (!uiMode)
            {
                DrawNavigationDebug(origin, size);
                DrawSceneIcons(origin, size);
                DrawComponentValueGizmos(origin, size, camera);
                DrawSceneGizmo(origin, size);
                DrawSceneViewGizmo(origin, size);
            }
            draw.PopClipRect();
            // While flying or panning the Scene view keeps the mouse: the camera button below stays the active item, which stops
            // other windows (Hierarchy rows) hovering as the hidden or dragged cursor passes over them.
            var sceneGizmoOwnsMouse = !uiMode && !sceneMouseCaptured && !scenePanning
                && (sceneViewGizmoOwnsMouse || SceneGizmo.bf_gizmo_over() || SceneGizmo.bf_gizmo_using());
            ImGui.SetCursorScreenPos(origin);
            if (sceneGizmoOwnsMouse)
                ImGui.Dummy(size);
            else
            {
                // Active while any mouse button is held, so a fly or pan that leaves the view does not hover other windows.
                ImGui.InvisibleButton("##SceneCamera"u8, size, ImGuiButtonFlags.MouseButtonLeft | ImGuiButtonFlags.MouseButtonRight | ImGuiButtonFlags.MouseButtonMiddle);
                KeepDefaultCursorForLastItem();
                if (!uiMode && play == null && AcceptDraggedPrefab(null, () => SceneDropWorldPosition(origin, size, ImGui.GetIO().MousePos)))
                    viewport?.PreviewPrefabPlacement(null, float3.Zero);
            }
            var sceneCameraHovered = ImGui.IsItemHovered() && !sceneGizmoOwnsMouse;
            if (!uiMode && ImGui.IsWindowHovered(ImGuiHoveredFlags.AllowWhenBlockedByActiveItem)
                && ImGui.IsMouseHoveringRect(origin, origin + size) && ImGui.IsMouseClicked(ImGuiMouseButton.Right))
                SetSceneMouseCapture(true);
            if (!uiMode && sceneCameraHovered && !io.MouseDown[1] && io.MouseWheel != 0)
                camera = camera.Orthographic
                    ? camera with { OrthographicHeight = Math.Clamp(camera.OrthographicHeight * MathF.Pow(.85f,io.MouseWheel), .05f, 3000) }
                    : camera with { Eye = camera.Eye + camera.Forward * (io.MouseWheel * userPreferences.SceneSpeed * userPreferences.SceneSpeedMultiplier * .5f) };
            if (!uiMode)
                PanSceneCamera(origin, size, sceneCameraHovered);
            if (!uiMode && sceneMouseCaptured && io.MouseDown[1])
            {
                yaw += io.MouseDelta.X * .003f;
                pitch = Math.Clamp(pitch - io.MouseDelta.Y * .003f, -1.5f, 1.5f);
                float3 forward = new float3(MathF.Sin(yaw) * MathF.Cos(pitch), MathF.Sin(pitch), -MathF.Cos(yaw) * MathF.Cos(pitch));
                float3 right = float3.Normalize(float3.Cross(forward, float3.UnitY));
                bool Down(Brutal.GlfwApi.GlfwKey key) => window.GetKey(key) != Brutal.GlfwApi.GlfwKeyAction.Release;
                float3 move = forward * ((Down(Brutal.GlfwApi.GlfwKey.W) ? 1 : 0) - (Down(Brutal.GlfwApi.GlfwKey.S) ? 1 : 0)) + right * ((Down(Brutal.GlfwApi.GlfwKey.D) ? 1 : 0) - (Down(Brutal.GlfwApi.GlfwKey.A) ? 1 : 0)) + float3.UnitY * ((Down(Brutal.GlfwApi.GlfwKey.E) ? 1 : 0) - (Down(Brutal.GlfwApi.GlfwKey.Q) ? 1 : 0));
                if (io.MouseWheel != 0)
                {
                    userPreferences.SceneSpeedMultiplier = Math.Clamp(userPreferences.SceneSpeedMultiplier * MathF.Pow(1.25f, io.MouseWheel), .1f, 100);
                    sceneSpeedPopupUntil = ImGui.GetTime() + 1.25;
                }
                camera = camera with
                {
                    Forward = forward,
                    Up = float3.UnitY,
                    Eye = camera.Eye + move * dt * userPreferences.SceneSpeed * userPreferences.SceneSpeedMultiplier * (io.KeyShift ? 3 : 1)
                };
            }
            if (!uiMode && ImGui.GetTime() < sceneSpeedPopupUntil)
            {
                ImGui.SetNextWindowPos(origin + size * .5f, ImGuiCond.Always, new float2(.5f));
                ImGui.SetNextWindowBgAlpha(.68f);
                if (ImGui.Begin("##camera-speed"u8, ImGuiWindowFlags.NoDecoration | ImGuiWindowFlags.AlwaysAutoResize | ImGuiWindowFlags.NoSavedSettings | ImGuiWindowFlags.NoInputs))
                {
                    ImGui.Text(U8.Get($"Camera Speed  x{userPreferences.SceneSpeedMultiplier:0.##}"));
                    ImGui.End();
                }
            }
        }
        if (play != null && !uiMode && !sceneVisible && pausedRuntimeHierarchy != null)
        {
            viewport?.ClearRuntimeScene();
            pausedRuntimeHierarchy = null;
        }
        ImGui.End();
        var hasSceneCameraTarget = play != null && !uiMode
            || viewport != null && (document.Scene.Root.Name is "level" or "prefab" || viewport is IUiSceneViewport { HasUiPreview: true });
        // A hidden Scene tab (for example behind the Game tab) costs the player a second full scene render, so the player
        // draws the Scene camera only while the tab is shown, docked side by side or detached.
        if (play != null && (uiMode || !hasSceneCameraTarget || !sceneVisible))
            play.ClearSceneCamera();
        // Embedded (Workshop) editing tests the level in the game itself.
        if (prefabMode || embeddedOptions != null)
        {
            gameViewVisible = false;
            return;
        }
        if (detachGame)
        {
            ImGui.SetNextWindowDockID(0, ImGuiCond.Always);
            var main = ImGui.GetMainViewport();
            ImGui.SetNextWindowPos(main.Pos + new float2(main.Size.X + 30, 50), ImGuiCond.Always);
            ImGui.SetNextWindowSize(new float2(640, 400), ImGuiCond.Always);
            detachGame = false;
        }
        if (redockGame)
        {
            ImGui.SetNextWindowDockID(sceneDock, ImGuiCond.Always);
            redockGame = false;
        }
        if (focusGameView)
        {
            ImGui.SetNextWindowFocus();
            focusGameView = false;
        }
        var gameVisible = ImGui.Begin("Game"u8);
        gameViewVisible = gameVisible;
        if (!gameVisible)
        {
            play?.ReleaseEditorPointerCapture(window);
            play?.Hide();
            ImGui.End();
            return;
        }
        var gameContentOrigin = ImGui.GetCursorScreenPos();
        var gameContentWidth = ImGui.GetContentRegionAvail().X;
        ImGui.SetCursorScreenPos(gameContentOrigin + new float2(Math.Max(0, gameContentWidth - ImGui.GetFrameHeight() - 2), 0));
        if (ImGui.SmallButton("..."u8))
            ImGui.OpenPopup("Game view options"u8);
        var gameOptionsHovered = ImGui.IsItemHovered();
        if (ImGui.BeginPopup("Game view options"u8))
        {
            if (ImGui.MenuItem("Gizmos"u8, selected: gameGizmosVisible))
                gameGizmosVisible = !gameGizmosVisible;
            if (play == null)
            {
                DrawCameraRenderMenu(new int2(Math.Max(1, lastGameViewWidth), Math.Max(1, lastGameViewHeight)), framebuffer);
            }
            ImGui.EndPopup();
        }
        ImGui.SetCursorScreenPos(gameContentOrigin);
        if (play != null)
        {
            var gameOrigin = ImGui.GetCursorScreenPos();
            var gameSize = ImGui.GetContentRegionAvail();
            gameSize.X = Math.Max(1, gameSize.X);
            gameSize.Y = Math.Max(1, gameSize.Y);
            if (play.TryReadGameFrame(out var frameWidth, out var frameHeight, out var framePixels) && framePixels != null)
                UpdatePlayerGameTexture(frameWidth, frameHeight, framePixels);
            if (playerGameTexture != 0)
                ImGui.GetWindowDrawList().AddImage(new ImTextureRef { _TexID = new ImTextureID((nint)playerGameTexture) }, gameOrigin, gameOrigin + gameSize, new float2(0, 1), new float2(1, 0));
            else if (gameViewSnapshotTexture != 0)
                ImGui.GetWindowDrawList().AddImage(new ImTextureRef { _TexID = new ImTextureID((nint)gameViewSnapshotTexture) }, gameOrigin, gameOrigin + gameSize, new float2(0, 1), new float2(1, 0));
            else
                ImGui.GetWindowDrawList().AddRectFilled(gameOrigin, gameOrigin + gameSize, new ImColor8(20, 23, 28));
            if (gameGizmosVisible && TryGetGameGizmoCamera(out var gameCamera))
                DrawComponentValueGizmos(gameOrigin, gameSize, gameCamera);
            ImGui.SetCursorScreenPos(gameOrigin);
            ImGui.InvisibleButton("##GameSurface"u8, gameSize);
            var hovered = ImGui.IsItemHovered();
            var pointerCaptured = play.PointerCaptured;
            var focused = PlaySession.IsGameViewInputFocused(window.GetAttribute(GlfwWindowAttribute.Focused) != 0,
                ImGui.IsWindowFocused(), hovered && !gameOptionsHovered, ImGui.IsItemFocused(), play.PointerCaptureRequested, pointerCaptured);
            var detached = ImGui.GetWindowViewport().ID != ImGui.GetMainViewport().ID;
            play.SetDetached(detached);
            var inputScale = Math.Min(1, 2048 / Math.Max(gameSize.X, gameSize.Y));
            var inputSize = gameSize * inputScale;
            var mouse = (pointerCaptured ? gameSize * .5f : io.MousePos - gameOrigin) * inputScale;
            var mouseDelta = io.MouseDelta;
            Array.Clear(gameViewInputControls);
            for (var key = 32; key < 349; key++)
            {
                var mapped = UiWindowInput.ToImGuiKey(key);
                gameViewInputControls[key] = mapped != ImGuiKey.None && ImGui.IsKeyDown(mapped);
            }
            for (var button = 0; button < 5; button++)
                gameViewInputControls[349 + button] = io.MouseDown[button] && !gameOptionsHovered;
            gameViewGamepad.Poll();
            play.PublishInputSnapshot(gameViewInputControls, mouse, mouseDelta, io.MouseWheel, inputSize, focused, true, io.InputQueueCharacters.Span, gameViewGamepad.Snapshot);
            play.ApplyEditorPointerCapture(window, focused && !detached);
        }
        else
        {
            var gameOrigin = ImGui.GetCursorScreenPos();
            var gameSize = ImGui.GetContentRegionAvail();
            gameSize.X = Math.Max(1, gameSize.X);
            gameSize.Y = Math.Max(1, gameSize.Y);
            var gameArea = gameSize;
            // A chosen shot size shows exactly what Render Camera to PNG writes: its aspect, drawn as the game draws it.
            var shotPreview = GamePreviewSize != null;
            (gameOrigin, gameSize) = LetterboxGamePreview(gameOrigin, gameSize);
            viewport?.PreviewPrefabPlacement(null, float3.Zero);
            if (SceneCamera() is { } sceneCamera)
            {
                var texture = shotPreview
                    ? viewport?.RenderGame(sceneCamera, (int)gameSize.X, (int)gameSize.Y, framebuffer) ?? 0
                    : viewport?.Render(sceneCamera, (int)gameSize.X, (int)gameSize.Y, framebuffer) ?? 0;
                lastGameViewTexture = texture;
                lastGameViewWidth = (int)gameSize.X;
                lastGameViewHeight = (int)gameSize.Y;
                if (texture != 0)
                    ImGui.GetWindowDrawList().AddImage(new ImTextureRef { _TexID = new ImTextureID((nint)texture) }, gameOrigin, gameOrigin + gameSize, new float2(0, 1), new float2(1, 0));
                else
                    ScenePresentation.Draw(document.Scene, gameOrigin, gameSize, sceneCamera.Eye, sceneCamera.Forward,
                        sceneCamera.Fov, false, expandCanvasToScreen: true, up: sceneCamera.Up,
                        orthographicHeight: sceneCamera.Orthographic ? sceneCamera.OrthographicHeight : 0, materials: ScenePrimitiveMaterials(),
                        nearPlane: sceneCamera.NearPlane, farPlane: sceneCamera.FarPlane);
            }
            else
                ImGui.GetWindowDrawList().AddRectFilled(gameOrigin, gameOrigin + gameSize, new ImColor8(20, 23, 28));
            if (viewport is IUiSceneViewport { HasUiPreview: true } uiPreview)
            {
                var seconds = animateUiPreview ? ImGui.GetTime() - uiPreviewStarted : 0;
                uiPreview.DrawUi(document.Scene.Root, gameOrigin, gameSize, seconds);
            }
            if (gameGizmosVisible && SceneCamera() is { } gameCamera)
                DrawComponentValueGizmos(gameOrigin, gameSize, gameCamera);
            ImGui.Dummy(gameArea);
            var afterGameView = ImGui.GetCursorScreenPos();
            ImGui.SetCursorScreenPos(gameContentOrigin + new float2(2, 0));
            DrawGamePreviewSizeCombo();
            ImGui.SetCursorScreenPos(afterGameView);
            ImGui.Dummy(float2.Zero);
        }
        var optionsMin = gameContentOrigin + new float2(Math.Max(0, gameContentWidth - ImGui.GetFrameHeight() - 2), 0);
        var optionsMax = optionsMin + new float2(ImGui.GetFrameHeight());
        ImGui.GetWindowDrawList().AddRectFilled(optionsMin, optionsMax, new ImColor8(24, 27, 33, 220), 3);
        var dots = ImGui.CalcTextSize("..."u8);
        ImGui.GetWindowDrawList().AddText(optionsMin + (optionsMax - optionsMin - dots) * .5f, new ImColor8(235, 238, 244), "..."u8);
        ImGui.End();
    }
    private void ToggleParticlePreview(string id)
    {
        particlePreviewPlaying = particlePreviewId != id || !particlePreviewPlaying;
        particlePreviewId = id;
    }
    private BrutalForge.Runtime.Assets.PrimitiveMaterialLibrary ScenePrimitiveMaterials()
    {
        var library=document.Scene.Materials ??= new(project.AssetRoot);
        library.PreviewDocument = path => materialBatch?.Find(path)?.Root ?? (contentDocument?.Root.Name=="material" && string.Equals(contentDocument.Path,path,StringComparison.OrdinalIgnoreCase) ? contentDocument.Root : null);
        return library;
    }
    private void SetSceneMouseCapture(bool captured)
    {
        if (sceneMouseCaptured == captured)
            return;
        sceneMouseCaptured = captured;
        if (captured)
        {
            yaw = MathF.Atan2(camera.Forward.X, -camera.Forward.Z);
            pitch = MathF.Asin(Math.Clamp(camera.Forward.Y, -1, 1));
        }
        window.SetInputMode(GlfwInputMode.Cursor, (int)(captured ? GlfwCursorMode.Disabled : GlfwCursorMode.Normal));
        if (Glfw.RawMotionSupported())
            window.SetInputMode(GlfwInputMode.RawMouseMotion, captured ? 1 : 0);
    }
    /// <summary>Middle-drag pan: moves the camera across the view so the point under the cursor follows the mouse.</summary>
    private void PanSceneCamera(float2 origin, float2 size, bool hovered)
    {
        var io = ImGui.GetIO();
        if (!io.MouseDown[2] || sceneMouseCaptured)
            scenePanning = false;
        else if (!scenePanning && hovered && ImGui.IsMouseClicked(ImGuiMouseButton.Middle))
        {
            scenePanning = true;
            // Pan at the depth of what the cursor is over (geometry, else the ground), so that point stays under it.
            var depth = float3.Dot(SceneDropWorldPosition(origin, size, io.MousePos) - camera.Eye, camera.Forward);
            scenePanDepth = float.IsFinite(depth) ? Math.Clamp(depth, .5f, 1000) : 10;
        }
        if (!scenePanning)
            return;
        ImGui.SetMouseCursor(ImGuiMouseCursor.ResizeAll);
        var delta = io.MouseDelta;
        if (delta.X == 0 && delta.Y == 0)
            return;
        var right = float3.Normalize(float3.Cross(camera.Forward, camera.Up));
        var up = float3.Cross(right, camera.Forward);
        var perPixel = camera.Orthographic
            ? camera.OrthographicHeight / size.Y
            : 2 * scenePanDepth * MathF.Tan(camera.Fov * MathF.PI / 360) / size.Y;
        if (!float.IsFinite(perPixel) || !float.IsFinite(right.X))
            return;
        camera = camera with { Eye = camera.Eye + (up * delta.Y - right * delta.X) * perPixel };
    }
    private float3 SceneDropWorldPosition(float2 origin, float2 size, float2 mousePosition)
    {
        var point = (mousePosition - origin) / size;
        var (rayOrigin,direction) = ScenePicking.Ray(camera,point,size);
        if (viewport?.TryGetPlacementPosition(rayOrigin, direction, out float3 surfacePosition) == true)
            return surfacePosition;
        if (MathF.Abs(direction.Y) > 1e-5f)
        {
            var distance = -rayOrigin.Y / direction.Y;
            if (distance >= 0 && float.IsFinite(distance))
                return rayOrigin + direction * distance;
        }
        return rayOrigin + direction * 5;
    }
    private ViewCamera? SceneCamera()
    {
        foreach (var node in document.Scene.Root.Descendants("entity"))
        {
            if (node.AncestorsAndSelf("entity").Any(e => (bool?)e.Property("active") == false))
                continue;
            var component = node.Children("component").FirstOrDefault(c => (string?)c.Property("type") == "Engine.Camera" && (bool?)c.Property("enabled") != false);
            if (component == null)
                continue;
            float4x4 matrix = SceneDocument.World(node);
            var imported = document.Scene.Root.Name == "level" && (bool?)node.Child("transform")?.Property("native") != true;
            if (imported)
                matrix = float4x4.CreateScale(1, 1, -1) * matrix * float4x4.CreateScale(1, 1, -1);
            float3 forward = float3.Normalize(float3.TransformNormal(-float3.UnitZ, matrix));
            float3 up = float3.Normalize(float3.TransformNormal(float3.UnitY, matrix));
            var field = component.Children().FirstOrDefault(e => (string?)e.Property("name") is "fov" or "field of view" or "m_FieldOfView")?.Value;
            var fov = float.TryParse(field, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var parsed) ? Math.Clamp(parsed, 1, 179) : 70;
            var settings = ComponentDocument.Load<Camera>(component);
            return new(matrix.Translation, forward, up, fov)
            {
                NearPlane = settings.NearPlane, FarPlane = settings.FarPlane,
                Orthographic = settings.Projection == CameraProjection.Orthographic, OrthographicHeight = Math.Max(.001f, settings.OrthographicSize * 2)
            };
        }
        return null;
    }
    private static string Text(AssetNode node)
    {
        if (node.Property("text") is { } text)
            return text.Value;
        var components = node.Children("component").Where(c => (bool?)c.Property("enabled") != false).ToArray();
        var component = components.FirstOrDefault(c => (string?)c.Property("type") == "Engine.UI.Button")
            ?? components.FirstOrDefault(c => (string?)c.Property("type") is "Engine.UI.Text" or "Engine.UI.RichText")
            ?? components.FirstOrDefault();
        var label = component?.Children().FirstOrDefault(f => (string?)f.Property("name") == "label");
        return component?.Children().FirstOrDefault(f => (string?)f.Property("name") is "content" or "text" or "m_text" or "m_Text")?.Value
            ?? label?.Children().FirstOrDefault(f => (string?)f.Property("name") is "content" or "text")?.Value
            ?? components.SelectMany(c => c.Children()).FirstOrDefault(f => (string?)f.Property("name") is "m_text" or "m_Text" or "text")?.Value ?? "";
    }
    private void Canvas(float2 origin, float2 size, int2 framebuffer)
    {
        var canvasProfileStart = profileUiSelection ? Stopwatch.GetTimestamp() : 0;
        void FinishCanvasProfile()
        {
            if (profileUiSelection)
                uiCanvasProfileTicks = Stopwatch.GetTimestamp() - canvasProfileStart;
        }
        var settings = CanvasSettings.From(document.Scene.Root) with
        {
            ExpandToScreen = false
        };
        float2 reference = settings.ReferenceResolution;
        float2 logicalSize = settings.LogicalSize(new float2(size.X, size.Y));
        var layout = UiLayoutSystem.ResolveAll(document.Scene.Root, logicalSize);
        var rectDataCache = uiRectDataCache;
        rectDataCache.Clear();
        AssetNode? RectDataFor(AssetNode node)
        {
            if (!rectDataCache.TryGetValue(node, out var data))
                rectDataCache[node] = data = SceneObjects.RectData(node);
            return data;
        }
        var canvasCache = uiCanvasCache;
        canvasCache.Clear();
        AssetNode? CanvasFor(AssetNode node)
        {
            if (!canvasCache.TryGetValue(node, out var canvas))
                canvasCache[node] = canvas = SceneObjects.CanvasFor(node);
            return canvas;
        }
        var layoutBoundsCache = uiLayoutBoundsCache;
        layoutBoundsCache.Clear();
        var previewParentBoundsCache = uiPreviewParentBoundsCache;
        previewParentBoundsCache.Clear();
        var layoutParentCache = uiLayoutParentCache;
        layoutParentCache.Clear();
        var visualCache = uiVisualCache;
        visualCache.Clear();
        uiNodesById.Clear();
        uiActiveCache.Clear();
        var draw = ImGui.GetWindowDrawList();
        var fit = Math.Min(size.X / reference.X, size.Y / reference.Y);
        var factor = fit * canvasZoom;
        var canvasSize = new float2(reference.X, reference.Y) * factor;
        var start = origin + (size - canvasSize) * .5f + canvasPan;
        var io = ImGui.GetIO();
        var mouse = io.MousePos;
        var canvasHovered = mouse.X >= origin.X && mouse.Y >= origin.Y && mouse.X < origin.X + size.X && mouse.Y < origin.Y + size.Y;
        if (canvasHovered)
        {
            if (ImGui.IsMouseClicked(ImGuiMouseButton.Right))
                canvasPanning = true;
            if (io.MouseWheel != 0 && (io.KeyCtrl || viewport is not IUiSceneViewport scrollPreview || !scrollPreview.IsUiScrollHovered(mouse)))
            {
                var point = (mouse - start) / factor;
                canvasZoom = Math.Clamp(canvasZoom * MathF.Pow(1.15f, io.MouseWheel), .2f, 8);
                factor = fit * canvasZoom;
                canvasSize = new float2(reference.X, reference.Y) * factor;
                canvasPan = mouse - origin - (size - canvasSize) * .5f - point * factor;
                start = origin + (size - canvasSize) * .5f + canvasPan;
            }
        }
        if (!io.MouseDown[1])
            canvasPanning = false;
        if (canvasPanning && io.MouseDown[1])
        {
            canvasPan += io.MouseDelta;
            start += io.MouseDelta;
        }
        if (!ImGui.GetIO().MouseDown[0])
        {
            canvasHandle = -1;
            draggingRect = null;
            rectDragStart = null;
            rectGroupDrag = [];
        }
        float2 Screen(float2 point) => start + new float2(point.X, logicalSize.Y - point.Y) * factor;
        float2 PreviewOffset(AssetNode node) => (viewport as IUiSceneViewport)?.UiPreviewScrollOffset(node) ?? float2.Zero;
        Rect PreviewParentRect(AssetNode node)
        {
            if (previewParentBoundsCache.TryGetValue(node, out var cached))
                return cached;
            var parentNode = node.Ancestors("entity").FirstOrDefault(e => RectDataFor(e) != null);
            var parent = parentNode != null && layout.TryGetValue(parentNode, out var bounds) ? bounds : new Rect(float2.Zero, logicalSize);
            var result = new Rect(parent.Min + PreviewOffset(node), parent.Size);
            previewParentBoundsCache[node] = result;
            return result;
        }
        Rect LayoutBounds(AssetNode node)
        {
            if (layoutBoundsCache.TryGetValue(node, out var cached))
                return cached;
            var bounds = layout.TryGetValue(node, out var calculated) ? calculated : RectTransform.From(RectDataFor(node)!, TopLeft).Resolve(PreviewParentRect(node));
            var result = new Rect(bounds.Min + PreviewOffset(node), bounds.Size);
            layoutBoundsCache[node] = result;
            return result;
        }
        float3x2 Visual(AssetNode node)
        {
            if (visualCache.TryGetValue(node, out var cached))
                return cached;
            if (RectDataFor(node) == null)
                return visualCache[node] = float3x2.Identity;
            var data = RectTransform.From(RectDataFor(node)!, TopLeft);
            float3x2 matrix = data.VisualMatrix(LayoutBounds(node));
            var parent = LayoutParent(node);
            return visualCache[node] = parent == null ? matrix : matrix * Visual(parent);
        }
        AssetNode? LayoutParent(AssetNode node)
        {
            if (!layoutParentCache.TryGetValue(node, out var parent))
                layoutParentCache[node] = parent = node.Ancestors("entity").FirstOrDefault(e => RectDataFor(e) != null);
            return parent;
        }
        void WriteRectCached(AssetNode node, RectTransform value)
        {
            WriteRect(node, value);
            rectDataCache.Remove(node);
            layoutBoundsCache.Clear();
            previewParentBoundsCache.Clear();
            visualCache.Clear();
        }
        float2 ObjectScreen(AssetNode node, float2 point) => Screen(float2.Transform(point, Visual(node)));
        float3x2 ParentVisual(AssetNode node) => LayoutParent(node) is { } parent ? Visual(parent) : float3x2.Identity;
        float2 AnchorScreen(AssetNode node, float2 point) => Screen(float2.Transform(point, ParentVisual(node)));
        float2 ScreenDelta(float2 delta, float3x2 visual)
        {
            float2 point = new float2(delta.X / factor, -delta.Y / factor);
            return float3x2.Invert(visual, out float3x2 inverse) ? float2.TransformNormal(point, inverse) : float2.Zero;
        }
        var preview = viewport as IUiSceneViewport;
        var renderedUi = preview?.HasUiPreview == true;
        if (!renderedUi)
        {
            // No game-specific preview: draw the scene's canvases with the runtime UI renderer.
            draw.AddRectFilled(start, start + canvasSize, new ImColor8(32, 36, 45));
            var seconds = animateUiPreview ? ImGui.GetTime() - uiPreviewStarted : 0;
            var previewSize = size * canvasZoom;
            renderedUi = DrawCanvasPreview(origin + (size - previewSize) * .5f + canvasPan, previewSize, seconds);
        }
        else
        {
            var previewSize = size * canvasZoom;
            var previewOrigin = origin + (size - previewSize) * .5f + canvasPan;
            var seconds = animateUiPreview ? ImGui.GetTime() - uiPreviewStarted : 0;
            uint background = 0;
            Try(() => background = preview!.RenderUiBackground(Math.Max(1, (int)previewSize.X), Math.Max(1, (int)previewSize.Y), framebuffer, seconds));
            if (background != 0)
                draw.AddImage(new ImTextureRef { _TexID = new ImTextureID((nint)background) }, previewOrigin, previewOrigin + previewSize, new float2(0, 1), new float2(1, 0));
            else
                draw.AddRectFilled(previewOrigin, previewOrigin + previewSize, new ImColor8(32, 36, 45));
            Try(() => preview!.DrawUi(document.Scene.Root, previewOrigin, previewSize, seconds));
        }
        draw.AddRect(start, start + canvasSize, new ImColor8(130, 170, 220, 230), 0, ImDrawFlags.None, 1.5f);
        var nodes = document.Scene.Entities.Where(e => RectDataFor(e) != null && CanvasFor(e) != null).ToArray();
        foreach (var node in nodes)
        if (node.Property("id") is { } id)
            uiNodesById.TryAdd(id.Value, node);
        bool IsEmptyRect(AssetNode node) => !SceneObjects.Canvas(node) && !node.Children("component").Any(component =>
            (bool?)component.Property("enabled") != false && (string?)component.Property("type") is
                "Engine.UI.Scanlines" or "Engine.UI.Line" or "Engine.UI.Panel" or "Engine.UI.Outline" or "Engine.UI.Text" or "Engine.UI.RichText" or
                "Engine.UI.Image" or "Engine.UI.AnimatedImage" or "Engine.UI.Button" or "Engine.UI.ProgressBar" or "Engine.UI.Slider" or
                "Engine.UI.ScrollBar" or "Engine.UI.Dropdown" or "Engine.UI.Toggle");
        var activeCache = uiActiveCache;
        bool Active(AssetNode node)
        {
            if (activeCache.TryGetValue(node, out var cached))
                return cached;
            var active = !node.AncestorsAndSelf("entity").Any(e => (bool?)e.Property("active") == false) && (bool?)node.Property("active") != false;
            var parent = (string?)node.Property("parent") ?? "";
            while (active && parent.Length > 0)
            {
                if (!uiNodesById.TryGetValue(parent, out var p) || (bool?)p.Property("active") == false)
                {
                    active = false;
                    break;
                }
                parent = (string?)p.Property("parent") ?? "";
            }
            activeCache[node] = active;
            return active;
        }
        AssetNode[] selectedRectGroup;
        if (play != null)
            selectedRectGroup = [];
        else if (hierarchySelection.Count > 1)
            selectedRectGroup = nodes.Where(node => IsHierarchySelected((string?)node.Property("id") ?? "") && Active(node)).ToArray();
        else if (selected != null && uiNodesById.TryGetValue(selected, out var selectedUiNode) && Active(selectedUiNode))
            selectedRectGroup = [selectedUiNode];
        else
            selectedRectGroup = [];
        var selectedRectRoots = selectedRectGroup.Where(node => !node.Ancestors("entity").Any(ancestor => IsHierarchySelected((string?)ancestor.Property("id") ?? ""))).ToArray();
        (float2 Min, float2 Max) ScreenBounds(AssetNode[] selection)
        {
            var points = selection.SelectMany(node =>
            {
                var bounds = LayoutBounds(node);
                return new[] { bounds.Min, new float2(bounds.Max.X, bounds.Min.Y), bounds.Max, new float2(bounds.Min.X, bounds.Max.Y) }
                    .Select(point => ObjectScreen(node, point));
            }).ToArray();
            return (new(points.Min(point => point.X), points.Min(point => point.Y)), new(points.Max(point => point.X), points.Max(point => point.Y)));
        }
        var nodeDrawProfileStart = profileUiSelection ? Stopwatch.GetTimestamp() : 0;
        foreach (var node in nodes.Reverse())
        {
            if (!Active(node))
                continue;
            var rect = LayoutBounds(node);
            var top = Screen(new(rect.Min.X, rect.Max.Y));
            var bottom = Screen(new(rect.Max.X, rect.Min.Y));
            var id = (string)node.Property("id")!;
            var color = IsHierarchySelected(id) ? new ImColor8(255, 200, 75) : new ImColor8(90, 165, 230, 110);
            var firstVertex = draw.VtxBuffer.Count;
            var buttonTextComponent = node.Children("component").FirstOrDefault(c => (string?)c.Property("type") == "Engine.UI.Button");
            var textComponent = node.Children("component").FirstOrDefault(c => (string?)c.Property("type") == "Engine.UI.Text");
            var buttonLabel = buttonTextComponent?.Children().FirstOrDefault(f => (string?)f.Property("name") == "label");
            var sizeComponent = buttonLabel ?? buttonTextComponent ?? textComponent;
            if (!renderedUi)
                draw.AddRect(top, bottom, color);
            var text = (string?)node.Property("kind") != "container" ? Text(node) : "";
            var fontField = sizeComponent?.Children().FirstOrDefault(f => (string?)f.Property("name") is "fontSize" or "m_fontSize")
                ?? node.Children("component").Children().FirstOrDefault(f => (string?)f.Property("name") is "fontSize" or "m_fontSize");
            var fontSize = (float?)node.Property("fontSize") ?? (fontField != null && float.TryParse(fontField.Value, System.Globalization.CultureInfo.InvariantCulture, out var parsedFont) ? parsedFont : 30);
            var autoSizeField = sizeComponent?.Children().FirstOrDefault(f => (string?)f.Property("name") == "autoSize")
                ?? textComponent?.Children().FirstOrDefault(f => (string?)f.Property("name") == "autoSize");
            var autoSize = bool.TryParse(autoSizeField?.Value, out var autoSizeEnabled) && autoSizeEnabled;
            var maxSizeField = sizeComponent?.Children().FirstOrDefault(f => (string?)f.Property("name") == "maxSize")
                ?? textComponent?.Children().FirstOrDefault(f => (string?)f.Property("name") == "maxSize");
            var minSizeField = sizeComponent?.Children().FirstOrDefault(f => (string?)f.Property("name") == "minSize")
                ?? textComponent?.Children().FirstOrDefault(f => (string?)f.Property("name") == "minSize");
            var maxSize = maxSizeField != null && (string?)maxSizeField.Property("null") != "true" && float.TryParse(maxSizeField.Value, System.Globalization.CultureInfo.InvariantCulture, out var parsedMaxSize) && float.IsFinite(parsedMaxSize) ? Math.Max(0, parsedMaxSize) : Math.Max(0, fontSize);
            var minSize = minSizeField != null && float.TryParse(minSizeField.Value, System.Globalization.CultureInfo.InvariantCulture, out var parsedMinSize) && float.IsFinite(parsedMinSize) ? Math.Max(0, parsedMinSize) : 1;
            if (!renderedUi && text.Length > 0)
            {
                var font = hasPreviewFont ? previewFont : ImGui.GetFont();
                var pixels = autoSize ? maxSize * factor : Math.Max(8, fontSize * factor);
                var point = top;
                if (autoSize)
                {
                    var fitted = TextAutoSize.Fit(new(bottom.X - top.X, bottom.Y - top.Y), minSize * factor, maxSize * factor, size =>
                    {
                        ImGui.PushFont(font, Math.Max(1, size));
                        var measured = ImGui.CalcTextSize(U8.Get(text));
                        ImGui.PopFont();
                        return new(measured.X, measured.Y);
                    });
                    pixels = fitted;
                }
                if (TopLeft && id != "language" && !id.StartsWith("text-", StringComparison.Ordinal))
                {
                    ImGui.PushFont(font, pixels);
                    var width = ImGui.CalcTextSize(U8.Get(text)).X;
                    ImGui.PopFont();
                    point.X += (bottom.X - top.X - width) * .5f;
                }
                draw.AddText(font, pixels, point, new ImColor8(235, 240, 255), U8.Get(text)[..^1]);
            }
            float3x2 screenMatrix = UiDrawTransform.ScreenMatrix(Visual(node), start + new float2(0, logicalSize.Y * factor), factor, true);
            UiDrawTransform.Apply(draw, firstVertex, screenMatrix);
        }
        if (profileUiSelection)
            uiCanvasNodeProfileTicks = Stopwatch.GetTimestamp() - nodeDrawProfileStart;
        var coords = new[] { new float2(0, 0), new(.5f, 0), new(1, 0), new(1, .5f), new(1, 1), new(.5f, 1), new(0, 1), new(0, .5f) };
        bool Near(float2 point) => (point - mouse).LengthSquared() <= 64;
        bool Hit(AssetNode node)
        {
            if (preview?.IsUiPreviewPointVisible(node, mouse) == false)
                return false;
            var rect = LayoutBounds(node);
            if (!float3x2.Invert(Visual(node), out float3x2 inverse))
                return false;
            float2 point = float2.Transform(new float2((mouse.X - start.X) / factor, logicalSize.Y - (mouse.Y - start.Y) / factor), inverse);
            return point.X >= rect.Min.X && point.Y >= rect.Min.Y && point.X <= rect.Max.X && point.Y <= rect.Max.Y;
        }
        int PickHandle(AssetNode current)
        {
            if (RectDataFor(current) is not { } data)
                return -1;
            var value = RectTransform.From(data, TopLeft);
            var bounds = LayoutBounds(current);
            var parentBounds = PreviewParentRect(current);
            var childWidthControlled = UiLayoutSystem.ControlsChildAxis(current, true);
            var childHeightControlled = UiLayoutSystem.ControlsChildAxis(current, false);
            for (var i = 0; i < coords.Length; i++)
            {
                float2 uv = coords[i];
                if (childWidthControlled && uv.X != .5f || childHeightControlled && uv.Y != .5f)
                    continue;
                if (Near(ObjectScreen(current, bounds.Min + bounds.Size * uv)))
                    return 100 + i;
            }
            if (io.KeyAlt && Near(ObjectScreen(current, bounds.Min + bounds.Size * value.Pivot)))
                return 200;
            for (var i = 0; i < 4; i++)
            {
                float2 anchor = new float2((i & 1) != 0 ? value.AnchorMax.X : value.AnchorMin.X, (i & 2) != 0 ? value.AnchorMax.Y : value.AnchorMin.Y);
                if ((AnchorScreen(current, parentBounds.Min + parentBounds.Size * anchor) + new float2((i & 1) != 0 ? 5 : -5, (i & 2) != 0 ? -5 : 5) - mouse).LengthSquared() <= 25)
                    return i;
            }
            return -1;
        }
        ImGuiMouseCursor HandleCursor(AssetNode node, int handle)
        {
            if (handle is < 100 or >= 108)
                return ImGuiMouseCursor.ResizeAll;
            float2 direction = float2.TransformNormal(coords[handle - 100] - new float2(.5f), Visual(node));
            direction.Y = -direction.Y;
            var angle = (int)MathF.Round(MathF.Atan2(direction.Y, direction.X) / (MathF.PI / 4));
            return ((angle % 4 + 4) % 4) switch
            {
                0 => ImGuiMouseCursor.ResizeEW,
                1 => ImGuiMouseCursor.ResizeNWSE,
                2 => ImGuiMouseCursor.ResizeNS,
                _ => ImGuiMouseCursor.ResizeNESW
            };
        }
        var hovered = ImGui.IsWindowHovered(ImGuiHoveredFlags.None) && Contains(origin, origin + size, mouse);
        if (draggingRect != null && io.MouseDown[0] && Selected is { } draggedRect)
            ImGui.SetMouseCursor(HandleCursor(draggedRect, canvasHandle));
        else if (hovered && !canvasPanning && !io.WantTextInput && preview?.IsUiScrollHovered(mouse, true) != true)
        {
            if (selectedRectGroup.Length > 1 && ScreenBounds(selectedRectGroup) is var group && Contains(group.Min, group.Max, mouse))
                ImGui.SetMouseCursor(ImGuiMouseCursor.ResizeAll);
            else if (selectedRectGroup.Length <= 1 && Selected is { } current && Active(current) && RectDataFor(current) != null && PickHandle(current) is var handle && handle >= 0)
                ImGui.SetMouseCursor(HandleCursor(current, handle));
            else if (nodes.Reverse().Any(n => Active(n) && Hit(n)))
                ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
        }
        if (hovered && !io.WantTextInput && preview?.IsUiScrollHovered(mouse, true) != true && ImGui.IsMouseClicked(ImGuiMouseButton.Left))
        {
            canvasHandle = -1;
            draggingRect = null;
            rectGroupDrag = [];
            if (selectedRectGroup.Length > 1)
            {
                var groupBounds = ScreenBounds(selectedRectGroup);
                if (mouse.X >= groupBounds.Min.X && mouse.Y >= groupBounds.Min.Y && mouse.X <= groupBounds.Max.X && mouse.Y <= groupBounds.Max.Y)
                {
                    rectGroupDrag = selectedRectRoots.Select(node => new RectGroupDrag(node, new AssetNode(RectDataFor(node)!), ParentVisual(node))).ToArray();
                    if (rectGroupDrag.Length > 0)
                    {
                        draggingRect = selected;
                        rectDragMouse = mouse;
                    }
                }
            }
            else if (Selected is { } current && Active(current) && RectDataFor(current) is { } currentData)
            {
                canvasHandle = PickHandle(current);
                if (canvasHandle >= 0)
                    draggingRect = (string?)current.Property("id");
                else if (IsEmptyRect(current) && Hit(current))
                    draggingRect = (string?)current.Property("id");
            }
            if (draggingRect == null)
            {
                var hit = nodes.Reverse().FirstOrDefault(n => Active(n) && Hit(n));
                if (hit != null)
                {
                    Select(hit);
                    draggingRect = (string?)hit.Property("id");
                }
                else
                    Select(null);
            }
            if (draggingRect != null && Selected is { } target)
            {
                rectDragStart = new AssetNode(RectDataFor(target)!);
                rectDragMouse = mouse;
                rectDragBounds = LayoutBounds(target);
                rectDragVisual = Visual(target);
                rectDragParentVisual = ParentVisual(target);
            }
        }
        float? snapX = null, snapY = null;
        if (rectGroupDrag.Length > 0 && draggingRect == selected && io.MouseDown[0] && ImGui.IsMouseDragging(ImGuiMouseButton.Left))
        {
            var pixelDelta = mouse - rectDragMouse;
            foreach (var item in rectGroupDrag)
            {
                var value = RectTransform.From(item.Start, TopLeft);
                value.Position += ScreenDelta(pixelDelta, item.ParentVisual);
                Change(() => WriteRectCached(item.Node, value));
            }
        }
        else if (io.MouseDown[0] && draggingRect == selected && rectDragStart != null && Selected is { } dragged && ImGui.IsMouseDragging(ImGuiMouseButton.Left))
        {
            var value = RectTransform.From(rectDragStart, TopLeft);
            var bounds = rectDragBounds;
            var parentBounds = PreviewParentRect(dragged);
            var xs = new List<float>();
            var ys = new List<float>();
            foreach (var fraction in new[] { 0f, .25f, .5f, .75f, 1f })
            {
                xs.Add(start.X + canvasSize.X * fraction);
                ys.Add(start.Y + canvasSize.Y * fraction);
            }
            foreach (var fraction in new[] { 0f, .5f, 1f })
            {
                var point = AnchorScreen(dragged, parentBounds.Min + parentBounds.Size * fraction);
                xs.Add(point.X);
                ys.Add(point.Y);
            }
            foreach (float2 anchor in new[] { value.AnchorMin, value.AnchorMax })
            {
                var point = AnchorScreen(dragged, parentBounds.Min + parentBounds.Size * anchor);
                xs.Add(point.X);
                ys.Add(point.Y);
            }
            foreach (var other in nodes.Where(n => n != dragged && !selectedRectGroup.Contains(n) && CanvasFor(n) == CanvasFor(dragged) && !n.Ancestors().Contains(dragged) && !dragged.Ancestors().Contains(n) && Active(n)))
            {
                var rect = LayoutBounds(other);
                var points = new[] { rect.Min, new float2(rect.Max.X, rect.Min.Y), rect.Max, new float2(rect.Min.X, rect.Max.Y) }.Select(p => ObjectScreen(other, p)).ToArray();
                var min = new float2(points.Min(p => p.X), points.Min(p => p.Y));
                var max = new float2(points.Max(p => p.X), points.Max(p => p.Y));
                xs.AddRange([min.X, (min.X + max.X) * .5f, max.X]);
                ys.AddRange([min.Y, (min.Y + max.Y) * .5f, max.Y]);
            }
            var pixelDelta = mouse - rectDragMouse;
            float2 Correction(IEnumerable<float> movingX, IEnumerable<float> movingY)
            {
                if (io.KeyCtrl)
                    return new float2(0);
                var x = RectAlignment.Find(movingX, xs, 6);
                var y = RectAlignment.Find(movingY, ys, 6);
                snapX = x.Guide;
                snapY = y.Guide;
                return new(x.Delta, y.Delta);
            }
            if (canvasHandle < 0)
            {
                var points = new[] { bounds.Min, new float2(bounds.Max.X, bounds.Min.Y), bounds.Max, new float2(bounds.Min.X, bounds.Max.Y) }
                    .Select(p => Screen(float2.Transform(p, rectDragVisual)) + pixelDelta).ToArray();
                var min = new float2(points.Min(p => p.X), points.Min(p => p.Y));
                var max = new float2(points.Max(p => p.X), points.Max(p => p.Y));
                pixelDelta += Correction([min.X, (min.X + max.X) * .5f, max.X], [min.Y, (min.Y + max.Y) * .5f, max.Y]);
                value.Position += ScreenDelta(pixelDelta, rectDragParentVisual);
            }
            else if (canvasHandle >= 100 && canvasHandle < 108)
            {
                float2 uv = coords[canvasHandle - 100];
                float2 delta = ScreenDelta(pixelDelta, rectDragVisual);
                if (uv.X == .5f)
                    delta.X = 0;
                if (uv.Y == .5f)
                    delta.Y = 0;
                float2 displacement = float2.TransformNormal(delta, rectDragVisual);
                var point = Screen(float2.Transform(bounds.Min + bounds.Size * uv, rectDragVisual)) + new float2(displacement.X, -displacement.Y) * factor;
                if (uv.X == .5f || uv.Y == .5f)
                {
                    float2 axis = uv.X == .5f ? float2.UnitY : float2.UnitX;
                    var direction = float2.TransformNormal(axis, rectDragVisual) * factor;
                    direction.Y = -direction.Y;
                    if (!io.KeyCtrl)
                    {
                        var snap = RectAlignment.Along(new(point.X, point.Y), direction, xs, ys, 6);
                        delta += axis * snap.Delta;
                        snapX = snap.X;
                        snapY = snap.Y;
                    }
                }
                else
                    delta += ScreenDelta(Correction([point.X], [point.Y]), rectDragVisual);
                float2 min = value.OffsetMin;
                float2 max = value.OffsetMax;
                if (uv.X == 0)
                    min.X += Math.Min(delta.X, bounds.Size.X - 1);
                if (uv.X == 1)
                    max.X += Math.Max(delta.X, 1 - bounds.Size.X);
                if (uv.Y == 0)
                    min.Y += Math.Min(delta.Y, bounds.Size.Y - 1);
                if (uv.Y == 1)
                    max.Y += Math.Max(delta.Y, 1 - bounds.Size.Y);
                value.OffsetMin = min;
                value.OffsetMax = max;
                // Rotation/scaling pivot changes during a resize must not move the opposite edge.
                float2 fixedUv = float2.One - uv;
                float2 fixedBefore = float2.Transform(bounds.Min + bounds.Size * fixedUv, rectDragVisual);
                var after = value.Resolve(parentBounds);
                float2 fixedAfter = float2.Transform(after.Min + after.Size * fixedUv, value.VisualMatrix(after) * rectDragParentVisual);
                if (float3x2.Invert(rectDragParentVisual, out float3x2 inverseParent))
                    value.Position += float2.TransformNormal(fixedBefore - fixedAfter, inverseParent);
            }
            else if (canvasHandle == 200)
            {
                float2 delta = ScreenDelta(pixelDelta, rectDragVisual);
                value.SetPivot(value.Pivot + new float2(delta.X / Math.Max(1, bounds.Size.X), delta.Y / Math.Max(1, bounds.Size.Y)), parentBounds, !rawEdit);
            }
            else
            {
                float2 delta = ScreenDelta(pixelDelta, rectDragParentVisual);
                float2 change = new float2(delta.X / Math.Max(1, parentBounds.Size.X), delta.Y / Math.Max(1, parentBounds.Size.Y));
                float2 min = value.AnchorMin;
                float2 max = value.AnchorMax;
                if ((canvasHandle & 1) != 0)
                    max.X = Math.Clamp(max.X + change.X, min.X, 1);
                else
                    min.X = Math.Clamp(min.X + change.X, 0, max.X);
                if ((canvasHandle & 2) != 0)
                    max.Y = Math.Clamp(max.Y + change.Y, min.Y, 1);
                else
                    min.Y = Math.Clamp(min.Y + change.Y, 0, max.Y);
                value.SetAnchors(min, max, parentBounds, !rawEdit);
            }
            Change(() => WriteRectCached(dragged, value));
            foreach (var fraction in new[] { .25f, .5f, .75f })
            {
                draw.AddLine(new(start.X + canvasSize.X * fraction, start.Y), new(start.X + canvasSize.X * fraction, start.Y + canvasSize.Y), new ImColor8(110, 160, 210, 70));
                draw.AddLine(new(start.X, start.Y + canvasSize.Y * fraction), new(start.X + canvasSize.X, start.Y + canvasSize.Y * fraction), new ImColor8(110, 160, 210, 70));
            }
            if (snapX is { } gx)
                draw.AddLine(new(gx, origin.Y), new(gx, origin.Y + size.Y), new ImColor8(255, 105, 220), 1.5f);
            if (snapY is { } gy)
                draw.AddLine(new(origin.X, gy), new(origin.X + size.X, gy), new ImColor8(255, 105, 220), 1.5f);
        }
        if (selectedRectGroup.Length > 1)
        {
            var bounds = ScreenBounds(selectedRectGroup);
            draw.AddRect(bounds.Min, bounds.Max, new ImColor8(255, 200, 75), 0, ImDrawFlags.None, 2);
            FinishCanvasProfile();
            return;
        }
        if (Selected is not { } selectedNode || !Active(selectedNode) || RectDataFor(selectedNode) is not { } selectedData)
        {
            FinishCanvasProfile();
            return;
        }
        var r = RectTransform.From(selectedData, TopLeft);
        var parent = PreviewParentRect(selectedNode);
        var resolved = LayoutBounds(selectedNode);
        var yellow = new ImColor8(255, 200, 75);
        var blue = new ImColor8(90, 200, 255);
        if (renderedUi)
        {
            var points = new[] { resolved.Min, new float2(resolved.Max.X, resolved.Min.Y), resolved.Max, new float2(resolved.Min.X, resolved.Max.Y) };
            for (var i = 0; i < 4; i++)
                draw.AddLine(ObjectScreen(selectedNode, points[i]), ObjectScreen(selectedNode, points[(i + 1) % 4]), yellow);
        }
        var parentTop = AnchorScreen(selectedNode, new(parent.Min.X, parent.Max.Y));
        var parentBottom = AnchorScreen(selectedNode, new(parent.Max.X, parent.Min.Y));
        if (!renderedUi)
            draw.AddRect(parentTop, parentBottom, new ImColor8(100, 140, 190, 130));
        var anchorGuide = new ImColor8(90, 200, 255, 100);
        foreach (var x in r.AnchorMin.X == r.AnchorMax.X ? new[] { r.AnchorMin.X } : new[] { r.AnchorMin.X, r.AnchorMax.X })
        {
            draw.AddLine(AnchorScreen(selectedNode, new(parent.Min.X + parent.Size.X * x, parent.Min.Y)), AnchorScreen(selectedNode, new(parent.Min.X + parent.Size.X * x, parent.Max.Y)), anchorGuide);
        }
        foreach (var y in r.AnchorMin.Y == r.AnchorMax.Y ? new[] { r.AnchorMin.Y } : new[] { r.AnchorMin.Y, r.AnchorMax.Y })
        {
            draw.AddLine(AnchorScreen(selectedNode, new(parent.Min.X, parent.Min.Y + parent.Size.Y * y)), AnchorScreen(selectedNode, new(parent.Max.X, parent.Min.Y + parent.Size.Y * y)), anchorGuide);
        }
        for (var corner = 0; corner < 4; corner++)
        {
            var xMax = (corner & 1) != 0;
            var yMax = (corner & 2) != 0;
            float2 anchor = new float2(xMax ? r.AnchorMax.X : r.AnchorMin.X, yMax ? r.AnchorMax.Y : r.AnchorMin.Y);
            var point = AnchorScreen(selectedNode, parent.Min + parent.Size * anchor);
            var grip = point + new float2(xMax ? 5 : -5, yMax ? -5 : 5);
            draw.AddLine(point, grip, blue, 2);
            draw.AddCircleFilled(grip, 4, blue);
        }
        var selectedWidthControlled = UiLayoutSystem.ControlsChildAxis(selectedNode, true);
        var selectedHeightControlled = UiLayoutSystem.ControlsChildAxis(selectedNode, false);
        for (var handle = 0; handle < 8; handle++)
        {
            float2 uv = coords[handle];
            var point = ObjectScreen(selectedNode, resolved.Min + resolved.Size * uv);
            if (selectedWidthControlled && uv.X != .5f || selectedHeightControlled && uv.Y != .5f)
                continue;
            draw.AddRectFilled(point - new float2(3), point + new float2(3), yellow);
        }
        var pivot = ObjectScreen(selectedNode, resolved.Min + resolved.Size * r.Pivot);
        draw.AddCircle(pivot, 5, yellow);
        if (hovered && !io.MouseDown[0] && Near(pivot))
            ImGui.SetTooltip("Drag to move. Alt+drag edits the pivot. Hold Ctrl to disable alignment snapping."u8);
        FinishCanvasProfile();
    }
}
