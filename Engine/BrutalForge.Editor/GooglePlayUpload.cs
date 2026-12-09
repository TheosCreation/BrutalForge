using System.Text.Json.Nodes;
using Brutal.ImGuiApi;
using BrutalForge.Editor.Contracts;
using BrutalForge.Runtime.Text;

namespace BrutalForge.Editor;

/// <summary>
/// The Google Play destination of File &gt; Build Player: builds the game's App Bundle with the next free version code
/// and releases it on a Google Play track (closed testing by default) through <see cref="GooglePlayPublisher"/>.
/// </summary>
public sealed partial class EditorApp
{
    private bool googlePlayOpen;
    private readonly ImInputString googlePlayTrack = new(64);
    private string googlePlayMessage = "";
    private Task<string>? googlePlayCheck;

    private string AndroidSettingsPath => Path.Combine(project.Root, "ProjectSettings", "Android.json");

    // ProjectSettings/Android.json, which tools/Build-Android.ps1 also reads (applicationId, versionCode) and which keeps the
    // Google Play track ("playTrack", default "alpha", Play Console's closed testing track).
    private JsonObject AndroidSettings() => File.Exists(AndroidSettingsPath) ? JsonNode.Parse(File.ReadAllText(AndroidSettingsPath)) as JsonObject ?? new() : new();

    private void SaveAndroidSettings(JsonObject settings)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(AndroidSettingsPath)!);
        File.WriteAllText(AndroidSettingsPath, settings.ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true }) + Environment.NewLine);
    }

    private string GooglePlayPackage() => AndroidSettings()["applicationId"]?.GetValue<string>() is { Length: > 0 } id ? id
        : throw new InvalidOperationException("Set \"applicationId\" (your Play Console package name) in ProjectSettings/Android.json.");

    private string GooglePlayTrackName() => AndroidSettings()["playTrack"]?.GetValue<string>() is { Length: > 0 } track ? track : "alpha";

    private void DrawGooglePlayWindow()
    {
        if (!googlePlayOpen)
            return;
        ImGui.SetNextWindowSize(new Brutal.Numerics.float2(600, 0), ImGuiCond.FirstUseEver);
        if (ImGui.Begin("Google Play Upload"u8, ref googlePlayOpen, ImGuiWindowFlags.NoDocking | ImGuiWindowFlags.NoCollapse))
        {
            var key = GooglePlayPublisher.FindKey(ProjectId);
            ImGui.TextWrapped(key == null
                ? "No service account key. In Google Cloud (the project linked to your Play Console), create a service account and a JSON key for it. Then invite its email in Play Console > Users and permissions with release permissions for this app, and choose the key here."u8
                : U8.Get($"Uploads sign in with the service account key at {key}. It is kept for this Windows user only, never in the project."));
            if (ImGui.Button("Choose Service Account Key..."u8))
                Try(() =>
                {
                    if (dialogs?.PickCustomAssetFile(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Service account key", ["json"]) is { } path)
                        googlePlayMessage = "Saved the key for " + GooglePlayPublisher.StoreKey(ProjectId, path) + ".";
                });
            if (googlePlayTrack.IsEmpty)
                googlePlayTrack.SetValue(GooglePlayTrackName().AsSpan());
            ImGui.InputText("Track"u8, googlePlayTrack);
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("alpha = closed testing, internal = internal testing, beta = open testing, production, or a custom track's name."u8);
            if (ImGui.Button("Save Track"u8))
                Try(() =>
                {
                    var settings = AndroidSettings();
                    settings["playTrack"] = googlePlayTrack.ToString().Trim();
                    SaveAndroidSettings(settings);
                    googlePlayMessage = "Track saved in ProjectSettings/Android.json.";
                });
            ImGui.SameLine();
            ImGui.BeginDisabled(key == null || googlePlayCheck is { IsCompleted: false });
            if (ImGui.Button("Check Connection"u8))
                Try(() =>
                {
                    var package = GooglePlayPackage();
                    googlePlayCheck = Task.Run(async () => $"Connected. The highest version code on Google Play for {package} is {await GooglePlayPublisher.HighestVersionCode(key!, package)}.");
                });
            ImGui.EndDisabled();
            if (googlePlayCheck is { IsCompleted: true } check)
            {
                googlePlayMessage = check.IsCompletedSuccessfully ? check.Result : "Connection failed: " + check.Exception?.GetBaseException().Message;
                googlePlayCheck = null;
            }
            if (googlePlayMessage.Length > 0)
                ImGui.TextWrapped(U8.Get(googlePlayMessage));
        }
        ImGui.End();
    }

    private const string GooglePlayDestinationId = "google-play";

    /// <summary>Google Play as a Build Player destination: the Android App Bundle, released on the saved track.</summary>
    private EditorPublishDestination GooglePlayDestination() => new(GooglePlayDestinationId, "Google Play", [BuildSupport.AndroidTarget], _ =>
    {
        if (!BuildSupport.AndroidInstalled)
            throw new InvalidOperationException("Android build support is not installed (File > Build Player > Install Android Build Support).");
        if (BuildSupport.Signing(ProjectId) == null)
            throw new InvalidOperationException("Google Play needs builds signed with your upload key. Set it up in File > Build Player > Android Signing.");
        var key = GooglePlayPublisher.FindKey(ProjectId) ?? throw new InvalidOperationException("Choose a service account key in File > Build Player > Google Play Upload Settings.");
        var package = GooglePlayPackage();
        var track = GooglePlayTrackName();
        // Every upload needs a version code above all earlier ones; take the next one and keep it in Android.json, which
        // the Android build reads.
        status = "Asking Google Play for the latest version code...";
        var highest = Task.Run(() => GooglePlayPublisher.HighestVersionCode(key, package)).GetAwaiter().GetResult();
        var settings = AndroidSettings();
        var versionCode = Math.Max(highest + 1, settings["versionCode"]?.GetValue<long>() ?? 1);
        settings["versionCode"] = versionCode;
        SaveAndroidSettings(settings);
        var version = versionCode.ToString(System.Globalization.CultureInfo.InvariantCulture);
        return (outputs, token) =>
        {
            var folder = outputs[BuildSupport.AndroidTarget];
            var bundle = Directory.GetFiles(folder, "*.aab").FirstOrDefault() ?? throw new FileNotFoundException("The build made no .aab in " + folder);
            var symbols = Directory.GetFiles(folder, "*.native-debug-symbols.zip").FirstOrDefault();
            return GooglePlayPublisher.UploadAsync(key, package, track, bundle, symbols, version, line => buildProgressMessage = line, token);
        };
    })
    {
        Description = "Uploads the App Bundle with the next version code to the track set in Google Play Upload Settings.",
        Unavailable = () => !BuildSupport.AndroidAvailable ? "Android builds are made on Windows."
            : !BuildSupport.AndroidInstalled ? "install Android Build Support"
            : GooglePlayPublisher.FindKey(ProjectId) == null ? "no service account key" : null
    };
}
