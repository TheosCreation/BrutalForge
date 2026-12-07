using System.Text;

namespace BrutalForge.Runtime.Text;

/// <summary>
/// Prepares right-to-left Arabic text for a left-to-right glyph renderer: letters take their contextual
/// presentation forms (Unicode Arabic Presentation Forms-B) and each line is reordered into visual order.
/// Markup tags (<c>&lt;sprite ...&gt;</c>) and value placeholders (<c>{name}</c>) stay intact as left-to-right runs.
/// </summary>
public static class ArabicShaping
{
    // Isolated, final, initial, medial forms per letter from U+0621; zero means the form does not exist.
    private static readonly ushort[,] forms =
    {
        { 0xFE80, 0, 0, 0 },                  // 0621 hamza
        { 0xFE81, 0xFE82, 0, 0 },             // 0622 alef with madda
        { 0xFE83, 0xFE84, 0, 0 },             // 0623 alef with hamza above
        { 0xFE85, 0xFE86, 0, 0 },             // 0624 waw with hamza
        { 0xFE87, 0xFE88, 0, 0 },             // 0625 alef with hamza below
        { 0xFE89, 0xFE8A, 0xFE8B, 0xFE8C },   // 0626 yeh with hamza
        { 0xFE8D, 0xFE8E, 0, 0 },             // 0627 alef
        { 0xFE8F, 0xFE90, 0xFE91, 0xFE92 },   // 0628 beh
        { 0xFE93, 0xFE94, 0, 0 },             // 0629 teh marbuta
        { 0xFE95, 0xFE96, 0xFE97, 0xFE98 },   // 062A teh
        { 0xFE99, 0xFE9A, 0xFE9B, 0xFE9C },   // 062B theh
        { 0xFE9D, 0xFE9E, 0xFE9F, 0xFEA0 },   // 062C jeem
        { 0xFEA1, 0xFEA2, 0xFEA3, 0xFEA4 },   // 062D hah
        { 0xFEA5, 0xFEA6, 0xFEA7, 0xFEA8 },   // 062E khah
        { 0xFEA9, 0xFEAA, 0, 0 },             // 062F dal
        { 0xFEAB, 0xFEAC, 0, 0 },             // 0630 thal
        { 0xFEAD, 0xFEAE, 0, 0 },             // 0631 reh
        { 0xFEAF, 0xFEB0, 0, 0 },             // 0632 zain
        { 0xFEB1, 0xFEB2, 0xFEB3, 0xFEB4 },   // 0633 seen
        { 0xFEB5, 0xFEB6, 0xFEB7, 0xFEB8 },   // 0634 sheen
        { 0xFEB9, 0xFEBA, 0xFEBB, 0xFEBC },   // 0635 sad
        { 0xFEBD, 0xFEBE, 0xFEBF, 0xFEC0 },   // 0636 dad
        { 0xFEC1, 0xFEC2, 0xFEC3, 0xFEC4 },   // 0637 tah
        { 0xFEC5, 0xFEC6, 0xFEC7, 0xFEC8 },   // 0638 zah
        { 0xFEC9, 0xFECA, 0xFECB, 0xFECC },   // 0639 ain
        { 0xFECD, 0xFECE, 0xFECF, 0xFED0 },   // 063A ghain
        { 0, 0, 0, 0 }, { 0, 0, 0, 0 }, { 0, 0, 0, 0 }, { 0, 0, 0, 0 }, { 0, 0, 0, 0 }, // 063B-063F
        { 0x0640, 0x0640, 0x0640, 0x0640 },   // 0640 tatweel
        { 0xFED1, 0xFED2, 0xFED3, 0xFED4 },   // 0641 feh
        { 0xFED5, 0xFED6, 0xFED7, 0xFED8 },   // 0642 qaf
        { 0xFED9, 0xFEDA, 0xFEDB, 0xFEDC },   // 0643 kaf
        { 0xFEDD, 0xFEDE, 0xFEDF, 0xFEE0 },   // 0644 lam
        { 0xFEE1, 0xFEE2, 0xFEE3, 0xFEE4 },   // 0645 meem
        { 0xFEE5, 0xFEE6, 0xFEE7, 0xFEE8 },   // 0646 noon
        { 0xFEE9, 0xFEEA, 0xFEEB, 0xFEEC },   // 0647 heh
        { 0xFEED, 0xFEEE, 0, 0 },             // 0648 waw
        { 0xFEEF, 0xFEF0, 0, 0 },             // 0649 alef maksura
        { 0xFEF1, 0xFEF2, 0xFEF3, 0xFEF4 },   // 064A yeh
    };

    /// <summary>True when the text contains Arabic letters that need shaping.</summary>
    public static bool ContainsArabic(string text)
    {
        foreach (var c in text)
            if (IsArabic(c))
                return true;
        return false;
    }

    /// <summary>Shapes Arabic letters and reorders every line of <paramref name="text"/> for left-to-right drawing.</summary>
    public static string ToVisual(string text)
    {
        if (!ContainsArabic(text))
            return text;
        var lines = text.Split('\n');
        for (var i = 0; i < lines.Length; i++)
            lines[i] = Reorder(Shape(lines[i]));
        return string.Join('\n', lines);
    }

    private static bool IsArabic(char c) => c is >= '؀' and <= 'ۿ' or >= 'ﭐ' and <= '﷿' or >= 'ﹰ' and <= '﻿';
    private static bool IsTransparent(char c) => c is >= 'ً' and <= 'ٟ' or 'ٰ';
    private static bool HasForms(char c) => c is >= 'ء' and <= 'ي' && forms[c - 0x0621, 0] != 0;
    private static bool JoinsForward(char c) => HasForms(c) && forms[c - 0x0621, 2] != 0;
    private static bool IsAlef(char c) => c is 'آ' or 'أ' or 'إ' or 'ا';

    private static int Neighbour(string text, int index, int step)
    {
        for (var i = index + step; i >= 0 && i < text.Length; i += step)
            if (!IsTransparent(text[i]))
                return i;
        return -1;
    }

    private static string Shape(string text)
    {
        var result = new StringBuilder(text.Length);
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (!HasForms(c))
            {
                result.Append(c);
                continue;
            }
            var previous = Neighbour(text, i, -1);
            var next = Neighbour(text, i, 1);
            var joinsPrevious = previous >= 0 && JoinsForward(text[previous]);
            if (c == 'ل' && next >= 0 && IsAlef(text[next]))
            {
                var ligature = text[next] switch { 'آ' => 0xFEF5, 'أ' => 0xFEF7, 'إ' => 0xFEF9, _ => 0xFEFB };
                result.Append((char)(ligature + (joinsPrevious ? 1 : 0)));
                for (var mark = i + 1; mark < next; mark++)
                    result.Append(text[mark]);
                i = next;
                continue;
            }
            var joinsNext = JoinsForward(c) && next >= 0 && HasForms(text[next]);
            var form = joinsPrevious ? joinsNext ? 3 : 1 : joinsNext ? 2 : 0;
            var shaped = forms[c - 0x0621, form];
            result.Append((char)(shaped != 0 ? shaped : forms[c - 0x0621, joinsPrevious ? 1 : 0]));
        }
        return result.ToString();
    }

    private enum Direction { Neutral, LeftToRight, RightToLeft }

    // A minimal right-to-left paragraph reorder: left-to-right runs (Latin, digits, tags, placeholders) keep their order,
    // everything else is mirrored, and the run order is reversed.
    private static string Reorder(string line)
    {
        var tokens = new List<(string Text, Direction Direction)>();
        for (var i = 0; i < line.Length;)
        {
            var c = line[i];
            var close = c == '<' ? line.IndexOf('>', i) : c == '{' ? line.IndexOf('}', i) : -1;
            if (close > i)
            {
                tokens.Add((line[i..(close + 1)], Direction.LeftToRight));
                i = close + 1;
                continue;
            }
            var start = i;
            if (IsArabic(c))
                while (i < line.Length && (IsArabic(line[i]) || IsTransparent(line[i])))
                    i++;
            else
                i++;
            var direction = IsArabic(c) ? Direction.RightToLeft : char.IsLetterOrDigit(c) ? Direction.LeftToRight : Direction.Neutral;
            tokens.Add((line[start..i], direction));
        }
        for (var i = 0; i < tokens.Count; i++)
        {
            if (tokens[i].Direction != Direction.Neutral)
                continue;
            var before = i - 1;
            while (before >= 0 && tokens[before].Direction == Direction.Neutral)
                before--;
            var after = i + 1;
            while (after < tokens.Count && tokens[after].Direction == Direction.Neutral)
                after++;
            var ltr = before >= 0 && after < tokens.Count &&
                tokens[before].Direction == Direction.LeftToRight && tokens[after].Direction == Direction.LeftToRight;
            tokens[i] = (tokens[i].Text, ltr ? Direction.LeftToRight : Direction.RightToLeft);
        }
        var result = new StringBuilder(line.Length);
        for (var end = tokens.Count; end > 0;)
        {
            var start = end - 1;
            var direction = tokens[start].Direction;
            while (start > 0 && tokens[start - 1].Direction == direction)
                start--;
            if (direction == Direction.LeftToRight)
                for (var i = start; i < end; i++)
                    result.Append(tokens[i].Text);
            else
                for (var i = end - 1; i >= start; i--)
                    AppendMirrored(result, tokens[i].Text);
            end = start;
        }
        return result.ToString();
    }

    // Reverses a right-to-left run, keeping combining marks after their base letter and mirroring brackets.
    private static void AppendMirrored(StringBuilder result, string text)
    {
        for (var end = text.Length; end > 0;)
        {
            var start = end - 1;
            while (start > 0 && IsTransparent(text[start]))
                start--;
            for (var i = start; i < end; i++)
                result.Append(text[i] switch { '(' => ')', ')' => '(', '[' => ']', ']' => '[', '«' => '»', '»' => '«', _ => text[i] });
            end = start;
        }
    }
}
