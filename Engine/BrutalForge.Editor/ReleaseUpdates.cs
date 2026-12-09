using System.Diagnostics;
using System.Text.Json;
using System.Text.RegularExpressions;
using Brutal.ImGuiApi;
using BrutalForge.Runtime.Text;

namespace BrutalForge.Editor;

public sealed partial class EditorApp
{
    private readonly ReleaseUpdates releaseUpdates = new();
}

internal sealed class ReleaseUpdates
{
    private const string Repository = "TheosCreation/BrutalForge";
    private const string Releases = "https://github.com/" + Repository + "/releases";
    private static readonly HttpClient Client = new() { Timeout = TimeSpan.FromSeconds(12) };
    private readonly string? current = ReadVersion();
    private Task<string?>? check;
    private bool requested;

    internal bool Available => current != null;

    internal void Open()
    {
        if (current == null) return;
        requested = true;
        if (check == null || check.IsCompleted)
            check = CheckAsync(current);
    }

    internal void Draw()
    {
        if (requested)
        {
            ImGui.OpenPopup("Editor Updates"u8);
            requested = false;
        }
        if (!ImGui.BeginPopupModal("Editor Updates"u8, ImGuiWindowFlags.AlwaysAutoResize | ImGuiWindowFlags.NoSavedSettings))
            return;
        ImGui.Text(U8.Get($"Installed version: {current}"));
        if (check is { IsCompletedSuccessfully: true })
        {
            if (check.Result is { } version)
            {
                ImGui.Text(U8.Get($"Version {version} is available."));
                if (ImGui.Button("Download Installer"u8))
                    OpenUrl($"{Releases}/download/v{version}/BrutalForge-{version}-win-x64-setup.exe");
            }
            else
                ImGui.Text("No newer installer is available."u8);
        }
        else if (check?.IsCompleted == true)
        {
            _ = check.Exception;
            ImGui.Text("Could not check GitHub for updates."u8);
        }
        else
            ImGui.Text("Checking GitHub for updates..."u8);
        if (ImGui.Button("GitHub Releases"u8)) OpenUrl(Releases);
        ImGui.SameLine();
        if (ImGui.Button("Close"u8)) ImGui.CloseCurrentPopup();
        ImGui.EndPopup();
    }

    private static void OpenUrl(string url)
    {
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true })?.Dispose(); }
        catch (Exception error) when (error is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            BrutalForge.Runtime.Logging.DebugConsole.Runtime.Warning($"Could not open {url}: {error.Message}");
        }
    }

    private static async Task<string?> CheckAsync(string current)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, $"https://api.github.com/repos/{Repository}/releases?per_page=50");
        request.Headers.UserAgent.ParseAdd("BrutalForge-Editor");
        request.Headers.Accept.ParseAdd("application/vnd.github+json");
        using var response = await Client.SendAsync(request).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        await using var stream = await response.Content.ReadAsStreamAsync().ConfigureAwait(false);
        using var releases = await JsonDocument.ParseAsync(stream).ConfigureAwait(false);
        return FindNewerInstaller(current, releases.RootElement);
    }

    internal static string? FindNewerInstaller(string current, JsonElement releases)
    {
        string? best = null;
        foreach (var release in releases.EnumerateArray())
        {
            if (release.GetProperty("draft"u8).GetBoolean() ||
                (!current.Contains('-') && release.GetProperty("prerelease"u8).GetBoolean()))
                continue;
            var tag = release.GetProperty("tag_name"u8).GetString();
            if (tag is not { Length: > 1 } || tag[0] != 'v' || !IsVersion(tag[1..]))
                continue;
            var version = tag[1..];
            if ((!current.Contains('-') && version.Contains('-')) ||
                CompareVersions(version, best ?? current) <= 0)
                continue;
            if (release.GetProperty("assets"u8).EnumerateArray().Any(asset =>
                    asset.GetProperty("name"u8).GetString() == $"BrutalForge-{version}-win-x64-setup.exe"))
                best = version;
        }
        return best;
    }

    private static int CompareVersions(string left, string right)
    {
        var a = left.Split('-', 2);
        var b = right.Split('-', 2);
        var core = Version.Parse(a[0]).CompareTo(Version.Parse(b[0]));
        if (core != 0) return core;
        if (a.Length == 1 || b.Length == 1) return b.Length.CompareTo(a.Length);
        var preA = a[1].Split('.');
        var preB = b[1].Split('.');
        for (var i = 0; i < Math.Min(preA.Length, preB.Length); i++)
        {
            var numericA = preA[i].All(char.IsAsciiDigit);
            var numericB = preB[i].All(char.IsAsciiDigit);
            var difference = numericA == numericB
                ? numericA && preA[i].Length != preB[i].Length ? preA[i].Length.CompareTo(preB[i].Length)
                    : StringComparer.Ordinal.Compare(preA[i], preB[i])
                : numericA ? -1 : 1;
            if (difference != 0) return difference;
        }
        return preA.Length.CompareTo(preB.Length);
    }

    private static string? ReadVersion()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "ReleaseVersion.txt");
        try
        {
            var value = File.ReadAllText(path).Trim();
            return IsVersion(value) ? value : null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return null; }
    }

    private static bool IsVersion(string value) =>
        Regex.IsMatch(value, @"^[0-9]+\.[0-9]+\.[0-9]+(?:-[0-9A-Za-z]+(?:[.-][0-9A-Za-z]+)*)?$")
        && Version.TryParse(value.Split('-', 2)[0], out _);
}
