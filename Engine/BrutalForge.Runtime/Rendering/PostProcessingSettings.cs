using System.Text.Json;
namespace BrutalForge.Runtime.Rendering;

// Project defaults are packaged alongside the game; player intensity sliders remain personal.
public sealed class PostProcessingSettings
{
    public bool Enabled { get; set; } = true;
    public float MotionScale { get; set; } = 1;
    public float ChromaticScale { get; set; } = 1;
    public float SoftBlur { get; set; } = 0;
    public float FocusStart { get; set; } = 500;
    public float FocusEnd { get; set; } = 1000;
    public float FocusRadius { get; set; } = 1;
    public int ToneMapping { get; set; } = 0;
    public float Exposure { get; set; } = 1.25f;
    /// <summary>Glow around HDR colour brighter than <see cref="BloomThreshold"/>.</summary>
    public bool Bloom { get; set; }
    public float BloomThreshold { get; set; } = 1;
    /// <summary>Fraction of the threshold over which bloom fades in, instead of a hard cut-off.</summary>
    public float BloomSoftKnee { get; set; } = .5f;
    public float BloomIntensity { get; set; } = .6f;
    /// <summary>Horizontal plus vertical blur pass pairs; more passes give a wider glow.</summary>
    public int BloomPasses { get; set; } = 5;
    /// <summary>Distance between blur taps in half-resolution texels.</summary>
    public float BloomSpread { get; set; } = 1;
    /// <summary>Automatically placed, baked reflection probes; materials reflect them by their Smoothness.</summary>
    public bool Reflections { get; set; } = true;
    /// <summary>Distance between probes on the placement grid, in world units (widened to fit the probe limit).</summary>
    public float ReflectionProbeSpacing { get; set; } = 8;
    public float ReflectionIntensity { get; set; } = 1;
    /// <summary>Probe cube faces re-baked per frame after the level changes; each is one small render of the level.</summary>
    public int ReflectionFacesPerFrame { get; set; } = 2;
    /// <summary>The project's settings file (Rendering/post-processing.json under its assets), set by the game before renderers are created.</summary>
    public static string FilePath { get; set; } = "";
    public static PostProcessingSettings Load()
    {
        if (FilePath.Length == 0 || !File.Exists(FilePath))
            return new();
        try
        {
            var value = JsonSerializer.Deserialize<PostProcessingSettings>(File.ReadAllText(FilePath)) ?? new();
            value.Validate();
            return value;
        }
        catch (Exception e) when (e is IOException or JsonException) { return new(); }
    }
    public void Validate()
    {
        static float Safe(float v, float fallback, float lo, float hi) => float.IsFinite(v) ? Math.Clamp(v, lo, hi) : fallback;
        MotionScale = Safe(MotionScale, 1, 0, 3);
        ChromaticScale = Safe(ChromaticScale, 1, 0, 3);
        SoftBlur = Safe(SoftBlur, 0, 0, 8);
        FocusStart = Safe(FocusStart, 500, .04f, 2999);
        FocusEnd = Safe(FocusEnd, 1000, FocusStart + .01f, 3000);
        FocusRadius = Safe(FocusRadius, 1, 0, 8);
        Exposure = Safe(Exposure, 1.25f, .05f, 8);
        ToneMapping = Math.Clamp(ToneMapping, 0, 3);
        BloomThreshold = Safe(BloomThreshold, 1, 0, 10);
        BloomSoftKnee = Safe(BloomSoftKnee, .5f, 0, 1);
        BloomIntensity = Safe(BloomIntensity, .6f, 0, 4);
        BloomPasses = Math.Clamp(BloomPasses, 1, 10);
        BloomSpread = Safe(BloomSpread, 1, .25f, 4);
        ReflectionProbeSpacing = Safe(ReflectionProbeSpacing, 8, 2, 100);
        ReflectionIntensity = Safe(ReflectionIntensity, 1, 0, 2);
        ReflectionFacesPerFrame = Math.Clamp(ReflectionFacesPerFrame, 1, 48);
    }
    public void Save()
    {
        Validate();
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        File.WriteAllText(FilePath, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
    }
}
