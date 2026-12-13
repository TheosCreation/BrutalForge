using Brutal.Numerics;
using System.Text.Json;
using BrutalForge.Runtime.DependencyInjection;
using BrutalForge.Runtime.Logging;
using BrutalForge.Runtime.Accessibility;

namespace BrutalForge.Runtime.Audio;

/// <summary>Audio Engine.</summary>
/// <remarks>Full reference: <seealso href="https://deviousdevs.co.nz/brutalforge/reference/BrutalForge.Runtime.Audio.AudioEngine.html">Open in Script Reference</seealso>.</remarks>
public sealed class AudioEngine : IDisposable, IInjectionAware
{
    private IAudioBackend? backend;
    private string? acousticsPath;
    private Scenes.SceneDocument? acousticsScene;
    private string requestedBackend = "openal", backendId = "openal";
    private string userBackend = "openal";
    private readonly bool hasProjectBackend;
    private readonly bool noSoundOutput, disabled, saveSettings;
    private readonly Dictionary<string, List<IAudioSample>> sounds = new(StringComparer.Ordinal);
    private readonly Dictionary<string, IAudioSample> assetSounds = new(StringComparer.Ordinal);
    private readonly List<IAudioVoice> voices = [];
    private readonly Dictionary<IAudioVoice, CancellationToken> voiceLifetimes = [];
    private readonly Dictionary<IAudioVoice, float3> voicePositions = [];
    private readonly List<PendingMusicDecode> pendingMusicDecodes = [];
    /// <summary>Preloaded sound assets decoding on worker threads; the main thread only makes their samples.</summary>
    private readonly Dictionary<string, Task<AudioPcm>> pendingAssetDecodes = new(StringComparer.Ordinal);
    /// <summary>Sounds played before their asset was decoded: they start when the decode finishes (dropped if that takes
    /// longer than <see cref="DecodeWaitSeconds"/>), so a first play does not stop the game to decode.</summary>
    private readonly List<(AudioEvent Sound, AudioBus Bus, long Requested)> waitingForDecode = [];
    private const double DecodeWaitSeconds = .2;
    private Func<float3, float3, float3>? spatialResolver;
    private readonly Dictionary<string, (string Path, IAudioVoice Voice, bool Positional)> loopVoices = [];
    private IAudioVoice? musicVoice;
    private string? musicPath;
    private bool disposed;
    private int musicGeneration;
    private int revision = -1;
    private float3 listenerPosition;
    private float3 listenerForward;
    [Inject] private IAudioCueCatalog? catalog = null;
    private sealed record PendingMusicDecode(string Path, int Generation, IAudioPcmBackend Backend, Task<AudioPcm> Decode);
    public bool Available => backend != null;
    public IAudioVoice? PlayStream(IAudioMonoStream stream, float3 position, float range = 20, float volume = 1)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (backend is not IAudioStreamingBackend streaming) return null;
        RemoveFinished();
        var voice = streaming.PlayStream(stream, position, range, volume);
        voices.Add(voice);
        return voice;
    }
    public void LoadAcoustics(string path)
    {
        (backend as IAudioAcousticsBackend)?.LoadAcoustics(path);
        acousticsPath = path;
    }
    public void ConfigureAcoustics(Scenes.SceneDocument scene, string assetRoot)
    {
        var settings = AcousticScene.Settings(scene);
        if (settings == null || string.IsNullOrWhiteSpace(settings.BakedData)) { ClearAcoustics(); return; }
        LoadAcoustics(AcousticScene.DataPath(assetRoot, settings.BakedData));
        acousticsScene = scene;
    }
    public void ReleaseAcoustics(Scenes.SceneDocument scene)
    {
        if (ReferenceEquals(acousticsScene, scene)) ClearAcoustics();
    }
    public void ClearAcoustics()
    {
        (backend as IAudioAcousticsBackend)?.ClearAcoustics();
        acousticsPath = null;
        acousticsScene = null;
    }
    public string BackendId => backendId;
    public IReadOnlyList<IAudioBackendFactory> AvailableBackends => AudioBackendRegistry.All.Where(factory => factory.Available).ToArray();
    public string Status { get; private set; } = "Audio disabled.";
    public int LoadedSamples
    {
        get; private set;
    }
    public int ImportedSamples
    {
        get; private set;
    }
    public int PlayedSounds
    {
        get; private set;
    }
    public int ActiveVoices => voices.Count;
    public int ActiveLoops => loopVoices.Count;
    public int PreparedAssetSamples => assetSounds.Count;
    public bool MusicPlaying => musicVoice?.Playing == true;
    public float MasterVolume = .75f, EffectsVolume = .8f, MusicVolume = 1, MusicDucking = 1;
    public float MusicGain => Available ? Math.Clamp(MusicVolume, 0, 1) * Math.Clamp(MusicDucking, 0, 1) : 0;
    public bool Muted;
    /// <summary>
    /// Pauses (true) or resumes (false) all sound output, such as while a phone app is in the background. Playback state is
    /// kept, so music and sounds continue where they stopped. Safe to call from any thread.
    /// </summary>
    public static void SetOutputSuspended(bool suspended) => OpenAlBackend.SetOutputSuspended(suspended);
    public static string PreferredBackend
    {
        get
        {
            try
            {
                return File.Exists(SettingsPath) ? System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(SettingsPath))?["Backend"]?.GetValue<string>() ?? "openal" : "openal";
            }
            catch (Exception error) when (error is IOException or JsonException) { return "openal"; }
        }
        set
        {
            var source = File.Exists(SettingsPath) ? SettingsPath : LegacySettingsPath;
            var defaults = JsonSerializer.SerializeToNode(new Settings(.75f, .8f, false));
            var settings = File.Exists(source) ? System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(source)) ?? defaults! : defaults!;
            settings["Backend"] = value;
            Directory.CreateDirectory(Path.GetDirectoryName(SettingsPath)!);
            var pending = SettingsPath + ".pending-" + Guid.NewGuid().ToString("N");
            try
            {
                File.WriteAllText(pending, settings.ToJsonString());
                File.Move(pending, SettingsPath, true);
            }
            finally { if (File.Exists(pending)) File.Delete(pending); }
        }
    }
    public AudioEngine(bool disabled = false, bool noSoundOutput = false, bool saveSettings = true, string? projectBackend = null)
    {
        this.disabled = disabled;
        this.noSoundOutput = noSoundOutput;
        this.saveSettings = saveSettings;
        hasProjectBackend = projectBackend != null;
        Plugins.PluginRuntime.Load(EnginePaths.ContentRoot);
        if (saveSettings)
            ReadSettings();
        if (projectBackend != null)
            requestedBackend = projectBackend;
        if (disabled)
            return;
        if (!SelectBackend(requestedBackend) && requestedBackend != "openal" && projectBackend == null)
        {
            var failure = Status;
            SelectBackend("openal");
            Status += " Requested backend unavailable: " + failure;
        }
    }
    public bool SelectBackend(string id)
    {
        if (disabled || disposed)
            return false;
        if (backend != null && backendId == id)
            return true;
        var factory = AvailableBackends.FirstOrDefault(factory => factory.Id == id);
        if (factory == null)
        {
            Status = "Audio backend is not installed or ready: " + id;
            return false;
        }
        IAudioBackend next;
        try
        {
            next = AudioAcoustics.Attach(factory.Create(noSoundOutput), noSoundOutput);
            try { if (acousticsPath != null) (next as IAudioAcousticsBackend)?.LoadAcoustics(acousticsPath); }
            catch { next.Dispose(); throw; }
        }
        catch (Exception error) when (IsAudioFailure(error))
        {
            Status = "Audio unavailable: " + error.GetBaseException().Message;
            DebugConsole.Runtime.Warning(Status);
            return false;
        }
        var track = musicPath;
        var previous = backendId;
        Shutdown();
        backend = next;
        backendId = requestedBackend = id;
        try
        {
            if (catalog != null)
                Load();
            if (track != null)
                PlayMusic(track);
            return true;
        }
        catch (Exception error) when (IsAudioFailure(error))
        {
            var failure = error.Message;
            Shutdown();
            backendId = requestedBackend = previous;
            if (previous != id)
            {
                SelectBackend(previous);
                if (track != null)
                    PlayMusic(track);
            }
            Status = "Backend switch failed: " + failure;
            DebugConsole.Runtime.Warning(Status);
            return false;
        }
    }
    public void OnInjected()
    {
        if (Available && catalog != null)
            Load();
    }
    public void Load()
    {
        if (backend == null)
            return;
        StopAll();
        foreach (var sample in sounds.Values.SelectMany(samples => samples))
            sample.Dispose();
        sounds.Clear();
        LoadedSamples = ImportedSamples = 0;
        foreach (var cue in catalog?.CueIds ?? [])
        {
            var loaded = new List<IAudioSample>();
            sounds[cue] = loaded;
            try
            {
                foreach (var sample in catalog!.Samples(cue))
                {
                    try
                    {
                        loaded.Add(backend.CreateSample(sample.Bytes));
                        ImportedSamples++;
                    }
                    catch (Exception error) when (IsAudioFailure(error)) { DebugConsole.Assets.Warning($"Sound {sample.Path}: {error.Message}"); }
                }
            }
            catch (Exception error) when (IsAudioFailure(error)) { DebugConsole.Assets.Warning($"Sound {cue}: {error.Message}"); }
            if (loaded.Count == 0)
                loaded.Add(backend.CreateSample(catalog!.Fallback(cue)));
            LoadedSamples += loaded.Count;
        }
        Status = $"{backend.Name} ready: {LoadedSamples} samples ({ImportedSamples} imported, {LoadedSamples - ImportedSamples} generated).";
    }
    private IAudioSample Asset(string path)
    {
        if (!assetSounds.TryGetValue(path, out var sample))
        {
            try
            {
                // A preload still decoding: wait for it rather than decoding again.
                if (pendingAssetDecodes.Remove(path, out var decode) && backend is IAudioPcmBackend pcmBackend)
                    assetSounds[path] = sample = pcmBackend.CreateSample(decode.GetAwaiter().GetResult());
                else
                    assetSounds[path] = sample = backend!.CreateSample(File.ReadAllBytes(path));
            }
            catch (InvalidDataException error) { throw new InvalidDataException($"Cannot decode audio '{path}': {error.Message}", error); }
        }
        return sample;
    }

    /// <summary>Starts decoding a preloaded asset on a worker thread (backends that take PCM); others decode now.</summary>
    private void Preload(string path)
    {
        if (assetSounds.ContainsKey(path) || pendingAssetDecodes.ContainsKey(path))
            return;
        if (backend is IAudioPcmBackend)
            pendingAssetDecodes[path] = Task.Run(() => AudioDecoder.Decode(File.ReadAllBytes(path)));
        else
            Asset(path);
    }

    /// <summary>Starts the sounds whose assets finished decoding; drops those that waited too long or failed to decode.</summary>
    private void PlayDecoded()
    {
        for (var i = 0; i < waitingForDecode.Count;)
        {
            var (sound, bus, requested) = waitingForDecode[i];
            var path = sound.AssetPath!;
            var ready = assetSounds.ContainsKey(path);
            if (!ready && pendingAssetDecodes.ContainsKey(path) && System.Diagnostics.Stopwatch.GetElapsedTime(requested).TotalSeconds < DecodeWaitSeconds)
            {
                i++;
                continue;
            }
            waitingForDecode.RemoveAt(i);
            if (ready && System.Diagnostics.Stopwatch.GetElapsedTime(requested).TotalSeconds < DecodeWaitSeconds)
                PlayOnBus(sound, bus);
        }
    }

    /// <summary>Makes samples for the preloads that finished decoding.</summary>
    private void CompleteAssetDecodes()
    {
        if (pendingAssetDecodes.Count == 0)
            return;
        List<string>? finished = null;
        foreach (var (path, decode) in pendingAssetDecodes)
            if (decode.IsCompleted)
                (finished ??= []).Add(path);
        if (finished == null)
            return;
        foreach (var path in finished)
        {
            pendingAssetDecodes.Remove(path, out var decode);
            try
            {
                if (backend is IAudioPcmBackend pcmBackend && !assetSounds.ContainsKey(path))
                    assetSounds[path] = pcmBackend.CreateSample(decode!.GetAwaiter().GetResult());
                else if (decode!.IsFaulted)
                    _ = decode.Exception;
            }
            catch (Exception error) when (IsAudioFailure(error)) { DebugConsole.Assets.Warning($"Sound preload {path}: {error.Message}"); }
        }
    }
    private void RemoveFinished()
    {
        for (var i = 0; i < voices.Count;)
        {
            var voice = voices[i];
            if (voice.Playing)
            {
                i++;
                continue;
            }
            voice.Dispose();
            voices.RemoveAt(i);
            voiceLifetimes.Remove(voice);
            voicePositions.Remove(voice);
        }
    }
    public void Play(AudioEvent sound, bool preview = false) => PlayOnBus(sound, preview ? AudioBus.Preview : AudioBus.Effects);
    /// <summary>Plays menu feedback without pausing it with gameplay effects.</summary>
    public void PlayUi(AudioEvent sound) => PlayOnBus(sound with { Position = null }, AudioBus.UI);
    private void PlayOnBus(AudioEvent sound, AudioBus bus)
    {
        if (backend == null || sound.Lifetime.IsCancellationRequested)
            return;
        var requested = sound;
        var originalPosition = sound.Position;
        if (bus == AudioBus.Effects && sound.Position is { } source && spatialResolver != null)
            sound = sound with
            {
                Position = spatialResolver(listenerPosition, source)
            };
        if (sound.Position is { } position && float3.DistanceSquared(position, listenerPosition) > sound.MaxDistance * sound.MaxDistance)
            return;
        try
        {
            IAudioSample sample;
            if (sound.AssetPath is { } path && !assetSounds.ContainsKey(path) && backend is IAudioPcmBackend)
            {
                Preload(path);
                if (waitingForDecode.Count < 64)
                    waitingForDecode.Add((requested, bus, System.Diagnostics.Stopwatch.GetTimestamp()));
                return;
            }
            if (sound.AssetPath is { } assetPath)
                sample = Asset(assetPath);
            else if (sound.SoundId is { } cue && sounds.TryGetValue(cue, out var choices) && choices.Count > 0)
                sample = choices[Random.Shared.Next(choices.Count)];
            else
                return;
            RemoveFinished();
            if (voices.Count >= 48)
                return;
            var volume = sound.AssetPath is { } volumePath ? catalog?.AssetVolume(volumePath) ?? 1
                : sound.SoundId is { } id ? catalog?.Volume(id) ?? 1 : 1;
            var variation = sound.AssetPath == null && sound.SoundId is { } pitchId ? catalog?.PitchVariation(pitchId) ?? 0 : 0;
            var voice = backend.Play(sample, bus, false, sound.Position, sound.MaxDistance, Math.Clamp(float.IsFinite(sound.Volume) ? sound.Volume : 1, 0, 2) * volume, Math.Clamp(float.IsFinite(sound.Pitch) ? sound.Pitch : 1, .01f, 4) * (1 + (Random.Shared.NextSingle() * 2 - 1) * variation));
            if (voice is IAudioFalloffVoice falloffVoice)
                falloffVoice.SetFalloff(sound.Falloff);
            voices.Add(voice);
            if (sound.Lifetime.CanBeCanceled)
                voiceLifetimes[voice] = sound.Lifetime;
            if (bus == AudioBus.Effects && originalPosition is { } worldPosition)
                voicePositions[voice] = worldPosition;
            PlayedSounds++;
            if (bus == AudioBus.Effects)
                SoundCaptions.Report(sound.SoundId ?? sound.AssetPath, originalPosition, listenerPosition, listenerForward);
        }
        catch (Exception error) when (IsAudioFailure(error)) { DebugConsole.Assets.Warning($"Audio asset: {error.Message}"); }
    }
    public void PlayMusic(string? path)
    {
        if (backend == null || musicPath == path)
            return;
        musicGeneration++;
        musicVoice?.Dispose();
        musicVoice = null;
        musicPath = path;
        if (path == null)
            return;
        SoundCaptions.Report("Music:" + path);
        StartMusic(path);
    }
    /// <summary>Requests a music track, decoding it off-thread when the active backend supports PCM uploads.</summary>
    public void RequestMusic(string? path)
    {
        if (backend == null || musicPath == path)
            return;
        musicGeneration++;
        musicVoice?.Dispose();
        musicVoice = null;
        musicPath = path;
        if (path == null)
            return;
        SoundCaptions.Report("Music:" + path);
        if (assetSounds.TryGetValue(path, out var cached))
        {
            StartMusic(cached);
            return;
        }
        if (backend is not IAudioPcmBackend pcmBackend)
        {
            StartMusic(path);
            return;
        }
        var generation = musicGeneration;
        pendingMusicDecodes.Add(new(path, generation, pcmBackend,
            Task.Run(() => AudioDecoder.Decode(File.ReadAllBytes(path)))));
    }
    private void StartMusic(string path)
    {
        try
        {
            StartMusic(Asset(path));
        }
        catch (Exception error) when (IsAudioFailure(error))
        {
            DebugConsole.Assets.Warning($"Music: {error.Message}");
            musicPath = null;
        }
    }
    private void StartMusic(IAudioSample sample)
    {
        var currentBackend = backend;
        if (currentBackend == null)
            return;
        try
        {
            musicVoice = currentBackend.Play(sample, AudioBus.Music, true, null, 30, 1, 1);
        }
        catch (Exception error) when (IsAudioFailure(error))
        {
            DebugConsole.Assets.Warning($"Music: {error.Message}");
            musicPath = null;
        }
    }
    /// <summary>Updates audio state and decodes queued asset preloads.</summary>
    /// <param name="events">The scene audio events and loops.</param>
    /// <param name="position">The listener position.</param>
    /// <param name="forward">The listener forward direction.</param>
    /// <param name="paused">Whether gameplay effects are paused.</param>
    /// <param name="maxPreloads">The maximum queued assets to decode this update; defaults to draining the queue.</param>
    public void Update(AudioEvents events, float3 position, float3 forward, bool paused, int maxPreloads = int.MaxValue)
    {
        foreach (var (voice, lifetime) in voiceLifetimes)
        {
            if (!lifetime.IsCancellationRequested)
                continue;
            voice.Dispose();
            voices.Remove(voice);
            voiceLifetimes.Remove(voice);
            voicePositions.Remove(voice);
        }
        listenerPosition = position;
        listenerForward = forward;
        if (revision != events.Revision)
        {
            StopAll();
            revision = events.Revision;
        }
        spatialResolver = events.SpatialPositionResolver;
        if (backend != null)
        {
            try
            {
                CompleteMusicDecodes();
                CompleteAssetDecodes();
                PlayDecoded();
                for (var remainingPreloads = Math.Max(0, maxPreloads); remainingPreloads > 0 && events.TryPreload(out var path); remainingPreloads--)
                {
                    try
                    {
                        Preload(path);
                    }
                    catch (Exception error) when (IsAudioFailure(error)) { DebugConsole.Assets.Warning($"Sound preload: {error.Message}"); }
                }
                var orientation = ListenerOrientation(forward);
                foreach (var (voice, source) in voicePositions)
                    if (voice is IAudioSpatialVoice spatial)
                        spatial.SetPosition(spatialResolver?.Invoke(position, source) ?? source);
                if (acousticsScene != null && backend is IAudioAcousticsBackend dynamicBackend)
                {
                    var geometry = AcousticScene.DynamicGeometry(acousticsScene);
                    dynamicBackend.UpdateDynamicGeometry(geometry.Triangles,geometry.Materials);
                }
                (backend as IAudioEnvironmentBackend)?.SetEnvironment(events.Environment);
                backend.Update(position, orientation.Forward, orientation.Up, Muted ? 0 : Math.Clamp(MasterVolume, 0, 1), Math.Clamp(EffectsVolume, 0, 1), MusicGain, paused);
                foreach (var (key, existing) in loopVoices)
                {
                    if (events.Loops.ContainsKey(key))
                        continue;
                    existing.Voice.Dispose();
                    loopVoices.Remove(key);
                }
                foreach (var (key, loop) in events.Loops)
                {
                    var apparent = loop.Position is { } loopPosition ? spatialResolver?.Invoke(position, loopPosition) ?? loopPosition : (float3?)null;
                    if (!loopVoices.TryGetValue(key, out var current) || current.Path != loop.Path || current.Positional != apparent.HasValue)
                    {
                        current.Voice?.Dispose();
                        current = (loop.Path, backend.Play(Asset(loop.Path), AudioBus.Effects, true, apparent, loop.MaxDistance, loop.Volume, loop.Pitch), apparent.HasValue);
                        SoundCaptions.Report(loop.Path, loop.Position, position, forward);
                        if (current.Voice is IAudioFalloffVoice falloffLoop)
                            falloffLoop.SetFalloff(loop.Falloff);
                        loopVoices[key] = current;
                    }
                    current.Voice.Volume = loop.Volume;
                    current.Voice.Pitch = loop.Pitch;
                    if (apparent is { } loopSource && current.Voice is IAudioSpatialVoice spatialLoop)
                        spatialLoop.SetPosition(loopSource);
                }
                while (events.TryDequeue(out var sound))
                if (!paused)
                    Play(sound);
                RemoveFinished();
                return;
            }
            catch (Exception error) when (IsAudioFailure(error))
            {
                Status = "Audio stopped: " + error.Message;
                DebugConsole.Runtime.Warning(Status);
                Shutdown();
            }
        }
        while (events.TryDequeue(out _))
        {
        }
        while (events.TryPreload(out _))
        {
        }
    }
    private void CompleteMusicDecodes()
    {
        for (var i = pendingMusicDecodes.Count - 1; i >= 0; i--)
        {
            var request = pendingMusicDecodes[i];
            if (!request.Decode.IsCompleted)
                continue;
            pendingMusicDecodes.RemoveAt(i);
            if (request.Generation != musicGeneration || request.Path != musicPath ||
                !ReferenceEquals(backend, request.Backend))
            {
                if (request.Decode.IsFaulted)
                    _ = request.Decode.Exception;
                continue;
            }
            try
            {
                var sample = assetSounds.TryGetValue(request.Path, out var cached) ? cached
                    : assetSounds[request.Path] = request.Backend.CreateSample(request.Decode.GetAwaiter().GetResult());
                musicVoice = backend!.Play(sample, AudioBus.Music, true, null, 30, 1, 1);
            }
            catch (Exception error) when (IsAudioFailure(error) || error is InvalidDataException)
            {
                DebugConsole.Assets.Warning($"Music: {error.Message}");
                musicPath = null;
            }
        }
    }
    public void StopAll()
    {
        waitingForDecode.Clear();
        foreach (var loop in loopVoices.Values)
            loop.Voice.Dispose();
        loopVoices.Clear();
        foreach (var voice in voices)
            voice.Dispose();
        voices.Clear();
        voiceLifetimes.Clear();
        voicePositions.Clear();
    }
    private static bool IsAudioFailure(Exception error) => error is AudioBackendException or Brutal.OpenAlApi.AlException or Brutal.OpenAlApi.AlcException or IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException or InvalidOperationException or NotSupportedException or DllNotFoundException or EntryPointNotFoundException or BadImageFormatException or TypeInitializationException;
    private void Shutdown()
    {
        StopAll();
        musicGeneration++;
        musicVoice?.Dispose();
        musicVoice = null;
        musicPath = null;
        foreach (var sample in sounds.Values.SelectMany(samples => samples))
            sample.Dispose();
        sounds.Clear();
        foreach (var sample in assetSounds.Values)
            sample.Dispose();
        assetSounds.Clear();
        backend?.Dispose();
        backend = null;
    }
    public static (float3 Forward, float3 Up) ListenerOrientation(float3 forward)
    {
        if (!float.IsFinite(forward.LengthSquared()) || forward.LengthSquared() < 1e-12f)
            forward = -float3.UnitZ;
        forward = float3.Normalize(forward);
        float3 reference = MathF.Abs(float3.Dot(forward, float3.UnitY)) > 0.999f ? float3.UnitZ : float3.UnitY;
        float3 right = float3.Normalize(float3.Cross(forward, reference));
        return (forward, float3.Normalize(float3.Cross(right, forward)));
    }
    private static string SettingsPath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "BrutalForge", "audio-settings.json");
    private static string LegacySettingsPath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "HelloBrutal", "audio-settings.json");
    private sealed record Settings(float MasterVolume, float EffectsVolume, bool Muted, float MusicVolume = 1, string Backend = "openal");
    private void ReadSettings()
    {
        try
        {
            var settingsPath = File.Exists(SettingsPath) ? SettingsPath : LegacySettingsPath;
            if (File.Exists(settingsPath) && JsonSerializer.Deserialize<Settings>(File.ReadAllText(settingsPath)) is { } settings)
            {
                MasterVolume = float.IsFinite(settings.MasterVolume) ? Math.Clamp(settings.MasterVolume, 0, 1) : 0.75f;
                EffectsVolume = float.IsFinite(settings.EffectsVolume) ? Math.Clamp(settings.EffectsVolume, 0, 1) : 0.8f;
                Muted = settings.Muted;
                userBackend = requestedBackend = settings.Backend;
                MusicVolume = float.IsFinite(settings.MusicVolume) ? Math.Clamp(settings.MusicVolume, 0, 1) : 1;
            }
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { DebugConsole.Runtime.Warning($"Audio settings: {e.Message}"); }
    }
    public void Dispose()
    {
        if (disposed)
            return;
        disposed = true;
        Shutdown();
        foreach (var request in pendingMusicDecodes)
            if (request.Decode.IsFaulted)
                _ = request.Decode.Exception;
            else if (!request.Decode.IsCompleted)
                _ = request.Decode.ContinueWith(task => _ = task.Exception, CancellationToken.None,
                    TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        pendingMusicDecodes.Clear();
        foreach (var decode in pendingAssetDecodes.Values)
            _ = decode.ContinueWith(task => _ = task.Exception, CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        pendingAssetDecodes.Clear();
        if (!saveSettings)
            return;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(SettingsPath)!);
            File.WriteAllText(SettingsPath, JsonSerializer.Serialize(new Settings(MasterVolume, EffectsVolume, Muted, MusicVolume, hasProjectBackend ? userBackend : requestedBackend)));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { DebugConsole.Runtime.Warning($"Audio settings: {e.Message}"); }
    }
}
