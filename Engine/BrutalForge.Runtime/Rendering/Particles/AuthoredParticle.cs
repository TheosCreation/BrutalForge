using Brutal.Numerics;
using BrutalForge.Runtime.Documents;
using System.Runtime.CompilerServices;
using BrutalForge.Runtime.Assets;
using BrutalForge.Runtime.Scenes;

namespace BrutalForge.Runtime.Rendering;

internal sealed record AuthoredParticleDefinition(string Id, string Name, GameComponentData Data, GameMaterial Material, GameMaterial TrailMaterial, float4x4 Local)
{
    private readonly Dictionary<string, float4[]> gradients = [];
    private sealed record CurveFields(string Scalar, string Minimum, string Mode, string MinCurve, string MaxCurve);
    private sealed record ColorFields(string Mode, string MinColor, string MaxColor, string MinGradient, string MaxGradient);
    private static readonly ConditionalWeakTable<GameComponentData, Dictionary<string, CurveFields>> curveFields = new();
    private readonly Dictionary<string, ColorFields> colorFields = [];
    private readonly Dictionary<string, (string Source, float4 Value)> colors = [];
    public AuthoredParticleForceField[] ForceFields { get; init; } = [];
    public float SpeedMultiplier { get; init; } = 1;
    public float GravityMultiplier { get; init; } = 1;
    private float4 GradientValue(string name, float t)
    {
        if (!gradients.TryGetValue(name, out var lut))
        {
            var field = Data.Element.FirstChild;
            while (field != null && (field.Name != "field" || (string?)field.Property("name") != name))
                field = field.NextSibling;
            lut = new float4[256];
            for (var index = 0; index < lut.Length; index++)
                lut[index] = Gradient(field, index / 255f);
            gradients.Add(name, lut);
        }
        var n = Math.Clamp(t, 0, 1) * 255;
        var i = (int)n;
        return float4.Lerp(lut[i], lut[Math.Min(i + 1, 255)], n - i);
    }
    public bool Trails => Data.Boolean("TrailModule.enabled");
    public bool LocalSpace => Data.Integer("moveWithTransform") == 1;
    // Additive, independent sprites can stay entirely on the GPU without CPU depth sorting.
    // Curved/orbiting effects, trails, collision subemitters and local-space effects keep full CPU semantics.
    public bool ComputeEligible => !Trails && !LocalSpace && ForceFields.Length == 0
        && !Data.Boolean("CollisionModule.enabled") && !Data.Boolean("SubModule.enabled")
        && !Data.Boolean("VelocityModule.enabled") && !Data.Boolean("SizeModule.enabled") && !Data.Boolean("ColorModule.enabled")
        && Data.Integer("InitialModule.gravityModifier.minMaxState") is 0 or 3
        && (!Data.Boolean("RotationModule.enabled") || Data.Integer("RotationModule.curve.minMaxState") is 0 or 3)
        && (Material.Additive || Material.Shader.Contains("Additive", StringComparison.OrdinalIgnoreCase));
    public float Curve(string prefix, float t, float random = .5f, float fallback = 1)
        => EvaluateCurve(Data, prefix, t, random, fallback);
    public static float EvaluateCurve(GameComponentData data, string prefix, float t, float random = .5f, float fallback = 1)
    {
        var fields = curveFields.GetValue(data, static _ => new());
        if (!fields.TryGetValue(prefix, out var names))
            fields[prefix] = names = new(prefix + ".scalar", prefix + ".minScalar", prefix + ".minMaxState", prefix + ".minCurve", prefix + ".maxCurve");
        var maximum = data.Number(names.Scalar, fallback);
        var minimum = data.Number(names.Minimum, maximum);
        return data.Integer(names.Mode) switch
        {
            1 => maximum * data.SampleCurve(names.MaxCurve, t, 1),
            2 => minimum * data.SampleCurve(names.MinCurve, t, 1) * (1 - random) + maximum * data.SampleCurve(names.MaxCurve, t, 1) * random,
            3 => minimum + (maximum - minimum) * random,
            _ => maximum
        };
    }
    public float4 Color(string prefix, float t, float random = .5f)
    {
        if (!colorFields.TryGetValue(prefix, out var names))
            colorFields[prefix] = names = new(prefix + ".minMaxState", prefix + ".minColor", prefix + ".maxColor", prefix + ".minGradient", prefix + ".maxGradient");
        float4 Value(string name)
        {
            var source = Data.Text(name, "1 1 1 1");
            if (colors.TryGetValue(name, out var cached) && cached.Source == source)
                return cached.Value;
            var n = GameAssetCatalog.Numbers(source, 4);
            float4 value = new float4(n[0], n[1], n[2], n[3]);
            colors[name] = (source, value);
            return value;
        }
        return Data.Integer(names.Mode) switch
        {
            1 => GradientValue(names.MaxGradient, t),
            2 => float4.Lerp(Value(names.MinColor), Value(names.MaxColor), random),
            3 => float4.Lerp(GradientValue(names.MinGradient, t), GradientValue(names.MaxGradient, t), random),
            4 => GradientValue(names.MaxGradient, random),
            _ => Value(names.MaxColor)
        };
    }
    public static float4 Gradient(AssetNode? gradient, float t)
    {
        float Sample((float Time, float Value)[] keys, float fallback)
        {
            if (keys.Length == 0)
                return fallback;
            if (t <= keys[0].Time)
                return keys[0].Value;
            for (var i = 1; i < keys.Length; i++)
            if (t <= keys[i].Time)
            {
                var u = (t - keys[i - 1].Time) / Math.Max(.00001f, keys[i].Time - keys[i - 1].Time);
                return keys[i - 1].Value + (keys[i].Value - keys[i - 1].Value) * u;
            }
            return keys[^1].Value;
        }
        var colors = gradient?.Children("color").Select(e => (Time: (float)e.Property("time")!, Value: GameAssetCatalog.Numbers((string)e.Property("value")!, 4))).ToArray() ?? [];
        return new(Sample(colors.Select(k => (k.Time, k.Value[0])).ToArray(), 1), Sample(colors.Select(k => (k.Time, k.Value[1])).ToArray(), 1), Sample(colors.Select(k => (k.Time, k.Value[2])).ToArray(), 1), Sample(gradient?.Children("alpha").Select(e => ((float)e.Property("time")!, (float)e.Property("value")!)).ToArray() ?? [], 1));
    }
}
internal sealed record AuthoredParticleForceField(GameComponentData Data, float4x4 Local, int Layer);
internal sealed class AuthoredParticle(AuthoredParticleDefinition definition, float3 position, float3 velocity, float lifetime, float size, float rotation, float seed, float4 color)
{
    public AuthoredParticleDefinition Definition = definition;
    public float3 Position = position, Velocity = velocity;
    public float3 EmitterOrigin, OrbitalAxisX, OrbitalAxisY, OrbitalAxisZ;
    public float4x4 ParticleRootTransform;
    public float Age, Lifetime = lifetime, InitialSize = size, Rotation = rotation, Seed = seed;
    public float4 InitialColor = color;
    internal object? GpuOwner
    {
        get; private set;
    }
    private float3 gpuStartPosition, gpuStartVelocity;
    private float gpuStartAge, gpuStartRotation, gpuStepSquares, gpuGravity, gpuSpin;
    internal float ComputeGravity => 9.81f * Definition.Curve("InitialModule.gravityModifier", 0, Seed, 0) * Definition.GravityMultiplier;
    internal float ComputeSpin => Definition.Data.Boolean("RotationModule.enabled") ? Definition.Curve("RotationModule.curve", 0, Seed, 0) : 0;
    internal void BeginGpu(object owner)
    {
        if (GpuOwner == owner)
            return;
        if (GpuOwner != null)
            throw new InvalidOperationException("Particle already belongs to another GPU simulation.");
        GpuOwner = owner;
        gpuStartPosition = Position;
        gpuStartVelocity = Velocity;
        gpuStartAge = Age;
        gpuStartRotation = Rotation;
        gpuStepSquares = 0;
        gpuGravity = ComputeGravity;
        gpuSpin = ComputeSpin;
    }
    internal void AdvanceGpu(float dt) => gpuStepSquares += dt * dt;
    internal void ReleaseGpu(object owner)
    {
        if (GpuOwner != owner)
            return;
        var elapsed = Age - gpuStartAge;
        Position = gpuStartPosition + gpuStartVelocity * elapsed - float3.UnitY * (gpuGravity * .5f * (elapsed * elapsed + gpuStepSquares));
        Velocity = gpuStartVelocity - float3.UnitY * (gpuGravity * elapsed);
        Rotation = gpuStartRotation + gpuSpin * elapsed;
        GpuOwner = null;
    }
    public string? Follow;
    public float3? SurfaceNormal;
    public List<(float3 Position, float Time)> Trail = [(position, 0)];
    public float Size => InitialSize * (Definition.Data.Boolean("SizeModule.enabled") ? Definition.Curve("SizeModule.curve", Age / Lifetime, Seed) : 1);
    public float4 Color => InitialColor * (Definition.Data.Boolean("ColorModule.enabled") ? Definition.Color("ColorModule.gradient", Age / Lifetime, Seed) : float4.One);
}
