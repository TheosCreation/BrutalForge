using System.Diagnostics;
using System.Text;
using Brutal.GlfwApi;
using Brutal.ImGuiApi;
using Brutal.Numerics;
using Brutal.OpenGlApi;
using BrutalForge.Runtime.Rendering;
using BrutalForge.Runtime.Text;
using static Brutal.OpenGlApi.OpenGl;

namespace BrutalForge.Editor;

internal static class ProjectLauncher
{
    internal static string? Show(string cli)
    {
        if (!Glfw.Init())
            throw new InvalidOperationException("GLFW initialization failed.");
        try
        {
            Glfw.WindowHint(GlfwWindowHint.ContextVersionMajor, 4);
            Glfw.WindowHint(GlfwWindowHint.ContextVersionMinor, 1);
            Glfw.WindowHint(GlfwWindowHint.OpenGlProfile, Glfw.Constants.GLFW_OPENGL_CORE_PROFILE);
            using var window = GraphicsWindow.Create(new GlfwWindow.CreateInfo
            {
                Title = "BrutalForge | New Game",
                Size = new int2(700, 360)
            });
            window.MakeContextCurrent();
            Glfw.SwapInterval(1);
            using var ui = new UiContext(window);
            return Run(window, ui, cli);
        }
        finally { Glfw.Terminate(); }
    }

    private static string? Run(GlfwWindow window, UiContext ui, string cli)
    {
        var name = new byte[128];
        var location = new byte[4096];
        SetText(name, "MyGame");
        SetText(location, DefaultGamesFolder());
        var recents = RecentProjects.Read();
        var updates = new ReleaseUpdates();
        string? project = null;
        string? error = null;
        Task<string>? creation = null;
        Task<string?>? picker = null;
        var pickingProject = false;
        while (project == null && (!window.ShouldClose || creation != null || picker != null))
        {
            if (window.ShouldClose && (creation != null || picker != null))
                window.ShouldClose = false;
            if (picker?.IsCompleted == true)
            {
                try
                {
                    if (picker.GetAwaiter().GetResult() is { } selected)
                    {
                        if (pickingProject)
                            OpenProject(selected);
                        else
                            SetText(location, selected);
                    }
                }
                catch (Exception failure) { error = failure.Message; }
                picker = null;
            }
            if (creation?.IsCompleted == true)
            {
                try { project = creation.GetAwaiter().GetResult(); }
                catch (Exception failure) { error = failure.Message; }
                creation = null;
                if (project != null)
                    break;
            }

            Glfw.PollEvents();
            ui.Begin();
            ImGui.SetNextWindowPos(float2.Zero);
            ImGui.SetNextWindowSize(ImGui.GetIO().DisplaySize);
            ImGui.Begin("New Game"u8, ImGuiWindowFlags.NoDecoration | ImGuiWindowFlags.NoSavedSettings
                | ImGuiWindowFlags.NoMove | ImGuiWindowFlags.NoResize);
            ImGui.Text("Create a game"u8);
            ImGui.TextWrapped("Start with an editable scene and a C# solution containing Game, Player, and Editor projects."u8);
            ImGui.Spacing();
            ImGui.BeginDisabled(creation != null || picker != null);
            ImGui.Text("Game name"u8);
            ImGui.SetNextItemWidth(-1);
            ImGui.InputText("##game-name"u8, name);
            ImGui.Text("Parent folder"u8);
            ImGui.SetNextItemWidth(-85);
            ImGui.InputText("##game-location"u8, location);
            ImGui.SameLine();
            if (ImGui.Button("Browse..."u8))
                StartPicker(false);
            ImGui.Spacing();
            if (ImGui.Button("Create Game"u8))
                creation = CreateAsync(cli, ReadText(name).Trim(), ReadText(location).Trim());
            ImGui.SameLine();
            if (ImGui.Button("Open Existing..."u8))
                StartPicker(true);
            if (updates.Available)
            {
                ImGui.SameLine();
                if (ImGui.Button("Check for Updates"u8))
                    updates.Open();
            }
            if (recents.Length > 0)
            {
                ImGui.Spacing();
                ImGui.SeparatorText("Recent Projects"u8);
                for (var i = 0; i < recents.Length; i++)
                {
                    var recent = recents[i];
                    ImGui.PushID(i);
                    if (ImGui.Selectable(U8.Get(Path.GetFileName(Path.GetDirectoryName(recent)) ?? recent)))
                        OpenProject(recent);
                    if (ImGui.IsItemHovered())
                        ImGui.SetTooltip(U8.Get(recent));
                    ImGui.PopID();
                }
            }
            ImGui.EndDisabled();
            if (creation != null)
                ImGui.TextWrapped("Creating and building the game. The first build restores NuGet packages."u8);
            else if (error != null)
                ImGui.TextWrapped(U8.Get(error));
            updates.Draw();
            ImGui.End();

            var size = window.FramebufferSize;
            Viewport(0, 0, size.X, size.Y);
            ClearColor(new float4(.08f, .09f, .11f, 1));
            Clear(GlClearBit.Color);
            ui.Render();
            window.SwapBuffers();
        }
        return project;

        void StartPicker(bool openProject)
        {
            error = null;
            pickingProject = openProject;
            picker = PickPath(ReadText(location), openProject);
        }

        void OpenProject(string selected)
        {
            error = null;
            try
            {
                _ = new BrutalForge.Runtime.Projects.GameProject(selected);
                project = selected;
            }
            catch (Exception failure) { error = failure.Message; }
        }
    }

    private static string DefaultGamesFolder()
    {
        var root = AppContext.BaseDirectory;
        if (File.Exists(Path.Combine(root, "Installed.txt"))
            && new DirectoryInfo(root).Parent is { Name: "Versions", Parent: { } installation })
            return Path.Combine(installation.FullName, "Games");
        if (!File.Exists(Path.Combine(root, "Sdk", "Runtime.props")))
            for (var folder = new DirectoryInfo(root); folder != null; folder = folder.Parent)
                if (Directory.Exists(Path.Combine(folder.FullName, "Engine", "BrutalForge.Runtime")))
                {
                    root = folder.FullName;
                    break;
                }
        return Path.Combine(root, "Games");
    }

    private static Task<string?> PickPath(string current, bool openProject)
    {
        var completion = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                var folder = Directory.Exists(current) ? current : Path.GetDirectoryName(current) ?? "";
                string? selected;
                using (var dialogs = new AssetDialogs())
                    selected = openProject
                        ? dialogs.PickCustomAssetFile(folder, "BrutalForge game project", ["json", "xml"])
                        : dialogs.PickFolder(folder);
                completion.SetResult(selected);
            }
            catch (Exception error) { completion.SetException(error); }
        }) { IsBackground = true };
        if (OperatingSystem.IsWindows())
            thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return completion.Task;
    }

    private static async Task<string> CreateAsync(string cli, string name, string location)
    {
        if (!System.Text.RegularExpressions.Regex.IsMatch(name, @"^[A-Za-z_][A-Za-z0-9_]*$"))
            throw new ArgumentException("Use a C# identifier as the game name, such as MyGame.");
        if (string.IsNullOrEmpty(location) || !Path.IsPathFullyQualified(location))
            throw new ArgumentException("Enter an absolute path for the parent folder.");
        var destination = Path.Combine(location, name);
        await RunDotnet("Could not create the game.", cli, "new", name, destination).ConfigureAwait(false);
        await RunDotnet($"Game created at {destination}, but its first build failed.",
            "build", Path.Combine(destination, name + ".slnx"), "-c", "Debug", "--nologo", "-v", "quiet").ConfigureAwait(false);
        return Path.Combine(destination, "game.project.json");
    }

    private static async Task RunDotnet(string failure, params string[] arguments)
    {
        var start = new ProcessStartInfo(DotnetHost.Path)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        foreach (var argument in arguments)
            start.ArgumentList.Add(argument);
        using var process = Process.Start(start) ?? throw new InvalidOperationException("Could not start .NET.");
        var output = process.StandardOutput.ReadToEndAsync();
        var errors = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync().ConfigureAwait(false);
        var diagnostics = (await errors.ConfigureAwait(false) + await output.ConfigureAwait(false)).Trim();
        if (process.ExitCode != 0)
            throw new InvalidOperationException(failure + "\n" + diagnostics[..Math.Min(diagnostics.Length, 1200)]);
    }

    private static string ReadText(byte[] buffer) => Encoding.UTF8.GetString(buffer.AsSpan(0, Array.IndexOf(buffer, (byte)0)));

    private static void SetText(byte[] buffer, string value)
    {
        if (Encoding.UTF8.GetByteCount(value) >= buffer.Length)
            throw new ArgumentException("The folder path is too long.");
        Array.Clear(buffer);
        Encoding.UTF8.GetBytes(value, buffer);
    }
}

