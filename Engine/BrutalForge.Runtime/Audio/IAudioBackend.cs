using Brutal.Numerics;

namespace BrutalForge.Runtime.Audio;

/// <summary>Audio Bus.</summary>
/// <remarks>Full reference: <seealso href="file:///C:/Users/Theo/RiderProjects/HelloBrutal/.build/ScriptReference/BrutalForge.Runtime.Audio.AudioBus.html">Open in Script Reference</seealso>.</remarks>
public enum AudioBus
{
    Effects, Music, Preview, UI
}
/// <summary>I Audio Sample.</summary>
/// <remarks>Full reference: <seealso href="file:///C:/Users/Theo/RiderProjects/HelloBrutal/.build/ScriptReference/BrutalForge.Runtime.Audio.IAudioSample.html">Open in Script Reference</seealso>.</remarks>
public interface IAudioSample : IDisposable
{
}
/// <summary>I Audio Voice.</summary>
/// <remarks>Full reference: <seealso href="file:///C:/Users/Theo/RiderProjects/HelloBrutal/.build/ScriptReference/BrutalForge.Runtime.Audio.IAudioVoice.html">Open in Script Reference</seealso>.</remarks>
public interface IAudioVoice : IDisposable
{
    bool Playing
    {
        get;
    }
    float Volume
    {
        set;
    }
    float Pitch
    {
        set;
    }
}
/// <summary>Optional backend support for moving a positional voice while it plays.</summary>
public interface IAudioSpatialVoice
{
    void SetPosition(float3 position);
}
/// <summary>Optional backend support for a custom distance falloff curve.</summary>
public interface IAudioFalloffVoice
{
    void SetFalloff(Curves.Curve? curve);
}
/// <summary>A listener-wide effect on world sounds (the Effects bus), such as being underwater.
/// Music, UI and preview sounds stay dry.</summary>
/// <param name="LowPass">0 leaves sounds untouched; 1 removes almost all high frequencies.</param>
/// <param name="Reverb">0 is dry; 1 sends sounds fully into a long, dense reverb.</param>
public readonly record struct AudioEnvironment(float LowPass, float Reverb)
{
    public static AudioEnvironment Dry => default;
    public static AudioEnvironment Underwater => new(.9f, .7f);
}
/// <summary>Optional backend support for <see cref="AudioEnvironment"/>.</summary>
public interface IAudioEnvironmentBackend
{
    void SetEnvironment(AudioEnvironment environment);
}
/// <summary>I Audio Backend.</summary>
/// <remarks>Full reference: <seealso href="file:///C:/Users/Theo/RiderProjects/HelloBrutal/.build/ScriptReference/BrutalForge.Runtime.Audio.IAudioBackend.html">Open in Script Reference</seealso>.</remarks>
public interface IAudioBackend : IDisposable
{
    string Name
    {
        get;
    }
    IAudioSample CreateSample(byte[] encoded);
    IAudioVoice Play(IAudioSample sample, AudioBus bus, bool loop, float3? position, float range, float volume, float pitch);
    void Update(float3 position, float3 forward, float3 up, float master, float effects, float music, bool paused);
}
public interface IAudioPcmBackend
{
    IAudioSample CreateSample(AudioPcm pcm);
}
/// <summary>I Audio Backend Factory.</summary>
/// <remarks>Full reference: <seealso href="file:///C:/Users/Theo/RiderProjects/HelloBrutal/.build/ScriptReference/BrutalForge.Runtime.Audio.IAudioBackendFactory.html">Open in Script Reference</seealso>.</remarks>
public interface IAudioBackendFactory
{
    string Id
    {
        get;
    }
    string Name
    {
        get;
    }
    bool Available
    {
        get;
    }
    IAudioBackend Create(bool noSoundOutput);
}
/// <summary>Audio Backend Exception.</summary>
/// <remarks>Full reference: <seealso href="file:///C:/Users/Theo/RiderProjects/HelloBrutal/.build/ScriptReference/BrutalForge.Runtime.Audio.AudioBackendException.html">Open in Script Reference</seealso>.</remarks>
public sealed class AudioBackendException(string message) : Exception(message);
