using Brutal.ImGuiApi;
using Brutal.Numerics;
using BrutalForge.Graphics;
using BrutalForge.Runtime.Rendering;
using static BrutalForge.Graphics.Gpu;
namespace BrutalForge.Runtime.UI;

public sealed unsafe class TextShader : IDisposable
{
    private GpuProgram program;
    public double? PresentationTime;
    private static readonly ImDrawCallback begin = Begin, end = End;
    private static GpuProgram previous;
    internal struct Parameters
    {
        public GpuProgram Program; public float Time; public float2 Position, Size;
    }
    /// <summary>The draw callbacks' addresses, by which the graphics layer's UI renderer recognises them.</summary>
    internal static nint BeginCallback => System.Runtime.InteropServices.Marshal.GetFunctionPointerForDelegate(begin);
    internal static nint EndCallback => System.Runtime.InteropServices.Marshal.GetFunctionPointerForDelegate(end);
    public void Initialize()
    {
        using var vertex = CreateShader(ShaderType.Vertex);
        using var fragment = CreateShader(ShaderType.Fragment);
        var source = Path.Combine(BrutalForge.Runtime.EnginePaths.Shaders, "ui-text.glsl");
        ShaderSourceLoader.Compile(vertex, source, ShaderStage.Vertex);
        ShaderSourceLoader.Compile(fragment, source, ShaderStage.Fragment);
        program = CreateProgram();
        try
        {
            program.Attach(vertex).Attach(fragment).Link();
        }
        catch { program.Dispose(); program = default; throw; }
    }
    public void Push(ImDrawListPtr draw)
    {
        var viewport = ImGui.GetWindowViewport();
        var data = new Parameters { Program = program, Time = (float)(PresentationTime ?? ImGui.GetTime()), Position = viewport.Pos, Size = ImGui.GetIO().DisplaySize };
        draw.AddCallback(begin, in data);
    }
    public void Pop(ImDrawListPtr draw) => draw.AddCallback(end, default);
    private static void Begin(ImDrawList* list, ImDrawCmd* command)
    {
        Span<int> current = stackalloc int[1];
        GetIntegerv(StateQuery.CurrentProgram, current);
        previous = new GpuProgram((uint)current[0]);
        var data = *(Parameters*)command->UserCallbackData;
        var shader = data.Program;
        shader.Use();
        shader.Uniform(shader.GetUniformLocation("uTime\0"u8), data.Time);
        shader.Uniform(shader.GetUniformLocation("uDisplayPos\0"u8), data.Position);
        shader.Uniform(shader.GetUniformLocation("uDisplaySize\0"u8), data.Size);
        shader.Uniform(shader.GetUniformLocation("Texture\0"u8), 0);
    }
    private static void End(ImDrawList* list, ImDrawCmd* command) => previous.Use();
    public void Dispose()
    {
        if (program.Id != 0)
            program.Dispose();
        program = default;
    }
}
