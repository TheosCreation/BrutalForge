using System.Buffers.Binary;

namespace BrutalForge.Runtime.Audio;

/// <summary>Audio Pcm.</summary>
/// <remarks>Full reference: <seealso href="file:///C:/Users/Theo/RiderProjects/HelloBrutal/.build/ScriptReference/BrutalForge.Runtime.Audio.AudioPcm.html">Open in Script Reference</seealso>.</remarks>
public sealed record AudioPcm(short[] Samples, int Channels, int SampleRate);
/// <summary>Audio Decoder.</summary>
/// <remarks>Full reference: <seealso href="file:///C:/Users/Theo/RiderProjects/HelloBrutal/.build/ScriptReference/BrutalForge.Runtime.Audio.AudioDecoder.html">Open in Script Reference</seealso>.</remarks>
public static class AudioDecoder
{
    public static AudioPcm Decode(byte[] bytes)
    {
        using var input = new MemoryStream(bytes, false);
        if (bytes.AsSpan().StartsWith("RIFF"u8))
            return Wave(bytes);
        if (bytes.AsSpan().StartsWith("OggS"u8))
        {
            using var vorbis = new NVorbis.VorbisReader(input, false);
            return Read(vorbis.Channels, vorbis.SampleRate, buffer => vorbis.ReadSamples(buffer, 0, buffer.Length));
        }
        var prepared = ShortMpeg(bytes);
        using var mpegInput = new MemoryStream(prepared.Bytes, false);
        using var mp3 = new NLayer.MpegFile(mpegInput);
        var decoded = Read(mp3.Channels, mp3.SampleRate, buffer => mp3.ReadSamples(buffer, 0, buffer.Length));
        return prepared.MaximumFrames is { } frames && decoded.Samples.Length > frames * mp3.Channels ? decoded with
        {
            Samples = decoded.Samples[..(frames * mp3.Channels)]
        } : decoded;
    }
    private static (byte[] Bytes, int? MaximumFrames) ShortMpeg(byte[] bytes)
    {
        // NLayer validates three consecutive frames. Very short clips (including
        // the imported EmptyClip) can contain only a Xing header and one frame.
        // Supply validation lookahead, then discard any duplicated audio samples.
        if (bytes.Length > 4096 || bytes.Length < 4)
            return (bytes, null);
        var offset = 0;
        var count = 0;
        var last = 0;
        var samplesPerFrame = 1152;
        var firstLength = 0;
        while (offset + 4 <= bytes.Length)
        {
            var header = BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(offset));
            var version = (header >> 19) & 3;
            var layer = (header >> 17) & 3;
            var bitrate = (int)(header >> 12) & 15;
            var frequency = (int)(header >> 10) & 3;
            if ((header & 0xFFE00000) != 0xFFE00000 || version == 1 || layer != 1 || bitrate is 0 or 15 || frequency == 3)
                return (bytes, null);
            int[] rates = version == 3 ? [0, 32, 40, 48, 56, 64, 80, 96, 112, 128, 160, 192, 224, 256, 320] : [0, 8, 16, 24, 32, 40, 48, 56, 64, 80, 96, 112, 128, 144, 160];
            var rate = new[] { 44100, 48000, 32000 }[frequency] / (version == 3 ? 1 : version == 2 ? 2 : 4);
            samplesPerFrame = version == 3 ? 1152 : 576;
            var length = (version == 3 ? 144000 : 72000) * rates[bitrate] / rate + (int)(header >> 9 & 1);
            if (length < 4 || offset + length > bytes.Length)
                return (bytes, null);
            if (count == 0)
                firstLength = length;
            last = offset;
            offset += length;
            count++;
        }
        if (offset != bytes.Length || count >= 3)
            return (bytes, null);
        var xing = bytes.AsSpan(0, firstLength).IndexOf("Xing"u8);
        var info = bytes.AsSpan(0, firstLength).IndexOf("Info"u8);
        var audioFrames = count - (xing is >= 4 and < 64 || info is >= 4 and < 64 ? 1 : 0);
        if (audioFrames <= 0)
            return (bytes, null);
        using var padded = new MemoryStream();
        padded.Write(bytes);
        for (var i = count; i < 4; i++)
            padded.Write(bytes.AsSpan(last));
        return (padded.ToArray(), audioFrames * samplesPerFrame);
    }
    private static AudioPcm Read(int channels, int rate, Func<float[], int> read)
    {
        if (channels is < 1 or > 2 || rate <= 0)
            throw new InvalidDataException("Only mono/stereo audio is supported.");
        var samples = new List<short>();
        var buffer = new float[16384];
        int count;
        while ((count = read(buffer)) > 0)
        {
            for (var i = 0; i < count; i++)
                samples.Add(Convert(buffer[i]));
            if (samples.Count > 48000 * 2 * 60 * 30)
                throw new InvalidDataException("Audio exceeds the 30-minute decode limit.");
        }
        return new(samples.ToArray(), channels, rate);
    }
    private static short Convert(float value) => (short)Math.Clamp((int)(float.IsFinite(value) ? Math.Clamp(value, -1, 1) * 32767 : 0), short.MinValue, short.MaxValue);
    private static AudioPcm Wave(byte[] bytes)
    {
        if (bytes.Length < 12 || !bytes.AsSpan(8, 4).SequenceEqual("WAVE"u8))
            throw new InvalidDataException("Invalid WAV header.");
        ReadOnlySpan<byte> format = default, data = default;
        for (var offset = 12; offset + 8 <= bytes.Length;)
        {
            var size = BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(offset + 4));
            // Some source exports write the whole file length as the data size.
            // Read the PCM available at EOF while keeping metadata parsing strict.
            if (size > bytes.Length - offset - 8 && bytes.AsSpan(offset, 4).SequenceEqual("data"u8))
                size = (uint)(bytes.Length - offset - 8);
            if (size > int.MaxValue || size > bytes.Length - offset - 8)
                throw new InvalidDataException("Truncated WAV chunk.");
            var payload = bytes.AsSpan(offset + 8, (int)size);
            if (bytes.AsSpan(offset, 4).SequenceEqual("fmt "u8))
                format = payload;
            if (bytes.AsSpan(offset, 4).SequenceEqual("data"u8))
                data = payload;
            offset = checked(offset + 8 + (int)size + ((int)size & 1));
        }
        if (format.Length < 16 || data.Length == 0)
            throw new InvalidDataException("Missing WAV format or sample data.");
        var encoding = BinaryPrimitives.ReadUInt16LittleEndian(format);
        var channels = BinaryPrimitives.ReadUInt16LittleEndian(format[2..]);
        var rate = BinaryPrimitives.ReadInt32LittleEndian(format[4..]);
        var bits = BinaryPrimitives.ReadUInt16LittleEndian(format[14..]);
        if (encoding == 65534 && format.Length >= 40)
            encoding = BinaryPrimitives.ReadUInt16LittleEndian(format[24..]);
        if (channels is < 1 or > 2 || rate <= 0 || (encoding != 1 && encoding != 3) || bits is not (8 or 16 or 24 or 32 or 64) || encoding == 3 && bits is not (32 or 64) || encoding == 1 && bits == 64)
            throw new InvalidDataException("Unsupported WAV encoding.");
        var stride = bits / 8;
        var samples = new short[data.Length / stride];
        for (var i = 0; i < samples.Length; i++)
        {
            var value = data[(i * stride)..];
            samples[i] = encoding == 3 ? Convert(bits == 32 ? BitConverter.Int32BitsToSingle(BinaryPrimitives.ReadInt32LittleEndian(value)) : (float)BitConverter.Int64BitsToDouble(BinaryPrimitives.ReadInt64LittleEndian(value))) : bits switch
            {
                8 => (short)((value[0] - 128) << 8),
                16 => BinaryPrimitives.ReadInt16LittleEndian(value),
                24 => (short)((value[0] | value[1] << 8 | (sbyte)value[2] << 16) >> 8),
                _ => (short)(BinaryPrimitives.ReadInt32LittleEndian(value) >> 16)
            };
        }
        if (samples.Length % channels != 0)
            throw new InvalidDataException("Incomplete WAV sample frame.");
        return new(samples, channels, rate);
    }
}
