using System.Globalization;
using Brutal.Numerics;

namespace BrutalForge.Runtime;

/// <summary>An RGBA colour with named presets, used by UI and rendering settings.</summary>
public readonly struct Color : IEquatable<Color>
{
    private readonly float4 value;

    public float R => value.X;
    public float G => value.Y;
    public float B => value.Z;
    public float A => value.W;

    public Color(float r, float g, float b, float a = 1)
        : this(new float4(r, g, b, a)) { }

    private Color(float4 value) => this.value = value;

    public static readonly Color Clear = new(0, 0, 0, 0);
    public static readonly Color Transparent = Clear;
    public static readonly Color White = new(1, 1, 1, 1);
    public static readonly Color Black = new(0, 0, 0, 1);
    public static readonly Color Red = new(1, 0, 0, 1);
    public static readonly Color Green = new(0, 1, 0, 1);
    public static readonly Color Blue = new(0, 0, 1, 1);
    public static readonly Color Yellow = new(1, 1, 0, 1);
    public static readonly Color Cyan = new(0, 1, 1, 1);
    public static readonly Color Aqua = Cyan;
    public static readonly Color Magenta = new(1, 0, 1, 1);
    public static readonly Color Fuchsia = Magenta;
    public static readonly Color Gray = new(.5f, .5f, .5f, 1);
    public static readonly Color Grey = Gray;

    // Exact normalized shades for UI defaults, independent of byte-channel rounding.
    public static readonly Color Gray10 = new(.1f, .1f, .1f, 1);
    public static readonly Color Gray20 = new(.2f, .2f, .2f, 1);
    public static readonly Color Gray30 = new(.3f, .3f, .3f, 1);
    public static readonly Color Gray40 = new(.4f, .4f, .4f, 1);
    public static readonly Color Gray50 = Gray;
    public static readonly Color Gray60 = new(.6f, .6f, .6f, 1);
    public static readonly Color Gray70 = new(.7f, .7f, .7f, 1);
    public static readonly Color Gray80 = new(.8f, .8f, .8f, 1);
    public static readonly Color Gray90 = new(.9f, .9f, .9f, 1);
    public static readonly Color Grey10 = Gray10;
    public static readonly Color Grey20 = Gray20;
    public static readonly Color Grey30 = Gray30;
    public static readonly Color Grey40 = Gray40;
    public static readonly Color Grey50 = Gray50;
    public static readonly Color Grey60 = Gray60;
    public static readonly Color Grey70 = Gray70;
    public static readonly Color Grey80 = Gray80;
    public static readonly Color Grey90 = Gray90;

    public static readonly Color WhiteSmoke = FromRgb(245, 245, 245);
    public static readonly Color Snow = FromRgb(255, 250, 250);
    public static readonly Color Ivory = FromRgb(255, 255, 240);
    public static readonly Color Gainsboro = FromRgb(220, 220, 220);
    public static readonly Color Silver = FromRgb(192, 192, 192);
    public static readonly Color LightGray = FromRgb(211, 211, 211);
    public static readonly Color DimGray = FromRgb(105, 105, 105);
    public static readonly Color DarkGray = FromRgb(64, 64, 64);
    public static readonly Color SlateGray = FromRgb(112, 128, 144);
    public static readonly Color LightSlateGray = FromRgb(119, 136, 153);
    public static readonly Color DarkSlateGray = FromRgb(47, 79, 79);
    public static readonly Color Orange = FromRgb(255, 165, 0);
    public static readonly Color DarkOrange = FromRgb(255, 140, 0);
    public static readonly Color OrangeRed = FromRgb(255, 69, 0);
    public static readonly Color Amber = FromRgb(255, 191, 0);
    public static readonly Color Gold = FromRgb(255, 215, 0);
    public static readonly Color Khaki = FromRgb(240, 230, 140);
    public static readonly Color Cream = FromRgb(255, 253, 208);
    public static readonly Color Beige = FromRgb(245, 245, 220);
    public static readonly Color Coral = FromRgb(255, 127, 80);
    public static readonly Color Salmon = FromRgb(250, 128, 114);
    public static readonly Color Tomato = FromRgb(255, 99, 71);
    public static readonly Color Crimson = FromRgb(220, 20, 60);
    public static readonly Color DarkRed = FromRgb(139, 0, 0);
    public static readonly Color Maroon = FromRgb(128, 0, 0);
    public static readonly Color Pink = FromRgb(255, 192, 203);
    public static readonly Color HotPink = FromRgb(255, 105, 180);
    public static readonly Color DeepPink = FromRgb(255, 20, 147);
    public static readonly Color Rose = FromRgb(255, 0, 127);
    public static readonly Color Purple = FromRgb(128, 0, 128);
    public static readonly Color Violet = FromRgb(238, 130, 238);
    public static readonly Color DarkViolet = FromRgb(148, 0, 211);
    public static readonly Color Indigo = FromRgb(75, 0, 130);
    public static readonly Color Lavender = FromRgb(230, 230, 250);
    public static readonly Color Plum = FromRgb(221, 160, 221);
    public static readonly Color Orchid = FromRgb(218, 112, 214);
    public static readonly Color Lime = FromRgb(0, 255, 0);
    public static readonly Color LimeGreen = FromRgb(50, 205, 50);
    public static readonly Color LawnGreen = FromRgb(124, 252, 0);
    public static readonly Color Chartreuse = FromRgb(127, 255, 0);
    public static readonly Color ForestGreen = FromRgb(34, 139, 34);
    public static readonly Color DarkGreen = FromRgb(0, 100, 0);
    public static readonly Color SeaGreen = FromRgb(46, 139, 87);
    public static readonly Color SpringGreen = FromRgb(0, 255, 127);
    public static readonly Color Olive = FromRgb(128, 128, 0);
    public static readonly Color Mint = FromRgb(152, 255, 152);
    public static readonly Color Aquamarine = FromRgb(127, 255, 212);
    public static readonly Color Turquoise = FromRgb(64, 224, 208);
    public static readonly Color Teal = FromRgb(0, 128, 128);
    public static readonly Color DarkCyan = FromRgb(0, 139, 139);
    public static readonly Color Azure = FromRgb(240, 255, 255);
    public static readonly Color SkyBlue = FromRgb(135, 206, 235);
    public static readonly Color LightBlue = FromRgb(173, 216, 230);
    public static readonly Color CornflowerBlue = FromRgb(100, 149, 237);
    public static readonly Color RoyalBlue = FromRgb(65, 105, 225);
    public static readonly Color DodgerBlue = FromRgb(30, 144, 255);
    public static readonly Color SteelBlue = FromRgb(70, 130, 180);
    public static readonly Color SlateBlue = FromRgb(106, 90, 205);
    public static readonly Color Navy = FromRgb(0, 0, 128);
    public static readonly Color MidnightBlue = FromRgb(25, 25, 112);
    public static readonly Color Wheat = FromRgb(245, 222, 179);
    public static readonly Color Tan = FromRgb(210, 180, 140);
    public static readonly Color Brown = FromRgb(165, 42, 42);
    public static readonly Color Chocolate = FromRgb(210, 105, 30);
    public static readonly Color Sienna = FromRgb(160, 82, 45);
    public static readonly Color SaddleBrown = FromRgb(139, 69, 19);
    public static readonly Color LightGrey = LightGray;
    public static readonly Color DimGrey = DimGray;
    public static readonly Color DarkGrey = DarkGray;
    public static readonly Color SlateGrey = SlateGray;
    public static readonly Color LightSlateGrey = LightSlateGray;
    public static readonly Color DarkSlateGrey = DarkSlateGray;

    /// <summary>Creates a colour from byte channels without applying a colour-space conversion.</summary>
    public static Color FromRgb(byte r, byte g, byte b, byte a = 255) => new(r / 255f, g / 255f, b / 255f, a / 255f);

    /// <summary>Returns the same RGB channels with a different opacity.</summary>
    public Color WithAlpha(float alpha) => new(R, G, B, alpha);

    public static implicit operator float4(Color c) => c.value;
    public static implicit operator Color(float4 v) => new(v);

    public static Color Lerp(Color a, Color b, float t) => new(float4.Lerp(a.value, b.value, t));

    public override string ToString() => FormattableString.Invariant($"{R:R} {G:R} {B:R} {A:R}");

    public static Color Parse(string text)
    {
        var parts = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 3)
            return White;
        float r = float.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var rv) ? rv : 0;
        float g = float.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var gv) ? gv : 0;
        float b = float.TryParse(parts[2], NumberStyles.Float, CultureInfo.InvariantCulture, out var bv) ? bv : 0;
        float a = parts.Length > 3 && float.TryParse(parts[3], NumberStyles.Float, CultureInfo.InvariantCulture, out var av) ? av : 1;
        return new(r, g, b, a);
    }

    public bool Equals(Color other) => value == other.value;
    public override bool Equals(object? obj) => obj is Color c && Equals(c);
    public override int GetHashCode() => value.GetHashCode();
    public static bool operator ==(Color a, Color b) => a.Equals(b);
    public static bool operator !=(Color a, Color b) => !a.Equals(b);
}
