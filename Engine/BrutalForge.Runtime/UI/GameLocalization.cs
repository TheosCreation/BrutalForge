using BrutalForge.Runtime.Documents;
using BrutalForge.Runtime.Assets;

namespace BrutalForge.Runtime.UI;

public sealed class GameLocalization
{
    private readonly Dictionary<string, Dictionary<string, string>> translations = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> englishKeysByText = new(StringComparer.Ordinal);
    private static readonly Dictionary<string, string> localeNames = new(StringComparer.OrdinalIgnoreCase)
    {
        ["en"] = "English",
        ["mi-NZ"] = "Te Reo Māori",
        ["ru"] = "Русский",
        ["zh-Hans"] = "简体中文"
    };

    public string Locale { get; private set; } = "en";
    public IReadOnlyList<string> Locales
    {
        get;
    }
    public string LanguageLabel => $"{localeNames.GetValueOrDefault(Locale, Locale)} ({Locale})";

    public GameLocalization(GameAssetCatalog assets)
    {
        var sharedAsset = assets.Assets.Values.FirstOrDefault(asset => asset.Type == "Engine.Localization.Tables.SharedTableData");
        var sharedReference = sharedAsset?.Id;
        var sharedKeys = sharedAsset == null ? new Dictionary<long, string>() : ReadSharedKeys(assets.Resolve(sharedAsset.Path));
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
            var entries = ReadTableEntries(fields);
            var byKey = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var (id, value) in entries)
                if (sharedKeys.TryGetValue(id, out var key))
                    byKey[key] = value;
            translations[locale] = byKey;
        }

        if (!translations.ContainsKey("en") && translations.Count > 0)
            translations["en"] = translations.Values.First();
        foreach (var (key, text) in translations.GetValueOrDefault("en") ?? [])
            englishKeysByText.TryAdd(text, key);
        Locales = translations.Keys.OrderBy(locale => locale == "en" ? 0 : 1).ThenBy(locale => locale, StringComparer.OrdinalIgnoreCase).ToArray();
        if (Locales.Count == 0)
            Locales = ["en"];
    }

    public void SetLocale(string locale)
    {
        Locale = Locales.FirstOrDefault(available => available.Equals(locale, StringComparison.OrdinalIgnoreCase)) ?? "en";
        if (!translations.ContainsKey(Locale) && Locales.Count > 0)
            Locale = Locales[0];
    }

    public string CycleLocale()
    {
        var index = Locales.ToList().FindIndex(locale => locale.Equals(Locale, StringComparison.OrdinalIgnoreCase));
        Locale = Locales[(index + 1) % Locales.Count];
        return Locale;
    }

    public string Translate(string text)
    {
        return translations.TryGetValue(Locale, out var localized) && englishKeysByText.TryGetValue(text, out var key)
            ? localized.GetValueOrDefault(key, text)
            : text;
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
