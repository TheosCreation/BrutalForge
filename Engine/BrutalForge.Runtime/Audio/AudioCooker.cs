using OggVorbisEncoder;

namespace BrutalForge.Runtime.Audio;

/// <summary>
/// Build-time audio cooking: uncompressed WAV to Ogg Vorbis. <see cref="AudioDecoder.Decode"/> recognizes Ogg by its
/// magic, so packages store the result under the source file's path (and extension) and every reference and loader keeps
/// working unchanged. Output is deterministic (the stream serial comes from the content), so unchanged clips produce
/// identical bytes and SteamPipe uploads no delta for them.
/// </summary>
public static class AudioCooker
{
    /// <summary>Vorbis VBR quality (0..1): 0.5 is about 160 kbit/s for 44.1 kHz stereo, transparent for game audio.</summary>
    public const float Quality = .5f;
    /// <summary>Clips that shrink by less than this fraction keep their source file.</summary>
    public const double MinimumSaving = .1;

    /// <summary>Lowest signal-to-noise ratio (dB) against the source a cooked clip may have; also catches misalignment.</summary>
    public const double MinimumSnr = 12;

    public sealed record Result(byte[]? Packaged, int Channels, int SampleRate, string? SkipReason);

    public static Result Cook(byte[] source, float quality = Quality)
    {
        if (!source.AsSpan().StartsWith("RIFF"u8))
            return new(null, 0, 0, "not a WAV file");
        AudioPcm pcm;
        try
        {
            pcm = AudioDecoder.Decode(source);
        }
        catch (InvalidDataException e) { return new(null, 0, 0, e.Message); }
        var frames = pcm.Samples.Length / pcm.Channels;
        if (frames == 0)
            return new(null, pcm.Channels, pcm.SampleRate, "no samples");
        var encoded = Encode(pcm, quality, Serial(source));
        if (encoded.Length > source.Length * (1 - MinimumSaving))
            return new(null, pcm.Channels, pcm.SampleRate, $"Vorbis saves under {MinimumSaving:P0}");
        // Loops and cue timing rely on the exact length and alignment: ship the source unless the stream decodes to it.
        var decoded = AudioDecoder.Decode(encoded);
        if (decoded.Channels != pcm.Channels || decoded.SampleRate != pcm.SampleRate || decoded.Samples.Length != pcm.Samples.Length)
            return new(null, pcm.Channels, pcm.SampleRate, $"Vorbis decodes to {decoded.Samples.Length / Math.Max(1, decoded.Channels)} frames, not {frames}");
        if (SignalToNoise(pcm.Samples, decoded.Samples) is var snr && snr < MinimumSnr)
            return new(null, pcm.Channels, pcm.SampleRate, $"Vorbis is {snr:0.0} dB from the source, under {MinimumSnr} dB");
        return new(encoded, pcm.Channels, pcm.SampleRate, null);
    }

    /// <summary>Encodes PCM as Ogg Vorbis that decodes to exactly the same frames.</summary>
    public static byte[] Encode(AudioPcm pcm, float quality = Quality, int serial = 1)
    {
        // The encoder drops its first analysis window from the decoded output (no pre-skip in Vorbis), so lead with
        // that many frames of silence: the decoder then starts exactly on the first source frame.
        var lead = Lead(pcm.Channels, pcm.SampleRate, quality);
        return lead == 0 ? EncodeRaw(pcm, quality, serial) : EncodeRaw(pcm with { Samples = [.. new short[lead * pcm.Channels], .. pcm.Samples] }, quality, serial);
    }

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<(int, int, float), int> leads = new();
    /// <summary>Frames the encoder loses at the start for a format, measured once by encoding a short probe.</summary>
    private static int Lead(int channels, int rate, float quality) => leads.GetOrAdd((channels, rate, quality), key =>
    {
        var frames = Math.Max(8192, rate / 4);
        var probe = new short[frames * channels];
        for (var i = 0; i < probe.Length; i++)
            probe[i] = (short)(8000 * Math.Sin(i / channels * .05));
        var decoded = AudioDecoder.Decode(EncodeRaw(new(probe, channels, rate), quality, 1));
        return Math.Max(0, frames - decoded.Samples.Length / channels);
    });

    private static double SignalToNoise(short[] source, short[] decoded)
    {
        double signal = 0, noise = 0;
        for (var i = 0; i < source.Length; i++)
        {
            signal += (double)source[i] * source[i];
            var difference = (double)decoded[i] - source[i];
            noise += difference * difference;
        }
        return signal == 0 ? double.PositiveInfinity : 10 * Math.Log10(signal / Math.Max(1, noise));
    }

    private static byte[] EncodeRaw(AudioPcm pcm, float quality, int serial)
    {
        var info = VorbisInfo.InitVariableBitRate(pcm.Channels, pcm.SampleRate, quality);
        var stream = new OggStream(serial);
        using var output = new MemoryStream();
        void Flush(bool force)
        {
            while (stream.PageOut(out var page, force))
            {
                output.Write(page.Header);
                output.Write(page.Body);
            }
        }
        stream.PacketIn(HeaderPacketBuilder.BuildInfoPacket(info));
        stream.PacketIn(HeaderPacketBuilder.BuildCommentsPacket(new Comments()));
        stream.PacketIn(HeaderPacketBuilder.BuildBooksPacket(info));
        // Audio starts on a fresh page, as the Vorbis spec requires.
        Flush(true);

        var state = ProcessingState.Create(info);
        const int Block = 1024;
        var frames = pcm.Samples.Length / pcm.Channels;
        var buffer = new float[pcm.Channels][];
        for (var channel = 0; channel < pcm.Channels; channel++)
            buffer[channel] = new float[Block];
        void Drain()
        {
            while (!stream.Finished && state.PacketOut(out var packet))
            {
                stream.PacketIn(packet);
                Flush(false);
            }
        }
        for (var start = 0; start < frames; start += Block)
        {
            var count = Math.Min(Block, frames - start);
            for (var frame = 0; frame < count; frame++)
                for (var channel = 0; channel < pcm.Channels; channel++)
                    buffer[channel][frame] = pcm.Samples[(start + frame) * pcm.Channels + channel] / 32768f;
            state.WriteData(buffer, count, 0);
            Drain();
        }
        state.WriteEndOfStream();
        Drain();
        Flush(true);
        return output.ToArray();
    }

    private static int Serial(byte[] source)
    {
        var hash = System.Security.Cryptography.SHA256.HashData(source);
        return BitConverter.ToInt32(hash, 0) & int.MaxValue;
    }
}
