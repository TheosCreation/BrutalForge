using Brutal.GlfwApi;
using Brutal.ImGuiApi;
using Brutal.Numerics;
using BrutalForge.Runtime.Text;
using BrutalForge.Runtime.Projects;
using BrutalForge.Runtime.Rendering;
using static BrutalForge.Graphics.Gpu;
using BrutalForge.Graphics;
namespace BrutalForge.Runtime.Player;

/// <summary>Startup Configuration.</summary>
/// <remarks>Full reference: <seealso href="https://deviousdevs.co.nz/brutalforge/reference/BrutalForge.Runtime.Player.StartupConfiguration.html">Open in Script Reference</seealso>.</remarks>
public sealed record StartupConfiguration(PlayerSettings Settings, string Root)
{
    public static StartupConfiguration ForProject(GameProject project) => new(PlayerSettings.Load(project), project.Root);
    public static StartupConfiguration Find(string fallbackProject)
    {
        foreach (var start in new[] { EnginePaths.ContentRoot, AppContext.BaseDirectory, Environment.CurrentDirectory })
            for (var directory = new DirectoryInfo(start); directory != null; directory = directory.Parent)
            {
                var json = Path.Combine(directory.FullName, "game.project.json");
                if (File.Exists(json))
                    return ForProject(new(json));
                var xml = Path.Combine(directory.FullName, "game.project.json");
                if (File.Exists(xml))
                    return ForProject(new(xml));
            }
        var fallback = Documents.AssetDocument.ResolvePath(fallbackProject);
        if (File.Exists(fallback))
            return ForProject(new(fallback));
        return new(new PlayerSettings { ProductName = "BRUTAL application" }, AppContext.BaseDirectory);
    }
}

/// <summary>Startup Splash.</summary>
/// <remarks>Full reference: <seealso href="https://deviousdevs.co.nz/brutalforge/reference/BrutalForge.Runtime.Player.StartupSplash.html">Open in Script Reference</seealso>.</remarks>
public static class StartupSplash
{
    public static event Action<SplashSlide>? FrameRendered;
    /// <summary>
    /// Shows the startup sequence and keeps the final slide visible until initialization finishes. A tap, click, Space,
    /// Enter or Escape skips the current slide; the BRUTAL slide only once it has shown for
    /// <see cref="PlayerSettings.MinimumBrutalSeconds"/>.
    /// </summary>
    /// <param name="initializationWork">Optional startup work whose completion gates leaving the final slide.</param>
    public static bool Play(GlfwWindow window, StartupConfiguration configuration, PlayerConnection? connection = null, Task? initializationWork = null)
    {
        var slides = SplashSequence.Build(configuration.Settings, configuration.Root, connection?.Attached == true);
        if (slides.Length == 0)
            return !window.ShouldClose && connection?.StopRequested != true;
        using var ui = new UiContext(window);
        using var renderer = new SplashRenderer();
        for (var slideIndex = 0; slideIndex < slides.Length; slideIndex++)
        {
            var slide = slides[slideIndex];
            var shown = false;
            var skipped = false;
            var timer = new System.Diagnostics.Stopwatch();
            while (!window.ShouldClose && connection?.StopRequested != true
                && (!shown || !skipped && timer.Elapsed.TotalSeconds < slide.Seconds || slideIndex == slides.Length - 1 && initializationWork is { IsCompleted: false }))
            {
                if (connection == null)
                    Glfw.PollEvents();
                else
                    connection.PollEvents(window);
                var size = window.FramebufferSize;
                if (size.X <= 0 || size.Y <= 0)
                {
                    timer.Stop();
                    Thread.Sleep(15);
                    continue;
                }
                var visible = window.GetAttribute(GlfwWindowAttribute.Visible) != 0 && window.GetAttribute(GlfwWindowAttribute.Iconified) == 0;
                if (shown)
                {
                    if (visible)
                        timer.Start();
                    else
                        timer.Stop();
                }
                ui.Begin();
                if (shown && !skipped && (!slide.Brutal || timer.Elapsed.TotalSeconds >= PlayerSettings.MinimumBrutalSeconds)
                    && (ImGui.IsMouseClicked(ImGuiMouseButton.Left) || ImGui.IsKeyPressed(ImGuiKey.Space, false)
                        || ImGui.IsKeyPressed(ImGuiKey.Enter, false) || ImGui.IsKeyPressed(ImGuiKey.Escape, false)))
                    skipped = true;
                Viewport(0, 0, size.X, size.Y);
                ClearColor(new float4(slide.Background.X, slide.Background.Y, slide.Background.Z, 1));
                Clear(BrutalForge.Graphics.ClearMask.Color);
                var viewport = ImGui.GetMainViewport();
                ImGui.SetNextWindowPos(viewport.Pos);
                ImGui.SetNextWindowSize(viewport.Size);
                ImGui.Begin("Startup"u8, ImGuiWindowFlags.NoDecoration | ImGuiWindowFlags.NoMove | ImGuiWindowFlags.NoSavedSettings | ImGuiWindowFlags.NoInputs | ImGuiWindowFlags.NoBackground);
                try
                {
                    renderer.Draw(slide, viewport.Pos, viewport.Size);
                    var status = initializationWork switch
                    {
                        { IsFaulted: true } => "Asset indexing failed.",
                        { IsCanceled: true } => "Asset indexing was cancelled.",
                        { IsCompleted: false } => "Indexing project assets...",
                        _ => null
                    };
                    if (status != null)
                    {
                        ImGui.SetCursorPosX(24);
                        ImGui.SetCursorPosY(Math.Max(24, viewport.Size.Y - ImGui.GetTextLineHeightWithSpacing() - 24));
                        ImGui.Text(U8.Get(status));
                    }
                }
                catch (Exception error) when (!slide.Brutal && error is IOException or InvalidDataException or NotSupportedException)
                {
                    Console.Error.WriteLine("Startup splash '" + slide.Name + "': " + error.Message);
                    ImGui.End();
                    ImGui.EndFrame();
                    break;
                }
                ImGui.End();
                ui.Render();
                if (!shown)
                    FrameRendered?.Invoke(slide);
                if (BrutalForge.Graphics.GraphicsDevice.For(window) is { } graphics)
                    graphics.EndFrame();
                else
                    window.SwapBuffers();
                connection?.FramePresented();
                if (!shown)
                {
                    shown = true;
                    if (visible)
                        timer.Start();
                }
            }
            if (window.ShouldClose || connection?.StopRequested == true)
                return false;
        }
        return true;
    }
}
