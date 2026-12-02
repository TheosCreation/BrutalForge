using Brutal.Numerics;
using Brutal.OpenGlApi;
using static Brutal.OpenGlApi.OpenGl;

namespace BrutalForge.Runtime.Rendering;

/// <summary>
/// One occlusion test for a cluster cull (two-pass occlusion culling, see <see cref="RenderPipelineAsset.OcclusionCulling"/>).
/// <paramref name="Phase"/> 1 draws the clusters that were visible last frame; phase 2 tests every cluster against
/// <paramref name="Pyramid"/> (built from the depth phase 1 left), draws the newly visible ones and records visibility for
/// the next frame.
/// </summary>
internal readonly record struct OcclusionTest(int Phase, HiZPyramid? Pyramid, float4x4 ViewProjection);

/// <summary>
/// The cluster culling compute pass of GPU-driven rendering: one thread per cluster tests frustum planes, the normal cone
/// and optionally a depth pyramid, and writes a DrawElementsIndirectCommand (zero triangles when culled).
/// </summary>
internal sealed unsafe class ClusterCuller : IDisposable
{
    internal const uint Storage = 0x90D2;
    private readonly GlProgram program;
    private readonly int planes, eye, cones, count, phase, viewProjection, hiZ, hiZLevels, shadowPass;

    internal static ClusterCuller? TryCreate()
    {
        Span<int> version = stackalloc int[2];
        GetIntegerv((GlEnum)0x821B, version[..1]);
        GetIntegerv((GlEnum)0x821C, version[1..]);
        if (version[0] < 4 || version[0] == 4 && version[1] < 3 || Native.glDispatchCompute == null || Native.glMultiDrawElementsIndirect == null
            || Native.glMemoryBarrier == null || Native.glBindBufferBase == null)
        {
            Logging.DebugConsole.Renderer.Warning($"GPU-driven rendering unavailable on OpenGL {version[0]}.{version[1]} (needs 4.3); static geometry draws batch by batch.");
            return null;
        }
        try
        {
            return new();
        }
        catch (Exception exception)
        {
            Logging.DebugConsole.Renderer.Warning($"GPU-driven rendering disabled: the cluster cull shader failed to build. {exception.Message}");
            return null;
        }
    }

    private ClusterCuller()
    {
        using var shader = CreateShader(GlShaderType.Compute);
        shader.SetSource(System.Text.Encoding.UTF8.GetBytes(Source)).Compile();
        program = CreateProgram();
        try
        {
            program.Attach(shader).Link();
        }
        catch { program.Dispose(); throw; }
        planes = program.GetUniformLocation("uPlanes[0]"u8);
        eye = program.GetUniformLocation("uEye"u8);
        cones = program.GetUniformLocation("uCones"u8);
        count = program.GetUniformLocation("uCount"u8);
        phase = program.GetUniformLocation("uPhase"u8);
        viewProjection = program.GetUniformLocation("uViewProjection"u8);
        hiZ = program.GetUniformLocation("uHiZ"u8);
        hiZLevels = program.GetUniformLocation("uHiZLevels"u8);
        shadowPass = program.GetUniformLocation("uShadowPass"u8);
    }

    internal void Cull(SceneRenderer.StaticGeometryPool pool, ReadOnlySpan<float4> frustum, float3 eyePosition, bool coneCulling, OcclusionTest? occlusion, bool shadowMap)
    {
        program.Use();
        fixed (float4* data = frustum)
            Native.glUniform4fv(planes, 6, (float*)data);
        program.Uniform(eye, eyePosition);
        program.Uniform(cones, coneCulling ? 1 : 0);
        program.Uniform(shadowPass, shadowMap ? 1 : 0);
        program.Uniform(count, pool.Clusters);
        var test = occlusion ?? default;
        program.Uniform(phase, test.Phase);
        if (test.Phase == 2 && test.Pyramid is { } pyramid)
        {
            var matrix = test.ViewProjection;
            program.Uniform(viewProjection, matrix);
            ActiveTexture(GL_TEXTURE0);
            BindTexture(GL_TEXTURE_2D, pyramid.Texture);
            program.Uniform(hiZ, 0);
            program.Uniform(hiZLevels, pyramid.Levels);
        }
        Native.glBindBufferBase((GlEnum)Storage, 0, pool.ClusterBuffer);
        Native.glBindBufferBase((GlEnum)Storage, 1, pool.BatchBuffer);
        Native.glBindBufferBase((GlEnum)Storage, 2, pool.CommandBuffer);
        Native.glBindBufferBase((GlEnum)Storage, 3, pool.VisibilityBuffer);
        Native.glDispatchCompute((uint)((pool.Clusters + 63) / 64), 1, 1);
        // Commands are read by the draws; visibility by the next cull.
        Native.glMemoryBarrier((GlBitfield)(0x40 | 0x2000));
        for (uint i = 0; i < 4; i++)
            Native.glBindBufferBase((GlEnum)Storage, i, default);
        if (test.Phase == 2)
            BindTexture(GL_TEXTURE_2D, 0);
    }

    public void Dispose() => program.Dispose();

    private const string Source = """
        #version 430
        layout(local_size_x = 64) in;
        struct Cluster { vec4 minBounds; vec4 maxBounds; vec4 cone; uvec4 draw; };
        struct Command { uint count; uint instanceCount; uint firstIndex; int baseVertex; uint baseInstance; };
        layout(std430, binding = 0) readonly buffer Clusters { Cluster clusters[]; };
        layout(std430, binding = 1) readonly buffer Batches { uint batchVisible[]; };
        layout(std430, binding = 2) writeonly buffer Commands { Command commands[]; };
        layout(std430, binding = 3) buffer Visibility { uint visible[]; };
        uniform vec4 uPlanes[6];
        uniform vec3 uEye;
        uniform bool uCones;
        uniform int uCount;
        // 0: frustum and cones only. 1: clusters visible last frame. 2: test against the depth pyramid, draw the newly visible.
        uniform int uPhase;
        uniform mat4 uViewProjection;
        uniform sampler2D uHiZ;
        uniform int uHiZLevels;
        // Shadow maps skip clusters that cast no shadow (flag 2); views skip shadow-only ones (flag 4).
        uniform bool uShadowPass;

        // Conservative: true only when every pixel the box covers already has something nearer in front of it.
        bool occluded(vec3 lo, vec3 hi) {
            vec2 screenMin = vec2(1.0), screenMax = vec2(0.0);
            float nearest = 1.0;
            for (int i = 0; i < 8; i++) {
                vec3 corner = vec3((i & 1) != 0 ? hi.x : lo.x, (i & 2) != 0 ? hi.y : lo.y, (i & 4) != 0 ? hi.z : lo.z);
                vec4 clip = uViewProjection * vec4(corner, 1.0);
                if (clip.w <= 1e-4) return false;
                vec3 ndc = clip.xyz / clip.w;
                vec2 uv = ndc.xy * 0.5 + 0.5;
                screenMin = min(screenMin, uv);
                screenMax = max(screenMax, uv);
                nearest = min(nearest, ndc.z * 0.5 + 0.5);
            }
            screenMin = clamp(screenMin, 0.0, 1.0);
            screenMax = clamp(screenMax, 0.0, 1.0);
            if (any(greaterThanEqual(screenMin, screenMax))) return false;
            ivec2 baseSize = textureSize(uHiZ, 0);
            vec2 extent = (screenMax - screenMin) * vec2(baseSize);
            int level = clamp(int(ceil(log2(max(max(extent.x, extent.y), 1.0)))), 0, uHiZLevels - 1);
            // At most 2x2 texels of the chosen level cover the box; step up while it is more.
            ivec2 size = textureSize(uHiZ, level);
            ivec2 a = ivec2(screenMin * vec2(size)), b = min(ivec2(screenMax * vec2(size)), size - 1);
            while (level < uHiZLevels - 1 && (b.x - a.x > 1 || b.y - a.y > 1)) {
                level++;
                size = textureSize(uHiZ, level);
                a = ivec2(screenMin * vec2(size));
                b = min(ivec2(screenMax * vec2(size)), size - 1);
            }
            float farthest = 0.0;
            for (int y = a.y; y <= b.y; y++)
                for (int x = a.x; x <= b.x; x++)
                    farthest = max(farthest, texelFetch(uHiZ, ivec2(x, y), level).r);
            return nearest > farthest + 1e-5;
        }

        void main() {
            uint i = gl_GlobalInvocationID.x;
            if (i >= uint(uCount)) return;
            Cluster c = clusters[i];
            bool inView = batchVisible[c.draw.z] != 0u && (c.draw.w & (uShadowPass ? 2u : 4u)) == 0u;
            vec3 lo = c.minBounds.xyz, hi = c.maxBounds.xyz;
            vec3 center = (lo + hi) * 0.5, halfSize = (hi - lo) * 0.5;
            for (int p = 0; p < 6 && inView; p++)
                if (dot(uPlanes[p].xyz, center) + uPlanes[p].w + dot(abs(uPlanes[p].xyz), halfSize) < -0.001) inView = false;
            if (inView && uCones && (c.draw.w & 1u) != 0u) {
                vec3 toCenter = center - uEye;
                if (dot(toCenter, c.cone.xyz) >= c.cone.w * length(toCenter) + length(halfSize)) inView = false;
            }
            bool draw = inView;
            if (uPhase == 1)
                draw = inView && visible[i] != 0u;
            else if (uPhase == 2) {
                bool drawnBefore = inView && visible[i] != 0u;
                bool now = inView && !occluded(lo, hi);
                visible[i] = now ? 1u : 0u;
                draw = now && !drawnBefore;
            }
            commands[i].count = draw ? c.draw.y : 0u;
            commands[i].instanceCount = 1u;
            commands[i].firstIndex = c.draw.x;
            commands[i].baseVertex = 0;
            commands[i].baseInstance = 0u;
        }
        """;
}
