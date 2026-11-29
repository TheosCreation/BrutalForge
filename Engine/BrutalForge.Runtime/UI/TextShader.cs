using Brutal.ImGuiApi;
using Brutal.Numerics;
using Brutal.OpenGlApi;
using BrutalForge.Runtime.Rendering;
using static Brutal.OpenGlApi.OpenGl;

namespace BrutalForge.Runtime.UI;

public sealed unsafe class TextShader : IDisposable
{
    private GlProgram program;
    public double? PresentationTime;
    private static readonly ImDrawCallback begin = Begin, end = End;
    private static GlProgram previous;
    private struct Parameters
    {
        public GlProgram Program; public float Time; public float2 Position, Size;
    }
    public void Initialize()
    {
        using var vertex = CreateShader(GlShaderType.Vertex);
        using var fragment = CreateShader(GlShaderType.Fragment);
        var source = Path.Combine(BrutalForge.Runtime.EnginePaths.Shaders, "ui-text.glsl");
        vertex.SetSource(ShaderSourceLoader.ReadFile(source, ShaderStage.Vertex)).Compile();
        fragment.SetSource(ShaderSourceLoader.ReadFile(source, ShaderStage.Fragment)).Compile();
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
        GetIntegerv(GL_CURRENT_PROGRAM, current);
        previous = new GlProgram((uint)current[0]);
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
