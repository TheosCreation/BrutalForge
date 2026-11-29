using Brutal.Numerics;
using BrutalForge.Runtime.Assets;

namespace BrutalForge.Runtime.Scenes;

/// <summary>Fades, blinks, rotates and shrinks a sprite without changing its authored data.</summary>
/// <remarks>Full reference: <seealso href="file:///C:/Users/Theo/RiderProjects/HelloBrutal/.build/ScriptReference/BrutalForge.Runtime.Scenes.SpriteController.html">Open in Script Reference</seealso>.</remarks>
public sealed class SpriteController : SceneBehaviour
{
    /// <summary>Per-axis rotation factors applied against a randomized angle picked at <see cref="Initialize(float, float3)"/>.</summary>
    public float3 randomRotation;
    /// <summary>When true, alpha ping-pongs (blinks) instead of fading once toward zero.</summary>
    public bool blinking;
    /// <summary>Alpha fade speed per second of elapsed time.</summary>
    public float fadeSpeed;
    /// <summary>Scale shrink speed per second of elapsed time.</summary>
    public float shrinkSpeed;
    private float originalAlpha = 1, elapsed, rotationAngle;
    private float3 originalScale = float3.One;
    /// <summary>The current alpha at the elapsed time.</summary>
    public float Alpha => AlphaAt(elapsed);
    /// <summary>The current scale multiplier at the elapsed time.</summary>
    public float3 Scale => ScaleAt(elapsed);
    /// <summary>The current alpha relative to the alpha captured at <see cref="Initialize(float, float3)"/>.</summary>
    public float AlphaMultiplier => AlphaMultiplierAt(elapsed);
    /// <summary>Local-space effect matrix (rotation and scale) for visual sampling.</summary>
    public float4x4 LocalEffect
    {
        get
        {
            float3 scale = Scale;
            float3 ratio = new float3(originalScale.X == 0 ? 1 : scale.X / originalScale.X,
                originalScale.Y == 0 ? 1 : scale.Y / originalScale.Y, originalScale.Z == 0 ? 1 : scale.Z / originalScale.Z);
            float4x4 reflect = float4x4.CreateScale(1, 1, -1);
            return reflect * float4x4.CreateScale(ratio) * float4x4.CreateFromQuaternion(Rotation) * reflect;
        }
    }
    /// <summary>The current rotation caused by <see cref="randomRotation"/> factors on the randomized angle.</summary>
    public floatQuat Rotation => floatQuat.CreateFromYawPitchRoll(
        randomRotation.Y * rotationAngle, randomRotation.X * rotationAngle, randomRotation.Z * rotationAngle);

    public override void Start()
    {
        var color = GameAssetCatalog.Numbers((string?)Entity.Child("spriteRender")?.Property("color") ?? "1 1 1 1", 4);
        Initialize(color[3], GameAssetCatalog.Vector((string?)Entity.Child("transform")?.Property("scale") ?? "1 1 1"));
    }
    /// <summary>Captures the authored alpha and scale as the effect's baseline and resets elapsed time.</summary>
    public void Initialize(float alpha, float3 scale)
    {
        originalAlpha = Math.Clamp(alpha, 0, 1);
        originalScale = scale;
        rotationAngle = Random.Shared.NextSingle() * MathF.Tau;
        elapsed = 0;
    }

    public override void Update(float deltaTime)
    {
        if (float.IsFinite(deltaTime) && deltaTime > 0)
            elapsed += deltaTime;
    }
    /// <summary>Restarts the effect from zero elapsed time, for example when an object spawns again.</summary>
    public void Reset() => elapsed = 0;
    /// <summary>Alpha at <paramref name="time"/> seconds of elapsed effect time.</summary>
    public float AlphaAt(float time)
    {
        if (!float.IsFinite(time) || !float.IsFinite(fadeSpeed))
            return originalAlpha;
        time = Math.Max(0, time);
        if (!blinking || originalAlpha <= 0)
            return Math.Clamp(originalAlpha - fadeSpeed * time, 0, 1);
        var phase = Math.Abs(fadeSpeed) * time % (2 * originalAlpha);
        return Math.Abs(originalAlpha - phase);
    }
    /// <summary>Scale multiplier at <paramref name="time"/> seconds of elapsed effect time.</summary>
    public float3 ScaleAt(float time) => !float.IsFinite(time) || !float.IsFinite(shrinkSpeed) || shrinkSpeed <= 0
        ? originalScale : float3.Max(float3.Zero, originalScale - float3.One * (shrinkSpeed * Math.Max(0, time)));
    /// <summary>Alpha at <paramref name="time"/> relative to the alpha captured at <see cref="Initialize(float, float3)"/>.</summary>
    public float AlphaMultiplierAt(float time) => originalAlpha > 0 ? AlphaAt(time) / originalAlpha : 0;
    internal static SpriteController From(GameComponentData data, float alpha, float3 scale)
    {
        var controller = new SpriteController
        {
            randomRotation = data.Vector("randomRotation", float3.Zero),
            blinking = data.Boolean("blinking"),
            fadeSpeed = data.Number("fadeSpeed"),
            shrinkSpeed = data.Number("shrinkSpeed")
        };
        controller.Initialize(alpha, scale);
        return controller;
    }
}
