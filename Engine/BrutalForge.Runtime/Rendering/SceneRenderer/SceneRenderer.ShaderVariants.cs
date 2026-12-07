using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using BrutalForge.Graphics;
using BrutalForge.Runtime.Logging;
using BrutalForge.Runtime.Text;

namespace BrutalForge.Runtime.Rendering;

/// <summary>
/// World shader variants: the world shader is one large shader with every surface feature (triplanar mapping, shadows,
/// reflections, particles, reveal effects, game surface modes...) behind uniform switches. GPUs, mobile ones above all,
/// pay for the code of switched-off features anyway (registers, and drivers that run both sides of a branch), so each
/// draw uses a copy of the shader compiled without the features its uniforms leave off.
/// </summary>
/// <remarks>
/// <para>
/// Nothing changes for callers: uniforms are still set with <c>WorldUniform</c>, and the renderer remembers every value.
/// Just before each world draw (<see cref="BeforeWorldDraw"/>) the current values give the variant key; when it differs
/// from the bound variant's, that variant is bound (compiled the first time) and given the values it has not seen. A
/// feature is compiled out only when its uniforms switch it off, so every variant draws exactly what the full shader
/// would. The full shader (key 0) is the one <see cref="ReloadShaders"/> checks and the fallback when a variant fails.
/// </para>
/// <para><c>BRUTALFORGE_WORLD_VARIANTS=0</c> draws everything with the full shader, to compare.</para>
/// </remarks>
public sealed partial class SceneRenderer
{
    [Flags]
    private enum WorldFeatureOff
    {
        SurfaceEffects = 1 << 0,
        Triplanar = 1 << 1,
        Snow = 1 << 2,
        Reveal = 1 << 3,
        Shadows = 1 << 4,
        Reflections = 1 << 5,
        Particles = 1 << 6,
        Rigid = 1 << 7,
        LocalLights = 1 << 8,
        Deferred = 1 << 9,
        Retro = 1 << 10,
        Headlamp = 1 << 11,
        /// <summary>Not a feature: opaque shadow casters without alpha testing need depth alone.</summary>
        DepthOnly = 1 << 12
    }

    private static readonly (WorldFeatureOff Flag, string Define)[] VariantDefines =
    [
        (WorldFeatureOff.SurfaceEffects, "WORLD_NO_SURFACE_EFFECTS"), (WorldFeatureOff.Triplanar, "WORLD_NO_TRIPLANAR"),
        (WorldFeatureOff.Snow, "WORLD_NO_SNOW"), (WorldFeatureOff.Reveal, "WORLD_NO_REVEAL"), (WorldFeatureOff.Shadows, "WORLD_NO_SHADOWS"),
        (WorldFeatureOff.Reflections, "WORLD_NO_REFLECTIONS"), (WorldFeatureOff.Particles, "WORLD_NO_PARTICLES"),
        (WorldFeatureOff.Rigid, "WORLD_NO_RIGID"), (WorldFeatureOff.LocalLights, "WORLD_NO_LOCAL_LIGHTS"),
        (WorldFeatureOff.Deferred, "WORLD_NO_DEFERRED"), (WorldFeatureOff.Retro, "WORLD_NO_RETRO"),
        (WorldFeatureOff.Headlamp, "WORLD_NO_HEADLAMP"), (WorldFeatureOff.DepthOnly, "WORLD_DEPTH_ONLY")
    ];

    /// <summary>One compiled world shader variant, with its uniform locations and the uniform values it has seen.</summary>
    private sealed class WorldVariant(int key, GpuProgram program)
    {
        public readonly int Key = key;
        public readonly GpuProgram Program = program;
        private int[] locations = [];
        private int[] seen = [];

        private void Grow(int count)
        {
            if (locations.Length >= count)
                return;
            var size = Math.Max(count, locations.Length * 2);
            var old = locations.Length;
            Array.Resize(ref locations, size);
            Array.Resize(ref seen, size);
            Array.Fill(locations, int.MinValue, old, size - old);
        }

        /// <summary>Gives the program the uniform's current value.</summary>
        public void Upload(SceneRenderer renderer, int slot)
        {
            Grow(slot + 1);
            var location = locations[slot];
            if (location == int.MinValue)
                locations[slot] = location = Program.GetUniformLocation(U8.Get(renderer.uniformSlotNames[slot], stackalloc byte[256]));
            ref readonly var value = ref renderer.uniformSlots[slot];
            if (location >= 0)
                renderer.UploadSlot(Program, location, slot);
            seen[slot] = value.Version;
        }

        /// <summary>Gives the program every value set since it was last bound.</summary>
        public void CatchUp(SceneRenderer renderer)
        {
            var count = renderer.uniformSlotNames.Count;
            Grow(count);
            for (var slot = 0; slot < count; slot++)
            {
                ref readonly var value = ref renderer.uniformSlots[slot];
                if (value.Kind != UniformKind.None && seen[slot] != value.Version)
                    Upload(renderer, slot);
            }
        }
    }

    private readonly Dictionary<int, WorldVariant> worldVariants = [];
    private WorldVariant? activeVariant;
    // Read before every world draw: lock-free reads (renderers on other threads, such as thumbnail renderers, add theirs).
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<uint, SceneRenderer> variantOwners = new();
    private static readonly bool VariantsEnabled = Environment.GetEnvironmentVariable("BRUTALFORGE_WORLD_VARIANTS") != "0";
    /// <summary>World shader variants compiled since the shaders were last loaded (full shader included).</summary>
    internal int WorldVariantCount => worldVariants.Values.Distinct().Count();

    private WorldVariant AddWorldVariant(int key, GpuProgram program)
    {
        var variant = new WorldVariant(key, program);
        worldVariants[key] = variant;
        variantOwners[program.Id] = this;
        return variant;
    }

    private void UseWorldVariant(WorldVariant variant)
    {
        activeVariant = variant;
        worldProgram = variant.Program;
        variant.Program.Use();
        variant.CatchUp(this);
    }

    private void DisposeWorldVariants()
    {
        foreach (var variant in worldVariants.Values.Distinct())
        {
            variantOwners.TryRemove(variant.Program.Id, out _);
            variant.Program.Dispose();
        }
        worldVariants.Clear();
        activeVariant = null;
        worldProgram = default;
        surfaceEffectGates = null;
    }

    /// <summary>The world shader's includes for variant <paramref name="key"/>: its defines go in a copy of the GPU tier include.</summary>
    private IReadOnlyDictionary<string, string>? WorldVariantIncludes(int key)
    {
        var includes = ShadingModelIncludes();
        if (key == 0)
            return includes;
        var merged = includes == null ? new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) : new Dictionary<string, string>(includes, StringComparer.OrdinalIgnoreCase);
        var tier = merged.GetValueOrDefault("gpu-tier.glsl") ?? ShaderFile("gpu-tier.glsl");
        var defines = string.Concat(VariantDefines.Where(d => (key & (int)d.Flag) != 0).Select(d => "#define " + d.Define + "\n"));
        var path = Path.Combine(Path.GetTempPath(), $"brutalforge-world-{Environment.ProcessId}-{key:x}-{Path.GetFileName(tier)}");
        File.WriteAllText(path, defines + File.ReadAllText(tier));
        merged["gpu-tier.glsl"] = path;
        return merged;
    }

    private WorldVariant WorldVariantFor(int key)
    {
        if (worldVariants.TryGetValue(key, out var variant))
            return variant;
        try
        {
            variant = AddWorldVariant(key, Compile("world", WorldVariantIncludes(key)));
            RememberVariant(key);
            return variant;
        }
        catch (Exception error)
        {
            // The full shader draws it instead.
            DebugConsole.Renderer.Warning($"World shader variant {key:x} did not compile; using the full shader. {error.Message}");
            return worldVariants[key] = worldVariants[0];
        }
    }

    /// <summary>The variant keys drawn before (this and earlier runs), compiled while a level loads to avoid hitches.</summary>
    private static HashSet<int>? knownVariants;
    private static string KnownVariantsPath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "BrutalForge", "world-shader-variants.txt");

    private static HashSet<int> KnownVariants()
    {
        if (knownVariants != null)
            return knownVariants;
        knownVariants = [];
        try
        {
            if (File.Exists(KnownVariantsPath))
                foreach (var line in File.ReadLines(KnownVariantsPath))
                    if (int.TryParse(line, System.Globalization.NumberStyles.HexNumber, null, out var key) && key > 0 && key < 1 << VariantDefines.Length)
                        knownVariants.Add(key);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        return knownVariants;
    }

    private static void RememberVariant(int key)
    {
        if (!KnownVariants().Add(key))
            return;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(KnownVariantsPath)!);
            File.AppendAllText(KnownVariantsPath, key.ToString("x") + Environment.NewLine);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>Compiles the variants drawn in earlier runs that this one has not compiled yet (called while a level loads).</summary>
    internal void PrewarmWorldVariants()
    {
        if (!VariantsEnabled || DiagnosticShader || !worldVariants.ContainsKey(0))
            return;
        var previous = activeVariant;
        // Every variant drawn before on desktops (a few ms each); phones and low-end devices, which compile slowly, the first 64.
        var limit = OperatingSystem.IsAndroid() || DeviceClass.Tier == DeviceTier.Low ? 64 : 256;
        foreach (var key in KnownVariants().Take(limit).ToArray())
            WorldVariantFor(key);
        if (previous != null)
            UseWorldVariant(previous);
    }

    /// <summary>
    /// Called before every draw that may use the world shader: when the world shader is bound, binds the variant the
    /// current uniform values need.
    /// </summary>
    internal static void BeforeWorldDraw()
    {
        var program = Gpu.CurrentProgram.Id;
        if (program == 0 || !VariantsEnabled)
            return;
        if (variantOwners.TryGetValue(program, out var owner))
            owner.SelectWorldVariant();
    }

    private void SelectWorldVariant()
    {
        if (activeVariant == null || DiagnosticShader || !worldVariants.ContainsKey(0))
            return;
        var key = WorldVariantKey();
        if (key == activeVariant.Key || worldVariants.GetValueOrDefault(key) == activeVariant)
            return;
        UseWorldVariant(WorldVariantFor(key));
    }

    private sealed class VariantGates(SceneRenderer r)
    {
        public readonly int SurfaceMode = r.Uniform("uSurfaceMode"), HasTexture = r.Uniform("uHasTexture"),
            Triplanar = r.Uniform("uTriplanarTiling"), Snow = r.Uniform("uSnowCover"), Reveal = r.Uniform("uRevealProgress"),
            Lighting = r.Uniform("uLighting"), Shadows = r.Uniform("uShadows"), Probes = r.Uniform("uReflectionProbeCount"),
            Smoothness = r.Uniform("uSmoothness"), ParticleMode = r.Uniform("uParticleMode"), Paired = r.Uniform("uParticlePairedTextures"),
            Trail = r.Uniform("uTrail"), Weather = r.Uniform("uWeatherParticles"), RigidBatch = r.Uniform("uRigidPartBatch"),
            RigidInstances = r.Uniform("uRigidInstances"), LightCount = r.Uniform("uLightCount"), GBuffer = r.Uniform("uGBuffer"),
            Resolve = r.Uniform("uDeferredResolve"), Retro = r.Uniform("uRetroLighting"), Headlamp = r.Uniform("uHeadlamp"),
            Caster = r.Uniform("uShadowCaster"), Blend = r.Uniform("uBlendMode"), Cutoff = r.Uniform("uAlphaCutoff");
    }
    private VariantGates? variantGates;
    /// <summary>The uniforms that switch a game's surface-effect hooks on besides uSurfaceMode; null when unknown (never compiled out).</summary>
    private int[]? surfaceEffectGates;
    private bool surfaceEffectGatesRead;

    // A loop, not All(lambda): this runs before every world draw and must not allocate.
    private bool SurfaceEffectGatesOff()
    {
        foreach (var slot in surfaceEffectGates!)
            if (UniformNumber(slot) != 0)
                return false;
        return true;
    }

    private int WorldVariantKey()
    {
        var g = variantGates ??= new VariantGates(this);
        if (!surfaceEffectGatesRead)
        {
            surfaceEffectGatesRead = true;
            surfaceEffectGates = SurfaceEffectGateNames()?.Select(Uniform).ToArray();
        }
        float N(int slot) => UniformNumber(slot);
        var off = (WorldFeatureOff)0;
        var resolve = N(g.Resolve) != 0;
        var lighting = N(g.Lighting) != 0;
        if (surfaceEffectGates != null && N(g.SurfaceMode) == 0 && SurfaceEffectGatesOff())
            off |= WorldFeatureOff.SurfaceEffects;
        if (N(g.HasTexture) == 0 || N(g.Triplanar) <= 0)
            off |= WorldFeatureOff.Triplanar;
        if (N(g.Snow) <= 0)
            off |= WorldFeatureOff.Snow;
        if (N(g.Reveal) >= 1)
            off |= WorldFeatureOff.Reveal;
        if (N(g.Shadows) == 0 || !lighting)
            off |= WorldFeatureOff.Shadows;
        if (N(g.Probes) <= 0 || !lighting || !resolve && N(g.Smoothness) <= .001f)
            off |= WorldFeatureOff.Reflections;
        if (N(g.ParticleMode) == 0 && N(g.Paired) == 0 && N(g.Trail) == 0 && N(g.Weather) == 0)
            off |= WorldFeatureOff.Particles;
        if (N(g.RigidBatch) == 0 && N(g.RigidInstances) == 0)
            off |= WorldFeatureOff.Rigid;
        if (N(g.LightCount) <= 0)
            off |= WorldFeatureOff.LocalLights;
        if (N(g.GBuffer) == 0 && !resolve)
            off |= WorldFeatureOff.Deferred;
        // The lighting pass reads retro shading per pixel from the G-buffer.
        if (N(g.Retro) == 0 && !resolve)
            off |= WorldFeatureOff.Retro;
        if (N(g.Headlamp) == 0)
            off |= WorldFeatureOff.Headlamp;
        if (N(g.Caster) != 0 && N(g.SurfaceMode) == 0 && N(g.Blend) == 0 && (N(g.HasTexture) == 0 || N(g.Cutoff) < 0)
            && (off & WorldFeatureOff.SurfaceEffects) != 0)
            off |= WorldFeatureOff.DepthOnly;
        return (int)off;
    }

    /// <summary>
    /// The uniform names the active surface-effects.glsl lists in its <c>#define SURFACE_EFFECT_UNIFORMS</c> line (they cover
    /// the vertex stage's hooks too); null when an override has no such line, so its hooks are never compiled out.
    /// </summary>
    private static string[]? SurfaceEffectGateNames()
    {
        var path = ShaderFile("surface-effects.glsl");
        if (!File.Exists(path))
            return [];
        const string Prefix = "#define SURFACE_EFFECT_UNIFORMS";
        var line = File.ReadLines(path).Select(l => l.Trim()).FirstOrDefault(l => l.StartsWith(Prefix, StringComparison.Ordinal));
        return line?[Prefix.Length..].Split(' ', StringSplitOptions.RemoveEmptyEntries);
    }
}
