using System.Runtime.InteropServices;
using Brutal.ImGuiApi;
using BrutalForge.Runtime.Assets;

namespace BrutalForge.Runtime.Text;

/// <summary>Im Gui Font Support.</summary>
/// <remarks>Full reference: <seealso href="file:///C:/Users/Theo/RiderProjects/HelloBrutal/.build/ScriptReference/BrutalForge.Runtime.Text.ImGuiFontSupport.html">Open in Script Reference</seealso>.</remarks>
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

    public static unsafe bool MergeCjkFallback(ImFontAtlasPtr atlas, string? fallbackFont, float size)
    {
        if (string.IsNullOrWhiteSpace(fallbackFont))
            return false;
        if (!File.Exists(fallbackFont))
            throw new FileNotFoundException("The CJK fallback font could not be found.", fallbackFont);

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
            atlas.AddFontFromFileTTF(U8.Get(fallbackFont), size, config, cjkRanges);
            return true;
        }
        finally { NativeMemory.Free(memory); }
    }
}
