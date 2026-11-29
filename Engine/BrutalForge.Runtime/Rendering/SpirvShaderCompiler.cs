using System.Text;
using Brutal.ShaderCApi;

namespace BrutalForge.Runtime.Rendering;

/// <summary>Shader Stage.</summary>
/// <remarks>Full reference: <seealso href="file:///C:/Users/Theo/RiderProjects/HelloBrutal/.build/ScriptReference/BrutalForge.Runtime.Rendering.ShaderStage.html">Open in Script Reference</seealso>.</remarks>
public enum ShaderStage
{
    Vertex, Fragment, Compute, Geometry, TessellationControl, TessellationEvaluation
}
/// <summary>Shader Target.</summary>
/// <remarks>Full reference: <seealso href="file:///C:/Users/Theo/RiderProjects/HelloBrutal/.build/ScriptReference/BrutalForge.Runtime.Rendering.ShaderTarget.html">Open in Script Reference</seealso>.</remarks>
public enum ShaderTarget
{
    Vulkan, OpenGl
}

public static unsafe class SpirvShaderCompiler
{
    public static byte[] Compile(ReadOnlySpan<byte> source, string sourcePath, ShaderStage stage, ShaderTarget target = ShaderTarget.Vulkan, bool debug = false)
    {
        if (source.IsEmpty)
            throw new ArgumentException("Shader source is empty.", nameof(source));
        var sourceText = ShaderSourceLoader.SelectStage(Encoding.UTF8.GetString(source), stage);
        using var compiler = ShaderC.CreateCompiler();
        using var options = ShaderC.CreateCompilerOptions();
        options.SetTargetEnv(target == ShaderTarget.Vulkan ? TargetEnv.Vulkan : TargetEnv.Opengl,
            (uint)(target == ShaderTarget.Vulkan ? EnvVersion.Vulkan_1_3 : EnvVersion.Opengl_4_5));
        options.SetAutoMapLocations(true);
        options.SetAutoBindUniforms(true);
        options.SetOptimizationLevel(debug ? OptimizationLevel.Zero : OptimizationLevel.Performance);
        if (debug)
            options.SetGenerateDebugInfo();
        options.SetDefaultIncludeCallbacks();
        var kind = stage switch
        {
            ShaderStage.Vertex => ShaderKind.VertexShader,
            ShaderStage.Fragment => ShaderKind.FragmentShader,
            ShaderStage.Compute => ShaderKind.ComputeShader,
            ShaderStage.Geometry => ShaderKind.GeometryShader,
            ShaderStage.TessellationControl => ShaderKind.TessControlShader,
            ShaderStage.TessellationEvaluation => ShaderKind.TessEvaluationShader,
            _ => throw new ArgumentOutOfRangeException(nameof(stage))
        };
        using var result = compiler.Compile(Encoding.UTF8.GetBytes(sourceText), kind, Encoding.UTF8.GetBytes(sourcePath), "main"u8, options);
        return new ReadOnlySpan<byte>(result.GetBytes(), checked((int)result.GetLength().Value)).ToArray();
    }
    public static byte[] CompileFile(string path, ShaderStage stage, ShaderTarget target = ShaderTarget.Vulkan, bool debug = false)
        => Compile(ShaderSourceLoader.ReadFile(path, stage), Path.GetFullPath(path), stage, target, debug);
}
