using BrutalForge.Runtime.Assets;
using BrutalForge.Runtime.Scenes;

namespace BrutalForge.Runtime.Audio;

/// <summary>A reusable music track: a clip the <see cref="MusicManager"/> plays for a scene, menu or campaign level.</summary>
public sealed class MusicTrack : CodeAsset
{
    public override string AssetType => "MusicTrack";
    [AssetReference]
    public AudioClip? Clip
    {
        get; set;
    }
}
