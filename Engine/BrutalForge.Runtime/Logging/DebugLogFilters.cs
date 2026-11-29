using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using Brutal.Logging;

namespace BrutalForge.Runtime.Logging;

/// <summary>A registered, typed category for optional diagnostic messages.</summary>
public readonly struct DebugLogFilter
{
    internal DebugLogFilter(string id) => Id = id;
    /// <summary>Gets the stable category ID used by the editor and player connection.</summary>
    public string Id
    {
        get;
    }
}

/// <summary>Registers and controls typed diagnostic log categories.</summary>
/// <remarks>New categories are disabled until explicitly enabled.</remarks>
public static class DebugLogFilters
{
    private const string FilterMarker = "[BF-DEBUG:";
    private const string RegistrationMarker = "[BF-FILTER-REGISTER:";
    private static readonly ConcurrentDictionary<string, DebugLogFilter> filters = new(StringComparer.Ordinal);
    private static readonly ConcurrentDictionary<string, bool> enabled = new(StringComparer.Ordinal);
    private static Action<string>? registrationSink;

    /// <summary>Registers a category and returns its typed handle.</summary>
    /// <param name="id">A stable ID containing ASCII letters, digits, '.', '-', '_' or '/'.</param>
    public static DebugLogFilter Register(string id)
    {
        ValidateId(id);
        if (filters.TryGetValue(id, out var existing))
            return existing;
        var filter = new DebugLogFilter(id);
        if (filters.TryAdd(id, filter))
            Volatile.Read(ref registrationSink)?.Invoke(id);
        return filters[id];
    }

    /// <summary>Gets a snapshot of all registered categories.</summary>
    public static DebugLogFilter[] Registered => filters.Values.OrderBy(filter => filter.Id, StringComparer.Ordinal).ToArray();

    internal static void SetRegistrationSink(Action<string>? sink) => Volatile.Write(ref registrationSink, sink);

    internal static void AnnounceRegistered()
    {
        var sink = Volatile.Read(ref registrationSink);
        if (sink == null)
            return;
        foreach (var filter in Registered)
            sink(filter.Id);
    }

    internal static bool IsEnabled(DebugLogFilter filter)
        => filter.Id is { Length: > 0 } id && enabled.GetValueOrDefault(id, false);

    /// <summary>Enables or disables a typed category.</summary>
    public static void SetEnabled(DebugLogFilter filter, bool value) => SetEnabled(filter.Id, value);

    /// <summary>Checks whether a stable category ID is valid.</summary>
    public static bool IsValidId(string? id)
        => !string.IsNullOrWhiteSpace(id) && !id.Any(character =>
            !char.IsAsciiLetterOrDigit(character) && character is not ('.' or '-' or '_' or '/'));

    /// <summary>Enables or disables a category by its stable ID.</summary>
    public static void SetEnabled(string id, bool value)
    {
        ValidateId(id);
        enabled[id] = value;
    }

    public static bool TryReadFilterId(string message, out string id)
        => TryReadId(message, FilterMarker, out id);

    public static bool TryReadRegistration(string message, out string id)
        => TryReadId(message, RegistrationMarker, out id);

    private static bool TryReadId(string message, string marker, out string id)
    {
        var start = message.IndexOf(marker, StringComparison.Ordinal);
        if (start < 0)
        {
            id = "";
            return false;
        }
        start += marker.Length;
        var end = message.IndexOf(']', start);
        if (end <= start)
        {
            id = "";
            return false;
        }
        id = message[start..end];
        try
        {
            ValidateId(id);
            return true;
        }
        catch (ArgumentException) { id = ""; return false; }
    }

    private static void ValidateId(string id)
    {
        if (!IsValidId(id))
            throw new ArgumentException("Debug log filter IDs may contain only ASCII letters, digits, '.', '-', '_' and '/'.", nameof(id));
    }
}

[InterpolatedStringHandler]
public ref struct DebugLogInterpolatedStringHandler
{
    private DefaultInterpolatedStringHandler message;
    internal bool IsEnabled
    {
        get;
    }

    public DebugLogInterpolatedStringHandler(int literalLength, int formattedCount, DebugLogFilter filter, out bool shouldAppend)
    {
        IsEnabled = DebugLogFilters.IsEnabled(filter);
        shouldAppend = IsEnabled;
        message = IsEnabled ? new DefaultInterpolatedStringHandler(literalLength, formattedCount) : default;
    }

    public void AppendLiteral(string value) => message.AppendLiteral(value);
    public void AppendFormatted<T>(T value) => message.AppendFormatted(value);
    public void AppendFormatted<T>(T value, string? format) => message.AppendFormatted(value, format);
    public void AppendFormatted<T>(T value, int alignment) => message.AppendFormatted(value, alignment);
    public void AppendFormatted<T>(T value, int alignment, string? format) => message.AppendFormatted(value, alignment, format);
    public void AppendFormatted(ReadOnlySpan<char> value) => message.AppendFormatted(value);
    public void AppendFormatted(ReadOnlySpan<char> value, int alignment, string? format = null) => message.AppendFormatted(value, alignment, format);
    internal string ToStringAndClear() => message.ToStringAndClear();
}

public static class DebugLogCategoryExtensions
{
    public static void Info(this LogCategory category, DebugLogFilter filter,
        [InterpolatedStringHandlerArgument(nameof(filter))] ref DebugLogInterpolatedStringHandler message)
    {
        if (message.IsEnabled)
            category.Info($"[BF-DEBUG:{filter.Id}] {message.ToStringAndClear()}");
    }

    public static void Warning(this LogCategory category, DebugLogFilter filter,
        [InterpolatedStringHandlerArgument(nameof(filter))] ref DebugLogInterpolatedStringHandler message)
    {
        if (message.IsEnabled)
            category.Warning($"[BF-DEBUG:{filter.Id}] {message.ToStringAndClear()}");
    }

    public static void Error(this LogCategory category, DebugLogFilter filter,
        [InterpolatedStringHandlerArgument(nameof(filter))] ref DebugLogInterpolatedStringHandler message)
    {
        if (message.IsEnabled)
            category.Error($"[BF-DEBUG:{filter.Id}] {message.ToStringAndClear()}");
    }
}
