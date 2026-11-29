using System.Buffers.Binary;

namespace BrutalForge.Runtime.Rendering;

/// <summary>
/// Build-time albedo cooking: RGBA image to a block-compressed DDS (BC1 when opaque, BC3 with alpha)
/// carrying a full mip chain, deflated into a <see cref="TextureImage.CookedMagic"/> container (raw BC data is
/// larger on disk than PNG). <see cref="TextureImage.Decode"/> recognizes the container by its magic, so packages
/// store it under the source file's path and every loader keeps working unchanged.
/// </summary>
public static class TextureCooker
{
    /// <summary>Minimum level-0 PSNR (dB) for colour and alpha. Images that compress worse keep their source file.</summary>
    public const double MinimumPsnr = 35;

    public sealed record Result(byte[]? Packaged, string Format, double Psnr, string? SkipReason);

    public static Result Cook(byte[] source)
    {
        TextureImage image;
        try
        {
            image = TextureImage.Decode(source);
        }
        catch (Exception e) when (e is InvalidDataException or NotSupportedException) { return new(null, "", 0, e.Message); }
        if (image.IsCompressed)
            return new(null, "", 0, "already block-compressed");
        var pixels = image.Pixels;
        var alpha = false;
        for (var i = 3; i < pixels.Length; i += 4)
            if (pixels[i] != 255) { alpha = true; break; }
        var levels = MipChain(image.Width, image.Height, pixels);
        var encoded = new byte[levels.Count][];
        for (var level = 0; level < levels.Count; level++)
        {
            var (w, h, data) = levels[level];
            encoded[level] = Encode(w, h, data, alpha);
        }
        var psnr = Psnr(image.Width, image.Height, pixels, Decompress(image.Width, image.Height, encoded[0], alpha));
        var format = alpha ? "BC3" : "BC1";
        if (psnr < MinimumPsnr)
            return new(null, format, psnr, $"{format} quality {psnr:0.0} dB is below {MinimumPsnr} dB");
        return new(Pack(WriteDds(image.Width, image.Height, alpha, encoded)), format, psnr, null);
    }

    // Box-filtered chain down to 1x1. Colour is averaged premultiplied so transparent texels do not bleed dark fringes.
    internal static List<(int Width, int Height, byte[] Pixels)> MipChain(int width, int height, byte[] pixels)
    {
        var levels = new List<(int, int, byte[])> { (width, height, pixels) };
        while (width > 1 || height > 1)
        {
            int nw = Math.Max(1, width / 2), nh = Math.Max(1, height / 2);
            var next = new byte[nw * nh * 4];
            for (var y = 0; y < nh; y++)
            for (var x = 0; x < nw; x++)
            {
                int r = 0, g = 0, b = 0, a = 0;
                for (var dy = 0; dy < 2; dy++)
                for (var dx = 0; dx < 2; dx++)
                {
                    var sx = Math.Min(width - 1, x * 2 + dx);
                    var sy = Math.Min(height - 1, y * 2 + dy);
                    var i = (sy * width + sx) * 4;
                    var pa = pixels[i + 3];
                    r += pixels[i] * pa; g += pixels[i + 1] * pa; b += pixels[i + 2] * pa; a += pa;
                }
                var o = (y * nw + x) * 4;
                if (a > 0)
                {
                    next[o] = (byte)((r + a / 2) / a);
                    next[o + 1] = (byte)((g + a / 2) / a);
                    next[o + 2] = (byte)((b + a / 2) / a);
                }
                next[o + 3] = (byte)((a + 2) / 4);
            }
            levels.Add((nw, nh, next));
            (width, height, pixels) = (nw, nh, next);
        }
        return levels;
    }

    internal static byte[] Encode(int width, int height, byte[] pixels, bool alpha)
    {
        int bw = (width + 3) / 4, bh = (height + 3) / 4, blockSize = alpha ? 16 : 8;
        var output = new byte[bw * bh * blockSize];
        Span<byte> block = stackalloc byte[64];
        for (var by = 0; by < bh; by++)
        for (var bx = 0; bx < bw; bx++)
        {
            // Edge blocks repeat the last row/column; the GPU ignores texels outside the image.
            for (var y = 0; y < 4; y++)
            for (var x = 0; x < 4; x++)
            {
                var s = (Math.Min(height - 1, by * 4 + y) * width + Math.Min(width - 1, bx * 4 + x)) * 4;
                pixels.AsSpan(s, 4).CopyTo(block[((y * 4 + x) * 4)..]);
            }
            var o = (by * bw + bx) * blockSize;
            if (alpha)
            {
                EncodeAlpha(block, output.AsSpan(o, 8));
                EncodeColor(block, output.AsSpan(o + 8, 8), true);
            }
            else
                EncodeColor(block, output.AsSpan(o, 8), false);
        }
        return output;
    }

    private static void EncodeAlpha(ReadOnlySpan<byte> block, Span<byte> output)
    {
        byte min = 255, max = 0;
        for (var i = 0; i < 16; i++)
        {
            var a = block[i * 4 + 3];
            min = Math.Min(min, a);
            max = Math.Max(max, a);
        }
        output[0] = max;
        output[1] = min;
        Span<int> palette = stackalloc int[8];
        palette[0] = max;
        palette[1] = min;
        for (var i = 1; i < 7; i++)
            palette[i + 1] = ((7 - i) * max + i * min + 3) / 7;
        ulong bits = 0;
        for (var i = 0; i < 16; i++)
        {
            var a = block[i * 4 + 3];
            var best = 0;
            for (var p = 1; p < 8; p++)
                if (Math.Abs(palette[p] - a) < Math.Abs(palette[best] - a))
                    best = p;
            bits |= (ulong)best << (i * 3);
        }
        for (var i = 0; i < 6; i++)
            output[2 + i] = (byte)(bits >> (i * 8));
    }

    // Principal-axis endpoint fit plus one least-squares refinement, keeping whichever has less error.
    // Four-colour mode only, so BC3 colour blocks decode identically on every GPU.
    private static void EncodeColor(ReadOnlySpan<byte> block, Span<byte> output, bool ignoreTransparent)
    {
        Span<float> colors = stackalloc float[48];
        var count = 0;
        for (var i = 0; i < 16; i++)
        {
            if (ignoreTransparent && block[i * 4 + 3] == 0)
                continue;
            colors[count * 3] = block[i * 4];
            colors[count * 3 + 1] = block[i * 4 + 1];
            colors[count * 3 + 2] = block[i * 4 + 2];
            count++;
        }
        if (count == 0)
        {
            output.Clear();
            return;
        }
        float mr = 0, mg = 0, mb = 0;
        for (var i = 0; i < count; i++) { mr += colors[i * 3]; mg += colors[i * 3 + 1]; mb += colors[i * 3 + 2]; }
        mr /= count; mg /= count; mb /= count;
        float crr = 0, crg = 0, crb = 0, cgg = 0, cgb = 0, cbb = 0;
        for (var i = 0; i < count; i++)
        {
            float r = colors[i * 3] - mr, g = colors[i * 3 + 1] - mg, b = colors[i * 3 + 2] - mb;
            crr += r * r; crg += r * g; crb += r * b; cgg += g * g; cgb += g * b; cbb += b * b;
        }
        // Start from the covariance row with the largest variance: a fixed (1,1,1) start is orthogonal
        // to anti-correlated pairs such as red/blue and would collapse both endpoints to one colour.
        float ar, ag, ab;
        if (crr >= cgg && crr >= cbb) (ar, ag, ab) = (crr, crg, crb);
        else if (cgg >= cbb) (ar, ag, ab) = (crg, cgg, cgb);
        else (ar, ag, ab) = (crb, cgb, cbb);
        for (var iteration = 0; iteration < 8; iteration++)
        {
            float nr = crr * ar + crg * ag + crb * ab, ng = crg * ar + cgg * ag + cgb * ab, nb = crb * ar + cgb * ag + cbb * ab;
            var length = MathF.Max(MathF.Abs(nr), MathF.Max(MathF.Abs(ng), MathF.Abs(nb)));
            if (length < 1e-6f) break;
            ar = nr / length; ag = ng / length; ab = nb / length;
        }
        float minT = float.MaxValue, maxT = float.MinValue;
        int minI = 0, maxI = 0;
        for (var i = 0; i < count; i++)
        {
            var t = (colors[i * 3] - mr) * ar + (colors[i * 3 + 1] - mg) * ag + (colors[i * 3 + 2] - mb) * ab;
            if (t < minT) { minT = t; minI = i; }
            if (t > maxT) { maxT = t; maxI = i; }
        }
        var c0 = Pack565(colors[maxI * 3], colors[maxI * 3 + 1], colors[maxI * 3 + 2]);
        var c1 = Pack565(colors[minI * 3], colors[minI * 3 + 1], colors[minI * 3 + 2]);
        Span<int> indices = stackalloc int[16];
        Span<int> candidate = stackalloc int[16];
        var error = Fit(block, ignoreTransparent, c0, c1, indices);
        void Try(ushort a, ushort b, ReadOnlySpan<byte> block, Span<int> indices, Span<int> candidate, ref ushort c0, ref ushort c1, ref long error)
        {
            var candidateError = Fit(block, ignoreTransparent, a, b, candidate);
            if (candidateError >= error)
                return;
            (c0, c1, error) = (a, b, candidateError);
            candidate.CopyTo(indices);
        }
        // Bounding-box corners catch blocks the principal axis fits poorly.
        float lr = 255, lg = 255, lb = 255, hr = 0, hg = 0, hb = 0;
        for (var i = 0; i < count; i++)
        {
            lr = MathF.Min(lr, colors[i * 3]); lg = MathF.Min(lg, colors[i * 3 + 1]); lb = MathF.Min(lb, colors[i * 3 + 2]);
            hr = MathF.Max(hr, colors[i * 3]); hg = MathF.Max(hg, colors[i * 3 + 1]); hb = MathF.Max(hb, colors[i * 3 + 2]);
        }
        Try(Pack565(hr, hg, hb), Pack565(lr, lg, lb), block, indices, candidate, ref c0, ref c1, ref error);
        if (Refine(block, ignoreTransparent, indices, out var r0, out var r1))
            Try(r0, r1, block, indices, candidate, ref c0, ref c1, ref error);
        if (c0 < c1)
        {
            (c0, c1) = (c1, c0);
            for (var i = 0; i < 16; i++)
                indices[i] = indices[i] switch { 0 => 1, 1 => 0, 2 => 3, _ => 2 };
        }
        if (c0 == c1)
            indices.Clear();
        BinaryPrimitives.WriteUInt16LittleEndian(output, c0);
        BinaryPrimitives.WriteUInt16LittleEndian(output[2..], c1);
        uint bits = 0;
        for (var i = 0; i < 16; i++)
            bits |= (uint)indices[i] << (i * 2);
        BinaryPrimitives.WriteUInt32LittleEndian(output[4..], bits);
    }

    // Picks the nearest four-colour palette entry for each texel; returns the summed squared error.
    private static long Fit(ReadOnlySpan<byte> block, bool ignoreTransparent, ushort c0, ushort c1, Span<int> indices)
    {
        Span<int> palette = stackalloc int[12];
        Palette(c0, c1, palette);
        long total = 0;
        for (var i = 0; i < 16; i++)
        {
            int r = block[i * 4], g = block[i * 4 + 1], b = block[i * 4 + 2];
            var best = 0;
            var bestError = int.MaxValue;
            for (var p = 0; p < 4; p++)
            {
                int dr = r - palette[p * 3], dg = g - palette[p * 3 + 1], db = b - palette[p * 3 + 2];
                var e = dr * dr + dg * dg + db * db;
                if (e < bestError) { bestError = e; best = p; }
            }
            indices[i] = best;
            if (!ignoreTransparent || block[i * 4 + 3] != 0)
                total += bestError;
        }
        return total;
    }

    // Least-squares endpoints for fixed indices (weights 1, 0, 2/3, 1/3 toward the first endpoint).
    private static bool Refine(ReadOnlySpan<byte> block, bool ignoreTransparent, ReadOnlySpan<int> indices, out ushort c0, out ushort c1)
    {
        ReadOnlySpan<float> weights = [1, 0, 2f / 3, 1f / 3];
        float aa = 0, bb = 0, ab = 0;
        Span<float> ax = stackalloc float[3];
        Span<float> bx = stackalloc float[3];
        ax.Clear(); bx.Clear();
        for (var i = 0; i < 16; i++)
        {
            if (ignoreTransparent && block[i * 4 + 3] == 0)
                continue;
            var a = weights[indices[i]];
            var b = 1 - a;
            aa += a * a; bb += b * b; ab += a * b;
            for (var c = 0; c < 3; c++)
            {
                ax[c] += a * block[i * 4 + c];
                bx[c] += b * block[i * 4 + c];
            }
        }
        var determinant = aa * bb - ab * ab;
        if (MathF.Abs(determinant) < 1e-6f)
        {
            c0 = c1 = 0;
            return false;
        }
        Span<float> e0 = stackalloc float[3];
        Span<float> e1 = stackalloc float[3];
        for (var c = 0; c < 3; c++)
        {
            e0[c] = (ax[c] * bb - bx[c] * ab) / determinant;
            e1[c] = (bx[c] * aa - ax[c] * ab) / determinant;
        }
        c0 = Pack565(e0[0], e0[1], e0[2]);
        c1 = Pack565(e1[0], e1[1], e1[2]);
        return true;
    }

    private static ushort Pack565(float r, float g, float b)
    {
        static int Q(float v, int max) => Math.Clamp((int)MathF.Round(Math.Clamp(v, 0, 255) * max / 255f), 0, max);
        return (ushort)((Q(r, 31) << 11) | (Q(g, 63) << 5) | Q(b, 31));
    }

    private static void Palette(ushort c0, ushort c1, Span<int> palette)
    {
        Unpack565(c0, palette);
        Unpack565(c1, palette[3..]);
        for (var c = 0; c < 3; c++)
        {
            palette[6 + c] = (2 * palette[c] + palette[3 + c]) / 3;
            palette[9 + c] = (palette[c] + 2 * palette[3 + c]) / 3;
        }
    }

    private static void Unpack565(ushort value, Span<int> rgb)
    {
        int r = value >> 11 & 31, g = value >> 5 & 63, b = value & 31;
        rgb[0] = r << 3 | r >> 2;
        rgb[1] = g << 2 | g >> 4;
        rgb[2] = b << 3 | b >> 2;
    }

    /// <summary>Reference BC1/BC3 decoder, used for the quality gate and by tests.</summary>
    public static byte[] Decompress(int width, int height, byte[] data, bool alpha)
    {
        var pixels = new byte[width * height * 4];
        int bw = (width + 3) / 4, bh = (height + 3) / 4, blockSize = alpha ? 16 : 8;
        Span<int> palette = stackalloc int[12];
        Span<int> alphas = stackalloc int[8];
        for (var by = 0; by < bh; by++)
        for (var bx = 0; bx < bw; bx++)
        {
            var block = data.AsSpan((by * bw + bx) * blockSize, blockSize);
            ulong alphaBits = 0;
            if (alpha)
            {
                alphas[0] = block[0];
                alphas[1] = block[1];
                if (block[0] > block[1])
                    for (var i = 1; i < 7; i++) alphas[i + 1] = ((7 - i) * block[0] + i * block[1] + 3) / 7;
                else
                {
                    for (var i = 1; i < 5; i++) alphas[i + 1] = ((5 - i) * block[0] + i * block[1] + 2) / 5;
                    alphas[6] = 0;
                    alphas[7] = 255;
                }
                for (var i = 0; i < 6; i++) alphaBits |= (ulong)block[2 + i] << (i * 8);
                block = block[8..];
            }
            var c0 = BinaryPrimitives.ReadUInt16LittleEndian(block);
            var c1 = BinaryPrimitives.ReadUInt16LittleEndian(block[2..]);
            var bits = BinaryPrimitives.ReadUInt32LittleEndian(block[4..]);
            Palette(c0, c1, palette);
            // BC1 switches to three colours plus transparent when c0 <= c1; BC3 colour blocks always use four.
            var punchThrough = !alpha && c0 <= c1;
            if (punchThrough)
                for (var c = 0; c < 3; c++)
                {
                    palette[6 + c] = (palette[c] + palette[3 + c]) / 2;
                    palette[9 + c] = 0;
                }
            for (var i = 0; i < 16; i++)
            {
                int x = bx * 4 + i % 4, y = by * 4 + i / 4;
                if (x >= width || y >= height)
                    continue;
                var index = (int)(bits >> (i * 2) & 3);
                var o = (y * width + x) * 4;
                pixels[o] = (byte)palette[index * 3];
                pixels[o + 1] = (byte)palette[index * 3 + 1];
                pixels[o + 2] = (byte)palette[index * 3 + 2];
                pixels[o + 3] = alpha ? (byte)alphas[(int)(alphaBits >> (i * 3) & 7)] : punchThrough && index == 3 ? (byte)0 : (byte)255;
            }
        }
        return pixels;
    }

    // Lowest of colour PSNR (over visible texels) and alpha PSNR.
    internal static double Psnr(int width, int height, byte[] expected, byte[] actual)
    {
        double color = 0, alpha = 0;
        long colorSamples = 0;
        for (var i = 0; i < width * height * 4; i += 4)
        {
            var da = expected[i + 3] - actual[i + 3];
            alpha += da * da;
            if (expected[i + 3] == 0)
                continue;
            for (var c = 0; c < 3; c++)
            {
                var d = expected[i + c] - actual[i + c];
                color += d * d;
            }
            colorSamples += 3;
        }
        static double ToPsnr(double squared, long samples) => samples == 0 || squared == 0 ? double.PositiveInfinity : 10 * Math.Log10(255.0 * 255.0 / (squared / samples));
        return Math.Min(ToPsnr(color, colorSamples), ToPsnr(alpha, width * height));
    }

    private static byte[] Pack(byte[] dds)
    {
        using var output = new MemoryStream();
        output.Write(TextureImage.CookedMagic);
        output.Write(BitConverter.GetBytes(dds.Length));
        using (var zlib = new System.IO.Compression.ZLibStream(output, System.IO.Compression.CompressionLevel.SmallestSize, true))
            zlib.Write(dds);
        return output.ToArray();
    }

    private static byte[] WriteDds(int width, int height, bool alpha, byte[][] levels)
    {
        var output = new byte[128 + levels.Sum(level => level.Length)];
        var header = output.AsSpan();
        "DDS "u8.CopyTo(header);
        BinaryPrimitives.WriteInt32LittleEndian(header[4..], 124);
        // CAPS | HEIGHT | WIDTH | PIXELFORMAT | MIPMAPCOUNT | LINEARSIZE
        BinaryPrimitives.WriteInt32LittleEndian(header[8..], 0x1 | 0x2 | 0x4 | 0x1000 | 0x20000 | 0x80000);
        BinaryPrimitives.WriteInt32LittleEndian(header[12..], height);
        BinaryPrimitives.WriteInt32LittleEndian(header[16..], width);
        BinaryPrimitives.WriteInt32LittleEndian(header[20..], levels[0].Length);
        BinaryPrimitives.WriteInt32LittleEndian(header[28..], levels.Length);
        BinaryPrimitives.WriteInt32LittleEndian(header[76..], 32);
        BinaryPrimitives.WriteInt32LittleEndian(header[80..], 0x4);
        (alpha ? "DXT5"u8 : "DXT1"u8).CopyTo(header[84..]);
        // TEXTURE | COMPLEX | MIPMAP
        BinaryPrimitives.WriteInt32LittleEndian(header[108..], 0x1000 | 0x8 | 0x400000);
        var offset = 128;
        foreach (var level in levels)
        {
            level.CopyTo(output, offset);
            offset += level.Length;
        }
        return output;
    }
}
