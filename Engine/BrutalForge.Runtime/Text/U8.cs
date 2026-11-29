using Brutal.Strings;

namespace BrutalForge.Runtime.Text;

public static class U8
{
    [ThreadStatic] private static byte[]? buf;

    // Valid until the next call on this thread. Use caller-owned storage for multiple arguments.
    public static ReadOnlySpan<byte> Get(string s)
    {
        var need = Utf8.GetMaxByteCount(s.Length);
        if (buf == null || need > buf.Length)
            buf = new byte[Math.Max(256, need)];
        return Get(s.AsSpan(), buf);
    }

    // Includes the native null terminator. Storage belongs to the caller and can be reused after consumption.
    public static ReadOnlySpan<byte> Get(ReadOnlySpan<char> text, Span<byte> destination)
    {
        if (destination.IsEmpty || !Utf8.TryGetBytes(text, destination[..^1], out var written))
            throw new ArgumentException("UTF-8 storage must include room for a null terminator.", nameof(destination));
        destination[written] = 0;
        return destination[..(written + 1)];
    }
}
