using Brutal.ImGuiApi;
using Brutal.Numerics;
using BrutalForge.Runtime.Rendering;
using BrutalForge.Runtime.Text;
using BrutalForge.Editor.Contracts;

namespace BrutalForge.Editor;

/// <summary>
/// Shot sizes for the scene's Camera. The edit-mode Game view previews a chosen shot size (letterboxed to its aspect) from
/// the dropdown at its top-left, and renders it to PNG from the "..." menu. At start-up,
/// <c>--render-camera [file.png] --render-size 3840x1240,1438x410</c> renders each size once the scene has loaded and closes
/// the editor; <c>--render-view "eye;target;lens"</c> renders from that view instead of the scene's Camera (see
/// <see cref="TryParseRenderView"/>).
/// </summary>
public sealed partial class EditorApp
{
    private int2 cameraRenderCustomSize = new(3840, 2160);
    private string? startupCameraRenderPath;
    private int2[] startupCameraRenderSizes = [];
    private ViewCamera? startupCameraRenderView;
    private int startupCameraRenderFrames;

    /// <summary>The last camera render written, for tools and tests.</summary>
    public string? LastCameraRender { get; private set; }

    /// <summary>
    /// Renders the scene's Camera to <paramref name="path"/> (or <c>Screenshots/</c> in the project when null) at each of
    /// <paramref name="sizes"/> once the scene has loaded, then closes the editor. With several sizes, each file name gets
    /// its size added (<c>shot-3840x1240.png</c>).
    /// </summary>
    public void RenderCameraOnStart(string? path, params int2[] sizes)
    {
        startupCameraRenderPath = path ?? "";
        startupCameraRenderSizes = sizes;
    }

    /// <summary>
    /// Makes the start-up render (<see cref="RenderCameraOnStart"/>) look from <paramref name="view"/> instead of the scene's
    /// Camera, so any scene can be rendered from any spot without adding a Camera to it.
    /// </summary>
    public void RenderCameraViewOnStart(ViewCamera view) => startupCameraRenderView = view;

    /// <summary>
    /// Parses a render view: <c>eyeX,eyeY,eyeZ;targetX,targetY,targetZ;lens</c> in world space, where the lens is a vertical
    /// field of view in degrees (<c>40</c>) or an orthographic half height (<c>ortho12</c>). The lens defaults to 70 degrees.
    /// </summary>
    public static bool TryParseRenderView(string? text, out ViewCamera view)
    {
        view = null!;
        var parts = (text ?? "").Split(';', StringSplitOptions.TrimEntries);
        if (parts.Length is < 2 or > 3 || !TryParseVector(parts[0], out var eye) || !TryParseVector(parts[1], out var target))
            return false;
        var forward = target - eye;
        if (forward.Length() < 1e-4f)
            return false;
        forward = float3.Normalize(forward);
        var right = float3.Cross(forward, float3.UnitY);
        var up = right.Length() < 1e-4f ? float3.UnitZ : float3.Normalize(float3.Cross(float3.Normalize(right), forward));
        var lens = parts.Length > 2 ? parts[2] : "70";
        var orthographic = lens.StartsWith("ortho", StringComparison.OrdinalIgnoreCase);
        if (!float.TryParse(orthographic ? lens[5..] : lens, System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out var value) || value <= 0 || !orthographic && value >= 179)
            return false;
        view = new ViewCamera(eye, forward, up, orthographic ? 70 : value) { Orthographic = orthographic, OrthographicHeight = orthographic ? value * 2 : 10 };
        return true;

        static bool TryParseVector(string text, out float3 vector)
        {
            vector = default;
            var values = text.Split(',', StringSplitOptions.TrimEntries);
            var parsed = new float[3];
            if (values.Length != 3)
                return false;
            for (var i = 0; i < 3; i++)
                if (!float.TryParse(values[i], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out parsed[i]))
                    return false;
            vector = new(parsed[0], parsed[1], parsed[2]);
            return true;
        }
    }

    /// <summary>The shot size the edit-mode Game view previews, or null for Free Aspect.</summary>
    private int2? GamePreviewSize => CameraCapture.TryParseSize(userPreferences.GamePreviewSize, out var size) ? size : null;

    /// <summary>The dropdown over the Game view's top-left corner choosing the previewed shot size.</summary>
    private void DrawGamePreviewSizeCombo()
    {
        var current = GamePreviewSize;
        var label = current is { } size ? $"{size.X} x {size.Y}" : "Free Aspect";
        ImGui.SetNextItemWidth(Math.Max(120, ImGui.CalcTextSize(U8.Get(label)).X + ImGui.GetFrameHeight() + 16));
        if (!ImGui.BeginCombo("##game-preview-size"u8, U8.Get(label)))
            return;
        if (ImGui.Selectable("Free Aspect"u8, current == null))
            userPreferences.GamePreviewSize = "";
        foreach (var (name, presetSize) in CameraCapture.Presets)
            if (ImGui.Selectable(U8.Get(name), current == presetSize))
                userPreferences.GamePreviewSize = $"{presetSize.X}x{presetSize.Y}";
        ImGui.EndCombo();
    }

    /// <summary>Fits the previewed shot's aspect inside the Game view area, darkening the bars around it.</summary>
    private (float2 Origin, float2 Size) LetterboxGamePreview(float2 origin, float2 size)
    {
        if (GamePreviewSize is not { } shot)
            return (origin, size);
        var aspect = (float)shot.X / shot.Y;
        var fitted = size.X / size.Y > aspect ? new float2(size.Y * aspect, size.Y) : new float2(size.X, size.X / aspect);
        fitted = new(Math.Max(1, MathF.Floor(fitted.X)), Math.Max(1, MathF.Floor(fitted.Y)));
        var inner = origin + (size - fitted) * .5f;
        var draw = ImGui.GetWindowDrawList();
        draw.AddRectFilled(origin, origin + size, new ImColor8(12, 13, 16));
        draw.AddRect(inner - new float2(1), inner + fitted + new float2(1), new ImColor8(70, 76, 88));
        return (inner, fitted);
    }

    /// <summary>Game view menu entries: the previewed shot, presets, the Game view's own size and a custom size.</summary>
    private void DrawCameraRenderMenu(int2 gameViewSize, int2 framebuffer)
    {
        if (!ImGui.BeginMenu("Render Camera to PNG"u8))
            return;
        var hasCamera = SceneCamera() != null && viewport != null;
        if (!hasCamera)
            ImGui.TextDisabled("The scene needs an enabled Camera."u8);
        ImGui.BeginDisabled(!hasCamera);
        if (GamePreviewSize is { } shot && ImGui.MenuItem(U8.Get($"Previewed shot ({shot.X} x {shot.Y})")))
            RenderCameraFromMenu(shot, framebuffer);
        if (ImGui.MenuItem(U8.Get($"Game view size ({gameViewSize.X} x {gameViewSize.Y})")))
            RenderCameraFromMenu(gameViewSize, framebuffer);
        foreach (var (name, size) in CameraCapture.Presets)
            if (ImGui.MenuItem(U8.Get(name)))
                RenderCameraFromMenu(size, framebuffer);
        ImGui.Separator();
        ImGui.SetNextItemWidth(160);
        ImGui.InputInt2("##camera-render-size"u8, ref cameraRenderCustomSize);
        cameraRenderCustomSize = new(Math.Clamp(cameraRenderCustomSize.X, 1, CameraCapture.MaxRenderSide), Math.Clamp(cameraRenderCustomSize.Y, 1, CameraCapture.MaxRenderSide));
        ImGui.SameLine();
        if (ImGui.Button("Render"u8))
        {
            RenderCameraFromMenu(cameraRenderCustomSize, framebuffer);
            ImGui.CloseCurrentPopup();
        }
        ImGui.EndDisabled();
        if (LastCameraRender != null && File.Exists(LastCameraRender))
        {
            ImGui.Separator();
            if (ImGui.MenuItem("Show last render in folder"u8))
                Try(() => RevealContentInExplorer(LastCameraRender));
        }
        ImGui.EndMenu();
    }

    private void RenderCameraFromMenu(int2 size, int2 framebuffer) => Try(() =>
    {
        var path = RenderCameraToPng(null, size, framebuffer);
        status = $"Saved camera render: {path}";
        AddConsoleMessage($"Saved {size.X} x {size.Y} camera render to {path}", ConsoleSeverity.Info);
    });

    /// <summary>
    /// Draws <paramref name="view"/>, or the scene's first enabled Camera, as the game shows it and saves it; returns the file
    /// written.
    /// </summary>
    private string RenderCameraToPng(string? path, int2 size, int2 framebuffer, ViewCamera? view = null)
    {
        if ((view ?? SceneCamera()) is not { } camera)
            throw new InvalidOperationException("The scene has no enabled Camera to render from.");
        if (viewport == null)
            throw new InvalidOperationException("The scene view is not ready.");
        var supersample = CameraCapture.Supersample(size);
        var width = size.X * supersample;
        var height = size.Y * supersample;
        var texture = viewport.RenderGame(camera, width, height, framebuffer);
        var pixels = CameraCapture.ReadTexture(texture, width, height, supersample);
        path = string.IsNullOrWhiteSpace(path) ? CameraCapture.DefaultPath(project.Root, document.Scene.Name, size) : Path.GetFullPath(path);
        CameraCapture.SavePng(path, pixels, size.X, size.Y);
        LastCameraRender = path;
        return path;
    }

    /// <summary>
    /// Runs the start-up render once the scene and its assets have settled; returns true when the editor should close.
    /// Waits a fixed number of frames after loading finishes, so textures and background bakes have started streaming in.
    /// </summary>
    private bool UpdateStartupCameraRender(int2 framebuffer)
    {
        if (startupCameraRenderPath == null)
            return false;
        if (documentLoad != null || viewport == null)
        {
            startupCameraRenderFrames = 0;
            return false;
        }
        if (++startupCameraRenderFrames < 90)
            return false;
        try
        {
            foreach (var size in startupCameraRenderSizes)
            {
                var path = startupCameraRenderPath;
                if (path.Length > 0 && startupCameraRenderSizes.Length > 1)
                    path = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(path))!,
                        $"{Path.GetFileNameWithoutExtension(path)}-{size.X}x{size.Y}{Path.GetExtension(path)}");
                Console.WriteLine($"Saved camera render: {RenderCameraToPng(path, size, framebuffer, startupCameraRenderView)}");
            }
        }
        catch (Exception error)
        {
            Console.Error.WriteLine($"Camera render failed: {error.Message}");
            Environment.ExitCode = 1;
        }
        startupCameraRenderPath = null;
        return true;
    }
}
