using System.Text.Json;

namespace BrutalForge.Runtime.Plugins;

/// <summary>Plugin Manifest.</summary>
/// <remarks>Full reference: <seealso href="file:///C:/Users/Theo/RiderProjects/HelloBrutal/.build/ScriptReference/BrutalForge.Runtime.Plugins.PluginManifest.html">Open in Script Reference</seealso>.</remarks>
public record PluginManifest
{
    public string Id { get; init; } = "";
    public string Version { get; init; } = "1.0.0";
    public string Name { get; init; } = "";
    public string Description { get; init; } = "";
    public string Author { get; init; } = "";
    public string License { get; init; } = "";
    public string Website { get; init; } = "";
    public int ApiVersion { get; init; } = 1;
    public string Category { get; init; } = "General";
    public string EntryAssembly { get; init; } = "";
    public string EditorAssembly { get; init; } = "";
    public string EntryType { get; init; } = "";
    public string RuntimeFile { get; init; } = "";
    public Dictionary<string, string> RuntimeFiles { get; init; } = [];
    public string RuntimeFileFor(string runtimeIdentifier) => RuntimeFiles.GetValueOrDefault(runtimeIdentifier, RuntimeFile);
    public string AudioBackendId { get; init; } = "";
    public string PhysicsBackend3DId { get; init; } = "";
    public string PhysicsBackend2DId { get; init; } = "";
    public string[] Platforms { get; init; } = [];
}
/// <summary>Plugin Catalog Entry.</summary>
/// <remarks>Full reference: <seealso href="file:///C:/Users/Theo/RiderProjects/HelloBrutal/.build/ScriptReference/BrutalForge.Runtime.Plugins.PluginCatalogEntry.html">Open in Script Reference</seealso>.</remarks>
public sealed record PluginCatalogEntry : PluginManifest
{
    public bool Builtin
    {
        get; init;
    }
    public string DownloadUrl { get; init; } = "";
    public string Sha256 { get; init; } = "";
}
/// <summary>Plugin Catalog.</summary>
/// <remarks>Full reference: <seealso href="file:///C:/Users/Theo/RiderProjects/HelloBrutal/.build/ScriptReference/BrutalForge.Runtime.Plugins.PluginCatalog.html">Open in Script Reference</seealso>.</remarks>
public sealed record PluginCatalog(int Version, PluginCatalogEntry[] Plugins);
/// <summary>Installed Plugin.</summary>
/// <remarks>Full reference: <seealso href="file:///C:/Users/Theo/RiderProjects/HelloBrutal/.build/ScriptReference/BrutalForge.Runtime.Plugins.InstalledPlugin.html">Open in Script Reference</seealso>.</remarks>
public sealed record InstalledPlugin(string Id, string Version, string Sha256, bool Enabled = true);
/// <summary>Plugin Lock.</summary>
/// <remarks>Full reference: <seealso href="file:///C:/Users/Theo/RiderProjects/HelloBrutal/.build/ScriptReference/BrutalForge.Runtime.Plugins.PluginLock.html">Open in Script Reference</seealso>.</remarks>
public sealed record PluginLock(int Version, InstalledPlugin[] Plugins);
/// <summary>I Engine Plugin.</summary>
/// <remarks>Full reference: <seealso href="file:///C:/Users/Theo/RiderProjects/HelloBrutal/.build/ScriptReference/BrutalForge.Runtime.Plugins.IEnginePlugin.html">Open in Script Reference</seealso>.</remarks>
public interface IEnginePlugin
{
    void Initialize(PluginContext context);
}
/// <summary>Plugin Context.</summary>
/// <remarks>Full reference: <seealso href="file:///C:/Users/Theo/RiderProjects/HelloBrutal/.build/ScriptReference/BrutalForge.Runtime.Plugins.PluginContext.html">Open in Script Reference</seealso>.</remarks>
public sealed record PluginContext(string Directory)
{
    public void RegisterAudioBackend(Audio.IAudioBackendFactory factory) => Audio.AudioBackendRegistry.Register(factory);
    public void RegisterPhysicsBackend3D(Physics.IPhysicsWorld3DFactory factory) => Physics.PhysicsBackends.Register3D(factory);
    public void RegisterPhysicsBackend2D(Physics.IPhysicsWorld2DFactory factory) => Physics.PhysicsBackends.Register2D(factory);
    public void RegisterPlatformServices(IPlatformServices value) => PlatformServices.Register(value);
}

/// <summary>Optional platform overlay (e.g. Steam) that games may use for achievements, leaderboards, and workshop.</summary>
public interface IPlatformServices
{
    IDisposable? StartSession(string projectRoot);
    bool RestartRequested { get; }
    string? LastError { get; }
    bool OverlayActive { get; }
    void Update();
}

/// <summary>Generic platform user avatar (RGBA pixels).</summary>
public sealed record PlatformAvatar(int Width, int Height, byte[] Rgba);
/// <summary>Plugin Json.</summary>
/// <remarks>Full reference: <seealso href="file:///C:/Users/Theo/RiderProjects/HelloBrutal/.build/ScriptReference/BrutalForge.Runtime.Plugins.PluginJson.html">Open in Script Reference</seealso>.</remarks>
public static class PluginJson
{
    public static readonly JsonSerializerOptions Options = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase, PropertyNameCaseInsensitive = true, WriteIndented = true };
    public static T Read<T>(string path) => JsonSerializer.Deserialize<T>(File.ReadAllText(path), Options) ?? throw new InvalidDataException("Empty plugin document: " + path);
}
