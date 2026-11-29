using BrutalForge.Runtime.Assets;
using BrutalForge.Runtime.Curves;
using BrutalForge.Runtime.Scenes;

namespace BrutalForge.Runtime.Audio;

/// <summary>Authored audio-source data. Playback is owned by the host's audio service.</summary>
public sealed class AudioSource : ComponentDocument
{
    [JsonSerialization(Name = "m_Resource")]
    public AudioClip? Clip = null;
    [JsonSerialization(Name = "m_Volume")]
    public float Volume = 1;
    [JsonSerialization(Name = "m_Pitch")]
    public float Pitch = 1;
    [JsonSerialization(Name = "MaxDistance")]
    public float MaxDistance = 30;
    [JsonSerialization(Name = "playOnStart")]
    public bool PlayOnStart = false;
    [JsonSerialization(Name = "loop")]
    public bool Loop = false;
    [JsonSerialization(Name = "is3D")]
    public bool Is3D = true;
    /// <summary>Distance attenuation applied when <see cref="Is3D"/> is set. Ignored for 2D sources.</summary>
    [JsonSerialization(Name = "falloff")]
    public Curve Falloff = new();
}
