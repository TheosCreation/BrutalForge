using System.Buffers.Binary;

namespace BrutalForge.Runtime.Audio;

public interface IVoiceCapture : IDisposable
{
    string Status { get; }
    bool Transmitting => false;
    void SetTransmitting(bool enabled);
    bool TryDequeue(out byte[] packet);
}

public interface IVoicePlayback : IAudioMonoStream, IDisposable
{
    void Receive(uint sequence, ReadOnlySpan<byte> opus);
}

public interface IVoiceChatFactory
{
    IVoiceCapture CreateCapture();
    IVoicePlayback CreatePlayback();
}

/// <summary>Voice codec and microphone provider installed by an engine plugin.</summary>
public static class VoiceChat
{
    public static IVoiceChatFactory? Factory { get; private set; }
    public static void Register(IVoiceChatFactory factory) => Factory = factory;
}

/// <summary>Small binary voice envelope. Servers replace speaker identity using the authenticated transport peer.</summary>
public static class VoicePacket
{
    public const int MaxPayload = 400;
    public static bool IsVoice(ReadOnlySpan<byte> data) => data.StartsWith("VOP1"u8);
    public static byte[] Encode(int speaker, uint sequence, ReadOnlySpan<byte> opus)
    {
        if (opus.Length is < 1 or > MaxPayload) throw new ArgumentOutOfRangeException(nameof(opus));
        var packet = new byte[12 + opus.Length];
        "VOP1"u8.CopyTo(packet);
        BinaryPrimitives.WriteInt32LittleEndian(packet.AsSpan(4), speaker);
        BinaryPrimitives.WriteUInt32LittleEndian(packet.AsSpan(8), sequence);
        opus.CopyTo(packet.AsSpan(12));
        return packet;
    }
    public static bool TryRead(ReadOnlySpan<byte> packet, out int speaker, out uint sequence)
    {
        speaker = 0; sequence = 0;
        if (!IsVoice(packet) || packet.Length is < 13 or > 12 + MaxPayload) return false;
        speaker = BinaryPrimitives.ReadInt32LittleEndian(packet[4..]);
        sequence = BinaryPrimitives.ReadUInt32LittleEndian(packet[8..]);
        return true;
    }
}
