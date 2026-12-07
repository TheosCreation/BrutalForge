using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Threading.Channels;
using BrutalForge.Runtime.Logging;

namespace BrutalForge.Runtime.Accessibility;

/// <summary>A platform text-to-speech voice used by <see cref="Narrator"/>.</summary>
public interface ISpeechBackend
{
    /// <summary>Speaks <paramref name="text"/> in <paramref name="locale"/>; <paramref name="interrupt"/> stops speech already playing.</summary>
    void Speak(string text, string locale, bool interrupt);
    /// <summary>Stops any speech in progress.</summary>
    void Stop();
}

/// <summary>
/// Reads menus aloud for players who cannot see the screen well. UI calls <see cref="Speak"/> when the focused item
/// changes; nothing is spoken unless <see cref="Enabled"/>. Windows uses the built-in SAPI voice, macOS <c>say</c>,
/// Linux <c>spd-say</c>; other platforms install a <see cref="Backend"/> (Android installs its TextToSpeech voice).
/// </summary>
public static class Narrator
{
    private static ISpeechBackend? backend;
    private static string lastSpoken = "";
    private static long lastSpokenAt;

    /// <summary>Whether menu narration is on (a player option).</summary>
    public static bool Enabled { get; set; }

    /// <summary>Language of spoken text, such as <c>en</c> or <c>zh-Hans</c>; voices for that language are preferred.</summary>
    public static string Locale { get; set; } = "en";

    /// <summary>The platform voice. Defaults to the desktop voice for the current operating system.</summary>
    public static ISpeechBackend? Backend
    {
        get => backend ??= CreateDesktopBackend();
        set => backend = value;
    }

    /// <summary>Speaks <paramref name="text"/> when narration is enabled. The same text is not repeated within half a second.</summary>
    public static void Speak(string? text, bool interrupt = true)
    {
        if (!Enabled || string.IsNullOrWhiteSpace(text))
            return;
        text = Clean(text);
        if (text.Length == 0)
            return;
        var now = Stopwatch.GetTimestamp();
        if (text == lastSpoken && Stopwatch.GetElapsedTime(lastSpokenAt, now).TotalSeconds < .5)
            return;
        lastSpoken = text;
        lastSpokenAt = now;
        try
        {
            Backend?.Speak(text, Locale, interrupt);
        }
        catch (Exception error)
        {
            DebugConsole.Runtime.Warning($"Narration failed: {error.Message}");
            backend = null;
        }
    }

    /// <summary>Stops speech in progress.</summary>
    public static void Stop()
    {
        try { backend?.Stop(); }
        catch (Exception error) { DebugConsole.Runtime.Warning($"Narration stop failed: {error.Message}"); }
    }

    // Drops markup such as <sprite name="..."> and collapses whitespace, so only words are spoken.
    internal static string Clean(string text)
    {
        var result = new System.Text.StringBuilder(text.Length);
        var space = false;
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (c == '<' && text.IndexOf('>', i) is var end and > 0)
            {
                i = end;
                space = result.Length > 0;
                continue;
            }
            if (char.IsWhiteSpace(c))
            {
                space = result.Length > 0;
                continue;
            }
            if (space)
                result.Append(' ');
            space = false;
            result.Append(c);
        }
        return result.ToString();
    }

    private static ISpeechBackend? CreateDesktopBackend()
    {
        if (OperatingSystem.IsWindows())
            return new SapiSpeech();
        if (OperatingSystem.IsMacOS())
            return new ProcessSpeech("say", (text, locale) => ["--", text]);
        if (OperatingSystem.IsLinux())
            return new ProcessSpeech("spd-say", (text, locale) => ["-l", locale.Split('-')[0], "--", text]);
        return null;
    }
}

/// <summary>Speaks through a command-line voice (macOS <c>say</c>, Linux <c>spd-say</c>), one process at a time.</summary>
internal sealed class ProcessSpeech(string command, Func<string, string, string[]> arguments) : ISpeechBackend
{
    private Process? current;
    private bool unavailable;

    public void Speak(string text, string locale, bool interrupt)
    {
        if (unavailable)
            return;
        if (interrupt)
            Stop();
        var start = new ProcessStartInfo(command) { UseShellExecute = false, CreateNoWindow = true };
        foreach (var argument in arguments(text, locale))
            start.ArgumentList.Add(argument);
        try { current = Process.Start(start); }
        catch (System.ComponentModel.Win32Exception)
        {
            unavailable = true;
            DebugConsole.Runtime.Warning($"Narration needs '{command}', which is not installed.");
        }
    }

    public void Stop()
    {
        try
        {
            if (current is { HasExited: false })
                current.Kill();
        }
        catch (InvalidOperationException) { }
        current = null;
    }
}

/// <summary>
/// The Windows SAPI 5 voice (<c>SpVoice</c>), called through COM function pointers on a dedicated thread so it works
/// without COM interop marshalling. Prefers an installed voice for the narration language.
/// </summary>
internal sealed unsafe class SapiSpeech : ISpeechBackend
{
    private const uint SpeakAsync = 1, PurgeBeforeSpeak = 2, IsNotXml = 0x10;
    private static readonly Guid SpVoiceClass = new("96749377-3391-11D2-9EE3-00C04F797396");
    private static readonly Guid SpVoiceInterface = new("6C44DF74-72B9-4992-A1EC-EF996E0422D4");
    private static readonly Guid TokenCategoryClass = new("A910187F-0C7A-45AC-92CC-59EDAFB77B53");
    private static readonly Guid TokenCategoryInterface = new("2D3D3845-39AF-4850-BBF9-40B49780011D");
    // Desktop SAPI voices, then the OneCore voices Windows installs from Settings > Time & language > Speech > Add voices.
    private static readonly string[] VoiceCategories =
        [@"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Speech\Voices", @"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Speech_OneCore\Voices"];

    private readonly Channel<(string Text, string Locale, uint Flags)> requests = Channel.CreateUnbounded<(string, string, uint)>(new() { SingleReader = true });
    private readonly Thread thread;
    private readonly TaskCompletionSource<bool> started = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource<int> lastResult = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>For checks: search the OneCore voices before the desktop ones.</summary>
    internal static bool OneCoreFirst { get; set; }
    /// <summary>For checks: the voice category the last language change selected from.</summary>
    internal static string? SelectedCategory { get; private set; }

    /// <summary>Completes with whether the Windows voice was created.</summary>
    internal Task<bool> Started => started.Task;
    /// <summary>Completes with the HRESULT of the first Speak call, for checks.</summary>
    internal Task<int> FirstSpeakResult => lastResult.Task;

    public SapiSpeech()
    {
        thread = new Thread(Run) { IsBackground = true, Name = "Narrator" };
        thread.Start();
    }

    public void Speak(string text, string locale, bool interrupt) =>
        requests.Writer.TryWrite((text, locale, SpeakAsync | IsNotXml | (interrupt ? PurgeBeforeSpeak : 0)));

    public void Stop() => requests.Writer.TryWrite(("", "", SpeakAsync | PurgeBeforeSpeak));

    private void Run()
    {
        if (CoInitializeEx(null, 0) < 0)
        {
            started.TrySetResult(false);
            return;
        }
        nint voice = 0;
        try
        {
            var voiceClass = SpVoiceClass;
            var voiceInterface = SpVoiceInterface;
            if (CoCreateInstance(&voiceClass, 0, 1 | 4, &voiceInterface, &voice) < 0 || voice == 0)
            {
                started.TrySetResult(false);
                DebugConsole.Runtime.Warning($"Narration: the Windows speech voice is unavailable.");
                return;
            }
            started.TrySetResult(true);
            var voiceLocale = "";
            while (requests.Reader.WaitToReadAsync().AsTask().GetAwaiter().GetResult())
                while (requests.Reader.TryRead(out var request))
                {
                    if (request.Locale.Length > 0 && request.Locale != voiceLocale)
                    {
                        voiceLocale = request.Locale;
                        SelectVoice(voice, voiceLocale);
                    }
                    fixed (char* text = request.Text)
                        lastResult.TrySetResult(((delegate* unmanaged[Stdcall]<nint, char*, uint, uint*, int>)Method(voice, 20))(voice, text, request.Flags, null));
                }
        }
        finally
        {
            if (voice != 0)
                Release(voice);
            CoUninitialize();
        }
    }

    // ISpObjectTokenCategory.EnumTokens("Language=<lcid>") then ISpVoice.SetVoice(first token); keeps the current voice otherwise.
    private static void SelectVoice(nint voice, string locale)
    {
        int lcid;
        try { lcid = CultureInfo.GetCultureInfo(locale).LCID; }
        catch (CultureNotFoundException) { return; }
        foreach (var category in OneCoreFirst ? VoiceCategories.Reverse() : VoiceCategories)
            if (SelectVoice(voice, category, lcid))
            {
                SelectedCategory = category;
                return;
            }
        DebugConsole.Runtime.Warning($"Narration: no Windows voice for '{locale}' is installed; using the default voice.");
    }

    private static bool SelectVoice(nint voice, string categoryId, int lcid)
    {
        nint category = 0, tokens = 0, token = 0;
        var categoryClass = TokenCategoryClass;
        var categoryInterface = TokenCategoryInterface;
        try
        {
            if (CoCreateInstance(&categoryClass, 0, 1 | 4, &categoryInterface, &category) < 0 || category == 0)
                return false;
            fixed (char* id = categoryId)
                if (((delegate* unmanaged[Stdcall]<nint, char*, int, int>)Method(category, 15))(category, id, 0) < 0)
                    return false;
            // A neutral culture's voices match on the primary language; try the exact LCID first.
            foreach (var language in new[] { lcid, lcid & 0x3FF }.Distinct())
            {
                fixed (char* required = $"Language={language:X}")
                    if (((delegate* unmanaged[Stdcall]<nint, char*, char*, nint*, int>)Method(category, 18))(category, required, null, &tokens) < 0 || tokens == 0)
                        continue;
                uint fetched = 0;
                if (((delegate* unmanaged[Stdcall]<nint, uint, nint*, uint*, int>)Method(tokens, 3))(tokens, 1, &token, &fetched) == 0 && fetched == 1 && token != 0)
                    return ((delegate* unmanaged[Stdcall]<nint, nint, int>)Method(voice, 18))(voice, token) >= 0;
                Release(tokens);
                tokens = 0;
            }
            return false;
        }
        finally
        {
            if (token != 0) Release(token);
            if (tokens != 0) Release(tokens);
            if (category != 0) Release(category);
        }
    }

    private static nint Method(nint instance, int slot) => (*(nint**)instance)[slot];
    private static void Release(nint instance) => ((delegate* unmanaged[Stdcall]<nint, uint>)Method(instance, 2))(instance);

    [DllImport("ole32.dll")] private static extern int CoInitializeEx(void* reserved, uint model);
    [DllImport("ole32.dll")] private static extern void CoUninitialize();
    [DllImport("ole32.dll")] private static extern int CoCreateInstance(Guid* classId, nint outer, uint context, Guid* interfaceId, nint* instance);
}
