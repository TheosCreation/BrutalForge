using System.Text.RegularExpressions;
using BrutalForge.Runtime.Assets;
using BrutalForge.Runtime.Input;

namespace BrutalForge.Runtime.UI;

public readonly record struct InputSprite(string Texture, float X, float Y, float Width, float Height);

public sealed class InputSprites
{
    private readonly Dictionary<InputFamily, Dictionary<string, InputSprite>> families = [];
    public InputSprites(GameAssetCatalog assets)
    {
        foreach (var family in Enum.GetValues<InputFamily>())
        {
            var name = family switch
            {
                InputFamily.KeyboardMouse => "KBM_Sprites",
                InputFamily.GenericPad => "GenericPad_Sprites",
                InputFamily.PlayStation => "PS_Sprites",
                _ => family + "_Sprites"
            };
            var asset = assets.Assets.Values.FirstOrDefault(a => a.Name == name && a.Type == "TMPro.TMP_SpriteAsset");
            var sprites = new Dictionary<string, InputSprite>(StringComparer.Ordinal);
            families[family] = sprites;
            if (asset == null)
                continue;
            var data = new GameComponentData(GameAssetCatalog.ReadDocument(assets.Resolve(asset.Path)));
            var texture = data.Reference("spriteSheet");
            if (!assets.Assets.ContainsKey(texture))
                continue;
            var glyphs = new Dictionary<int, InputSprite>();
            for (var i = 0; i < data.Integer("m_GlyphTable.Array.size"); i++)
            {
                var key = $"m_GlyphTable.Array.data[{i}]";
                glyphs[data.Integer(key + ".m_Index")] = new(texture, data.Number(key + ".m_GlyphRect.m_X"), data.Number(key + ".m_GlyphRect.m_Y"), data.Number(key + ".m_GlyphRect.m_Width"), data.Number(key + ".m_GlyphRect.m_Height"));
            }
            for (var i = 0; i < data.Integer("m_SpriteCharacterTable.Array.size"); i++)
            {
                var key = $"m_SpriteCharacterTable.Array.data[{i}]";
                if (glyphs.TryGetValue(data.Integer(key + ".m_GlyphIndex"), out var glyph))
                    sprites[data.Text(key + ".m_Name")] = glyph;
            }
            // These original sheets use numbered names rather than semantic aliases.
            if (family == InputFamily.Steam)
            {
                Alias("A", 70);
                Alias("B", 54);
                Alias("Navigate", 27);
                Alias("RT", 11);
            }
            if (family == InputFamily.GenericPad)
            {
                Alias("South", 5);
                Alias("East", 2);
                Alias("Navigate", 10);
                Alias("RT", 19);
            }
            void Alias(string alias, int index)
            {
                if (glyphs.TryGetValue(index, out var glyph))
                    sprites[alias] = glyph;
            }
        }
    }
    public bool TryGet(InputFamily family, string name, out InputSprite sprite)
    {
        if (family == InputFamily.PlayStation)
            name = name switch { "A" or "South" => "Cross", "B" or "East" => "Circle", "X" or "West" => "Square", "Y" or "North" => "Triangle", _ => name };
        return families[family].TryGetValue(name, out sprite);
    }
    public static string Prompt(InputFamily family, string action) => (family, action) switch
    {
        (InputFamily.KeyboardMouse, "Submit") => "Key_Enter",
        (InputFamily.KeyboardMouse, "Back") => "Key_Escape",
        (InputFamily.KeyboardMouse, _) => "Key_Tab",
        (InputFamily.PlayStation, "Submit") => "Cross",
        (InputFamily.PlayStation, "Back") => "Circle",
        (InputFamily.PlayStation, _) => "DpadDown",
        (InputFamily.GenericPad, "Submit") => "South",
        (InputFamily.GenericPad, "Back") => "East",
        (InputFamily.GenericPad, _) => "Navigate",
        (_, "Submit") => "A",
        (_, "Back") => "B",
        (InputFamily.Steam, _) => "Navigate",
        _ => "DpadDown"
    };
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, (string Text, bool Sprite)[]> runCache = new(StringComparer.Ordinal), textRunCache = new(StringComparer.Ordinal);
    internal static (string Text, bool Sprite)[] Runs(string text) => Runs(text, true);
    /// <summary>Text and sprite runs; without <paramref name="sprites"/> (touch) the prompts and the spaces after them are left out.</summary>
    internal static (string Text, bool Sprite)[] Runs(string text, bool sprites)
    {
        var cache = sprites ? runCache : textRunCache;
        if (cache.TryGetValue(text, out var cached))
            return cached;
        if (cache.Count >= 512)
            cache.Clear();
        return sprites ? cache.GetOrAdd(text, static value => ParseRuns(value).ToArray())
            : cache.GetOrAdd(text, static value => TextRuns(ParseRuns(value)).ToArray());
    }
    private static IEnumerable<(string Text, bool Sprite)> TextRuns(IEnumerable<(string Text, bool Sprite)> runs)
    {
        var afterSprite = false;
        foreach (var run in runs)
        {
            if (run.Sprite)
            {
                afterSprite = true;
                continue;
            }
            var text = afterSprite ? run.Text.TrimStart() : run.Text;
            afterSprite = false;
            if (text.Length > 0)
                yield return (text, false);
        }
    }
    private static IEnumerable<(string Text, bool Sprite)> ParseRuns(string text)
    {
        var end = 0;
        foreach (Match tag in Regex.Matches(text, "<sprite name=\"([^\"]+)\">"))
        {
            if (tag.Index > end)
                yield return (text[end..tag.Index], false);
            yield return (tag.Groups[1].Value, true);
            end = tag.Index + tag.Length;
        }
        if (end < text.Length)
            yield return (text[end..], false);
    }
}
