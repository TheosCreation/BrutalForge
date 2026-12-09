using System.Diagnostics;
using System.Text.Json;
using Brutal.ImGuiApi;
using BrutalForge.Runtime.Text;

namespace BrutalForge.Editor;

/// <summary>
/// Optional platform build support. Android needs tools the editor does not ship (the .NET Android workload, an Android
/// SDK, a Java JDK and the Android NDK); <c>tools/Install-AndroidBuildSupport.ps1</c> installs them into
/// <see cref="AndroidRoot"/> and <c>tools/Build-Android.ps1</c> builds a game's APK or App Bundle with them.
/// </summary>
internal static class BuildSupport
{
    public const string AndroidTarget = "android-arm64";

    /// <summary>Where Android build support is installed.</summary>
    public static string AndroidRoot => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "BrutalForge", "BuildSupport", "Android");

    /// <summary>True when the installer finished (it writes installed.json last).</summary>
    public static bool AndroidInstalled => File.Exists(Path.Combine(AndroidRoot, "installed.json"));

    /// <summary>Android builds run the engine's PowerShell tools, which use Windows-only commands.</summary>
    public static bool AndroidAvailable => OperatingSystem.IsWindows();

    /// <summary>The id in a game.project.json (attributes.id), or the game folder's name.</summary>
    public static string ProjectId(string projectFile)
    {
        try
        {
            using var json = JsonDocument.Parse(File.ReadAllText(projectFile));
            if (json.RootElement.TryGetProperty("attributes"u8, out var attributes) && attributes.TryGetProperty("id"u8, out var id) && id.GetString() is { Length: > 0 } value)
                return value;
        }
        catch (Exception error) when (error is JsonException or IOException) { }
        return Path.GetFileName(Path.GetDirectoryName(Path.GetFullPath(projectFile)))!;
    }

    /// <summary>The folder holding a game's Android signing setup (tools/New-AndroidSigningKey.ps1).</summary>
    public static string SigningFolder(string projectId) =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "BrutalForge", "AndroidSigning", projectId);

    /// <summary>The keystore and key alias a game's Android builds are signed with, or null (debug key).</summary>
    public static (string Keystore, string Alias)? Signing(string projectId)
    {
        var file = Path.Combine(SigningFolder(projectId), "signing.json");
        if (!File.Exists(file))
            return null;
        try
        {
            using var json = JsonDocument.Parse(File.ReadAllText(file));
            return (json.RootElement.GetProperty("keystore"u8).GetString() ?? "", json.RootElement.GetProperty("alias"u8).GetString() ?? "");
        }
        catch (Exception error) when (error is JsonException or KeyNotFoundException or IOException)
        {
            return null;
        }
    }

    /// <summary>
    /// The engine's <c>tools/&lt;script&gt;</c>, found above the editor or the game (games sit in the engine checkout's
    /// <c>Games/</c> folder and reference its projects).
    /// </summary>
    public static string FindTool(string script, string projectRoot)
    {
        foreach (var start in new[] { AppContext.BaseDirectory, projectRoot })
            for (var directory = new DirectoryInfo(start); directory != null; directory = directory.Parent)
            {
                var path = Path.Combine(directory.FullName, "tools", script);
                if (File.Exists(path))
                    return path;
            }
        throw new FileNotFoundException($"tools/{script} was not found above the editor or the game. Android builds need the engine's source checkout.");
    }

    /// <summary>Runs an engine PowerShell tool with <paramref name="arguments"/>.</summary>
    public static ProcessStartInfo PowerShell(string script, string workingDirectory, params string[] arguments)
    {
        var info = new ProcessStartInfo("powershell.exe")
        {
            WorkingDirectory = workingDirectory, CreateNoWindow = true, UseShellExecute = false,
            RedirectStandardOutput = true, RedirectStandardError = true,
        };
        foreach (var argument in new[] { "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File", script })
            info.ArgumentList.Add(argument);
        foreach (var argument in arguments)
            info.ArgumentList.Add(argument);
        return info;
    }
}

public sealed partial class EditorApp
{
    // A build-support job (install, signing setup) running as the player build task; its name is used in status text.
    private string? buildSupportJob;
    private string androidPackageFormat = "apk";
    private bool androidSigningOpen;
    private readonly ImInputString androidKeyAlias = new(64), androidKeyPassword = new(128), androidKeyConfirm = new(128),
        androidKeyOwner = new(128), androidKeyOrganization = new(128), androidKeyCountry = new(8);

    // The id in game.project.json, as tools/Build-Android.ps1 reads it; signing is kept per game id.
    private string ProjectId => BuildSupport.ProjectId(project.FilePath);

    private void BuildSupportMenuItems()
    {
        ImGui.Separator();
        var available = BuildSupport.AndroidAvailable;
        var installed = available && BuildSupport.AndroidInstalled;
        ImGui.BeginDisabled(!installed);
        if (ImGui.MenuItem("Build Android (.apk)..."u8))
            Try(() => RequestAndroidBuild("apk"));
        AndroidDisabledTooltip(installed, available);
        if (ImGui.MenuItem("Build Android App Bundle (.aab)..."u8))
            Try(() => RequestAndroidBuild("aab"));
        AndroidDisabledTooltip(installed, available);
        if (ImGui.MenuItem("Android Signing..."u8))
            androidSigningOpen = true;
        AndroidDisabledTooltip(installed, available);
        GooglePlayMenuItems(installed);
        ImGui.EndDisabled();
        ImGui.BeginDisabled(!available);
        if (ImGui.MenuItem(installed ? "Repair Android Build Support"u8 : "Install Android Build Support..."u8))
            Try(RequestAndroidBuildSupportInstall);
        ImGui.EndDisabled();
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            ImGui.SetTooltip(U8.Get("Downloads the .NET Android workload, Android SDK, Java JDK and NDK (several GB) into " + BuildSupport.AndroidRoot
                + ". The workload install may ask for administrator rights."));
    }

    private static void AndroidDisabledTooltip(bool installed, bool available)
    {
        if (!installed && ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            ImGui.SetTooltip(available ? "Install Android Build Support first."u8 : "Android builds are made on Windows."u8);
    }

    private void RequestAndroidBuild(string format)
    {
        androidPackageFormat = format;
        RequestTargetPlayerPublish(BuildSupport.AndroidTarget);
    }

    private void RequestAndroidBuildSupportInstall()
    {
        var script = BuildSupport.FindTool("Install-AndroidBuildSupport.ps1", project.Root);
        RunBuildSupportJob("Installing Android build support", BuildSupport.PowerShell(script, Path.GetDirectoryName(Path.GetDirectoryName(script))!));
    }

    /// <summary>Runs a build-support tool in the build progress window, as the current build.</summary>
    private void RunBuildSupportJob(string name, ProcessStartInfo info)
    {
        if (play != null || playerBuildTask != null || playerCompileRequested)
        {
            status = "Wait for Play or the current build to finish first.";
            return;
        }
        buildSupportJob = name;
        playerBuildIsPublish = true;
        playerBuildOutputDirectory = null;
        playerBuildProfile = null;
        playerPublisher = null;
        playerBuildTask = Task.Run(async () =>
        {
            var (exitCode, output) = await RunBuildProcessAsync(info, false, playerBuildCancellation.Token);
            return new PlayerBuildResult(exitCode, output);
        });
        buildProgressOutput = "";
        buildProgressMessage = name + "...";
        buildProgressOpen = true;
        buildProgressActive = true;
        buildProgressKeepOpen = true;
        status = buildProgressMessage;
    }

    /// <summary>Builds the game's APK or App Bundle into <paramref name="outputDirectory"/> with tools/Build-Android.ps1.</summary>
    private ProcessStartInfo AndroidBuildStartInfo(string outputDirectory, string runtimeIdentifier)
    {
        if (!BuildSupport.AndroidInstalled)
            throw new InvalidOperationException("Android build support is not installed (File > Build Player > Install Android Build Support).");
        var script = BuildSupport.FindTool("Build-Android.ps1", project.Root);
        return BuildSupport.PowerShell(script, project.Root, "-Project", project.FilePath, "-Output", outputDirectory,
            "-RuntimeIdentifier", runtimeIdentifier, "-Format", androidPackageFormat);
    }

    private void DrawAndroidSigningWindow()
    {
        if (!androidSigningOpen)
            return;
        ImGui.SetNextWindowSize(new Brutal.Numerics.float2(560, 0), ImGuiCond.FirstUseEver);
        if (ImGui.Begin("Android Signing"u8, ref androidSigningOpen, ImGuiWindowFlags.NoDocking | ImGuiWindowFlags.NoCollapse))
        {
            var signing = BuildSupport.Signing(ProjectId);
            if (signing is { } key)
            {
                ImGui.TextWrapped(U8.Get($"Android builds are signed with key '{key.Alias}' from {key.Keystore}."));
                if (!File.Exists(key.Keystore))
                    ImGui.TextColored(new Brutal.Numerics.float4(1, .4f, .3f, 1), "The keystore file is missing. Restore it from your backup."u8);
                ImGui.TextWrapped("Back up this keystore and its password. Google Play only accepts updates signed with the same upload key."u8);
                if (ImGui.Button("Open Folder"u8))
                    Try(() => Process.Start(new ProcessStartInfo(Path.GetDirectoryName(key.Keystore)!) { UseShellExecute = true }));
                ImGui.Separator();
                ImGui.TextDisabled("To use a different key, set it up below. The current keystore file is kept."u8);
            }
            else
                ImGui.TextWrapped("Android builds are signed with the Android debug key: fine for installing on your own devices. Google Play needs an upload key; create one here (or use one you already have). Builds signed with it can only be updated with the same key, so keep the keystore and password backed up."u8);
            ImGui.Spacing();
            if (androidKeyAlias.IsEmpty)
                androidKeyAlias.SetValue("upload");
            ImGui.InputText("Key alias"u8, androidKeyAlias);
            ImGui.InputText("Password"u8, androidKeyPassword, ImGuiInputTextFlags.Password);
            ImGui.InputText("Confirm password"u8, androidKeyConfirm, ImGuiInputTextFlags.Password);
            ImGui.InputTextWithHint("Your name"u8, "Certificate owner"u8, androidKeyOwner);
            ImGui.InputTextWithHint("Organization"u8, "Optional"u8, androidKeyOrganization);
            ImGui.InputTextWithHint("Country code"u8, "e.g. NZ (optional)"u8, androidKeyCountry);
            var password = androidKeyPassword.ToString();
            var valid = password.Length >= 6 && password == androidKeyConfirm.ToString() && !androidKeyAlias.IsEmpty;
            ImGui.BeginDisabled(!valid || androidKeyOwner.IsEmpty || playerBuildTask != null || File.Exists(Path.Combine(BuildSupport.SigningFolder(ProjectId), "upload.keystore")));
            if (ImGui.Button("Create Upload Key"u8))
                Try(() => SetUpAndroidSigning(null));
            ImGui.EndDisabled();
            ImGui.SameLine();
            ImGui.BeginDisabled(!valid || playerBuildTask != null);
            if (ImGui.Button("Use Existing Keystore..."u8))
                Try(() =>
                {
                    if (dialogs?.PickFile(project.Root, false) is { } path)
                        SetUpAndroidSigning(path);
                });
            ImGui.EndDisabled();
            if (!valid)
                ImGui.TextDisabled("Enter the key alias and a password of at least 6 characters, twice."u8);
        }
        ImGui.End();
    }

    private void SetUpAndroidSigning(string? existingKeystore)
    {
        var script = BuildSupport.FindTool("New-AndroidSigningKey.ps1", project.Root);
        var arguments = new List<string> { "-Project", project.FilePath, "-Alias", androidKeyAlias.ToString() };
        if (existingKeystore != null)
            arguments.AddRange(["-Keystore", existingKeystore]);
        else
        {
            var owner = new List<string> { "CN=" + Escape(androidKeyOwner.ToString()) };
            if (!androidKeyOrganization.IsEmpty)
                owner.Add("O=" + Escape(androidKeyOrganization.ToString()));
            if (!androidKeyCountry.IsEmpty)
                owner.Add("C=" + Escape(androidKeyCountry.ToString()));
            arguments.AddRange(["-DistinguishedName", string.Join(", ", owner)]);
        }
        var info = BuildSupport.PowerShell(script, project.Root, [.. arguments]);
        // The password reaches the tool through its environment only, never its command line.
        info.Environment["BF_ANDROID_KEY_PASSWORD"] = androidKeyPassword.ToString();
        androidKeyPassword.Clear();
        androidKeyConfirm.Clear();
        RunBuildSupportJob(existingKeystore == null ? "Creating the Android upload key" : "Setting up Android signing", info);

        static string Escape(string value) => value.Replace("\\", "\\\\").Replace(",", "\\,").Replace("=", "\\=").Replace("\"", "\\\"");
    }
}
