namespace BrutalForge.Runtime.Scenes;

/// <summary>How a <see cref="Camera"/> projects the scene.</summary>
public enum CameraProjection
{
    /// <summary>Things shrink with distance; <see cref="Camera.FieldOfView"/> sets the view angle.</summary>
    Perspective,
    /// <summary>Things keep their size at any distance; <see cref="Camera.OrthographicSize"/> sets the view height.</summary>
    Orthographic
}

/// <summary>The authored camera settings read by the scene player.</summary>
public sealed class Camera : ComponentDocument
{
    /// <summary>Perspective or orthographic projection.</summary>
    [JsonSerialization(Name = "projection")]
    public CameraProjection Projection = CameraProjection.Perspective;
    /// <summary>Vertical field of view in degrees, for a perspective camera.</summary>
    [JsonSerialization(Name = "fov")]
    [ShowIf(nameof(Projection), CameraProjection.Perspective)]
    public float FieldOfView = 70;
    /// <summary>Half the view height in world units, for an orthographic camera; the width follows the image's aspect.</summary>
    [JsonSerialization(Name = "orthographicSize")]
    [ShowIf(nameof(Projection), CameraProjection.Orthographic)]
    public float OrthographicSize = 5;
    [JsonSerialization(Name = "nearPlane")]
    public float NearPlane = .05f;
    [JsonSerialization(Name = "farPlane")]
    public float FarPlane = 1000f;
    /// <summary>
    /// Geometry nearer than this many world units is blurred, more as it approaches the camera (a near depth of field for
    /// first-person hands and weapons). 0 turns it off. Drawn by the scene player's primitive presenter.
    /// </summary>
    [JsonSerialization(Name = "nearBlur")]
    public float NearBlur;
    /// <summary>Largest blur radius, in pixels at 720 lines of output height, reached at the camera.</summary>
    [JsonSerialization(Name = "nearBlurRadius")]
    public float NearBlurRadius = 6;

    /// <summary>The full view height of an orthographic camera, or 0 for a perspective one (the renderers' convention).</summary>
    public float OrthographicHeight => Projection == CameraProjection.Orthographic ? Math.Max(.001f, OrthographicSize * 2) : 0;

    public static (float Near, float Far) ClipPlanes(float near, float far)
    {
        near = float.IsFinite(near) && near > 0 && near < float.MaxValue / 2 ? near : .05f;
        far = float.IsFinite(far) && far > near ? far : Math.Max(1000f, near * 2);
        return (near, far);
    }
}
