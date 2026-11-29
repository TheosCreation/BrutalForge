using BrutalForge.Runtime.Assets;
using BrutalForge.Runtime.Documents;

namespace BrutalForge.Runtime.Audio;

/// <summary>
/// The session's music: one track at a time, which survives scene changes. Ask for a track (or none) whenever; asking for
/// the one already playing changes nothing, and a new one crosses over in the audio engine. <see cref="Ducking"/> lowers the
/// music for menus and loading screens and eases toward its target at <see cref="DuckingRate"/> per second.
/// </summary>
public sealed class MusicManager(AudioEngine audio)
{
    private bool requested;

    /// <summary>The clip path last asked for; null is silence.</summary>
    public string? Current
    {
        get; private set;
    }
    /// <summary>Music level to ease toward, 0 (silent) to 1 (full).</summary>
    public float Ducking { get; set; } = 1;
    /// <summary>How fast the music level moves toward <see cref="Ducking"/>, in full range per second.</summary>
    public float DuckingRate { get; set; } = 2;

    /// <summary>Plays a clip by path, or stops the music for null.</summary>
    public void Play(string? path)
    {
        if (requested && path == Current)
            return;
        audio.RequestMusic(path);
        Current = path;
        requested = true;
    }

    public void Play(MusicTrack? track) => Play(track?.Clip?.Path);

    public void Stop() => Play((string?)null);

    /// <summary>Eases the music level; the <see cref="AudioManager"/> calls this every frame.</summary>
    public void Update(float deltaSeconds)
        => audio.MusicDucking += Math.Clamp(Ducking - audio.MusicDucking, -deltaSeconds * DuckingRate, deltaSeconds * DuckingRate);

    /// <summary>
    /// The music a scene asks for in its environment (a <see cref="MusicTrack"/> or clip ID, or a file under the asset root).
    /// <paramref name="named"/> is true whenever the scene sets its music, even to silence (empty) or to a missing file, so
    /// callers fall back to their own track only when it is false.
    /// </summary>
    public static string? SceneMusic(AssetNode? scene, GameAssetCatalog? assets, out bool named)
    {
        named = false;
        if (scene?.Child("environment")?.Property("music") is not { } music)
            return null;
        named = true;
        var reference = music.Value;
        if (reference.Length == 0 || assets == null)
            return null;
        if (assets.Assets.TryGetValue(reference, out var asset))
            return asset.Type == "MusicTrack" ? assets.Load<MusicTrack>(reference)?.Clip?.Path : assets.Resolve(asset.Path);
        var root = Path.GetFullPath(assets.Root) + Path.DirectorySeparatorChar;
        var file = Path.GetFullPath(Path.Combine(root, reference));
        return file.StartsWith(root, StringComparison.OrdinalIgnoreCase) && File.Exists(file) ? file : null;
    }
}
