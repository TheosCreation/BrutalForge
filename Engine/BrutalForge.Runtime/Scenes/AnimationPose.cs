namespace BrutalForge.Runtime.Scenes;

/// <summary>
/// Holds the Animator on the same object at one frame of one of its states while editing, for still shots such as store
/// art and thumbnails: the scene view, the Game view and camera renders (<c>--render-camera</c>) show that frame instead of
/// the rest pose, with or without the Animate toggle. Play ignores it; the Animator plays as usual.
/// </summary>
public sealed class AnimationPose : ComponentDocument
{
    /// <summary>The Animator state to show, by name; empty shows the controller's default state.</summary>
    [JsonSerialization(Name = "state")]
    public string State = "";
    /// <summary>Seconds into the state's clip; a looping clip wraps, a one-shot clip holds its last frame.</summary>
    [JsonSerialization(Name = "time")]
    public float Time;
}
