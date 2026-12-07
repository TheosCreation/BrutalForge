using Brutal.Numerics;
using BrutalForge.Runtime.Assets;
using BrutalForge.Runtime.Events;
using BrutalForge.Runtime.Input;
using System.Globalization;
using System.Text.RegularExpressions;

namespace BrutalForge.Runtime.UI;

// Game code supplies values and actions, never screen coordinates or artwork.
public sealed class UiModel
{
    public Dictionary<string, object?> Values { get; } = [];
    public Dictionary<string, float3> Scales { get; } = [];
    private Dictionary<string, float2>? offsets;
    private Dictionary<string, float>? rotations;
    public Dictionary<string, float2> Offsets => offsets ??= [];
    public Dictionary<string, float> Rotations => rotations ??= [];
    internal bool TryGetOffset(string id, out float2 value)
    {
        value = default;
        return offsets?.TryGetValue(id, out value) == true;
    }
    internal bool TryGetRotation(string id, out float value)
    {
        value = default;
        return rotations?.TryGetValue(id, out value) == true;
    }
    public Dictionary<string, float> Opacities { get; } = [];
    public Dictionary<string, List<UiModel>> Lists { get; } = [];
    public Dictionary<string, string[]> Choices { get; } = [];
    public UiModel? Parent;
    public bool Preview;
    public Action<string, object?>? Changed;
    public Action<string>? ScrollEnd;
    public Action? PrepareForDraw;
    public Action<AudioClip, float>? AudioPlayback;
    public EventDispatcher? Events;
    private InputManager? inputManager;
    public InputManager? InputManager
    {
        get => inputManager ?? Parent?.InputManager; set => inputManager = value;
    }
    public Dictionary<string, string> ActionSources { get; } = [];
    public object? Get(string key) => Values.TryGetValue(key, out var value) ? value : Parent?.Get(key);
    public void Set(string key, object? value)
    {
        Values[key] = value;
        Changed?.Invoke(key, value);
    }
    public void PlayUiAudio(AudioClip? clip, float volume)
    {
        if (clip == null)
            return;
        if (AudioPlayback is { } play)
            play(clip, volume);
        else
            Parent?.PlayUiAudio(clip, volume);
    }
    private sealed record ExpansionBinding(int Index, int Length, string Name, string? Format);
    private sealed class Expansion(ExpansionBinding[] bindings)
    {
        internal readonly ExpansionBinding[] Bindings = bindings;
        internal readonly object?[] Values = new object?[bindings.Length];
        internal string? Result;
        internal bool Preview;
        internal int LocaleVersion = -1;
    }
    private readonly Dictionary<string, Expansion> expansions = new(StringComparer.Ordinal);
    public string Expand(string text) => Expand(text, null);
    /// <summary>Replaces <c>{name}</c> and <c>{name:format}</c> placeholders with model values; string values are translated by <paramref name="localization"/>.</summary>
    public string Expand(string text, GameLocalization? localization)
    {
        if (!text.Contains('{'))
            return text;
        if (!expansions.TryGetValue(text, out var expansion))
        {
            if (expansions.Count >= 256)
                expansions.Clear();
            var bindings = Regex.Matches(text, @"\{([^{}:]+)(?::([^{}]+))?\}").Select(match =>
                new ExpansionBinding(match.Index, match.Length, match.Groups[1].Value, match.Groups[2].Success ? match.Groups[2].Value : null)).ToArray();
            expansions[text] = expansion = new(bindings);
        }
        var localeVersion = localization?.Version ?? -1;
        var changed = expansion.Result == null || expansion.Preview != Preview || expansion.LocaleVersion != localeVersion;
        for (var i = 0; i < expansion.Bindings.Length; i++)
        {
            var value = Get(expansion.Bindings[i].Name);
            changed |= !Equals(value, expansion.Values[i]) || value != null && value is not (string or bool or byte or sbyte or short or ushort or int or uint or long or ulong or float or double or decimal or DateTime or TimeSpan);
            expansion.Values[i] = value;
        }
        if (!changed)
            return expansion.Result!;
        var result = new System.Text.StringBuilder(text.Length);
        var end = 0;
        for (var i = 0; i < expansion.Bindings.Length; i++)
        {
            var binding = expansion.Bindings[i];
            var value = expansion.Values[i];
            result.Append(text, end, binding.Index - end);
            result.Append(value is IFormattable formatted ? formatted.ToString(binding.Format, CultureInfo.InvariantCulture)
                : value is string textValue && localization != null ? localization.Translate(textValue) : value?.ToString() ?? (Preview ? binding.Name : ""));
            end = binding.Index + binding.Length;
        }
        result.Append(text, end, text.Length - end);
        expansion.Preview = Preview;
        expansion.LocaleVersion = localeVersion;
        return expansion.Result = result.ToString();
    }
}
