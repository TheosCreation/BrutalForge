using Brutal.TextureApi;
using BrutalForge.Runtime.Scenes;
using Brutal.Numerics;
using BrutalForge.Graphics;
using BrutalForge.Runtime.Assets;
using static BrutalForge.Graphics.Gpu;
namespace BrutalForge.Runtime.Rendering;

public sealed partial class SceneRenderer
{
    public RenderCamera? CameraOverride
    {
        get; set;
    }
    internal void SetSourceEnvironment(SceneGeometry? scene)
    {
        foreach (var texture in cubeTextures.Values)
            DeleteTextures([new GpuTexture(texture)]);
        cubeTextures.Clear();
        sourceState = scene?.RuntimeState;
        skyMaterial = null;
        SceneEnvironmentChanged(scene);
        if (skyPanorama != 0)
        {
            DeleteTextures([new GpuTexture(skyPanorama)]);
            skyPanorama = 0;
        }
        if (scene?.GameData?.Child("environment")?.Property("skybox")?.Value is { Length: > 0 } id && scene.GameAssets != null)
            skyMaterial = GameMaterial.Load(scene.GameAssets, id);
        if (scene?.GameData?.Child("environment")?.Property("panorama")?.Value is { Length: > 0 } panorama && scene.GameAssets != null)
        {
            skyPanorama = Upload(TextureImage.Decode(File.ReadAllBytes(scene.GameAssets.Resolve(panorama))));
            BindTexture(TextureTarget.Texture2D, skyPanorama);
            TexParameter(TextureTarget.Texture2D, TextureParameter.WrapT, TextureWrap.ClampToEdge);
        }
    }

    /// <summary>
    /// Draws the scene seen from another eye into the bound framebuffer, for a view into a texture such as a portal, a mirror
    /// or a security camera (render features call it from <see cref="SceneRenderFeature.RenderViews"/>). The caller binds
    /// the target, sets its viewport and scissor and clears it. <paramref name="view"/> is the world-to-view matrix (it may
    /// mirror: set <paramref name="mirrored"/>); <paramref name="clip"/> keeps only what lies on the positive side of a plane
    /// (and moves the near plane onto it); <paramref name="rect"/> is the NDC part of the screen the image covers, for
    /// culling; <paramref name="origin"/> is the screen pixel at the image's lower left, so screen-space effects line up.
    /// </summary>
    /// <returns>The projection used for depth, including any oblique near plane.</returns>
    internal float4x4 DrawOffscreenView(IRenderWorld world, float3 eye, float3 forward, float3 up, float4x4 view, float4x4 projection,
        float4 clip, float4 rect, int2 origin, int2 size, float alpha, bool mirrored, GameMaterial? sky)
    {
        offscreenOrigin = origin;
        mirroredView = mirrored;
        // The caller (a render feature) bound this target, so it is read back once per view.
        var previousTarget = sceneTarget;
        Span<int> state = stackalloc int[9];
        GetIntegerv(StateQuery.DrawFramebufferBinding, state[..1]);
        GetIntegerv(StateQuery.Viewport, state[1..5]);
        GetIntegerv(StateQuery.ScissorBox, state[5..]);
        sceneTarget = ((uint)state[0], new int4(state[1], state[2], state[3], state[4]), IsEnabled(Capability.ScissorTest),
            new int4(state[5], state[6], state[7], state[8]), IsEnabled(Capability.CullFace));
        try
        {
            var depthProjection = ObliqueProjection(projection, view, clip);
            DrawScene(world, eye, forward, up, depthProjection, alpha, size, clip,
                pass: new(view, CropProjection(view * projection, rect), projection, sky));
            return depthProjection;
        }
        finally
        {
            offscreenOrigin = null;
            mirroredView = false;
            sceneTarget = previousTarget;
        }
    }
    /// <summary>Narrows a view-projection to an NDC rectangle so culling only keeps what the opening can show.</summary>
    internal static float4x4 CropProjection(float4x4 viewProjection, float4 rect)
    {
        if (rect == new float4(-1, -1, 1, 1))
            return viewProjection;
        var crop = float4x4.Identity;
        crop.M11 = 2 / (rect.Z - rect.X);
        crop.M22 = 2 / (rect.W - rect.Y);
        crop.M41 = -(rect.X + rect.Z) / (rect.Z - rect.X);
        crop.M42 = -(rect.Y + rect.W) / (rect.W - rect.Y);
        return viewProjection * crop;
    }
    /// <summary>Moves the near plane onto the exit plane (Lengyel's oblique frustum) so the GPU clips geometry behind it.
    /// Planes very close to the eye or at grazing angles keep the normal projection; the shader clip still applies.</summary>
    internal static float4x4 ObliqueProjection(float4x4 projection, float4x4 view, float4 clip)
    {
        if (clip == float4.Zero || !float4x4.Invert(view, out float4x4 inverseView) || !float4x4.Invert(projection, out float4x4 inverseProjection))
            return projection;
        float4 plane = float4.Transform(clip, float4x4.Transpose(inverseView));
        var length = new float3(plane.X, plane.Y, plane.Z).Length();
        if (length < 1e-6f)
            return projection;
        plane /= length;
        if (plane.W > -.05f || -plane.Z < .35f)
            return projection;
        float4 corner = float4.Transform(new float4(plane.X >= 0 ? 1 : -1, plane.Y >= 0 ? 1 : -1, 1, 1), inverseProjection);
        float4 scaled = plane * (2 / float4.Dot(plane, corner));
        projection.M13 = scaled.X - projection.M14;
        projection.M23 = scaled.Y - projection.M24;
        projection.M33 = scaled.Z - projection.M34;
        projection.M43 = scaled.W - projection.M44;
        return projection;
    }
    /// <summary>Row-vector reflection through the plane with <paramref name="normal"/> passing through <paramref name="point"/>.</summary>
    internal static float4x4 Reflection(float3 normal, float3 point)
    {
        normal = float3.Normalize(normal);
        var d = -float3.Dot(normal, point);
        float x = normal.X, y = normal.Y, z = normal.Z;
        return new(
            1 - 2 * x * x, -2 * x * y, -2 * x * z, 0,
            -2 * y * x, 1 - 2 * y * y, -2 * y * z, 0,
            -2 * z * x, -2 * z * y, 1 - 2 * z * z, 0,
            -2 * d * x, -2 * d * y, -2 * d * z, 1);
    }

    internal void DisposeSourceEnvironment()
    {
        SetSourceEnvironment(null);
        DisposeSkyPrograms();
        DisposeOutlineProgram();
        if (skyVao.Id != 0)
            DeleteVertexArrays([skyVao]);
    }
}
