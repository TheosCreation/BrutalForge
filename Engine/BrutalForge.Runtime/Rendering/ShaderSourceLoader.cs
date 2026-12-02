using System.Text;
using Brutal.OpenGlApi;

namespace BrutalForge.Runtime.Rendering;

/// <summary>
/// Loads GLSL files with optional stage sections and relative includes. Each stage's <c>#version</c> is raised to the
/// current OpenGL context's GLSL version (<see cref="ContextVersion"/>, e.g. 460 on OpenGL 4.6), so one source can use
/// newer features behind <c>#if __VERSION__ &gt;= 430</c> and still compile, without them, on older contexts (410, 330).
/// </summary>
public static class ShaderSourceLoader
{
    private static int contextVersion;

    /// <summary>
    /// The GLSL version of the current OpenGL context (330, 400, 410, 420, 430, 440, 450 or 460), or 0 when no context is
    /// loaded; shaders are compiled at this version.
    /// </summary>
    public static unsafe int ContextVersion
    {
        get
        {
            if (contextVersion != 0 || OpenGl.Native.glGetIntegerv == null)
                return contextVersion;
            int major = 0, minor = 0;
            OpenGl.Native.glGetIntegerv((GlEnum)0x821B, &major);
            OpenGl.Native.glGetIntegerv((GlEnum)0x821C, &minor);
            return contextVersion = major > 3 || major == 3 && minor >= 3 ? major * 100 + minor * 10 : 0;
        }
    }

    /// <summary>
    /// Compiles one stage of a GLSL file into <paramref name="shader"/> at <see cref="ContextVersion"/>; if that fails, at
    /// the version the file declares, so a shader written for an older version keeps working.
    /// </summary>
    public static void Compile(GlShader shader, string path, ShaderStage stage, IReadOnlyDictionary<string, string>? includeOverrides = null)
    {
        try
        {
            shader.SetSource(ReadFile(path, stage, includeOverrides)).Compile();
        }
        catch (Exception exception) when (ContextVersion != 0)
        {
            Logging.DebugConsole.Renderer.Warning($"{Path.GetFileName(path)} ({stage}) did not compile as GLSL {ContextVersion}; using its declared version. {exception.Message}");
            shader.SetSource(ReadFile(path, stage, includeOverrides, upgradeVersion: false)).Compile();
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

    /// <summary>Reads one stage; <paramref name="upgradeVersion"/> false keeps the file's own <c>#version</c> (offline compilers).</summary>
    public static byte[] ReadFile(string path, ShaderStage stage, IReadOnlyDictionary<string, string>? includeOverrides, bool upgradeVersion)
    {
        var fullPath = Path.GetFullPath(path);
        var source = File.ReadAllText(fullPath);
        var expanded = Expand(SelectStage(source, stage), fullPath, new(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal), includeOverrides);
        return Encoding.UTF8.GetBytes(upgradeVersion ? UpgradeVersion(expanded, ContextVersion) : expanded);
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
                result.AppendLine(Expand(File.ReadAllText(resolved), resolved, includeStack, includeOverrides));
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
