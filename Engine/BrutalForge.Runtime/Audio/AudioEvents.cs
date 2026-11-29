using Brutal.Numerics;
using BrutalForge.Runtime.Curves;

namespace BrutalForge.Runtime.Audio;

/// <summary>
/// Describes one one-shot sound. Emit it through <see cref="AudioEvents.Emit(AudioEvent)"/>;
/// the scene's audio backend decodes, positions and plays it asynchronously.
/// </summary>
/// <summary>struct.</summary>
/// <remarks>Full reference: <seealso href="file:///C:/Users/Theo/RiderProjects/HelloBrutal/.build/ScriptReference/BrutalForge.Runtime.Audio.struct.html">Open in Script Reference</seealso>.</remarks>
public readonly record struct AudioEvent(string? SoundId, float3? Position = null, float Volume = 1)
{
    /// <summary>Cancellation token; cancelling stops the sound after the backend starts it.</summary>
    public CancellationToken Lifetime
    {
        get; init;
    }
    /// <summary>Path of an audio asset to play directly, when the event should bypass the sound id catalog.</summary>
    public string? AssetPath
    {
        get; init;
    }
    /// <summary>Maximum audible distance in world units for positional audio. Ignored when <see cref="Position"/> is null.</summary>
    public float MaxDistance { get; init; } = 60;
    /// <summary>Playback pitch multiplier, applied together with any cue pitch variation.</summary>
    public float Pitch { get; init; } = 1;
    /// <summary>Distance attenuation curve. Null uses the backend's default rolloff.</summary>
    public Curve? Falloff { get; init; }
}

/// <summary>
/// Scene audio service: queued one-shot events and authored loop definitions, consumed by the
/// audio backend each frame. Scripts reach it as <c>GameBehaviour.Audio</c>, or resolve
/// <see cref="AudioEvents"/> from scene services directly.
/// </summary>
/// <remarks>Full reference: <seealso href="file:///C:/Users/Theo/RiderProjects/HelloBrutal/.build/ScriptReference/BrutalForge.Runtime.Audio.AudioEvents.html">Open in Script Reference</seealso>.</remarks>
public sealed class AudioEvents
{
    /// <summary>A looping cue definition: asset path, volume and pitch multiplier.</summary>
    /// <remarks>Full reference: <seealso href="file:///C:/Users/Theo/RiderProjects/HelloBrutal/.build/ScriptReference/BrutalForge.Runtime.Audio.Loop.html">Open in Script Reference</seealso>.</remarks>
    public sealed record Loop(string Path, float Volume, float Pitch)
    {
        public float3? Position
        {
            get; init;
        }
        public float MaxDistance { get; init; } = 60;
        public Curve? Falloff { get; init; }
    }
    /// <summary>Listener-wide effect applied to world sounds, e.g. <see cref="AudioEnvironment.Underwater"/>. Persists across Clear.</summary>
    public AudioEnvironment Environment
    {
        get; set;
    }
    /// <summary>Optional scene routing from listener/source positions to an apparent sound position. Persists across Clear.</summary>
    public Func<float3, float3, float3>? SpatialPositionResolver
    {
        get; set;
    }

    private readonly Queue<AudioEvent> pending = new();
    private readonly HashSet<string> prepared = new(StringComparer.OrdinalIgnoreCase);
    private readonly Queue<string> preload = new();
    /// <summary>Keyed loop definitions shared by the scene; edit through <see cref="SetLoop"/>.</summary>
    public Dictionary<string, Loop> Loops { get; } = [];
    /// <summary>Loop definition count revision; the backend clears and re-syncs all loops whenever it changes.</summary>
    public int Revision
    {
        get; private set;
    }

    /// <summary>Queues a sound event for the audio backend. The queue holds up to 128 events; extra events are dropped.</summary>
    public void Emit(AudioEvent sound)
    {
        if (string.IsNullOrWhiteSpace(sound.SoundId) && string.IsNullOrWhiteSpace(sound.AssetPath))
            throw new ArgumentException("An audio event must specify a sound id or asset path.", nameof(sound));
        if (pending.Count < 128)
            pending.Enqueue(sound);
    }

    /// <summary>Queues a sound by its id from the backend's cue catalog.</summary>
    public void Emit(string soundId, float3? position = null, float volume = 1) =>
        Emit(new AudioEvent(soundId, position, volume));

    /// <summary>Dequeues the next pending event, consumed by the scene's audio backend.</summary>
    public bool TryDequeue(out AudioEvent sound) => pending.TryDequeue(out sound);
    /// <summary>Queues an asset to decode ahead of time so its first playback has no startup hitch.</summary>
    public void Preload(string path)
    {
        if (!string.IsNullOrWhiteSpace(path) && prepared.Add(path))
            preload.Enqueue(path);
    }
    internal bool TryPreload(out string path) => preload.TryDequeue(out path!);

    /// <summary>
    /// Queues a sound by asset path, also useful for one-off assets outside the audio catalog.
    /// The event plays positionally when <paramref name="position"/> is set.
    /// </summary>
    public void EmitAsset(string path, float3? position = null, float volume = 1, float maxDistance = 60)
    {
        Emit(new AudioEvent(null, position, volume) { AssetPath = path, MaxDistance = Math.Max(1.5f, maxDistance) });
    }

    /// <summary>
    /// Defines or removes a loop keyed by <paramref name="key"/>. A null path or a volume at or below
    /// zero removes the loop; volume and pitch are clamped to valid ranges. The backend applies loop changes next frame.
    /// </summary>
    public void SetLoop(string key, string? path, float volume, float pitch = 1)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        if (path == null || volume <= .0001f)
            Loops.Remove(key);
        else
            Loops[key] = new(path, Math.Clamp(float.IsFinite(volume) ? volume : 1, 0, 2), Math.Clamp(pitch, .1f, 4));
    }
    /// <summary>Defines a positional loop, retaining the same ownership and stop semantics as SetLoop.</summary>
    public void SetPositionalLoop(string key, string? path, float3 position, float volume, float pitch = 1, float maxDistance = 60, Curve? falloff = null)
    {
        SetLoop(key, path, volume, pitch);
        if (Loops.TryGetValue(key, out var loop))
            Loops[key] = loop with
            {
                Position = position,
                MaxDistance = Math.Max(1.5f, maxDistance),
                Falloff = falloff
            };
    }

    /// <summary>Drops pending events, prepared assets and loop definitions, and advances <see cref="Revision"/> so the backend stops all playing loops.</summary>
    public void Clear()
    {
        pending.Clear();
        prepared.Clear();
        preload.Clear();
        Loops.Clear();
        Revision++;
    }
}
