using Brutal.TextureApi;
using StbLoader = Brutal.TextureApi.Stb.Loader;

namespace BrutalForge.Runtime.Rendering;

// Owns a copy of one 2D image. DDS data stays block-compressed for direct GPU upload.
public sealed record TextureImage(int Width, int Height, byte[] Pixels)
{
    public TextureFormat Format { get; init; } = TextureFormat.R8G8B8A8_UNorm;
    public bool IsCompressed => Format is TextureFormat.BC1Rgb_UNorm_Block or TextureFormat.BC1Rgba_UNorm_Block
        or TextureFormat.BC2_UNorm_Block or TextureFormat.BC3_UNorm_Block;
    /// <summary>Precomputed levels after <see cref="Pixels"/> (level 1 onward), e.g. from a cooked DDS. Empty when none were stored.</summary>
    public IReadOnlyList<byte[]> MipLevels { get; init; } = [];

    /// <summary>Magic of a build-cooked texture: "BFTZ", int32 DDS length, then the DDS as a zlib stream.</summary>
    public static ReadOnlySpan<byte> CookedMagic => "BFTZ"u8;

    public static TextureImage Decode(byte[] bytes)
    {
        if (bytes.AsSpan().StartsWith(CookedMagic))
            bytes = Inflate(bytes);
        var format = bytes.AsSpan().StartsWith("DDS "u8) ? TextureLoader.FormatType.Dds : TextureLoader.FormatType.Tga;
        if (format == TextureLoader.FormatType.Dds)
            ValidateDds(bytes);
        // The TGA hint selects STB, which recognizes PNG/JPEG/BMP/TGA/etc. from their contents.
        using var loaded = TextureLoader.LoadFromMemory(bytes, format, StbLoader.LoadSettings.ForceRgba8).Using();
        var image = loaded.Texture!;
        var extent = image.Extent;
        if (extent.X < 1 || extent.Y < 1 || extent.X > 8192 || extent.Y > 8192)
            throw new InvalidDataException("Texture dimensions must be between 1 and 8192 pixels.");
        if (image.IsCubemap || image.IsArray || extent.Z != 1)
            throw new NotSupportedException("Albedo materials require a single 2D texture.");
        var mips = new byte[Math.Max(0, image.LevelCount - 1)][];
        for (var level = 1; level < image.LevelCount; level++)
            mips[level - 1] = image.ImageData(level, 0, 0).ToArray();
        var result = new TextureImage(extent.X, extent.Y, image.ImageData(0, 0, 0).ToArray()) { Format = image.Format, MipLevels = mips };
        if (result.Format != TextureFormat.R8G8B8A8_UNorm && !result.IsCompressed)
            throw new NotSupportedException($"Unsupported albedo format: {image.Format}");
        return result;
    }

    private static byte[] Inflate(byte[] packed)
    {
        var length = packed.Length < 8 ? -1 : BitConverter.ToInt32(packed, 4);
        if (length is < 128 or > 512 * 1024 * 1024)
            throw new InvalidDataException("Invalid cooked texture header.");
        var dds = new byte[length];
        using (var zlib = new System.IO.Compression.ZLibStream(new MemoryStream(packed, 8, packed.Length - 8), System.IO.Compression.CompressionMode.Decompress))
            zlib.ReadExactly(dds);
        return dds;
    }

    private static void ValidateDds(byte[] bytes)
    {
        if (bytes.Length < 128 || BitConverter.ToInt32(bytes, 4) != 124 || BitConverter.ToInt32(bytes, 76) != 32 ||
            (BitConverter.ToInt32(bytes, 80) & 4) == 0)
            throw new InvalidDataException("Invalid DDS header.");
        var width = BitConverter.ToInt32(bytes, 16);
        var height = BitConverter.ToInt32(bytes, 12);
        if (width < 1 || height < 1 || width > 8192 || height > 8192)
            throw new InvalidDataException("Invalid DDS dimensions.");
        if (BitConverter.ToInt32(bytes, 28) is < 0 or > 32)
            throw new InvalidDataException("Invalid DDS mip count.");
        var code = System.Text.Encoding.ASCII.GetString(bytes, 84, 4);
        var blockSize = code switch
        {
            "DXT1" => 8,
            "DXT3" or "DXT5" => 16,
            _ => throw new NotSupportedException($"Unsupported DDS format: {code}")
        };
        if (bytes.Length - 128 < ((width + 3) / 4) * ((height + 3) / 4) * blockSize)
            throw new InvalidDataException("Truncated DDS image.");
    }

    public static TextureImage Checker()
    {
        var pixels = new byte[64 * 64 * 4];
        for (var y = 0; y < 64; y++)
        for (var x = 0; x < 64; x++)
        {
            var value = (byte)(((x / 8 + y / 8) & 1) == 0 ? 215 : 90);
            var i = (y * 64 + x) * 4;
            pixels[i] = pixels[i + 1] = pixels[i + 2] = value;
            pixels[i + 3] = 255;
        }
        return new(64, 64, pixels);
    }
}
