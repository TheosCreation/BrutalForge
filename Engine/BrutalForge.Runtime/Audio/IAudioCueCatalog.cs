namespace BrutalForge.Runtime.Audio;

/// <summary>Audio Sample.</summary>
/// <remarks>Full reference: <seealso href="file:///C:/Users/Theo/RiderProjects/HelloBrutal/.build/ScriptReference/BrutalForge.Runtime.Audio.AudioSample.html">Open in Script Reference</seealso>.</remarks>
public sealed record AudioSample(string Path, byte[] Bytes);

/// <summary>I Audio Cue Catalog.</summary>
/// <remarks>Full reference: <seealso href="file:///C:/Users/Theo/RiderProjects/HelloBrutal/.build/ScriptReference/BrutalForge.Runtime.Audio.IAudioCueCatalog.html">Open in Script Reference</seealso>.</remarks>
public interface IAudioCueCatalog
{
    IEnumerable<string> CueIds
    {
        get;
    }
    IEnumerable<AudioSample> Samples(string cueId);
    byte[] Fallback(string cueId);
    float Volume(string cueId);
    float PitchVariation(string cueId);
    float AssetVolume(string path) => 1;
}
