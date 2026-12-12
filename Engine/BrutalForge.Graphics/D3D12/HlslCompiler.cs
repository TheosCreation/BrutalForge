using System.Runtime.Versioning;
using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Vortice.Dxc;

namespace BrutalForge.Graphics.D3D12;

/// <summary>
/// Turns a program's SPIR-V (from <see cref="Vulkan.SpirvCompiler"/>, bindings already laid out by
/// <see cref="Vulkan.ProgramObject.Reflect"/>) into DXIL for Direct3D 12: the native shader translator writes HLSL
/// (SPIRV-Cross; vertex stages negate Y), DXC compiles it for Shader Model 6.0. Binding i is register i of its kind in
/// space 0; the vertex-info and work-group-count constants SPIRV-Cross adds are placed in space 1
/// (<see cref="VertexInfoRegister"/>, <see cref="WorkgroupsRegister"/>). DXIL is cached in memory and on disk by the HLSL.
/// </summary>
[SupportedOSPlatform("windows")]
internal static partial class HlslCompiler
{
    // Bump when the translation, its options or the compiler arguments change, so cached DXIL is rebuilt.
    private const int Revision = 1;
    /// <summary>Register (space 1) of SPIRV_Cross_VertexInfo: gl_BaseVertex and gl_BaseInstance.</summary>
    public const int VertexInfoRegister = 0;
    /// <summary>Register (space 1) of SPIRV_Cross_NumWorkgroups: gl_NumWorkGroups.</summary>
    public const int WorkgroupsRegister = 1;
    private static readonly ConcurrentDictionary<string, byte[]> Memory = new(StringComparer.Ordinal);
    private static string? cacheDirectory;

    /// <summary>A compiled stage and the engine constants it reads.</summary>
    public readonly record struct Stage(byte[] Bytecode, bool VertexInfo, bool Workgroups);

    public static string CacheDirectory
    {
        get => cacheDirectory ??= Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.Create),
            "BrutalForge", "ShaderCache", "dxil");
        set => cacheDirectory = value;
    }

    /// <exception cref="GpuShaderException">The stage does not translate or compile.</exception>
    public static Stage Compile(ShaderType type, uint[] spirv)
    {
        var hlsl = Translate(spirv, type == ShaderType.Vertex);
        var vertexInfo = hlsl.Contains("SPIRV_Cross_VertexInfo", StringComparison.Ordinal);
        var workgroups = hlsl.Contains("SPIRV_Cross_NumWorkgroups", StringComparison.Ordinal);
        hlsl = AuxiliaryBuffer().Replace(hlsl, match => $"cbuffer {match.Groups[1].Value} : register(b{(match.Groups[1].Value == "SPIRV_Cross_VertexInfo" ? VertexInfoRegister : WorkgroupsRegister)}, space1)");
        var profile = type switch
        {
            ShaderType.Vertex => "vs_6_0",
            ShaderType.Fragment => "ps_6_0",
            ShaderType.Compute => "cs_6_0",
            ShaderType.Geometry => "gs_6_0",
            ShaderType.TessControl => "hs_6_0",
            _ => "ds_6_0"
        };
        var key = Key(profile, hlsl);
        if (Memory.TryGetValue(key, out var cached))
            return new Stage(cached, vertexInfo, workgroups);
        var file = Path.Combine(CacheDirectory, key + ".dxil");
        try
        {
            if (File.Exists(file))
                return new Stage(Memory[key] = File.ReadAllBytes(file), vertexInfo, workgroups);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        var bytecode = CompileDxil(hlsl, profile);
        Memory[key] = bytecode;
        try
        {
            Directory.CreateDirectory(CacheDirectory);
            var temporary = file + "." + Environment.CurrentManagedThreadId + ".tmp";
            File.WriteAllBytes(temporary, bytecode);
            File.Move(temporary, file, true);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        return new Stage(bytecode, vertexInfo, workgroups);
    }

    /// <summary>Compiles HLSL the engine wrote itself (presenting, blits) for <paramref name="profile"/>.</summary>
    public static byte[] CompileSource(string hlsl, string profile)
    {
        var key = Key(profile, hlsl);
        return Memory.TryGetValue(key, out var cached) ? cached : Memory[key] = CompileDxil(hlsl, profile);
    }

    [GeneratedRegex(@"cbuffer\s+(SPIRV_Cross_VertexInfo|SPIRV_Cross_NumWorkgroups)\b(\s*:\s*register\([^)]*\))?")]
    private static partial Regex AuxiliaryBuffer();

    private static byte[] CompileDxil(string hlsl, string profile)
    {
        // Optimised, without debug information; matrices as SPIRV-Cross lays them out (it writes their packing itself).
        using var result = DxcCompiler.Compile(hlsl, ["-E", "main", "-T", profile, "-O3", "-Qstrip_debug", "-Qstrip_reflect"]);
        if (result.GetStatus().Failure)
            throw new GpuShaderException($"The shader did not compile for Direct3D 12: {result.GetErrors()}\n{hlsl}");
        return result.GetObjectBytecodeArray();
    }

    private static unsafe string Translate(uint[] spirv, bool vertex)
    {
        byte* error = null;
        byte* output;
        fixed (uint* words = spirv)
            output = bf_shader_spirv_to_hlsl(words, spirv.Length, 60, vertex ? 1 : 0, &error);
        if (output == null)
        {
            var message = Marshal.PtrToStringUTF8((nint)error)?.Trim() ?? "unknown error";
            bf_shader_translator_free(error);
            throw new GpuShaderException($"The shader did not translate to HLSL: {message}");
        }
        var hlsl = Marshal.PtrToStringUTF8((nint)output)!;
        bf_shader_translator_free(output);
        return hlsl;
    }

    private static string Key(string profile, string hlsl)
        => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{Revision}|{profile}|{hlsl}")).AsSpan(0, 16));

    [LibraryImport("shadertranslator")]
    private static unsafe partial byte* bf_shader_spirv_to_hlsl(uint* spirv, int words, int shaderModel, int flipVertexY, byte** error);
    [LibraryImport("shadertranslator")]
    private static unsafe partial void bf_shader_translator_free(void* memory);
}
