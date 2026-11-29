using Brutal.Numerics;

namespace BrutalForge.Runtime.Audio;

/// <summary>
/// The session's sound: plays what scenes queue on <see cref="Events"/> from the listener's point of view, with the music.
/// Gameplay moves the listener and sets <see cref="Paused"/> or the environment; the player calls <see cref="Update"/>
/// once a frame.
/// </summary>
public sealed class AudioManager(AudioEngine engine, AudioEvents events, MusicManager music)
{
    public AudioEngine Engine => engine;
    public AudioEvents Events => events;
    public MusicManager Music => music;
    public float3 ListenerPosition
    {
        get; set;
    }
    public float3 ListenerForward { get; set; } = -float3.UnitZ;
    /// <summary>Holds every sound in place (menus, pause, an unfocused window); music keeps playing.</summary>
    public bool Paused
    {
        get; set;
    }
    /// <summary>Dry air or underwater (muffled), for everything heard this frame.</summary>
    public AudioEnvironment Environment
    {
        get => events.Environment;
        set => events.Environment = value;
    }
    /// <summary>Sounds the engine may load per frame; small while the editor is attached so a frame never stalls.</summary>
    public int MaxPreloadsPerFrame { get; set; } = int.MaxValue;

    /// <summary>Places the listener (the camera or the player's eye).</summary>
    public void SetListener(float3 position, float3 forward)
    {
        ListenerPosition = position;
        ListenerForward = forward;
    }

    public void Update(float deltaSeconds)
    {
        music.Update(deltaSeconds);
        engine.Update(events, ListenerPosition, ListenerForward, Paused, MaxPreloadsPerFrame);
    }
}
