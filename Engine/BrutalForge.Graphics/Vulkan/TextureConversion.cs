using System.Runtime.CompilerServices;
using Brutal.Numerics;
using Brutal.VulkanApi;

namespace BrutalForge.Graphics.Vulkan;

/// <summary>
/// Converts pixel data between OpenGL's client layouts (channels and component type, as passed to TexImage or asked of
/// ReadPixels) and Vulkan image formats. Matching layouts are copied row by row; others go through floats (or integers
/// for integer formats) texel by texel.
/// </summary>
internal static unsafe class TextureConversion
{
    /// <summary>Bytes per texel of a (non-compressed) Vulkan format.</summary>
    public static int TexelSize(VkFormat format) => format switch
    {
        VkFormat.R8UNorm or VkFormat.R8UInt or VkFormat.R8SInt => 1,
        VkFormat.R8G8UNorm or VkFormat.R16SFloat or VkFormat.D16UNorm => 2,
        VkFormat.R16G16B16A16SFloat or VkFormat.R32G32SFloat or VkFormat.R32G32UInt or VkFormat.D32SFloatS8UInt => 8,
        VkFormat.R32G32B32A32SFloat or VkFormat.R32G32B32A32UInt or VkFormat.R32G32B32A32SInt => 16,
        _ => 4
    };

    private static int Channels(PixelLayout layout) => layout switch
    {
        PixelLayout.Red or PixelLayout.RedInteger or PixelLayout.Depth => 1,
        PixelLayout.Rg or PixelLayout.RgInteger or PixelLayout.DepthStencil => 2,
        PixelLayout.Rgb => 3,
        _ => 4
    };

    /// <summary>Bytes per pixel of client data.</summary>
    public static int SourceTexelSize(PixelLayout layout, PixelType type)
        => type == PixelType.UnsignedInt24x8 ? 4 : Channels(layout) * VulkanGpu.TypeSize(type);

    private static bool Integer(PixelLayout layout) => layout is PixelLayout.RedInteger or PixelLayout.RgInteger or PixelLayout.RgbaInteger;

    /// <summary>Whether client data in this layout is byte-for-byte the image format's texel.</summary>
    private static bool Same(PixelLayout layout, PixelType type, VkFormat format) => (layout, type, format) switch
    {
        (PixelLayout.Rgba, PixelType.UnsignedByte, VkFormat.R8G8B8A8UNorm or VkFormat.R8G8B8A8SRGB) => true,
        (PixelLayout.Bgra, PixelType.UnsignedByte, VkFormat.B8G8R8A8UNorm or VkFormat.B8G8R8A8SRGB) => true,
        (PixelLayout.Rgba, PixelType.HalfFloat, VkFormat.R16G16B16A16SFloat) => true,
        (PixelLayout.Rgba, PixelType.Float, VkFormat.R32G32B32A32SFloat) => true,
        (PixelLayout.Red, PixelType.UnsignedByte, VkFormat.R8UNorm) => true,
        (PixelLayout.Rg, PixelType.UnsignedByte, VkFormat.R8G8UNorm) => true,
        (PixelLayout.Red, PixelType.Float, VkFormat.R32SFloat) => true,
        (PixelLayout.Red, PixelType.HalfFloat, VkFormat.R16SFloat) => true,
        (PixelLayout.Rg, PixelType.Float, VkFormat.R32G32SFloat) => true,
        (PixelLayout.Rg, PixelType.HalfFloat, VkFormat.R16G16SFloat) => true,
        (PixelLayout.RedInteger, PixelType.UnsignedInt, VkFormat.R32UInt) => true,
        (PixelLayout.RedInteger, PixelType.Int, VkFormat.R32SInt) => true,
        (PixelLayout.RgInteger, PixelType.UnsignedInt, VkFormat.R32G32UInt) => true,
        (PixelLayout.RgbaInteger, PixelType.UnsignedByte, VkFormat.R8G8B8A8UInt) => true,
        (PixelLayout.RgbaInteger, PixelType.UnsignedInt, VkFormat.R32G32B32A32UInt) => true,
        (PixelLayout.Depth, PixelType.Float, VkFormat.D32SFloat) => true,
        (PixelLayout.Depth, PixelType.UnsignedShort, VkFormat.D16UNorm) => true,
        _ => false
    };

    /// <summary>Converts <paramref name="height"/> rows of client data (rows <paramref name="sourceRow"/> bytes apart)
    /// into tightly packed texels of <paramref name="format"/>.</summary>
    public static void ToImage(byte* source, int sourceRow, PixelLayout layout, PixelType type, byte* destination, int width, int height, VkFormat format)
    {
        var texel = TexelSize(format);
        var row = width * texel;
        if (Same(layout, type, format))
        {
            for (var y = 0; y < height; y++)
                Buffer.MemoryCopy(source + (long)y * sourceRow, destination + (long)y * row, row, row);
            return;
        }
        var sourceTexel = SourceTexelSize(layout, type);
        for (var y = 0; y < height; y++)
        {
            var from = source + (long)y * sourceRow;
            var to = destination + (long)y * row;
            for (var x = 0; x < width; x++)
                Encode(format, to + x * texel, Decode(layout, type, from + x * sourceTexel));
        }
    }

    /// <summary>Converts tightly packed texels of <paramref name="format"/> into client data rows <paramref name="destinationRow"/> apart.</summary>
    public static void FromImage(byte* source, int width, int height, VkFormat format, byte* destination, int destinationRow, PixelLayout layout, PixelType type)
    {
        var texel = TexelSize(format);
        var row = width * texel;
        if (Same(layout, type, format))
        {
            for (var y = 0; y < height; y++)
                Buffer.MemoryCopy(source + (long)y * row, destination + (long)y * destinationRow, row, row);
            return;
        }
        var destinationTexel = SourceTexelSize(layout, type);
        for (var y = 0; y < height; y++)
        {
            var from = source + (long)y * row;
            var to = destination + (long)y * destinationRow;
            if (FastRow(from, format, to, layout, type, width))
                continue;
            for (var x = 0; x < width; x++)
                Write(layout, type, to + x * destinationTexel, Read(format, from + x * texel));
        }
    }

    /// <summary>The common readbacks (HDR targets and BGRA to RGBA bytes or floats) without the generic per-texel path.</summary>
    private static bool FastRow(byte* from, VkFormat format, byte* to, PixelLayout layout, PixelType type, int width)
    {
        if (layout != PixelLayout.Rgba)
            return false;
        switch (format, type)
        {
            case (VkFormat.R16G16B16A16SFloat, PixelType.UnsignedByte):
            {
                var half = (Half*)from;
                for (var i = 0; i < width * 4; i++)
                    to[i] = Unorm8((float)half[i]);
                return true;
            }
            case (VkFormat.R16G16B16A16SFloat, PixelType.Float):
            {
                var half = (Half*)from;
                var floats = (float*)to;
                for (var i = 0; i < width * 4; i++)
                    floats[i] = (float)half[i];
                return true;
            }
            case (VkFormat.R32G32B32A32SFloat, PixelType.UnsignedByte):
            {
                var floats = (float*)from;
                for (var i = 0; i < width * 4; i++)
                    to[i] = Unorm8(floats[i]);
                return true;
            }
            case (VkFormat.R8G8B8A8UNorm or VkFormat.R8G8B8A8SRGB, PixelType.Float):
            {
                var floats = (float*)to;
                for (var i = 0; i < width * 4; i++)
                    floats[i] = from[i] / 255f;
                return true;
            }
            case (VkFormat.B8G8R8A8UNorm or VkFormat.B8G8R8A8SRGB, PixelType.UnsignedByte):
                for (var i = 0; i < width; i++)
                {
                    to[i * 4] = from[i * 4 + 2];
                    to[i * 4 + 1] = from[i * 4 + 1];
                    to[i * 4 + 2] = from[i * 4];
                    to[i * 4 + 3] = from[i * 4 + 3];
                }
                return true;
            default:
                return false;
        }
    }

    // Texels travel as float4; integer formats keep their values exactly in the floats' range that matters (< 2^24).

    private static float Component(PixelType type, byte* at, int index, bool normalized) => type switch
    {
        PixelType.UnsignedByte => normalized ? at[index] / 255f : at[index],
        PixelType.Byte => normalized ? Math.Max(-1, ((sbyte*)at)[index] / 127f) : ((sbyte*)at)[index],
        PixelType.UnsignedShort => normalized ? ((ushort*)at)[index] / 65535f : ((ushort*)at)[index],
        PixelType.Short => normalized ? Math.Max(-1, ((short*)at)[index] / 32767f) : ((short*)at)[index],
        PixelType.UnsignedInt => normalized ? (float)(((uint*)at)[index] / 4294967295.0) : ((uint*)at)[index],
        PixelType.Int => ((int*)at)[index],
        PixelType.HalfFloat => (float)((Half*)at)[index],
        _ => ((float*)at)[index]
    };

    private static float4 Decode(PixelLayout layout, PixelType type, byte* at)
    {
        if (type == PixelType.UnsignedInt24x8)
            return new float4((*(uint*)at >> 8) / 16777215f, 0, 0, 1);
        var normalized = !Integer(layout);
        var channels = Channels(layout);
        var value = new float4(0, 0, 0, 1);
        for (var i = 0; i < channels; i++)
            value[i] = Component(type, at, i, normalized);
        if (layout == PixelLayout.Bgra)
            value = new float4(value.Z, value.Y, value.X, value.W);
        return value;
    }

    private static void Write(PixelLayout layout, PixelType type, byte* at, float4 value)
    {
        if (layout == PixelLayout.Bgra)
            value = new float4(value.Z, value.Y, value.X, value.W);
        var normalized = !Integer(layout);
        var channels = Channels(layout);
        for (var i = 0; i < channels; i++)
        {
            var v = value[i];
            switch (type)
            {
                case PixelType.UnsignedByte: at[i] = normalized ? (byte)Math.Clamp(MathF.Round(v * 255), 0, 255) : (byte)Math.Clamp(v, 0, 255); break;
                case PixelType.Byte: ((sbyte*)at)[i] = (sbyte)Math.Clamp(normalized ? MathF.Round(v * 127) : v, -128, 127); break;
                case PixelType.UnsignedShort: ((ushort*)at)[i] = (ushort)Math.Clamp(normalized ? MathF.Round(v * 65535) : v, 0, 65535); break;
                case PixelType.Short: ((short*)at)[i] = (short)Math.Clamp(normalized ? MathF.Round(v * 32767) : v, -32768, 32767); break;
                case PixelType.UnsignedInt: ((uint*)at)[i] = normalized ? (uint)Math.Clamp(Math.Round(v * 4294967295.0), 0, uint.MaxValue) : (uint)Math.Max(0, v); break;
                case PixelType.Int: ((int*)at)[i] = (int)v; break;
                case PixelType.HalfFloat: ((Half*)at)[i] = (Half)v; break;
                default: ((float*)at)[i] = v; break;
            }
        }
    }

    private static float4 Read(VkFormat format, byte* at) => format switch
    {
        VkFormat.R8G8B8A8UNorm or VkFormat.R8G8B8A8SRGB => new float4(at[0], at[1], at[2], at[3]) / 255f,
        VkFormat.B8G8R8A8UNorm or VkFormat.B8G8R8A8SRGB => new float4(at[2], at[1], at[0], at[3]) / 255f,
        VkFormat.R8UNorm => new float4(at[0] / 255f, 0, 0, 1),
        VkFormat.R8G8UNorm => new float4(at[0] / 255f, at[1] / 255f, 0, 1),
        VkFormat.R16SFloat => new float4((float)((Half*)at)[0], 0, 0, 1),
        VkFormat.R16G16SFloat => new float4((float)((Half*)at)[0], (float)((Half*)at)[1], 0, 1),
        VkFormat.R16G16B16A16SFloat => new float4((float)((Half*)at)[0], (float)((Half*)at)[1], (float)((Half*)at)[2], (float)((Half*)at)[3]),
        VkFormat.R32SFloat or VkFormat.D32SFloat or VkFormat.D32SFloatS8UInt => new float4(((float*)at)[0], 0, 0, 1),
        VkFormat.R32G32SFloat => new float4(((float*)at)[0], ((float*)at)[1], 0, 1),
        VkFormat.R32G32B32A32SFloat => new float4(((float*)at)[0], ((float*)at)[1], ((float*)at)[2], ((float*)at)[3]),
        VkFormat.R32UInt => new float4(((uint*)at)[0], 0, 0, 1),
        VkFormat.R32SInt => new float4(((int*)at)[0], 0, 0, 1),
        VkFormat.R32G32UInt => new float4(((uint*)at)[0], ((uint*)at)[1], 0, 1),
        VkFormat.R8G8B8A8UInt => new float4(at[0], at[1], at[2], at[3]),
        VkFormat.R32G32B32A32UInt => new float4(((uint*)at)[0], ((uint*)at)[1], ((uint*)at)[2], ((uint*)at)[3]),
        VkFormat.D16UNorm => new float4(((ushort*)at)[0] / 65535f, 0, 0, 1),
        // Depth aspect copies of D24 formats hold the depth in the low 24 bits.
        VkFormat.D24UNormS8UInt or VkFormat.X8D24UNormPack32 => new float4((((uint*)at)[0] & 0xFFFFFF) / 16777215f, 0, 0, 1),
        VkFormat.A2B10G10R10UNormPack32 => Unpack1010102(*(uint*)at),
        _ => new float4(at[0], at[1], at[2], at[3]) / 255f
    };

    private static float4 Unpack1010102(uint value) => new((value & 1023) / 1023f, ((value >> 10) & 1023) / 1023f, ((value >> 20) & 1023) / 1023f, (value >> 30) / 3f);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static byte Unorm8(float value) => value <= 0 ? (byte)0 : value >= 1 ? (byte)255 : (byte)(value * 255 + 0.5f);

    private static void Encode(VkFormat format, byte* at, float4 v)
    {
        switch (format)
        {
            case VkFormat.R8G8B8A8UNorm or VkFormat.R8G8B8A8SRGB:
                at[0] = Unorm8(v.X); at[1] = Unorm8(v.Y); at[2] = Unorm8(v.Z); at[3] = Unorm8(v.W); break;
            case VkFormat.B8G8R8A8UNorm or VkFormat.B8G8R8A8SRGB:
                at[0] = Unorm8(v.Z); at[1] = Unorm8(v.Y); at[2] = Unorm8(v.X); at[3] = Unorm8(v.W); break;
            case VkFormat.R8UNorm: at[0] = Unorm8(v.X); break;
            case VkFormat.R8G8UNorm: at[0] = Unorm8(v.X); at[1] = Unorm8(v.Y); break;
            case VkFormat.R16SFloat: ((Half*)at)[0] = (Half)v.X; break;
            case VkFormat.R16G16SFloat: ((Half*)at)[0] = (Half)v.X; ((Half*)at)[1] = (Half)v.Y; break;
            case VkFormat.R16G16B16A16SFloat:
                ((Half*)at)[0] = (Half)v.X; ((Half*)at)[1] = (Half)v.Y; ((Half*)at)[2] = (Half)v.Z; ((Half*)at)[3] = (Half)v.W; break;
            case VkFormat.R32SFloat or VkFormat.D32SFloat: ((float*)at)[0] = v.X; break;
            case VkFormat.R32G32SFloat: ((float*)at)[0] = v.X; ((float*)at)[1] = v.Y; break;
            case VkFormat.R32G32B32A32SFloat: *(float4*)at = v; break;
            case VkFormat.R32UInt: ((uint*)at)[0] = (uint)Math.Max(0, v.X); break;
            case VkFormat.R32SInt: ((int*)at)[0] = (int)v.X; break;
            case VkFormat.R32G32UInt: ((uint*)at)[0] = (uint)Math.Max(0, v.X); ((uint*)at)[1] = (uint)Math.Max(0, v.Y); break;
            case VkFormat.R8G8B8A8UInt: at[0] = (byte)v.X; at[1] = (byte)v.Y; at[2] = (byte)v.Z; at[3] = (byte)v.W; break;
            case VkFormat.R32G32B32A32UInt:
                ((uint*)at)[0] = (uint)v.X; ((uint*)at)[1] = (uint)v.Y; ((uint*)at)[2] = (uint)v.Z; ((uint*)at)[3] = (uint)v.W; break;
            case VkFormat.D16UNorm: ((ushort*)at)[0] = (ushort)Math.Clamp(MathF.Round(v.X * 65535), 0, 65535); break;
            case VkFormat.D24UNormS8UInt or VkFormat.X8D24UNormPack32: ((uint*)at)[0] = (uint)Math.Clamp(MathF.Round(v.X * 16777215), 0, 16777215); break;
            case VkFormat.A2B10G10R10UNormPack32:
                ((uint*)at)[0] = (uint)Math.Clamp(MathF.Round(v.X * 1023), 0, 1023) | (uint)Math.Clamp(MathF.Round(v.Y * 1023), 0, 1023) << 10
                    | (uint)Math.Clamp(MathF.Round(v.Z * 1023), 0, 1023) << 20 | (uint)Math.Clamp(MathF.Round(v.W * 3), 0, 3) << 30;
                break;
            default:
                at[0] = Unorm8(v.X); at[1] = Unorm8(v.Y); at[2] = Unorm8(v.Z); at[3] = Unorm8(v.W); break;
        }
    }
}
