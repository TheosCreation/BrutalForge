using System.Diagnostics;
using System.Text;
using Brutal.GlfwApi;
using Brutal.ImGuiApi;
using Brutal.Numerics;
using BrutalForge.Graphics;
using BrutalForge.Runtime.Rendering;
using BrutalForge.Runtime.Text;
using static BrutalForge.Graphics.Gpu;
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
                Title = "BrutalForge | Projects",
                Size = new int2(920, 560)
            });
            window.MakeContextCurrent();
            Glfw.SwapInterval(1);
            using var ui = new UiContext(window);
            EditorTheme.Apply(light: false);
            var style = ImGui.GetStyle();
            style.WindowPadding = new float2(24, 20);
            style.FramePadding = new float2(12, 8);
            style.ItemSpacing = new float2(10, 10);
            style.FrameRounding = 6;
            var fontPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Fonts), "segoeui.ttf");
            if (File.Exists(fontPath))
                ImGui.GetIO().FontDefault = ImGui.GetIO().Fonts.AddFontFromFileTTF(U8.Get(fontPath), 16);
            return Run(window, ui, cli);
        }
        finally { Glfw.Terminate(); }
    }

    private static string? Run(GlfwWindow window, UiContext ui, string cli)
    {
        var name = new byte[128];
        var location = new byte[4096];
        var search = new byte[256];
        SetText(name, "MyGame");
        SetText(location, DefaultGamesFolder());
        var recents = RecentProjects.Read();
        var updates = new ReleaseUpdates();
        string? project = null;
        string? error = null;
        Task<string>? creation = null;
        Task<string?>? picker = null;
        var pickingProject = false;
        string? createError = null;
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
                catch (Exception failure)
                {
                    if (pickingProject) error = failure.Message;
                    else createError = failure.Message;
                }
                picker = null;
            }
            if (creation?.IsCompleted == true)
            {
                try { project = creation.GetAwaiter().GetResult(); }
                catch (Exception failure) { createError = failure.Message; }
                creation = null;
                if (project != null)
                    break;
            }

            Glfw.PollEvents();
            ui.Begin();
            ImGui.SetNextWindowPos(float2.Zero);
            ImGui.SetNextWindowSize(ImGui.GetIO().DisplaySize);
            ImGui.Begin("Project launcher"u8, ImGuiWindowFlags.NoDecoration | ImGuiWindowFlags.NoSavedSettings
                | ImGuiWindowFlags.NoMove | ImGuiWindowFlags.NoResize);
            if (updates.Available) ImGui.AlignTextToFramePadding();
            ImGui.TextColored(new float4(.96f, .78f, .30f, 1), "BRUTALFORGE"u8);
            if (updates.Available)
            {
                var width = ImGui.CalcTextSize("Check for Updates"u8).X + ImGui.GetStyle().FramePadding.X * 2;
                ImGui.SameLine();
                ImGui.SetCursorPosX(Math.Max(ImGui.GetCursorPosX(), ImGui.GetWindowWidth() - ImGui.GetStyle().WindowPadding.X - width));
                ImGui.BeginDisabled(creation != null || picker != null);
                if (ImGui.Button("Check for Updates"u8))
                    updates.Open();
                ImGui.EndDisabled();
            }
            ImGui.Separator();
            ImGui.Spacing();
            ImGui.PushFont(ImGui.GetFont(), 34);
            ImGui.Text("Projects"u8);
            ImGui.PopFont();
            ImGui.BeginDisabled(creation != null || picker != null);
            var actionsWidth = ImGui.CalcTextSize("Open Existing"u8).X + ImGui.CalcTextSize("New Project"u8).X
                + 4 * ImGui.GetStyle().FramePadding.X + ImGui.GetStyle().ItemSpacing.X * 2;
            var inline = ImGui.GetContentRegionAvail().X >= actionsWidth + 180;
            ImGui.SetNextItemWidth(inline ? -actionsWidth : -1);
            ImGui.InputTextWithHint("##project-search"u8, "Search projects"u8, search);
            if (inline) ImGui.SameLine();
            if (ImGui.Button("Open Existing"u8))
                StartPicker(true);
            ImGui.SameLine();
            EditorTheme.PushPrimaryAction();
            var newProject = ImGui.Button("New Project"u8);
            ImGui.PopStyleColor(4);
            if (newProject)
            {
                createError = null;
                ImGui.OpenPopup("Create Project"u8);
            }
            ImGui.Spacing();
            DrawRecentProjects(recents, ReadText(search).Trim(), OpenProject);
            ImGui.EndDisabled();
            if (error != null)
                ImGui.TextWrapped(U8.Get(error));
            DrawCreateProject();
            updates.Draw();
            ImGui.End();

            var size = window.FramebufferSize;
            Viewport(0, 0, size.X, size.Y);
            ClearColor(new float4(.08f, .09f, .11f, 1));
            Clear(ClearMask.Color);
            ui.Render();
            window.SwapBuffers();
        }
        return project;

        void StartPicker(bool openProject)
        {
            if (openProject) error = null;
            else createError = null;
            pickingProject = openProject;
            picker = PickPath(ReadText(location), openProject);
        }

        void DrawCreateProject()
        {
            var viewport = ImGui.GetMainViewport();
            ImGui.SetNextWindowPos(viewport.Pos + viewport.Size * .5f, ImGuiCond.Appearing, new float2(.5f));
            ImGui.SetNextWindowSize(new float2(Math.Clamp(viewport.Size.X - 32, 200, 560), 0), ImGuiCond.Appearing);
            if (!ImGui.BeginPopupModal("Create Project"u8, ImGuiWindowFlags.AlwaysAutoResize | ImGuiWindowFlags.NoSavedSettings))
                return;
            ImGui.BeginDisabled(creation != null || picker != null);
            ImGui.Text("Project name"u8);
            if (ImGui.IsWindowAppearing())
                ImGui.SetKeyboardFocusHere();
            ImGui.SetNextItemWidth(-1);
            ImGui.InputText("##game-name"u8, name);
            ImGui.Text("Parent folder"u8);
            var browseWidth = ImGui.CalcTextSize("Browse"u8).X + ImGui.GetStyle().FramePadding.X * 2;
            ImGui.SetNextItemWidth(-browseWidth - ImGui.GetStyle().ItemSpacing.X);
            ImGui.InputText("##game-location"u8, location);
            ImGui.SameLine();
            if (ImGui.Button("Browse"u8))
                StartPicker(false);
            ImGui.Spacing();
            EditorTheme.PushPrimaryAction();
            var create = ImGui.Button("Create Project"u8);
            ImGui.PopStyleColor(4);
            if (create)
            {
                createError = null;
                creation = CreateAsync(cli, ReadText(name).Trim(), ReadText(location).Trim());
            }
            ImGui.SameLine();
            if (ImGui.Button("Cancel"u8))
                ImGui.CloseCurrentPopup();
            ImGui.EndDisabled();
            if (creation != null)
                ImGui.TextWrapped("Creating and building the starter game..."u8);
            else if (createError != null)
                ImGui.TextWrapped(U8.Get(createError));
            ImGui.EndPopup();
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

    private static void DrawRecentProjects(string[] recents, string search, Action<string> openProject)
    {
        var matches = recents.Select(path =>
        {
            var folder = Path.GetDirectoryName(path) ?? path;
            var name = Path.GetFileName(folder);
            return (Path: path, Folder: folder, Name: string.IsNullOrEmpty(name) ? path : name);
        }).Where(entry => entry.Name.Contains(search, StringComparison.OrdinalIgnoreCase)).ToArray();
        if (matches.Length == 0)
        {
            ImGui.Separator();
            ImGui.Spacing();
            ImGui.Text(search.Length == 0 ? "No recent projects"u8 : "No matching projects"u8);
            if (recents.Length == 0)
                ImGui.TextDisabled("Create a project or open an existing game.project.json."u8);
            return;
        }
        ImGui.TextDisabled("Recent projects"u8);
        var height = Math.Max(72, ImGui.GetContentRegionAvail().Y - 55);
        ImGui.PushStyleVar(ImGuiStyleVar.CellPadding, new float2(14, 9));
        if (ImGui.BeginTable("##recent-projects"u8, 2,
                ImGuiTableFlags.RowBg | ImGuiTableFlags.BordersInnerH | ImGuiTableFlags.ScrollY,
                new float2(0, height)))
        {
            ImGui.TableSetupColumn("Project"u8, ImGuiTableColumnFlags.WidthStretch);
            ImGui.TableSetupColumn("Open"u8, ImGuiTableColumnFlags.WidthFixed, 78);
            for (var i = 0; i < matches.Length; i++)
            {
                var recent = matches[i];
                ImGui.PushID(i);
                ImGui.TableNextRow();
                ImGui.TableSetColumnIndex(0);
                ImGui.Text(U8.Get(recent.Name));
                ImGui.TextDisabled(U8.Get(recent.Folder));
                if (ImGui.IsItemHovered())
                    ImGui.SetTooltip(U8.Get(recent.Path));
                ImGui.TableSetColumnIndex(1);
                if (ImGui.Button("Open"u8, new float2(-1, 0)))
                    openProject(recent.Path);
                ImGui.PopID();
            }
            ImGui.EndTable();
        }
        ImGui.PopStyleVar();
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

