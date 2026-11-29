using Brutal.Numerics;

namespace BrutalForge.Runtime.Rendering;

/// <summary>A view to render: eye, direction, up, vertical field of view, and an orthographic height (0: perspective).</summary>
public sealed record RenderCamera(float3 Eye, float3 Forward, float3 Up, float Fov, float OrthographicHeight = 0);
