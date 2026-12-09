namespace BrutalForge.Runtime.Audio;

/// <summary>
/// Renders the game's sound offline for recordings: instead of playing to speakers, the audio device mixes exactly as many
/// samples as each frame lasted (<see cref="Advance"/>) and hands them to <see cref="Sink"/>. Sound then stays in step with
/// video recorded at a fixed frame time, however slowly frames draw. Enable before the audio engine starts.
/// </summary>
/// <remarks>Only the OpenAL backend supports capture. While enabled nothing is heard from the speakers.</remarks>
public static class AudioCapture
{
    /// <summary>Samples per second per channel.</summary>
    public const int SampleRate = 48000;
    /// <summary>Interleaved channels (stereo).</summary>
    public const int Channels = 2;

    private static double pendingFrames;

    /// <summary>Whether audio is mixed for capture instead of played. Set before the audio engine is created.</summary>
    public static bool Enabled
    {
        get; set;
    }

    /// <summary>
    /// Receives each mixed block as interleaved 16-bit stereo, on the thread that updates audio; null drops the sound.
    /// </summary>
    public static Action<ReadOnlySpan<short>>? Sink
    {
        get; set;
    }

    /// <summary>Adds a frame's duration: the next audio update mixes that much sound.</summary>
    public static void Advance(double seconds)
    {
        if (Enabled && seconds > 0)
            pendingFrames += seconds * SampleRate;
    }

    /// <summary>Takes the whole sample frames owed since the last call, carrying the fraction over.</summary>
    internal static int TakeFrames()
    {
        var frames = (int)Math.Floor(pendingFrames);
        pendingFrames -= frames;
        return frames;
    }
}
