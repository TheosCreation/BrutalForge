using BrutalForge.Runtime.Documents;
using BrutalForge.Runtime.Assets;
using BrutalForge.Runtime.Text;

namespace BrutalForge.Runtime.UI;

/// <summary>Game text translations read from the project's localization string tables, keyed by their English source text.</summary>
public sealed class GameLocalization
{
    private readonly Dictionary<string, Dictionary<string, string>> translations = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> composed = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Dictionary<string, string>> logical = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<string, string> localeNames = new(StringComparer.OrdinalIgnoreCase)
    {
        ["en"] = "English",
        ["ar"] = ArabicShaping.ToVisual("العربية"),
        ["bg"] = "Български",
        ["cs"] = "Čeština",
        ["da"] = "Dansk",
        ["de"] = "Deutsch",
        ["el"] = "Ελληνικά",
        ["es"] = "Español (España)",
        ["es-419"] = "Español (Latinoamérica)",
        ["fi"] = "Suomi",
        ["fr"] = "Français",
        ["hu"] = "Magyar",
        ["id"] = "Bahasa Indonesia",
        ["it"] = "Italiano",
        ["ja"] = "日本語",
        ["ko"] = "한국어",
        ["mi-NZ"] = "Te Reo Māori",
        ["ms"] = "Bahasa Melayu",
        ["nl"] = "Nederlands",
        ["no"] = "Norsk",
        ["pl"] = "Polski",
        ["pt-BR"] = "Português (Brasil)",
        ["pt-PT"] = "Português (Portugal)",
        ["ro"] = "Română",
        ["ru"] = "Русский",
        ["sv"] = "Svenska",
        ["th"] = "ไทย",
        ["tr"] = "Türkçe",
        ["uk"] = "Українська",
        ["vi"] = "Tiếng Việt",
        ["zh-Hans"] = "简体中文",
        ["zh-Hant"] = "繁體中文"
    };

    /// <summary>The selected locale code, such as <c>en</c> or <c>zh-Hans</c>.</summary>
    public string Locale { get; private set; } = "en";
    /// <summary>Changes whenever the selected locale changes, so cached translated text can be refreshed.</summary>
    public int Version { get; private set; }
    /// <summary>Every locale with a string table, English first.</summary>
    public IReadOnlyList<string> Locales
    {
        get;
    }
    /// <summary>The selected language's native name followed by its locale code.</summary>
    public string LanguageLabel => $"{DisplayName(Locale)} ({Locale})";

    /// <summary>The native name of a locale, or the code itself when it has no known name.</summary>
    public static string DisplayName(string locale) => localeNames.GetValueOrDefault(locale, locale);

    /// <summary>True for Chinese, Japanese and Korean locales, which need the CJK fallback font.</summary>
    public static bool IsCjk(string locale) => locale.StartsWith("zh", StringComparison.OrdinalIgnoreCase) ||
        locale.StartsWith("ja", StringComparison.OrdinalIgnoreCase) || locale.StartsWith("ko", StringComparison.OrdinalIgnoreCase);

    /// <summary>True for right-to-left locales, whose text is shaped and reordered when the table loads.</summary>
    public static bool IsRightToLeft(string locale) => locale.StartsWith("ar", StringComparison.OrdinalIgnoreCase);

    /// <summary>Reads every string table that uses the project's shared localization keys.</summary>
    public GameLocalization(GameAssetCatalog assets)
    {
        var sharedAsset = assets.Assets.Values.FirstOrDefault(asset => asset.Type == "Engine.Localization.Tables.SharedTableData");
        var sharedReference = sharedAsset?.Id;
        var sharedKeys = sharedAsset == null ? new Dictionary<long, string>() : ReadSharedKeys(assets.Resolve(sharedAsset.Path));
        var tables = new Dictionary<string, Dictionary<long, string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var table in assets.Assets.Values.Where(asset => asset.Type == "Engine.Localization.Tables.StringTable"))
        {
            var xml = GameAssetCatalog.ReadDocument(assets.Resolve(table.Path));
            var fields = Fields(xml);
            var locale = fields.GetValueOrDefault("m_LocaleId.m_Code");
            if (string.IsNullOrWhiteSpace(locale))
                continue;
            var reference = xml.Children("field").FirstOrDefault(field => (string?)field.Property("name") == "m_SharedData")?.Property("ref")?.Value;
            if (sharedReference != null && reference != sharedReference)
                continue;
            tables[locale] = ReadTableEntries(fields);
        }

        // Map English source text to each locale's text. Several keys can share one English text,
        // so the first key with a non-empty translation wins.
        var english = tables.GetValueOrDefault("en") ?? tables.Values.FirstOrDefault() ?? [];
        foreach (var (locale, entries) in tables)
        {
            var byText = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var (id, source) in english)
                if (sharedKeys.ContainsKey(id) && !string.IsNullOrEmpty(source) &&
                    entries.TryGetValue(id, out var value) && !string.IsNullOrEmpty(value))
                {
                    byText.TryAdd(source, IsRightToLeft(locale) ? ArabicShaping.ToVisual(value) : value);
                    if (IsRightToLeft(locale))
                        (logical.TryGetValue(locale, out var spoken) ? spoken : logical[locale] = new(StringComparer.Ordinal)).TryAdd(source, value);
                }
            translations[locale] = byText;
        }
        translations.TryAdd("en", []);
        Locales = translations.Keys.OrderBy(locale => locale == "en" ? 0 : 1).ThenBy(locale => locale, StringComparer.OrdinalIgnoreCase).ToArray();
    }

    /// <summary>
    /// Text to speak for an English source string: the translation in reading order. Right-to-left translations are
    /// stored reordered for drawing, so speech uses the original.
    /// </summary>
    public string SpeechText(string text)
    {
        if (!IsRightToLeft(Locale))
            return Translate(text);
        return logical.TryGetValue(Locale, out var map) && map.TryGetValue(text, out var value) ? value : text;
    }

    /// <summary>Selects a locale by code; unknown codes fall back to English.</summary>
    public void SetLocale(string locale)
    {
        Locale = Locales.FirstOrDefault(available => available.Equals(locale, StringComparison.OrdinalIgnoreCase)) ?? "en";
        composed.Clear();
        if (!translations.ContainsKey(Locale) && Locales.Count > 0)
            Locale = Locales[0];
        Version++;
    }

    /// <summary>Selects the next available locale and returns its code.</summary>
    public string CycleLocale()
    {
        var index = Locales.ToList().FindIndex(locale => locale.Equals(Locale, StringComparison.OrdinalIgnoreCase));
        Locale = Locales[(index + 1) % Locales.Count];
        composed.Clear();
        Version++;
        return Locale;
    }

    /// <summary>
    /// Returns the selected locale's text for an English source string, or the string itself when untranslated.
    /// Text with markup tags or several lines, such as <c>&lt;sprite name="Back"&gt; Back</c>, is translated run by run.
    /// </summary>
    public string Translate(string text)
    {
        if (!translations.TryGetValue(Locale, out var localized) || localized.Count == 0 || text.Length == 0)
            return text;
        if (localized.TryGetValue(text, out var value))
            return value;
        if (text.IndexOf('<') < 0 && text.IndexOf('\n') < 0)
            return text;
        if (composed.TryGetValue(text, out value))
            return value;
        if (composed.Count >= 1024)
            composed.Clear();
        return composed[text] = TranslateRuns(text, localized);
    }

    private static string TranslateRuns(string text, Dictionary<string, string> localized)
    {
        var result = new System.Text.StringBuilder(text.Length);
        var start = 0;
        for (var i = 0; i <= text.Length; i++)
        {
            var tagEnd = i < text.Length && text[i] == '<' ? text.IndexOf('>', i) : -1;
            if (i < text.Length && text[i] != '\n' && tagEnd < 0)
                continue;
            AppendRun(result, text.AsSpan(start, i - start), localized);
            if (i == text.Length)
                break;
            var end = tagEnd >= 0 ? tagEnd + 1 : i + 1;
            result.Append(text, i, end - i);
            i = end - 1;
            start = end;
        }
        return result.ToString();
    }

    private static void AppendRun(System.Text.StringBuilder result, ReadOnlySpan<char> run, Dictionary<string, string> localized)
    {
        var trimmed = run.Trim();
        if (trimmed.Length == 0)
        {
            result.Append(run);
            return;
        }
        var lead = run.Length - run.TrimStart().Length;
        result.Append(run[..lead]);
        var source = trimmed.ToString();
        result.Append(localized.GetValueOrDefault(source, source));
        result.Append(run[(lead + trimmed.Length)..]);
    }

    private static Dictionary<long, string> ReadSharedKeys(string path)
    {
        var result = new Dictionary<long, string>();
        var fields = Fields(GameAssetCatalog.ReadDocument(path));
        for (var index = 0; fields.ContainsKey($"m_Entries.Array.data[{index}].m_Id"); index++)
        {
            var prefix = $"m_Entries.Array.data[{index}]";
            if (!long.TryParse(fields[prefix + ".m_Id"], out var id) || !fields.TryGetValue(prefix + ".m_Key", out var key))
                throw new InvalidDataException($"Invalid localization shared-table entry at index {index}.");
            result[id] = key;
        }
        return result;
    }

    private static Dictionary<long, string> ReadTableEntries(IReadOnlyDictionary<string, string> fields)
    {
        var result = new Dictionary<long, string>();
        for (var index = 0; fields.ContainsKey($"m_TableData.Array.data[{index}].m_Id"); index++)
        {
            var prefix = $"m_TableData.Array.data[{index}]";
            if (!long.TryParse(fields[prefix + ".m_Id"], out var id))
                throw new InvalidDataException($"Invalid localization table entry ID at index {index}.");
            if (fields.TryGetValue(prefix + ".m_Localized", out var value))
                result[id] = value;
        }
        return result;
    }

    private static Dictionary<string, string> Fields(AssetNode xml) => xml.Children("field")
        .Where(field => field.Property("name") != null)
        .ToDictionary(field => (string)field.Property("name")!, field => field.Value, StringComparer.Ordinal);
}
