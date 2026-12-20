using System.Text;
using BrutalForge.Graphics;
namespace BrutalForge.Runtime.Rendering;

/// <summary>
/// Loads GLSL files with optional stage sections and relative includes. Each stage's <c>#version</c> is raised to the
/// current OpenGL context's GLSL version (<see cref="ContextVersion"/>, e.g. 460 on OpenGL 4.6), so one source can use
/// newer features behind <c>#if __VERSION__ &gt;= 430</c> and still compile, without them, on older contexts (410, 330).
/// On OpenGL ES (Android) shaders are still written as desktop GLSL: they are prepared for the matching desktop version
/// and translated to OpenGL ES GLSL by <see cref="GlesShaderTranslator"/>.
/// </summary>
public static class ShaderSourceLoader
{
    private static int contextVersion, esVersion = -1;

    /// <summary>Forgets the cached versions: the next context (another window or backend) is asked again.</summary>
    internal static void ResetContext()
    {
        contextVersion = 0;
        esVersion = -1;
    }

    /// <summary>
    /// The GLSL version of the current OpenGL context (330, 400, 410, 420, 430, 440, 450 or 460), or 0 when no context is
    /// loaded; shaders are compiled at this version. On OpenGL ES it is the desktop version with the same features (430
    /// for OpenGL ES 3.1 and 3.2, 330 for 3.0): shaders are written for that and translated.
    /// </summary>
    public static unsafe int ContextVersion
    {
        get
        {
            if (contextVersion != 0 || !Gpu.IsReady)
                return contextVersion;
            // Vulkan and Direct3D 12 compile desktop GLSL with glslang (Vulkan's relaxed rules), whatever the platform.
            if (Gpu.Backend is GraphicsBackend.Vulkan or GraphicsBackend.Direct3D12)
                return contextVersion = 450;
            if (EsVersion != 0)
                return contextVersion = EsVersion >= 310 ? 430 : 330;
            var major = Gpu.GetInteger(StateQuery.MajorVersion);
            var minor = Gpu.GetInteger(StateQuery.MinorVersion);
            return contextVersion = major > 3 || major == 3 && minor >= 3 ? major * 100 + minor * 10 : 0;
        }
    }

    /// <summary>True when the current context is OpenGL ES.</summary>
    public static bool IsEs => EsVersion != 0;

    /// <summary>The OpenGL ES GLSL version of the current context (300, 310 or 320), or 0 on desktop OpenGL.</summary>
    public static unsafe int EsVersion
    {
        get
        {
            if (esVersion >= 0 || !Gpu.IsReady)
                return Math.Max(esVersion, 0);
            // "OpenGL ES 3.2 <vendor details>"; desktop contexts start with the version number.
            var text = Gpu.Backend == GraphicsBackend.OpenGl ? Gpu.GetString(StringName.Version) : "";
            const string prefix = "OpenGL ES ";
            if (!text.StartsWith(prefix, StringComparison.Ordinal))
                return esVersion = 0;
            var version = text[prefix.Length..].Split(' ')[0].Split('.');
            var major = version.Length > 0 && int.TryParse(version[0], out var a) ? a : 3;
            var minor = version.Length > 1 && int.TryParse(version[1], out var b) ? b : 0;
            return esVersion = major > 3 || major == 3 && minor >= 2 ? 320 : minor == 1 ? 310 : 300;
        }
    }

    /// <summary>Compiles GLSL held in code (not a file) into <paramref name="shader"/>; on OpenGL ES it is translated first.</summary>
    public static void CompileSource(GpuShader shader, string source, ShaderStage stage)
    {
        if (IsEs)
            source = GlesShaderTranslator.Translate(UpgradeVersion(source, ContextVersion), stage, EsVersion);
        CompileEs(shader, Encoding.UTF8.GetBytes(source), "source", stage);
    }

    /// <summary>
    /// Compiles prepared source. On OpenGL ES a failure also quotes the translated lines the driver's log points at: the
    /// line numbers refer to the translation, which exists only on the device.
    /// </summary>
    private static void CompileEs(GpuShader shader, byte[] source, string name, ShaderStage stage)
    {
        try
        {
            shader.SetSource(source.AsSpan()).Compile();
        }
        catch (Exception error) when (IsEs)
        {
            throw new InvalidOperationException($"{name} ({stage}) did not compile on this GPU: {error.Message.Trim()}{QuoteLines(Encoding.UTF8.GetString(source), error.Message)}", error);
        }
    }

    /// <summary>The source lines a compiler log mentions ("0:123:" or "ERROR: 0:123:", "(123)" on some drivers).</summary>
    internal static string QuoteLines(string source, string log)
    {
        var lines = source.Split('\n');
        var quoted = new StringBuilder();
        var seen = new HashSet<int>();
        foreach (System.Text.RegularExpressions.Match match in System.Text.RegularExpressions.Regex.Matches(log, @"\b\d+:(\d+)\b|\((\d+)\)"))
        {
            var number = int.Parse(match.Groups[1].Success ? match.Groups[1].Value : match.Groups[2].Value);
            if (number < 1 || number > lines.Length || seen.Count >= 6 || !seen.Add(number))
                continue;
            quoted.Append('\n').Append(number).Append(": ").Append(lines[number - 1].Trim());
        }
        return quoted.Length == 0 ? "" : "\nLines:" + quoted;
    }

    /// <summary>
    /// Compiles one stage of a GLSL file into <paramref name="shader"/> at <see cref="ContextVersion"/>; if that fails, at
    /// the version the file declares, so a shader written for an older version keeps working.
    /// </summary>
    public static void Compile(GpuShader shader, string path, ShaderStage stage, IReadOnlyDictionary<string, string>? includeOverrides = null)
    {
        try
        {
            CompileEs(shader, ReadFile(path, stage, includeOverrides), Path.GetFileName(path), stage);
        }
        catch (Exception exception) when (ContextVersion != 0 && !IsEs)
        {
            Logging.DebugConsole.Renderer.Warning($"{Path.GetFileName(path)} ({stage}) did not compile as GLSL {ContextVersion}; using its declared version. {exception.Message}");
            shader.SetSource(ReadFile(path, stage, includeOverrides, upgradeVersion: false).AsSpan()).Compile();
        }
    }
    /// <summary>Reads one stage, expanding quoted includes relative to each including file.</summary>
    public static byte[] ReadFile(string path, ShaderStage stage) => ReadFile(path, stage, null);

    /// <summary>
    /// Reads one stage; <paramref name="includeOverrides"/> maps an include name (as written, e.g. "shading-model.glsl")
    /// to the file used instead, so one shader can be built with interchangeable parts such as a shading model.
    /// </summary>
    public static byte[] ReadFile(string path, ShaderStage stage, IReadOnlyDictionary<string, string>? includeOverrides)
        => ReadFile(path, stage, includeOverrides, upgradeVersion: true);

    /// <summary>
    /// Reads one stage; <paramref name="upgradeVersion"/> false keeps the file's own <c>#version</c> and desktop GLSL
    /// (offline compilers). With it, the source is prepared for the current context, and translated on OpenGL ES.
    /// </summary>
    public static byte[] ReadFile(string path, ShaderStage stage, IReadOnlyDictionary<string, string>? includeOverrides, bool upgradeVersion)
    {
        var fullPath = Path.GetFullPath(path);
        var source = ReadText(fullPath);
        var expanded = Expand(SelectStage(source, stage), fullPath, new(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal), includeOverrides);
        if (!upgradeVersion)
            return Encoding.UTF8.GetBytes(expanded);
        var prepared = UpgradeVersion(expanded, ContextVersion);
        if (IsEs)
        {
            try
            {
                prepared = GlesShaderTranslator.Translate(prepared, stage, EsVersion);
            }
            catch (InvalidOperationException error)
            {
                throw new InvalidOperationException($"{Path.GetFileName(path)} ({stage}): {error.Message}", error);
            }
        }
        return Encoding.UTF8.GetBytes(prepared);
    }

    /// <summary>Raises the first <c>#version N</c> line to <paramref name="version"/> (core profile) when that is newer.</summary>
    internal static string UpgradeVersion(string source, int version)
    {
        if (version == 0)
            return source;
        var start = 0;
        while (start < source.Length)
        {
            var end = source.IndexOf('\n', start);
            if (end < 0)
                end = source.Length;
            var line = source.AsSpan(start, end - start).Trim();
            if (line.StartsWith("#version", StringComparison.Ordinal))
            {
                var rest = line["#version".Length..].Trim();
                var digits = 0;
                while (digits < rest.Length && char.IsAsciiDigit(rest[digits]))
                    digits++;
                if (!int.TryParse(rest[..digits], out var declared) || declared >= version)
                    return source;
                // Everything after the version line (its line break included) stays as it was.
                var lineEnd = end > start && source[end - 1] == '\r' ? end - 1 : end;
                return string.Concat(source.AsSpan(0, start), $"#version {version} core", source.AsSpan(lineEnd));
            }
            if (!line.IsEmpty && !line.StartsWith("//", StringComparison.Ordinal))
                return source;
            start = end + 1;
        }
        return source;
    }

    internal static string SelectStage(string source, ShaderStage stage)
    {
        if (source.StartsWith('\uFEFF'))
            source = source[1..];
        if (!HasStageSections(source))
            return source;
        using var reader = new StringReader(source);
        var result = new StringBuilder();
        var declaredStages = new HashSet<ShaderStage>();
        var found = false;
        var current = false;
        var beforeSections = true;
        string? line;
        while ((line = reader.ReadLine()) != null)
        {
            var trimmed = line.Trim();
            if (trimmed.StartsWith("#stage", StringComparison.Ordinal))
            {
                var name = trimmed["#stage".Length..].Trim();
                if (name.Length == 0 || !Enum.TryParse<ShaderStage>(name, true, out var parsed)
                    || !Enum.IsDefined(parsed) || !string.Equals(name, parsed.ToString(), StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException($"Invalid shader stage section '{line}'.");
                if (trimmed.Length > "#stage".Length && !char.IsWhiteSpace(trimmed["#stage".Length]))
                    throw new InvalidDataException($"Invalid shader stage section '{line}'.");
                if (!declaredStages.Add(parsed))
                    throw new InvalidDataException($"Shader contains more than one {parsed} section.");
                beforeSections = false;
                current = parsed == stage;
                found |= current;
                continue;
            }
            if (beforeSections)
            {
                if (trimmed.Length != 0)
                    throw new InvalidDataException("Content before the first #stage section is not supported.");
                continue;
            }
            if (current)
                result.AppendLine(line);
        }
        if (!found)
            throw new InvalidDataException($"Shader does not contain a {stage} section.");
        return result.ToString();
    }

    private static bool HasStageSections(string source)
    {
        using var reader = new StringReader(source);
        string? line;
        while ((line = reader.ReadLine()) != null)
            if (line.AsSpan().TrimStart().StartsWith("#stage", StringComparison.Ordinal))
                return true;
        return false;
    }

    // Shader files by full path. A level load compiles a hundred world variants that share the same dozen includes;
    // reading each from disk every time was about half of their compile time. The write time keeps edits live.
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, (DateTime Written, long Length, string Text)> texts =
        new(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);

    private static string ReadText(string fullPath)
    {
        var info = new FileInfo(fullPath);
        if (!info.Exists)
            return File.ReadAllText(fullPath);
        if (texts.TryGetValue(fullPath, out var cached) && cached.Written == info.LastWriteTimeUtc && cached.Length == info.Length)
            return cached.Text;
        var text = File.ReadAllText(fullPath);
        texts[fullPath] = (info.LastWriteTimeUtc, info.Length, text);
        return text;
    }

    private static string Expand(string source, string sourcePath, HashSet<string> includeStack, IReadOnlyDictionary<string, string>? includeOverrides = null)
    {
        var fullPath = Path.GetFullPath(sourcePath);
        if (!includeStack.Add(fullPath))
            throw new InvalidDataException($"Shader include cycle detected at '{fullPath}'.");
        try
        {
            using var reader = new StringReader(source);
            var result = new StringBuilder();
            string? line;
            while ((line = reader.ReadLine()) != null)
            {
                if (!TryGetInclude(line, out var includePath))
                {
                    result.AppendLine(line);
                    continue;
                }
                var resolved = includeOverrides != null && includeOverrides.TryGetValue(includePath, out var replacement)
                    ? Path.GetFullPath(replacement) : ResolveIncludePath(fullPath, includePath);
                result.AppendLine(Expand(ReadText(resolved), resolved, includeStack, includeOverrides));
            }
            return result.ToString();
        }
        finally { includeStack.Remove(fullPath); }
    }

    private static string ResolveIncludePath(string sourcePath, string includePath)
    {
        var local = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(sourcePath)!, includePath));
        if (File.Exists(local))
            return local;
        var engine = Path.GetFullPath(Path.Combine(BrutalForge.Runtime.EnginePaths.Shaders, includePath));
        if (File.Exists(engine))
            return engine;
        throw new FileNotFoundException($"Shader include '{includePath}' from '{sourcePath}' was not found.", local);
    }

    private static bool TryGetInclude(string line, out string path)
    {
        path = "";
        var text = line.AsSpan().TrimStart();
        if (!text.StartsWith("#include", StringComparison.Ordinal))
            return false;
        text = text["#include".Length..].TrimStart();
        if (text.Length < 2 || text[0] != '"')
            throw new InvalidDataException($"Use a quoted path for shader includes: '{line}'.");
        var end = text[1..].IndexOf('"');
        if (end < 0)
            throw new InvalidDataException($"Unterminated shader include path: '{line}'.");
        var name = text.Slice(1, end).Trim();
        if (name.IsEmpty)
            throw new InvalidDataException($"Shader include path is empty: '{line}'.");
        var trailing = text[(end + 2)..].TrimStart();
        if (!trailing.IsEmpty && !trailing.StartsWith("//", StringComparison.Ordinal) && !trailing.StartsWith("/*", StringComparison.Ordinal))
            throw new InvalidDataException($"Unexpected text after shader include path: '{line}'.");
        path = name.ToString();
        return true;
    }
}
