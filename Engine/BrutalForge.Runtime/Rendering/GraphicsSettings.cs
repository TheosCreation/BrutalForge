namespace BrutalForge.Runtime.Rendering;

/// <summary>How much of a costly rendering feature to draw, from none to everything the project asks for.</summary>
public enum GraphicsLevel
{
    /// <summary>The feature is not drawn.</summary>
    Off,
    /// <summary>The cheapest version that still shows the feature.</summary>
    Low,
    /// <summary>A middle ground between cost and detail.</summary>
    Medium,
    /// <summary>The project's own settings, uncapped.</summary>
    High
}

/// <summary>
/// The player's graphics choices for the costliest rendering features. They only cap what the project's render pipeline
/// (<see cref="RenderPipelineAsset"/>) and post-processing settings ask for: <see cref="GraphicsLevel.High"/> draws the
/// project exactly as authored. Set on <see cref="SceneRenderer.Graphics"/>; games keep the player's choice in their own options.
/// </summary>
public sealed class GraphicsSettings
{
    /// <summary>
    /// Sun shadows. Low draws one cascade at up to 1024 pixels with hard edges over at most 60 meters; Medium up to two
    /// cascades at up to 2048 pixels over at most 120 meters.
    /// </summary>
    public GraphicsLevel Shadows { get; set; } = GraphicsLevel.High;

    /// <summary>
    /// Baked reflection probes, and the resolution of views into textures such as mirrors and portals. Low places up to
    /// 16 probes and reflects only the nearest; Medium up to 32; High up to 64, blending the two nearest.
    /// </summary>
    public GraphicsLevel Reflections { get; set; } = GraphicsLevel.High;

    /// <summary>
    /// The settings a fresh install starts with on this device: lower on Android, where the GPU is shared with a phone's
    /// display and heat limits, and off on a <see cref="DeviceTier.Low"/> device.
    /// </summary>
    public static GraphicsSettings PlatformDefaults() => Defaults(DeviceClass.Tier);

    /// <summary>The settings a fresh install starts with on a <paramref name="tier"/> device.</summary>
    public static GraphicsSettings Defaults(DeviceTier tier) => tier switch
    {
        DeviceTier.Low => new() { Shadows = GraphicsLevel.Off, Reflections = GraphicsLevel.Off },
        DeviceTier.Medium => new() { Shadows = GraphicsLevel.Medium, Reflections = GraphicsLevel.Low },
        _ => new()
    };

    /// <summary>Most reflection probes placed at the <see cref="Reflections"/> level (0 when off).</summary>
    public int MaxReflectionProbes => Reflections switch
    {
        GraphicsLevel.Off => 0,
        GraphicsLevel.Low => 16,
        GraphicsLevel.Medium => 32,
        _ => SceneRenderer.MaxReflectionProbes
    };

    /// <summary>
    /// Resolution of views drawn into textures (mirrors, portals) relative to the screen at the <see cref="Reflections"/>
    /// level. Such a view redraws the scene, so it costs about as much as the main view per pixel it covers.
    /// </summary>
    public float ReflectionViewScale => Reflections switch
    {
        GraphicsLevel.Off or GraphicsLevel.Low => .5f,
        GraphicsLevel.Medium => .75f,
        _ => 1f
    };

    /// <summary>
    /// How far views drawn into textures (mirrors, portals) keep their resolution at the <see cref="Reflections"/> level:
    /// distance-based quality steps are stretched by this factor, so higher levels lose detail later.
    /// </summary>
    public float ReflectionViewDistanceScale => Reflections switch
    {
        GraphicsLevel.Off or GraphicsLevel.Low => 1f,
        GraphicsLevel.Medium => 1.5f,
        _ => 2.5f
    };
}
