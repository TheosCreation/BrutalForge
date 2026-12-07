using System.Diagnostics;
using System.Text.Json;
using System.Text.RegularExpressions;
using Brutal.ImGuiApi;
using Brutal.Numerics;
using Brutal.Strings;
using BrutalForge.Runtime.Text;

namespace BrutalForge.Runtime.Accessibility;

/// <summary>One caption rule: sounds whose name matches <see cref="Match"/> show <see cref="Caption"/>.</summary>
/// <param name="Match">Sound cue id or audio file name (without extension); <c>*</c> matches any text. Music uses <c>Music:&lt;file name&gt;</c>.</param>
/// <param name="Caption">English caption text, translated by <see cref="SoundCaptions.Translate"/>.</param>
/// <param name="Cooldown">Seconds before the same caption may appear again.</param>
public sealed record SoundCaptionRule(string Match, string Caption, float Cooldown = 1.5f);

/// <summary>
/// Shows important non-speech sounds as on-screen text for players who are deaf or hard of hearing. The audio engine
/// reports every sound it starts; sounds matching a game's <see cref="SoundCaptionRule"/> appear at the bottom of the
/// screen with an arrow for the side they came from. Games load their rules with <see cref="LoadRules"/>.
/// </summary>
public static partial class SoundCaptions
{
    private sealed class Entry(string caption)
    {
        public readonly string Caption = caption;
        public string Arrow = "";
        public int Count = 1;
        public double Expires;
    }

    private static (Regex Pattern, SoundCaptionRule Rule)[] rules = [];
    private static readonly Dictionary<string, SoundCaptionRule?> matches = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<string, double> lastShown = new(StringComparer.Ordinal);
    private static readonly List<Entry> visible = [];
    private static readonly Lock gate = new();

    /// <summary>Whether captions are shown (a player option).</summary>
    public static bool Enabled { get; set; }
    /// <summary>Seconds a caption stays on screen.</summary>
    public static float Duration { get; set; } = 3.5f;
    /// <summary>Caption text size as a fraction of the screen height.</summary>
    public static float TextScale { get; set; } = .034f;
    /// <summary>Translates English caption text into the player's language. Defaults to no translation.</summary>
    public static Func<string, string> Translate { get; set; } = text => text;
    /// <summary>Font for captions; the default ImGui font when unset.</summary>
    public static ImFontPtr? Font { get; set; }
    /// <summary>Number of caption rules loaded.</summary>
    public static int RuleCount => rules.Length;

    private static double Now => Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency;

    /// <summary>Replaces the caption rules.</summary>
    public static void SetRules(IEnumerable<SoundCaptionRule> captionRules)
    {
        lock (gate)
        {
            rules = captionRules.Select(rule => (new Regex("^" + Regex.Escape(rule.Match).Replace("\\*", ".*") + "$",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant), rule)).ToArray();
            matches.Clear();
        }
    }

    /// <summary>Loads caption rules from a JSON array of <c>{ "match", "caption", "cooldown" }</c> objects; a missing file clears them.</summary>
    public static void LoadRules(string path)
    {
        if (!File.Exists(path))
        {
            SetRules([]);
            return;
        }
        var options = new JsonSerializerOptions { PropertyNameCaseInsensitive = true, ReadCommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };
        using var stream = File.OpenRead(path);
        var loaded = JsonSerializer.Deserialize<SoundCaptionRule[]>(stream, options) ?? [];
        SetRules(loaded.Where(rule => !string.IsNullOrWhiteSpace(rule.Match) && !string.IsNullOrWhiteSpace(rule.Caption)));
    }

    /// <summary>The caption rule for a sound name, or null when the sound is not captioned.</summary>
    public static SoundCaptionRule? Find(string sound)
    {
        lock (gate)
        {
            if (matches.TryGetValue(sound, out var cached))
                return cached;
            SoundCaptionRule? found = null;
            foreach (var (pattern, rule) in rules)
                if (pattern.IsMatch(sound))
                {
                    found = rule;
                    break;
                }
            if (matches.Count > 4096)
                matches.Clear();
            return matches[sound] = found;
        }
    }

    /// <summary>
    /// Reports a sound that started playing. <paramref name="sound"/> is a cue id or audio path; positional sounds pass
    /// their world position and the listener's position and forward direction so the caption can point at them.
    /// </summary>
    public static void Report(string? sound, float3? position = null, float3 listener = default, float3 forward = default)
    {
        if (!Enabled || string.IsNullOrEmpty(sound) || rules.Length == 0)
            return;
        var name = sound.StartsWith("Music:", StringComparison.Ordinal) ? "Music:" + SoundName(sound[6..])
            : sound.IndexOfAny(['/', '\\', '.']) >= 0 ? SoundName(sound) : sound;
        if (Find(name) is not { } rule)
            return;
        Show(rule.Caption, Direction(position, listener, forward), rule.Cooldown);
    }

    // Audio file name without its extension or the "_<guid>_<file id>" suffix imported assets carry.
    private static string SoundName(string path) => ImportSuffix().Replace(Path.GetFileNameWithoutExtension(path), "");

    [GeneratedRegex("_[0-9a-fA-F]{32}_[0-9]+$")]
    private static partial Regex ImportSuffix();

    /// <summary>Shows a caption directly, for game events that have no sound name. <paramref name="arrow"/> is "&lt;", "&gt;", "v" or empty.</summary>
    public static void Show(string caption, string arrow = "", float cooldown = 0)
    {
        if (!Enabled)
            return;
        var now = Now;
        lock (gate)
        {
            if (lastShown.TryGetValue(caption, out var shown) && now - shown < cooldown)
            {
                // Still on screen: refresh it instead of stacking duplicates.
                if (visible.Find(entry => entry.Caption == caption) is { } repeated)
                    repeated.Expires = now + Duration;
                return;
            }
            lastShown[caption] = now;
            var existing = visible.Find(entry => entry.Caption == caption);
            if (existing != null)
            {
                existing.Count++;
                existing.Arrow = arrow;
                existing.Expires = now + Duration;
                return;
            }
            visible.Add(new Entry(caption) { Arrow = arrow, Expires = now + Duration });
            if (visible.Count > 4)
                visible.RemoveAt(0);
        }
    }

    /// <summary>Removes every caption on screen.</summary>
    public static void Clear()
    {
        lock (gate)
            visible.Clear();
    }

    /// <summary>The captions currently on screen, oldest first.</summary>
    public static IReadOnlyList<string> Visible
    {
        get
        {
            lock (gate)
            {
                Expire(Now);
                return visible.Select(Line).ToArray();
            }
        }
    }

    // Left/right relative to where the listener faces; "v" for sounds behind.
    private static string Direction(float3? position, float3 listener, float3 forward)
    {
        if (position is not { } source || forward == default)
            return "";
        var offset = source - listener;
        offset.Y = 0;
        var facing = new float3(forward.X, 0, forward.Z);
        if (offset.LengthSquared() < 4 || facing.LengthSquared() < 1e-6f)
            return "";
        offset = float3.Normalize(offset);
        facing = float3.Normalize(facing);
        var ahead = float3.Dot(offset, facing);
        var side = facing.X * offset.Z - facing.Z * offset.X; // dot(offset, forward x up): positive is to the right
        if (ahead < -.5f)
            return "v";
        return MathF.Abs(side) < .35f ? "" : side > 0 ? ">" : "<";
    }

    private static string Line(Entry entry)
    {
        var text = "[" + Translate(entry.Caption) + "]" + (entry.Count > 1 ? $" x{entry.Count}" : "");
        return entry.Arrow switch
        {
            "<" => "< " + text,
            ">" => text + " >",
            "v" => "v " + text + " v",
            _ => text
        };
    }

    private static void Expire(double now)
    {
        visible.RemoveAll(entry => entry.Expires <= now);
        if (visible.Count == 0)
            lastShown.Clear();
    }

    /// <summary>Draws the captions above everything else, centred near the bottom of the screen.</summary>
    public static void Draw()
    {
        if (!Enabled)
            return;
        string[] lines;
        lock (gate)
        {
            Expire(Now);
            if (visible.Count == 0)
                return;
            lines = visible.Select(Line).ToArray();
        }
        var display = ImGui.GetIO().DisplaySize;
        var size = MathF.Max(14, display.Y * TextScale * UiAccessibility.TextScale);
        var font = Font ?? ImGui.GetFont();
        var drawList = ImGui.GetForegroundDrawList();
        var padding = size * .3f;
        var y = display.Y * .82f - lines.Length * (size + padding * 2);
        var background = new ImColor8(0, 0, 0, (byte)(UiAccessibility.HighContrast ? 245 : 190));
        var color = UiAccessibility.HighContrast ? new ImColor8(255, 230, 0) : new ImColor8(255, 255, 255);
        foreach (var line in lines)
        {
            ImGui.PushFont(font, size);
            var width = ImGui.CalcTextSize(U8.Get(line)).X;
            ImGui.PopFont();
            var x = (display.X - width) * .5f;
            drawList.AddRectFilled(new float2(x - padding * 2, y), new float2(x + width + padding * 2, y + size + padding * 2), background, padding);
            drawList.AddText(font, size, new float2(x, y + padding), color, U8.Get(line)[..^1]);
            y += size + padding * 3;
        }
    }
}
