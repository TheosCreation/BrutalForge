using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace BrutalForge.Graphics.Vulkan;

/// <summary>
/// Compiles a program's desktop GLSL stages to SPIR-V for Vulkan with the native shader translator (glslang under Vulkan's
/// relaxed GLSL rules, see Engine/BrutalForge.Runtime/Native/ShaderTranslator). Vertex stages get OpenGL's clip-space depth
/// (-1..1) remapped to Vulkan's (0..1). Results are cached in memory and on disk, keyed by the sources.
/// </summary>
internal static partial class SpirvCompiler
{
    // Bump when the compiler, its options or the source preparation change, so cached SPIR-V is rebuilt.
    private const int Revision = 3;
    private static readonly ConcurrentDictionary<string, uint[][]> Memory = new(StringComparer.Ordinal);
    private static string? cacheDirectory;

    /// <summary>Where compiled programs are kept between runs.</summary>
    public static string CacheDirectory
    {
        get => cacheDirectory ??= Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.Create),
            "BrutalForge", "ShaderCache", "spirv");
        set => cacheDirectory = value;
    }

    /// <summary>The SPIR-V of each stage, in the order given.</summary>
    /// <exception cref="GpuShaderException">A stage does not compile, or the stages do not link.</exception>
    public static uint[][] Compile(IReadOnlyList<(ShaderType Type, string Source)> stages)
    {
        var prepared = stages.Select(stage => (stage.Type, Source: Prepare(stage.Type, stage.Source))).ToArray();
        var key = Key(prepared);
        if (Memory.TryGetValue(key, out var cached))
            return cached;
        var file = Path.Combine(CacheDirectory, key + ".spv");
        try
        {
            if (File.Exists(file) && Read(File.ReadAllBytes(file), prepared.Length) is { } loaded)
                return Memory[key] = loaded;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        var compiled = CompileNative(prepared);
        Memory[key] = compiled;
        try
        {
            Directory.CreateDirectory(CacheDirectory);
            var temporary = file + "." + Environment.CurrentManagedThreadId + ".tmp";
            File.WriteAllBytes(temporary, Write(compiled));
            File.Move(temporary, file, true);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        return compiled;
    }

    /// <summary>
    /// Vertex stages: wraps main so gl_Position's depth goes from OpenGL's -1..1 to Vulkan's 0..1. The version line is
    /// raised to 450 when lower (Vulkan's relaxed rules need it).
    /// </summary>
    private static string Prepare(ShaderType type, string source)
    {
        source = VersionLine().Replace(source, match => int.TryParse(match.Groups[1].Value, out var version) && version < 450 ? "#version 450" : match.Value, 1);
        if (type != ShaderType.Vertex)
            return source;
        var main = MainFunction().Match(source);
        if (!main.Success)
            return source;
        return source[..main.Index] + "void brutal_vertex_main(" + source[(main.Index + main.Length)..]
            + "\nvoid main() { brutal_vertex_main(); gl_Position.z = (gl_Position.z + gl_Position.w) * 0.5; }\n";
    }

    [GeneratedRegex(@"#version\s+(\d+)[^\n]*")]
    private static partial Regex VersionLine();
    [GeneratedRegex(@"\bvoid\s+main\s*\(")]
    private static partial Regex MainFunction();

    private static int StageNumber(ShaderType type) => type switch
    {
        ShaderType.Vertex => 0, ShaderType.Fragment => 1, ShaderType.Compute => 2, ShaderType.Geometry => 3,
        ShaderType.TessControl => 4, _ => 5
    };

    private static unsafe uint[][] CompileNative((ShaderType Type, string Source)[] stages)
    {
        var count = stages.Length;
        var sources = new byte[count][];
        var handles = new GCHandle[count];
        var pointers = stackalloc byte*[count];
        var numbers = stackalloc int[count];
        var spirv = stackalloc uint*[count];
        var words = stackalloc int[count];
        try
        {
            for (var i = 0; i < count; i++)
            {
                sources[i] = Encoding.UTF8.GetBytes(stages[i].Source + '\0');
                handles[i] = GCHandle.Alloc(sources[i], GCHandleType.Pinned);
                pointers[i] = (byte*)handles[i].AddrOfPinnedObject();
                numbers[i] = StageNumber(stages[i].Type);
                spirv[i] = null;
            }
            byte* error = null;
            if (bf_shader_compile_vulkan(count, pointers, numbers, spirv, words, &error) == 0)
            {
                var message = Marshal.PtrToStringUTF8((nint)error)?.Trim() ?? "unknown error";
                bf_shader_translator_free(error);
                throw new GpuShaderException($"The shader did not compile for Vulkan: {message}");
            }
            var result = new uint[count][];
            for (var i = 0; i < count; i++)
            {
                result[i] = new ReadOnlySpan<uint>(spirv[i], words[i]).ToArray();
                bf_shader_translator_free(spirv[i]);
            }
            return result;
        }
        finally
        {
            foreach (var handle in handles)
                if (handle.IsAllocated)
                    handle.Free();
        }
    }

    private static string Key((ShaderType Type, string Source)[] stages)
    {
        var text = new StringBuilder().Append(Revision);
        foreach (var (type, source) in stages)
            text.Append('|').Append((uint)type).Append('|').Append(source.Length).Append('|').Append(source);
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text.ToString())).AsSpan(0, 16));
    }

    private static byte[] Write(uint[][] stages)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write(stages.Length);
        foreach (var stage in stages)
        {
            writer.Write(stage.Length);
            writer.Write(MemoryMarshal.AsBytes(stage.AsSpan()));
        }
        return stream.ToArray();
    }

    private static uint[][]? Read(byte[] data, int count)
    {
        using var reader = new BinaryReader(new MemoryStream(data));
        if (reader.ReadInt32() != count)
            return null;
        var result = new uint[count][];
        for (var i = 0; i < count; i++)
        {
            var length = reader.ReadInt32();
            var bytes = reader.ReadBytes(length * 4);
            if (bytes.Length != length * 4)
                return null;
            result[i] = MemoryMarshal.Cast<byte, uint>(bytes).ToArray();
        }
        return result;
    }

    [LibraryImport("shadertranslator")]
    private static unsafe partial int bf_shader_compile_vulkan(int count, byte** sources, int* stages, uint** spirv, int* words, byte** error);
    [LibraryImport("shadertranslator")]
    private static unsafe partial void bf_shader_translator_free(void* memory);
}
