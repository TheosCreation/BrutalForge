using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace BrutalForge.Runtime.Rendering;

/// <summary>
/// Translates desktop GLSL into OpenGL ES GLSL (ESSL), so the engine's and games' shaders run unchanged on OpenGL ES
/// (Android). <see cref="ShaderSourceLoader"/> uses it automatically on an OpenGL ES context.
/// </summary>
/// <remarks>
/// The native translator (libshadertranslator, Engine/BrutalForge.Runtime/Native/ShaderTranslator) compiles the GLSL to
/// SPIR-V with glslang and writes it back out as ESSL with SPIRV-Cross, which takes care of what ESSL is stricter about
/// (no implicit int-to-float conversions, precision qualifiers, version-specific built-ins). Translations are cached in
/// memory and on disk, so each shader is translated once per install.
/// </remarks>
public static partial class GlesShaderTranslator
{
    // Bump when the translator or its options change, so cached translations are redone.
    private const int Revision = 1;
    private static readonly ConcurrentDictionary<string, string> Memory = new(StringComparer.Ordinal);
    private static string? cacheDirectory;

    /// <summary>Where translations are cached between runs.</summary>
    public static string CacheDirectory
    {
        get => cacheDirectory ??= Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.Create),
            "BrutalForge", "ShaderCache", "essl");
        set => cacheDirectory = value;
    }

    /// <summary>
    /// Translates one stage of desktop GLSL (a complete source with its <c>#version</c> line) into ESSL
    /// <paramref name="esVersion"/> (300, 310 or 320).
    /// </summary>
    /// <exception cref="InvalidOperationException">The source does not compile, or uses something OpenGL ES lacks.</exception>
    public static string Translate(string source, ShaderStage stage, int esVersion)
    {
        var key = Key(source, stage, esVersion);
        if (Memory.TryGetValue(key, out var cached))
            return cached;
        var file = Path.Combine(CacheDirectory, key + ".glsl");
        try
        {
            if (File.Exists(file))
                return Memory[key] = ForDevice(File.ReadAllText(file), stage);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        var translated = TranslateNative(source, stage, esVersion);
        Memory[key] = ForDevice(translated, stage);
        try
        {
            Directory.CreateDirectory(CacheDirectory);
            var temporary = file + "." + Environment.CurrentManagedThreadId + ".tmp";
            File.WriteAllText(temporary, translated);
            File.Move(temporary, file, true);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            Logging.DebugConsole.Renderer.Warning($"Could not cache a translated shader: {error.Message}");
        }
        return Memory[key];
    }

    /// <summary>
    /// Adapts a translation to the current device. The cache keeps the device-independent text; this runs on every load.
    /// Without GL_NV_shader_noperspective_interpolation (common on mobile GPUs), noperspective varyings become
    /// perspective-correct ones, which differ only for screen-space effects.
    /// Fragment outputs past the device's GL_MAX_DRAW_BUFFERS (4 on Mali GPUs) do not compile; they become plain variables,
    /// so a shader that also writes the deferred G-buffer still works for forward rendering (<see cref="MaxDrawBuffers"/>
    /// then turns deferred shading off).
    /// </summary>
    private static string ForDevice(string essl, ShaderStage stage)
    {
        const string noperspective = "#extension GL_NV_shader_noperspective_interpolation : require";
        if (essl.Contains(noperspective, StringComparison.Ordinal) && !HasExtension("GL_NV_shader_noperspective_interpolation"))
            essl = essl.Replace(noperspective, "", StringComparison.Ordinal).Replace("noperspective ", "", StringComparison.Ordinal);
        if (stage == ShaderStage.Fragment && MaxDrawBuffers is var max and > 0)
            essl = FragmentOutput().Replace(essl, match => int.Parse(match.Groups[1].Value) < max ? match.Value : match.Groups[2].Value);
        return essl;
    }

    [GeneratedRegex(@"layout\(location\s*=\s*(\d+)\)\s*out\s+((?:(?:highp|mediump|lowp)\s+)?\w+\s+\w+\s*;)")]
    private static partial Regex FragmentOutput();

    private static int maxDrawBuffers = -1;

    /// <summary>The current context's GL_MAX_DRAW_BUFFERS: how many colour outputs a fragment shader may write (0 if unknown).</summary>
    public static unsafe int MaxDrawBuffers
    {
        get
        {
            if (maxDrawBuffers < 0)
            {
                var value = 0;
                if (Brutal.OpenGlApi.OpenGl.Native.glGetIntegerv != null)
                    Brutal.OpenGlApi.OpenGl.Native.glGetIntegerv((Brutal.OpenGlApi.GlEnum)0x8824, &value);
                // BRUTALFORGE_GLES_MAX_DRAW_BUFFERS lowers the limit to test a mobile GPU's (e.g. 4 for Mali) on desktop.
                if (int.TryParse(Environment.GetEnvironmentVariable("BRUTALFORGE_GLES_MAX_DRAW_BUFFERS"), out var limit) && limit > 0)
                    value = value > 0 ? Math.Min(value, limit) : limit;
                maxDrawBuffers = value;
            }
            return maxDrawBuffers;
        }
    }

    private static HashSet<string>? extensions;

    /// <summary>True when the current OpenGL context offers <paramref name="name"/>.</summary>
    public static unsafe bool HasExtension(string name)
    {
        if (extensions == null)
        {
            var found = new HashSet<string>(StringComparer.Ordinal);
            if (Brutal.OpenGlApi.OpenGl.Native.glGetIntegerv != null && Brutal.OpenGlApi.OpenGl.Native.glGetStringi != null)
            {
                var count = 0;
                Brutal.OpenGlApi.OpenGl.Native.glGetIntegerv((Brutal.OpenGlApi.GlEnum)0x821D, &count);
                for (var i = 0; i < count; i++)
                    if (Marshal.PtrToStringUTF8((nint)Brutal.OpenGlApi.OpenGl.Native.glGetStringi((Brutal.OpenGlApi.GlEnum)0x1F03, (uint)i)) is { } extension)
                        found.Add(extension);
            }
            // BRUTALFORGE_GLES_HIDE_EXTENSIONS (comma-separated) hides extensions a desktop driver has but a phone lacks, so a
            // desktop run takes the phone's fallback paths (e.g. GL_EXT_base_instance,GL_NV_shader_noperspective_interpolation).
            foreach (var hidden in (Environment.GetEnvironmentVariable("BRUTALFORGE_GLES_HIDE_EXTENSIONS") ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                found.Remove(hidden);
            extensions = found;
        }
        return extensions.Contains(name);
    }

    private static unsafe string TranslateNative(string source, ShaderStage stage, int esVersion)
    {
        var keep = string.Join('\n', ExplicitLayoutNames(source));
        byte* error = null;
        byte* result;
        fixed (byte* sourceBytes = Encoding.UTF8.GetBytes(source + '\0'))
        fixed (byte* keepBytes = Encoding.UTF8.GetBytes(keep + '\0'))
            result = bf_shader_translate(sourceBytes, (int)stage, esVersion, keepBytes, &error);
        try
        {
            if (result == null)
                throw new InvalidOperationException($"The {stage} shader could not be translated to OpenGL ES: {Marshal.PtrToStringUTF8((nint)error)?.Trim()}");
            return Marshal.PtrToStringUTF8((nint)result)!;
        }
        finally
        {
            bf_shader_translator_free(result);
            bf_shader_translator_free(error);
        }
    }

    /// <summary>
    /// Names (variables, interface blocks and their instances) the source declares with an explicit
    /// <c>layout(location = …)</c> or <c>layout(binding = …)</c>. The translator keeps those and drops the locations it
    /// had to invent, so stages still match by name, as they do on desktop.
    /// </summary>
    internal static IEnumerable<string> ExplicitLayoutNames(string source)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        var text = Comments().Replace(source, " ");
        foreach (Match layout in Layout().Matches(text))
        {
            if (!layout.Groups[1].Value.Contains("location", StringComparison.Ordinal) && !layout.Groups[1].Value.Contains("binding", StringComparison.Ordinal))
                continue;
            var start = layout.Index + layout.Length;
            var end = text.IndexOfAny([';', '{'], start);
            if (end < 0)
                continue;
            foreach (Match identifier in Identifier().Matches(text, start)
                         .TakeWhile(m => m.Index < end))
                names.Add(identifier.Value);
            if (text[end] != '{')
                continue;
            // An interface block: its instance name follows the closing brace.
            var depth = 0;
            for (var i = end; i < text.Length; i++)
            {
                if (text[i] == '{')
                    depth++;
                else if (text[i] == '}' && --depth == 0)
                {
                    var instance = Identifier().Match(text, i + 1);
                    var semicolon = text.IndexOf(';', i + 1);
                    if (instance.Success && (semicolon < 0 || instance.Index < semicolon))
                        names.Add(instance.Value);
                    break;
                }
            }
        }
        return names;
    }

    private static string Key(string source, ShaderStage stage, int esVersion)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes($"{Revision}|{stage}|{esVersion}|{source}"));
        return Convert.ToHexString(bytes.AsSpan(0, 16));
    }

    [GeneratedRegex(@"//[^\n]*|/\*.*?\*/", RegexOptions.Singleline)]
    private static partial Regex Comments();
    [GeneratedRegex(@"\blayout\s*\(([^)]*)\)")]
    private static partial Regex Layout();
    [GeneratedRegex(@"[A-Za-z_][A-Za-z0-9_]*")]
    private static partial Regex Identifier();

    [LibraryImport("shadertranslator")]
    private static unsafe partial byte* bf_shader_translate(byte* source, int stage, int esVersion, byte* keepNames, byte** error);
    [LibraryImport("shadertranslator")]
    private static unsafe partial void bf_shader_translator_free(void* memory);
}
