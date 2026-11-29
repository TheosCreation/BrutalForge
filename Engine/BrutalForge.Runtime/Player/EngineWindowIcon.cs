using Brutal.GlfwApi;
using System.Buffers.Binary;
using BrutalForge.Runtime.Rendering;

namespace BrutalForge.Runtime.Player;

internal static class EngineWindowIcon
{
    public static unsafe void Apply(GlfwWindow window)
    {
        var image = Load();
        fixed (byte* pixels = image.Pixels)
            window.SetIcon(1, new GlfwImage { Width = image.Width, Height = image.Height, Pixels = pixels });
    }
    internal static TextureImage Load()
    {
        // Use the same bundled icon as the executable. RuntimeContent also works
        // when loose branding files are absent from the output directory.
        var bytes = RuntimeContent.Read("Branding/engine-icon.ico");
        int U16(int offset) => BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(offset, 2));
        int I32(int offset) => BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(offset, 4));
        if (bytes.Length < 6 || U16(0) != 0 || U16(2) != 1 || U16(4) == 0 || 6 + U16(4) * 16 > bytes.Length)
            throw new InvalidDataException("Invalid engine icon directory.");
        var entry = Enumerable.Range(0, U16(4)).Select(i => 6 + i * 16).MaxBy(i => (bytes[i] == 0 ? 256 : bytes[i]) * (bytes[i + 1] == 0 ? 256 : bytes[i + 1]));
        var width = bytes[entry] == 0 ? 256 : bytes[entry];
        var height = bytes[entry + 1] == 0 ? 256 : bytes[entry + 1];
        var length = I32(entry + 8);
        var start = I32(entry + 12);
        if (start < 0 || length < 40 || start > bytes.Length - length)
            throw new InvalidDataException("Invalid engine icon frame.");
        if (bytes.AsSpan(start, 8).SequenceEqual(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }))
            return TextureImage.Decode(bytes.AsSpan(start, length).ToArray());
        var header = I32(start);
        var pixelBytes = width * height * 4;
        var maskStride = (width + 31) / 32 * 4;
        if (header < 40 || header > length - pixelBytes || I32(start + 4) != width || I32(start + 8) != height * 2 || U16(start + 12) != 1 || U16(start + 14) != 32 || I32(start + 16) != 0)
            throw new InvalidDataException("Engine icon must contain an uncompressed 32-bit image.");
        var rgba = new byte[pixelBytes];
        var hasAlpha = false;
        for (var y = 0; y < height; y++)
        for (var x = 0; x < width; x++)
        {
            var source = start + header + ((height - 1 - y) * width + x) * 4;
            var target = (y * width + x) * 4;
            rgba[target] = bytes[source + 2];
            rgba[target + 1] = bytes[source + 1];
            rgba[target + 2] = bytes[source];
            rgba[target + 3] = bytes[source + 3];
            hasAlpha |= bytes[source + 3] != 0;
        }
        var mask = start + header + pixelBytes;
        var hasMask = header + pixelBytes + maskStride * height <= length;
        for (var y = 0; y < height; y++)
        for (var x = 0; x < width; x++)
        {
            var transparent = hasMask && (bytes[mask + (height - 1 - y) * maskStride + x / 8] & (0x80 >> (x % 8))) != 0;
            var alpha = (y * width + x) * 4 + 3;
            if (transparent)
                rgba[alpha] = 0;
            else if (!hasAlpha)
                rgba[alpha] = 255;
        }
        return new(width, height, rgba);
    }
}
