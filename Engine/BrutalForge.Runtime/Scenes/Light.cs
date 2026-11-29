namespace BrutalForge.Runtime.Scenes;

/// <summary>The serialized light kinds used by authored scenes.</summary>
public enum LightKind
{
    Spot = 0, Directional = 1, Point = 2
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
}
