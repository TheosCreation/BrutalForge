using Brutal.ImGuiApi;
using Brutal.Numerics;
using BrutalForge.Graphics;
using BrutalForge.Runtime.Rendering;
using static BrutalForge.Graphics.Gpu;
namespace BrutalForge.Runtime.UI;

internal sealed unsafe class ScanlineShader : IDisposable
{
    private GpuProgram program;
    private static readonly ImDrawCallback begin = Begin, end = End;
    private static GpuProgram previous;

    /// <summary>The draw callbacks' addresses, by which the graphics layer's UI renderer recognises them.</summary>
    internal static nint BeginCallback => System.Runtime.InteropServices.Marshal.GetFunctionPointerForDelegate(begin);
    internal static nint EndCallback => System.Runtime.InteropServices.Marshal.GetFunctionPointerForDelegate(end);

    internal struct Parameters
    {
        public GpuProgram Program;
        public float2 DisplayPosition, DisplaySize, NoiseSpeed;
        public float4 Background, LineColor;
        public float Time, LineCount, BandWidth, ScrollSpeed, FlickerAmount, NoiseAmount, NoiseScale, Opacity;
    }

    public void Initialize()
    {
        if (program.Id != 0)
            return;
        using var vertex = CreateShader(ShaderType.Vertex);
        using var fragment = CreateShader(ShaderType.Fragment);
        ShaderSourceLoader.Compile(vertex, Path.Combine(BrutalForge.Runtime.EnginePaths.Shaders, "ui-text.glsl"), ShaderStage.Vertex);
        ShaderSourceLoader.Compile(fragment, Path.Combine(BrutalForge.Runtime.EnginePaths.Shaders, "ui-scanlines.frag"), ShaderStage.Fragment);
        program = CreateProgram();
        try
        {
            program.Attach(vertex).Attach(fragment).Link();
        }
        catch { program.Dispose(); program = default; throw; }
    }

    public void Draw(ImDrawListPtr draw, float2 min, float2 max, float height, double time, Color background, Color lineColor,
        float spacing, float thickness, float scrollSpeed, float flickerAmount, float noiseAmount, float noiseScale, float2 noiseSpeed, float opacity)
    {
        if (program.Id == 0)
            throw new InvalidOperationException("The scanline shader is not initialized.");
        spacing = float.IsFinite(spacing) ? Math.Max(1, spacing) : 22;
        height = float.IsFinite(height) ? Math.Max(1, height) : 1;
        var viewport = ImGui.GetWindowViewport();
        var data = new Parameters
        {
            Program = program,
            DisplayPosition = viewport.Pos,
            DisplaySize = ImGui.GetIO().DisplaySize,
            Background = background,
            LineColor = lineColor,
            Time = double.IsFinite(time) ? (float)time : 0,
            LineCount = height / spacing,
            BandWidth = Math.Clamp((float.IsFinite(thickness) ? Math.Max(0, thickness) : 0) / spacing, 0, 1),
            ScrollSpeed = float.IsFinite(scrollSpeed) ? scrollSpeed / spacing : 0,
            FlickerAmount = float.IsFinite(flickerAmount) ? Math.Clamp(flickerAmount, 0, 1) : 0,
            NoiseAmount = float.IsFinite(noiseAmount) ? Math.Clamp(noiseAmount, 0, 1) : 0,
            NoiseScale = float.IsFinite(noiseScale) ? Math.Max(0, noiseScale) : 2000,
            NoiseSpeed = new(float.IsFinite(noiseSpeed.X) ? noiseSpeed.X : 0, float.IsFinite(noiseSpeed.Y) ? noiseSpeed.Y : 0),
            Opacity = float.IsFinite(opacity) ? Math.Clamp(opacity, 0, 1) : 0
        };
        draw.AddCallback(begin, in data);
        draw.AddImage(new ImTextureRef { _TexID = new ImTextureID(0) }, min, max, new float2(0), new float2(1), new ImColor8(255, 255, 255));
        draw.AddCallback(end, default);
    }

    private static void Begin(ImDrawList* list, ImDrawCmd* command)
    {
        Span<int> current = stackalloc int[1];
        GetIntegerv(StateQuery.CurrentProgram, current);
        previous = new GpuProgram((uint)current[0]);
        var data = *(Parameters*)command->UserCallbackData;
        var shader = data.Program;
        shader.Use();
        shader.Uniform(shader.GetUniformLocation("uTime\0"u8), data.Time);
        shader.Uniform(shader.GetUniformLocation("uDisplayPos\0"u8), data.DisplayPosition);
        shader.Uniform(shader.GetUniformLocation("uDisplaySize\0"u8), data.DisplaySize);
        shader.Uniform(shader.GetUniformLocation("uBackground\0"u8), data.Background);
        shader.Uniform(shader.GetUniformLocation("uLineColor\0"u8), data.LineColor);
        shader.Uniform(shader.GetUniformLocation("uLineCount\0"u8), data.LineCount);
        shader.Uniform(shader.GetUniformLocation("uBandWidth\0"u8), data.BandWidth);
        shader.Uniform(shader.GetUniformLocation("uScrollSpeed\0"u8), data.ScrollSpeed);
        shader.Uniform(shader.GetUniformLocation("uFlickerAmount\0"u8), data.FlickerAmount);
        shader.Uniform(shader.GetUniformLocation("uNoiseAmount\0"u8), data.NoiseAmount);
        shader.Uniform(shader.GetUniformLocation("uNoiseScale\0"u8), data.NoiseScale);
        shader.Uniform(shader.GetUniformLocation("uNoiseSpeed\0"u8), data.NoiseSpeed);
        shader.Uniform(shader.GetUniformLocation("uOpacity\0"u8), data.Opacity);
    }

    private static void End(ImDrawList* list, ImDrawCmd* command) => previous.Use();
    public void Dispose()
    {
        if (program.Id != 0)
            program.Dispose();
        program = default;
    }
}
