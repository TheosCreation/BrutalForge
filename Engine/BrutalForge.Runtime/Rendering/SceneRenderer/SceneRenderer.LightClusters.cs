using Brutal.Numerics;
using Brutal.OpenGlApi;
using static Brutal.OpenGlApi.OpenGl;

namespace BrutalForge.Runtime.Rendering;

/// <summary>
/// Clustered light culling (https://www.aortiz.me/2018/12/21/CG.html): the main view is split into
/// <see cref="LightClusterTiles"/> screen tiles and <see cref="LightClusterSlices"/> exponential depth slices. Each cluster
/// holds a bit mask of the uploaded point and spot lights whose range reaches it (from each light's projected bounds, so the
/// mask is conservative), and the world shader skips every light whose bit is clear for the cluster a point lies in. Views
/// into textures and orthographic views test every light.
/// </summary>
public sealed partial class SceneRenderer
{
    /// <summary>Above the G-buffer's units (<see cref="GBufferUnit"/> onwards).</summary>
    internal const int LightClusterUnit = 15;
    internal static readonly int2 LightClusterTiles = new(16, 9);
    internal const int LightClusterSlices = 24;
    internal const float LightClusterNear = .5f, LightClusterFar = 3000;
    private readonly uint[] lightClusterMasks = new uint[16 * 9 * LightClusterSlices];
    private GlBuffer lightClusterBuffer;
    private uint lightClusterTexture;
    /// <summary>Range spheres of the lights in upload order (shader indices), set by <see cref="ApplyLights"/>.</summary>
    internal readonly float4[] uploadedLightSpheres = new float4[RenderPipelineAsset.LightLimit];
    internal int uploadedLightCount;
    /// <summary>Clustered light culling is used (tests compare it with testing every light).</summary>
    internal bool ClusteredLights = true;

    /// <summary>Builds and binds the light clusters for a view, or turns clustering off (<paramref name="enabled"/> false).</summary>
    internal unsafe void ApplyLightClusters(float4x4 view, float4x4 projection, bool enabled)
    {
        enabled &= ClusteredLights && uploadedLightCount > 0 && projection.M44 == 0;
        WorldUniform(Uniform("uClusteredLights"), enabled ? 1 : 0);
        if (!enabled)
            return;
        Array.Clear(lightClusterMasks);
        var tiles = LightClusterTiles;
        var depthScale = LightClusterSlices / MathF.Log(LightClusterFar / LightClusterNear);
        int Slice(float depth) => Math.Clamp((int)MathF.Floor(MathF.Log(MathF.Max(depth, LightClusterNear) / LightClusterNear) * depthScale), 0, LightClusterSlices - 1);
        for (var light = 0; light < uploadedLightCount; light++)
        {
            var sphere = uploadedLightSpheres[light];
            var center = float3.Transform(sphere.XYZ, view);
            var radius = sphere.W;
            // View space looks down -Z: depth is -z, the w the shader divides by.
            var depth = -center.Z;
            if (depth + radius <= 0)
                continue;
            int x0 = 0, y0 = 0, x1 = tiles.X - 1, y1 = tiles.Y - 1;
            if (depth - radius > LightClusterNear)
            {
                float2 low = new(float.PositiveInfinity), high = new(float.NegativeInfinity);
                for (var corner = 0; corner < 8; corner++)
                {
                    var point = center + new float3((corner & 1) != 0 ? radius : -radius, (corner & 2) != 0 ? radius : -radius, (corner & 4) != 0 ? radius : -radius);
                    var clip = float4.Transform(new float4(point, 1), projection);
                    var ndc = new float2(clip.X, clip.Y) / clip.W;
                    low = float2.Min(low, ndc);
                    high = float2.Max(high, ndc);
                }
                // Lights beside the screen still reach the edge clusters: per-vertex shading looks up vertices just off
                // screen in the nearest edge cluster.
                x0 = Math.Clamp((int)MathF.Floor((low.X * .5f + .5f) * tiles.X), 0, tiles.X - 1);
                x1 = Math.Clamp((int)MathF.Floor((high.X * .5f + .5f) * tiles.X), 0, tiles.X - 1);
                y0 = Math.Clamp((int)MathF.Floor((low.Y * .5f + .5f) * tiles.Y), 0, tiles.Y - 1);
                y1 = Math.Clamp((int)MathF.Floor((high.Y * .5f + .5f) * tiles.Y), 0, tiles.Y - 1);
            }
            var bit = 1u << light;
            for (var slice = Slice(depth - radius); slice <= Slice(depth + radius); slice++)
                for (var y = y0; y <= y1; y++)
                    for (var x = x0; x <= x1; x++)
                        lightClusterMasks[(slice * tiles.Y + y) * tiles.X + x] |= bit;
        }
        if (lightClusterTexture == 0)
        {
            lightClusterBuffer = GenBuffer();
            Native.glBindBuffer((GlEnum)0x8C2A, lightClusterBuffer);
            Native.glBufferData((GlEnum)0x8C2A, lightClusterMasks.Length * sizeof(uint), null, (GlEnum)0x88E0);
            Span<GlTexture> ids = stackalloc GlTexture[1];
            GenTextures(ids);
            lightClusterTexture = ids[0].Id;
            ActiveTexture(GL_TEXTURE0 + LightClusterUnit);
            BindTexture((GlEnum)0x8C2A, lightClusterTexture);
            Native.glTexBuffer((GlEnum)0x8C2A, (GlEnum)0x8236, lightClusterBuffer);
            ActiveTexture(GL_TEXTURE0);
        }
        Native.glBindBuffer((GlEnum)0x8C2A, lightClusterBuffer);
        // A new store each frame (orphaning): updating the one the GPU may still be reading would make the CPU wait for it.
        fixed (uint* data = lightClusterMasks)
            Native.glBufferData((GlEnum)0x8C2A, lightClusterMasks.Length * sizeof(uint), data, (GlEnum)0x88E0);
        Native.glBindBuffer((GlEnum)0x8C2A, default);
        ActiveTexture(GL_TEXTURE0 + LightClusterUnit);
        BindTexture((GlEnum)0x8C2A, lightClusterTexture);
        ActiveTexture(GL_TEXTURE0);
        Matrix("uClusterViewProjection", view * projection);
        WorldUniform(Uniform("uClusterDepth"), new float2(LightClusterNear, depthScale));
    }

    internal void DisposeLightClusters()
    {
        if (lightClusterTexture == 0)
            return;
        DeleteTextures([new GlTexture(lightClusterTexture)]);
        DeleteBuffers([lightClusterBuffer]);
        lightClusterTexture = 0;
    }
}
