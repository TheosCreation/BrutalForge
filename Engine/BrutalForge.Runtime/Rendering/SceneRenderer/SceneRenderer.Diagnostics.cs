using Brutal.Numerics;
using BrutalForge.Graphics;
using BrutalForge.Runtime.Logging;
using static BrutalForge.Graphics.Gpu;
using System.Runtime.InteropServices;

namespace BrutalForge.Runtime.Rendering;

/// <summary>
/// Device diagnostics for GPUs that draw wrongly without reporting an error (missing geometry on some phones). Switched on
/// with environment variables, which Android Game Loop tests and debuggable builds set (see BrutalForgeActivity):
/// <c>BRUTALFORGE_GPU_DIAGNOSTICS=1</c> logs the GPU's limits once, then for a few main-view frames whether any level
/// fragment passed the depth test, the depth state and the centre pixel before and after the sky.
/// <c>BRUTALFORGE_NO_SKY=1</c> skips the sky, to tell geometry that is not drawn from geometry the sky covers.
/// <c>BRUTALFORGE_DIAG_FLAT=1</c> makes the world shader's fragment stage write plain magenta without any discard, and
/// <c>BRUTALFORGE_DIAG_NO_CULL=1</c> turns face culling off for materials, to tell the fragment stage from the vertex stage.
/// <c>BRUTALFORGE_DIAG_NO_DEPTH=1</c> turns the depth test off for opaque level geometry, to tell depth from rasterisation.
/// <c>BRUTALFORGE_DIAG_PROBE=1</c> makes the world shader's vertex stage colour each vertex by whether its position
/// attribute is non-zero (red), its clip w positive (green) and it lies inside the view (blue), and place it from
/// gl_VertexID instead, so every triangle rasterises; the frame's colour histogram is logged.
/// On a diagnosed frame the first level mesh draw also logs its vertex array state, its first triangle as read back from
/// the buffers and where the CPU puts that triangle in clip space.
/// </summary>
public sealed partial class SceneRenderer
{
    private static readonly bool GpuDiagnostics = Environment.GetEnvironmentVariable("BRUTALFORGE_GPU_DIAGNOSTICS") == "1";
    private static readonly bool SkyDisabled = Environment.GetEnvironmentVariable("BRUTALFORGE_NO_SKY") == "1";
    private static readonly bool DiagnosticFlatWorld = Environment.GetEnvironmentVariable("BRUTALFORGE_DIAG_FLAT") == "1";
    private static readonly bool DiagnosticNoCull = Environment.GetEnvironmentVariable("BRUTALFORGE_DIAG_NO_CULL") == "1";
    private static readonly bool DiagnosticNoDepth = Environment.GetEnvironmentVariable("BRUTALFORGE_DIAG_NO_DEPTH") == "1";
    private static readonly bool DiagnosticProbe = Environment.GetEnvironmentVariable("BRUTALFORGE_DIAG_PROBE") == "1";
    private static bool DiagnosticShader => DiagnosticFlatWorld || DiagnosticProbe;

    /// <summary>A copy of the GPU tier include that also defines <c>DIAG_FLAT</c> and/or <c>DIAG_PROBE</c> (see world.glsl).</summary>
    private static string DiagnosticTierInclude(string tierInclude)
    {
        var path = Path.Combine(Path.GetTempPath(), "brutalforge-diag-" + Path.GetFileName(tierInclude));
        var defines = (DiagnosticProbe ? "#define DIAG_PROBE\n" : "") + (DiagnosticFlatWorld && !DiagnosticProbe ? "#define DIAG_FLAT\n" : "");
        File.WriteAllText(path, defines + File.ReadAllText(tierInclude));
        return path;
    }
    private const uint DiagnosticAnySamples = 0x8C2F, DiagnosticPrimitives = 0x8C87, QueryResultValue = 0x8866;
    private int diagnosticFrame;
    private bool diagnosingFrame, diagnosticsDescribed, diagnosticPrimitivesActive;
    private GpuQuery diagnosticQuery, diagnosticPrimitivesQuery;
    private string diagnosticBeforeSky = "", diagnosticDraw = "";

    /// <summary>Starts diagnosing the main view's opaque geometry on a few chosen frames (after loading has settled).</summary>
    private void BeginGeometryDiagnostics(bool mainView)
    {
        diagnosingFrame = false;
        if (DiagnosticNoDepth && mainView)
            Disable(Capability.DepthTest);
        if (!GpuDiagnostics || !mainView)
            return;
        diagnosticFrame++;
        if (diagnosticFrame is not (60 or 240 or 600))
            return;
        if (!diagnosticsDescribed)
        {
            diagnosticsDescribed = true;
            DebugConsole.Renderer.Info($"GPU diagnostics: {GlesCompatibility.DeviceDescription}; deferred {DeferredShading}, tier {DeviceClass.Tier}, no sky {SkyDisabled}, flat {DiagnosticFlatWorld}, no cull {DiagnosticNoCull}, no depth {DiagnosticNoDepth}, probe {DiagnosticProbe}");
        }
        if (diagnosticQuery.Id == 0)
        {
            Span<GpuQuery> queries = stackalloc GpuQuery[2];
            GenQueries(queries);
            diagnosticQuery = queries[0];
            diagnosticPrimitivesQuery = queries[1];
        }
        diagnosingFrame = true;
        diagnosticDraw = "no level mesh draw";
        SceneMeshBuffer.DiagnosticDrawCapture = CaptureDiagnosticDraw;
        GetError();
        BeginQuery((QueryTarget)DiagnosticAnySamples, diagnosticQuery);
        // GL_PRIMITIVES_GENERATED (OpenGL ES 3.2): whether the draws reach primitive assembly at all.
        BeginQuery((QueryTarget)DiagnosticPrimitives, diagnosticPrimitivesQuery);
        diagnosticPrimitivesActive = GetError() == GpuError.None;
    }

    /// <summary>Ends the geometry query and records the depth state and the centre pixel the geometry left.</summary>
    private void EndGeometryDiagnostics(int2 size, bool mainView)
    {
        if (diagnosingFrame)
        {
            SceneMeshBuffer.DiagnosticDrawCapture = null;
            EndQuery((QueryTarget)DiagnosticAnySamples);
            if (diagnosticPrimitivesActive)
                EndQuery((QueryTarget)DiagnosticPrimitives);
            diagnosticBeforeSky = $"{DepthState()}; centre after geometry {CentrePixel(size)} (framebuffer {geometryFramebuffer}); colours {ColourHistogram(size)}; {WorldUniformValues()}";
        }
        if (DiagnosticNoDepth && mainView)
            Enable(Capability.DepthTest);
    }

    /// <summary>The world program's uniforms as the driver holds them after the last opaque draw (the last values set).</summary>
    private unsafe string WorldUniformValues()
    {
        var program = new GpuProgram(worldProgram.Id);
        var values = stackalloc float[16];
        var ints = stackalloc int[4];
        string Floats(string name, int count)
        {
            var location = program.GetUniformLocation(name);
            if (location < 0)
                return $"{name} -";
            Gpu.Api.GetUniform(program.Id, location, UniformType.Mat4, values);
            return $"{name} [{string.Join(' ', Enumerable.Range(0, count).Select(i => values[i].ToString("0.###", System.Globalization.CultureInfo.InvariantCulture)))}]";
        }
        string Int(string name)
        {
            var location = program.GetUniformLocation(name);
            if (location < 0)
                return $"{name} -";
            Gpu.Api.GetUniform(program.Id, location, UniformType.Int, ints);
            return $"{name} {ints[0]}";
        }
        return string.Join(", ", Floats("uViewProjection", 16), Floats("uModel", 16), Floats("uRevealProgress", 1), Floats("uHologram", 1),
            Floats("uClipPlane", 4), Floats("uVertexResolution", 1), Floats("uAlphaCutoff", 1), Int("uRigidInstances"), Int("uRigidPartBatch"),
            Int("uParticleMode"), Int("uPortalOcclusionQuery"), Int("uSurfaceMode"), Int("uBlendMode"), Int("uShadowCaster"), Int("uDeferredResolve"));
    }

    /// <summary>Logs the frame's findings once the sky (if any) is drawn.</summary>
    private void FinishGeometryDiagnostics(int2 size)
    {
        if (!diagnosingFrame)
            return;
        diagnosingFrame = false;
        Span<uint> passed = stackalloc uint[1], primitives = stackalloc uint[1];
        GetQueryObjectuiv(diagnosticQuery.Id, (QueryResult)QueryResultValue, passed);
        var generated = "unavailable";
        if (diagnosticPrimitivesActive)
        {
            GetQueryObjectuiv(diagnosticPrimitivesQuery.Id, (QueryResult)QueryResultValue, primitives);
            generated = primitives[0].ToString(System.Globalization.CultureInfo.InvariantCulture);
        }
        BindFramebuffer(FramebufferTarget.Framebuffer, new GpuFramebuffer(sceneTarget.Framebuffer));
        DebugConsole.Renderer.Info($"GPU diagnostics frame {diagnosticFrame}: geometry samples passed {passed[0] != 0}, primitives generated {generated}; {diagnosticBeforeSky}; centre after sky {CentrePixel(size)}; error {GetError()}");
        DebugConsole.Renderer.Info($"GPU diagnostics frame {diagnosticFrame} first level draw: {diagnosticDraw}");
    }

    /// <summary>Records the first level mesh draw of a diagnosed frame (the backend describes its vertex input, first
    /// triangle and samplers; see <see cref="GpuApi.DescribeDraw"/>).</summary>
    private void CaptureDiagnosticDraw(int firstIndexBytes, int indexCount, int baseVertex)
        => diagnosticDraw = Gpu.Api.DescribeDraw(worldProgram, firstIndexBytes, indexCount, baseVertex);

    /// <summary>The most common colours (quantised to 1/8) in the bound framebuffer's first colour attachment.</summary>
    private unsafe string ColourHistogram(int2 size)
    {
        if (size.X <= 0 || size.Y <= 0)
            return "-";
        var floating = geometryFramebuffer != sceneTarget.Framebuffer;
        var count = size.X * size.Y;
        var counts = new Dictionary<int, int>();
        if (floating)
        {
            var pixels = new float[count * 4];
            fixed (float* data = pixels)
                ReadPixels(0, 0, size.X, size.Y, PixelLayout.Rgba, PixelType.Float, data);
            for (var i = 0; i < count; i++)
                Count(Quantise(pixels[i * 4]), Quantise(pixels[i * 4 + 1]), Quantise(pixels[i * 4 + 2]));
        }
        else
        {
            var pixels = new byte[count * 4];
            fixed (byte* data = pixels)
                ReadPixels(0, 0, size.X, size.Y, PixelLayout.Rgba, PixelType.UnsignedByte, data);
            for (var i = 0; i < count; i++)
                Count(pixels[i * 4] >> 5, pixels[i * 4 + 1] >> 5, pixels[i * 4 + 2] >> 5);
        }
        return string.Join(", ", counts.OrderByDescending(pair => pair.Value).Take(6)
            .Select(pair => $"({(pair.Key >> 6) / 7f:0.##},{((pair.Key >> 3) & 7) / 7f:0.##},{(pair.Key & 7) / 7f:0.##}) {pair.Value * 100f / count:0.#}%"));

        static int Quantise(float value) => Math.Clamp((int)(value * 8), 0, 7);
        void Count(int r, int g, int b)
        {
            var key = (r << 6) | (g << 3) | b;
            counts[key] = counts.GetValueOrDefault(key) + 1;
        }
    }

    private static string DepthState() => Gpu.Api.DescribeDepthState();

    private unsafe string CentrePixel(int2 size)
    {
        byte* rgba = stackalloc byte[4];
        ReadPixels(size.X / 2, size.Y / 2, 1, 1, PixelLayout.Rgba, PixelType.UnsignedByte, rgba);
        return $"rgba({rgba[0]},{rgba[1]},{rgba[2]},{rgba[3]})";
    }
}
