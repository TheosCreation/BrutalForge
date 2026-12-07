namespace BrutalForge.Runtime.Scenes;

/// <summary>The serialized light kinds used by authored scenes.</summary>
public enum LightKind
{
    Spot = 0, Directional = 1, Point = 2
}

/// <summary>
/// How a light reaches the scene, with Unity's values (<c>m_Lightmapping</c>). Static level geometry takes Mixed and Baked
/// lights from the level's lighting bake (<see cref="Rendering.StaticLighting"/>), shadows included; levels without a bake
/// light everything in real time.
/// </summary>
public enum LightMode
{
    /// <summary>Baked into static geometry; moving objects and unbaked surfaces still get it in real time (with sun shadows).</summary>
    Mixed = 1,
    /// <summary>Baked into static geometry only; nothing is lit by it in real time.</summary>
    Baked = 2,
    /// <summary>Never baked: lights every surface in real time.</summary>
    Realtime = 4
}

/// <summary>Authored light data consumed by the engine's lighting pipeline.</summary>
public sealed class Light : ComponentDocument
{
    [JsonSerialization(Name = "m_Type")]
    public LightKind Kind = LightKind.Point;
    [JsonSerialization(Name = "m_Color")]
    public Color Color = Color.White;
    [JsonSerialization(Name = "m_Intensity")]
    public float Intensity = 1;
    [JsonSerialization(Name = "m_Range")]
    [ShowIf(nameof(Kind), LightKind.Spot, LightKind.Point)]
    public float Range = 10;
    [JsonSerialization(Name = "m_SpotAngle")]
    [ShowIf(nameof(Kind), LightKind.Spot)]
    public float SpotAngle = 30;
    /// <summary>Whether the lighting bake includes this light (see <see cref="LightMode"/>).</summary>
    [JsonSerialization(Name = "m_Lightmapping")]
    public LightMode Mode = LightMode.Mixed;

    /// <summary>Whether static geometry takes this light from the lighting bake.</summary>
    public bool BakedIntoStatic => Mode is LightMode.Mixed or LightMode.Baked;
}
