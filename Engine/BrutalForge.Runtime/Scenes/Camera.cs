namespace BrutalForge.Runtime.Scenes;

/// <summary>The authored camera settings read by the scene player.</summary>
public sealed class Camera : ComponentDocument
{
    [JsonSerialization(Name = "fov")]
    public float FieldOfView = 70;
    [JsonSerialization(Name = "nearPlane")]
    public float NearPlane = .05f;
    [JsonSerialization(Name = "farPlane")]
    public float FarPlane = 1000f;

    public static (float Near, float Far) ClipPlanes(float near, float far)
    {
        near = float.IsFinite(near) && near > 0 && near < float.MaxValue / 2 ? near : .05f;
        far = float.IsFinite(far) && far > near ? far : Math.Max(1000f, near * 2);
        return (near, far);
    }
}
