using System.Runtime.InteropServices;
using Brutal.ImGuiApi;
using BrutalForge.Runtime.Assets;

namespace BrutalForge.Runtime.Text;

/// <summary>Im Gui Font Support.</summary>
/// <remarks>Full reference: <seealso href="https://deviousdevs.co.nz/brutalforge/reference/BrutalForge.Runtime.Text.ImGuiFontSupport.html">Open in Script Reference</seealso>.</remarks>
public static class ImGuiFontSupport
{
    private static readonly uint[] cjkRanges =
    [
        0x2000,0x206F,
        0x3000,0x30FF,
        0x31F0,0x31FF,
        0x3400,0x4DBF,
        0x4E00,0x9FFF,
        0xF900,0xFAFF,
        0xFF00,0xFFEF,
        0
    ];
    private static readonly uint[] hangulRanges = [0x1100,0x11FF, 0x3130,0x318F, 0xAC00,0xD7AF, 0];
    private static readonly uint[] arabicRanges = [0x0600,0x06FF, 0x0750,0x077F, 0xFB50,0xFDFF, 0xFE70,0xFEFF, 0];
    private static readonly uint[] thaiRanges = [0x0E00,0x0E7F, 0];

    // Bundled fallback fonts for scripts the main UI font lacks: font asset name, locale prefixes, glyph ranges.
    private static readonly (string Asset, string[] Locales, uint[] Ranges)[] scriptFonts =
    [
        ("NotoSansKR", ["ko"], hangulRanges),
        ("NotoSansArabic", ["ar"], arabicRanges),
        ("NotoSansThai", ["th"], thaiRanges)
    ];

    /// <summary>
    /// Merges the bundled Korean, Arabic and Thai fallback fonts into the last font added to <paramref name="atlas"/>
    /// when any of <paramref name="locales"/> needs them. <paramref name="merged"/> records fonts already merged.
    /// </summary>
    public static void MergeScriptFallbacks(ImFontAtlasPtr atlas, GameAssetCatalog assets, IEnumerable<string> locales, float size, ISet<string> merged)
    {
        foreach (var (assetName, prefixes, ranges) in scriptFonts)
        {
            if (merged.Contains(assetName) ||
                !locales.Any(locale => prefixes.Any(prefix => locale.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))))
                continue;
            var asset = assets.Assets.Values.FirstOrDefault(a => a.Type == "Engine.Font" && a.Name.Equals(assetName, StringComparison.OrdinalIgnoreCase));
            if (asset != null && MergeFallback(atlas, assets.Resolve(asset.Path), size, ranges))
                merged.Add(assetName);
        }
    }

    public static string? FindCjkFont(GameAssetCatalog? assets = null)
    {
        var bundled = assets?.Assets.Values.FirstOrDefault(asset => asset.Type == "Engine.Font" &&
            asset.Name.Equals("chinese.msyh", StringComparison.OrdinalIgnoreCase));
        if (bundled != null)
            return assets!.Resolve(bundled.Path);

        var windowsFonts = Environment.GetFolderPath(Environment.SpecialFolder.Fonts);
        return new[]
        {
            Path.Combine(windowsFonts,"msyh.ttc"),
            Path.Combine(windowsFonts,"msyh.ttf"),
            "/System/Library/Fonts/PingFang.ttc",
            "/usr/share/fonts/opentype/noto/NotoSansCJK-Regular.ttc",
            "/usr/share/fonts/truetype/noto/NotoSansCJK-Regular.ttc"
        }.FirstOrDefault(File.Exists);
    }

    public static bool MergeCjkFallback(ImFontAtlasPtr atlas, string? fallbackFont, float size) => MergeFallback(atlas, fallbackFont, size, cjkRanges);

    private static unsafe bool MergeFallback(ImFontAtlasPtr atlas, string? fallbackFont, float size, uint[] ranges)
    {
        if (string.IsNullOrWhiteSpace(fallbackFont))
            return false;
        if (!File.Exists(fallbackFont))
            throw new FileNotFoundException("A fallback font could not be found.", fallbackFont);

        var memory = NativeMemory.AllocZeroed((nuint)sizeof(ImFontConfig));
        if (memory == null)
            throw new OutOfMemoryException("Could not allocate the ImGui font configuration.");
        try
        {
            var config = new ImFontConfigPtr((ImFontConfig*)memory);
            config.MergeMode = true;
            config.SizePixels = size;
            config.GlyphMaxAdvanceX = float.MaxValue;
            config.RasterizerMultiply = 1;
            config.RasterizerDensity = 1;
            config.OversampleH = 2;
            config.OversampleV = 1;
            atlas.AddFontFromFileTTF(U8.Get(fallbackFont), size, config, ranges);
            return true;
        }
        finally { NativeMemory.Free(memory); }
    }
}
