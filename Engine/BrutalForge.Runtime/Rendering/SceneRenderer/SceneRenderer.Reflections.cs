using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Brutal.GlfwApi;
using Brutal.TextureApi;
using BrutalForge.Runtime.Assets;
using BrutalForge.Runtime.Diagnostics;
using BrutalForge.Runtime.Documents;
using BrutalForge.Runtime.Logging;
using BrutalForge.Runtime.Physics;
using BrutalForge.Runtime.Scenes;
using BrutalForge.Runtime.Text;
using Brutal.Numerics;
using Brutal.OpenGlApi;
using static Brutal.OpenGlApi.OpenGl;

namespace BrutalForge.Runtime.Rendering;

/// <summary>
/// Automatic baked reflections. Probes are placed on a grid above every floor the physics world can find, then each
/// probe's static surroundings (opaque level geometry and sky, no characters or effects) are rendered into a cubemap a
/// probe at a time, a few each frame, and packed into one atlas as octahedral maps at three blur levels. The world
/// shader reflects the probe nearest each pixel, sharper and stronger with the material's smoothness, on top of
/// whichever shading model is active. Probes are re-placed and re-baked when the level's geometry changes.
/// </summary>
public sealed partial class SceneRenderer
{
    internal const int MaxReflectionProbes = 64;
    internal const int ProbeTile = 128, ProbeLevels = 3, ProbesPerRow = 8, ProbeAtlasUnit = 9;
    internal static readonly string[] probeNames = Enumerable.Range(0, MaxReflectionProbes).Select(i => $"uReflectionProbes[{i}]").ToArray();
    internal static readonly float[] ProbeLevelLods = [0, 2.5f, 4.5f];
    internal float3[] reflectionProbes = [];
    internal int reflectionProbesBaked, nextReflectionProbe, nextReflectionFace;
    internal bool reflectionsDirty = true, bakingReflections;
    internal SceneGeometry? reflectionMap;
    internal float reflectionSpacing;
    internal int reflectionLimit;
    internal (float3 Direction, float3 Color)? reflectionSun;
    internal GlTexture reflectionAtlas, reflectionCapture;
    internal GlFramebuffer reflectionAtlasFramebuffer, reflectionCaptureFramebuffer;
    internal GlRenderbuffer reflectionCaptureDepth;
    internal GlProgram reflectionProgram;
    internal int reflectionCaptureUniform, reflectionLodUniform;
    internal int ReflectionProbeCount => reflectionProbes.Length;
    internal int ReflectionProbesBaked => reflectionProbesBaked;
    internal IReadOnlyList<float3> ReflectionProbePositions => reflectionProbes;

    /// <summary>Bakes the next probe faces (re-placing the probes first when the level changed). Call outside the world pass.</summary>
    internal void BakeReflectionProbes(IRenderWorld world, float alpha)
    {
        var settings = PostProcessing;
        var limit = Graphics.MaxReflectionProbes;
        if (!EnvironmentBakes || !settings.Reflections || limit == 0 || world.Scene is not { } map)
            return;
        if (reflectionsDirty || !ReferenceEquals(map, reflectionMap) || reflectionSpacing != settings.ReflectionProbeSpacing || reflectionLimit != limit)
        {
            var placed = PlaceReflectionProbes(world, map, settings.ReflectionProbeSpacing, limit);
            // Unchanged positions keep their images until re-baked, so editing the level does not flash them off.
            if (!placed.SequenceEqual(reflectionProbes))
                reflectionProbesBaked = 0;
            reflectionProbes = placed;
            reflectionMap = map;
            reflectionSpacing = settings.ReflectionProbeSpacing;
            reflectionLimit = limit;
            reflectionsDirty = false;
            (nextReflectionProbe, nextReflectionFace) = (0, 0);
        }
        // The sun lights what the probes see: changing it re-bakes them (keeping the old images until then).
        var sun = Sun(world);
        if (sun != reflectionSun)
        {
            reflectionSun = sun;
            (nextReflectionProbe, nextReflectionFace) = (0, 0);
        }
        if (nextReflectionProbe >= reflectionProbes.Length)
            return;
        EnsureReflectionTargets();
        // Bake work is not part of the view: keep it out of the frame's draw and upload statistics.
        var (viewDrawCalls, viewUniformUploads) = (drawCalls, UniformUploads);
        Span<int> binding = stackalloc int[1];
        GetIntegerv(GL_DRAW_FRAMEBUFFER_BINDING, binding);
        Span<int> viewport = stackalloc int[4];
        GetIntegerv(GL_VIEWPORT, viewport);
        // A few cube faces a frame: each is one small render of the level, so baking never stalls the editor or game.
        for (var budget = SynchronousBakes ? int.MaxValue : Math.Max(1, settings.ReflectionFacesPerFrame); budget > 0 && nextReflectionProbe < reflectionProbes.Length; budget--)
        {
            BakeReflectionFace(world, alpha, nextReflectionProbe, nextReflectionFace);
            if (++nextReflectionFace < 6)
                continue;
            PackReflectionProbe(nextReflectionProbe);
            nextReflectionFace = 0;
            nextReflectionProbe++;
            reflectionProbesBaked = Math.Max(reflectionProbesBaked, nextReflectionProbe);
        }
        BindFramebuffer(GL_FRAMEBUFFER, new GlFramebuffer((uint)binding[0]));
        Viewport(viewport[0], viewport[1], viewport[2], viewport[3]);
        (drawCalls, UniformUploads) = (viewDrawCalls, viewUniformUploads);
    }

    /// <summary>
    /// Binds the atlas and the baked probes for the world shader (in the world pass, with the world program). Below High
    /// reflections, each pixel reflects only its nearest probe (half the texture reads).
    /// </summary>
    internal void ApplyReflections()
    {
        var count = bakingReflections || !EnvironmentBakes || !PostProcessing.Reflections || !Lighting || Graphics.MaxReflectionProbes == 0
            ? 0 : Math.Min(reflectionProbesBaked, reflectionProbes.Length);
        WorldUniform(Uniform("uReflectionProbeCount"), count);
        if (count == 0)
            return;
        WorldUniform(Uniform("uReflectionBlend"), Graphics.Reflections == GraphicsLevel.High ? 1 : 0);
        ActiveTexture(GL_TEXTURE0 + ProbeAtlasUnit);
        BindTexture(GL_TEXTURE_2D, reflectionAtlas.Id);
        ActiveTexture(GL_TEXTURE0);
        WorldUniform(Uniform("uReflectionAtlas"), ProbeAtlasUnit);
        WorldUniform(Uniform("uReflectionIntensity"), PostProcessing.ReflectionIntensity);
        for (var i = 0; i < count; i++)
            WorldUniform(Uniform(probeNames[i]), new float4(reflectionProbes[i], 1));
    }

    /// <summary>Renders one face of a probe's cubemap: the level's opaque geometry and sky as seen from the probe.</summary>
    internal void BakeReflectionFace(IRenderWorld world, float alpha, int index, int face)
    {
        var eye = reflectionProbes[index];
        float4x4 projection = float4x4.CreatePerspectiveFieldOfView(MathF.PI / 2, 1, .05f, 3000);
        projection.M33 = 2 * projection.M33 - projection.M34;
        projection.M43 = 2 * projection.M43 - projection.M44;
        // OpenGL cube face order and orientation (+X, -X, +Y, -Y, +Z, -Z), as rendered to a cubemap from its centre.
        ReadOnlySpan<(float3 Forward, float3 Up)> faces =
        [
            (float3.UnitX, -float3.UnitY), (-float3.UnitX, -float3.UnitY), (float3.UnitY, float3.UnitZ),
            (-float3.UnitY, -float3.UnitZ), (float3.UnitZ, -float3.UnitY), (-float3.UnitZ, -float3.UnitY)
        ];
        var previousPost = renderingPostWorld;
        bakingReflections = true;
        renderingPostWorld = true;
        try
        {
            BindFramebuffer(GL_FRAMEBUFFER, reflectionCaptureFramebuffer);
            Viewport(0, 0, ProbeTile, ProbeTile);
            FramebufferTexture2D(GL_FRAMEBUFFER, GL_COLOR_ATTACHMENT0, (GlEnum)((uint)GL_TEXTURE_CUBE_MAP_POSITIVE_X + face), reflectionCapture.Id, 0);
            Disable(GlCapability.ScissorTest);
            Disable(GlCapability.Blend);
            Disable(GlCapability.CullFace);
            Enable(GlCapability.DepthTest);
            DepthMask(true);
            ClearColor(new float4(0.035f, 0.045f, 0.065f, 1));
            Clear(GlClearBit.Color | GlClearBit.Depth);
            var (forward, up) = faces[face];
            var view = float4x4.CreateLookAt(eye, eye + forward, up);
            sceneTarget = (reflectionCaptureFramebuffer.Id, new int4(0, 0, ProbeTile, ProbeTile), false, new int4(0, 0, ProbeTile, ProbeTile), false);
            DrawScene(world, eye, forward, up, projection, alpha, new(ProbeTile, ProbeTile), float4.Zero,
                pass: new(view, view * projection, projection, null));
        }
        finally
        {
            bakingReflections = false;
            renderingPostWorld = previousPost;
        }
    }

    /// <summary>Packs the finished cubemap into the probe's atlas tiles, sharp to blurred.</summary>
    internal void PackReflectionProbe(int index)
    {
        ActiveTexture(GL_TEXTURE0);
        BindTexture(GL_TEXTURE_CUBE_MAP, reflectionCapture.Id);
        GenerateMipmap(GL_TEXTURE_CUBE_MAP);
        BindFramebuffer(GL_FRAMEBUFFER, reflectionAtlasFramebuffer);
        Disable(GlCapability.DepthTest);
        Disable(GlCapability.Blend);
        Disable(GlCapability.CullFace);
        DepthMask(false);
        reflectionProgram.Use();
        reflectionProgram.Uniform(reflectionCaptureUniform, 0);
        if (postVao.Id == 0)
            postVao = GenVertexArray();
        postVao.Bind();
        var (column, row) = (index % ProbesPerRow, index / ProbesPerRow);
        for (var level = 0; level < ProbeLevels; level++)
        {
            Viewport((column * ProbeLevels + level) * ProbeTile, row * ProbeTile, ProbeTile, ProbeTile);
            reflectionProgram.Uniform(reflectionLodUniform, ProbeLevelLods[level]);
            DrawArrays(GlTopology.Triangles, 3);
        }
        BindTexture(GL_TEXTURE_CUBE_MAP, 0);
        DepthMask(true);
        Enable(GlCapability.DepthTest);
        worldProgram.Use();
    }

    /// <summary>Probe positions: eye height above each floor found by downward rays on a grid over the level, widening
    /// the grid until at most <paramref name="limit"/> (up to <see cref="MaxReflectionProbes"/>) remain; one probe at the
    /// level's centre if none are found.</summary>
    internal static float3[] PlaceReflectionProbes(IRenderWorld world, SceneGeometry map, float spacing, int limit = MaxReflectionProbes)
    {
        limit = Math.Clamp(limit, 1, MaxReflectionProbes);
        var min = new float3(float.PositiveInfinity);
        var max = new float3(float.NegativeInfinity);
        foreach (var surface in map.Surfaces)
            foreach (var vertex in surface.Vertices)
            {
                min = float3.Min(min, vertex.Position);
                max = float3.Max(max, vertex.Position);
            }
        if (!(min.X <= max.X))
            return [];
        var center = (min + max) * .5f;
        spacing = Math.Max(1, spacing);
        // Water first: the downward rays pass through it (it is a trigger) and would bake probes on the lake bed, under the
        // surface, and a large level's widened grid can miss a lake altogether; reflective water then shows whichever
        // distant or drowned probe is nearest, patch by patch. Water gets probes of its own just above its surface, up to a
        // third of the budget.
        var water = world.Water;
        var waterProbes = new List<float3>();
        if (water is { HasVolumes: true })
            for (var waterSpacing = spacing; ; waterSpacing *= 1.4f)
            {
                waterProbes = water.SurfacePoints(waterSpacing).Select(p => p + new float3(0, 1.7f, 0)).ToList();
                if (waterProbes.Count <= limit / 3)
                    break;
            }
        while (true)
        {
            var probes = new List<float3>(waterProbes);
            var columns = (int)MathF.Ceiling((max.X - min.X) / spacing);
            var rows = (int)MathF.Ceiling((max.Z - min.Z) / spacing);
            for (var x = 0; x <= columns && probes.Count <= limit; x++)
            for (var z = 0; z <= rows && probes.Count <= limit; z++)
            {
                var origin = new float3(Math.Min(min.X + x * spacing, max.X), max.Y + 1, Math.Min(min.Z + z * spacing, max.Z));
                var lastFloor = float.PositiveInfinity;
                // Each storey below the column: floors face up; ceilings and floor undersides are stepped through.
                for (var hits = 0; hits < 16 && origin.Y > min.Y - .5f; hits++)
                {
                    if (!world.Raycast(origin, new float3(0, min.Y - 1 - origin.Y, 0), out var hit, includeSensors: false))
                        break;
                    if (hit.Normal.Y > .5f && lastFloor - hit.Point.Y > 2.5f)
                    {
                        // A floor under water (a lake bed) is covered by the water's own probes.
                        var probe = hit.Point + new float3(0, 1.7f, 0);
                        if (water?.Contains(probe) != true)
                            probes.Add(probe);
                        lastFloor = hit.Point.Y;
                    }
                    origin = hit.Point - new float3(0, .05f, 0);
                }
            }
            if (probes.Count <= limit)
                return probes.Count > 0 ? probes.ToArray() : [center];
            spacing *= 1.4f;
        }
    }

    internal unsafe void EnsureReflectionTargets()
    {
        if (reflectionProgram.Id == 0)
        {
            reflectionProgram = Compile("reflection-probe");
            reflectionCaptureUniform = reflectionProgram.GetUniformLocation("uCapture"u8);
            reflectionLodUniform = reflectionProgram.GetUniformLocation("uLod"u8);
        }
        if (reflectionAtlas.Id != 0)
            return;
        Span<GlTexture> textures = stackalloc GlTexture[2];
        GenTextures(textures);
        (reflectionAtlas, reflectionCapture) = (textures[0], textures[1]);
        Span<GlFramebuffer> framebuffers = stackalloc GlFramebuffer[2];
        GenFramebuffers(framebuffers);
        (reflectionAtlasFramebuffer, reflectionCaptureFramebuffer) = (framebuffers[0], framebuffers[1]);
        Span<GlRenderbuffer> depth = stackalloc GlRenderbuffer[1];
        GenRenderbuffers(depth);
        reflectionCaptureDepth = depth[0];
        ActiveTexture(GL_TEXTURE0);
        BindTexture(GL_TEXTURE_2D, reflectionAtlas.Id);
        TexImage2D(GL_TEXTURE_2D, 0, (int)GL_RGBA16F, ProbesPerRow * ProbeLevels * ProbeTile, MaxReflectionProbes / ProbesPerRow * ProbeTile, 0, GL_RGBA, GL_FLOAT, null);
        TexParameterFloat(GL_TEXTURE_2D, GL_TEXTURE_MIN_FILTER, (int)GL_LINEAR);
        TexParameterFloat(GL_TEXTURE_2D, GL_TEXTURE_MAG_FILTER, (int)GL_LINEAR);
        TexParameterFloat(GL_TEXTURE_2D, GL_TEXTURE_WRAP_S, (int)GL_CLAMP_TO_EDGE);
        TexParameterFloat(GL_TEXTURE_2D, GL_TEXTURE_WRAP_T, (int)GL_CLAMP_TO_EDGE);
        BindTexture(GL_TEXTURE_2D, 0);
        BindFramebuffer(GL_FRAMEBUFFER, reflectionAtlasFramebuffer);
        FramebufferTexture2D(GL_FRAMEBUFFER, GL_COLOR_ATTACHMENT0, GL_TEXTURE_2D, reflectionAtlas.Id, 0);
        if (CheckFramebufferStatus(GL_FRAMEBUFFER) != GL_FRAMEBUFFER_COMPLETE)
            throw new InvalidOperationException("The reflection probe atlas framebuffer is incomplete.");
        BindTexture(GL_TEXTURE_CUBE_MAP, reflectionCapture.Id);
        for (var face = 0; face < 6; face++)
            TexImage2D((GlEnum)((uint)GL_TEXTURE_CUBE_MAP_POSITIVE_X + face), 0, (int)GL_RGBA16F, ProbeTile, ProbeTile, 0, GL_RGBA, GL_FLOAT, null);
        TexParameterFloat(GL_TEXTURE_CUBE_MAP, GL_TEXTURE_MIN_FILTER, (int)GL_LINEAR_MIPMAP_LINEAR);
        TexParameterFloat(GL_TEXTURE_CUBE_MAP, GL_TEXTURE_MAG_FILTER, (int)GL_LINEAR);
        TexParameterFloat(GL_TEXTURE_CUBE_MAP, GL_TEXTURE_WRAP_S, (int)GL_CLAMP_TO_EDGE);
        TexParameterFloat(GL_TEXTURE_CUBE_MAP, GL_TEXTURE_WRAP_T, (int)GL_CLAMP_TO_EDGE);
        GenerateMipmap(GL_TEXTURE_CUBE_MAP);
        BindTexture(GL_TEXTURE_CUBE_MAP, 0);
        BindFramebuffer(GL_FRAMEBUFFER, reflectionCaptureFramebuffer);
        BindRenderbuffer(GL_RENDERBUFFER, reflectionCaptureDepth);
        RenderbufferStorage(GL_RENDERBUFFER, GL_DEPTH_COMPONENT24, ProbeTile, ProbeTile);
        FramebufferRenderbuffer(GL_FRAMEBUFFER, GL_DEPTH_ATTACHMENT, GL_RENDERBUFFER, reflectionCaptureDepth);
        FramebufferTexture2D(GL_FRAMEBUFFER, GL_COLOR_ATTACHMENT0, GL_TEXTURE_CUBE_MAP_POSITIVE_X, reflectionCapture.Id, 0);
        if (CheckFramebufferStatus(GL_FRAMEBUFFER) != GL_FRAMEBUFFER_COMPLETE)
            throw new InvalidOperationException("The reflection probe capture framebuffer is incomplete.");
        BindFramebuffer(GL_FRAMEBUFFER, default);
    }

    internal void DisposeReflections()
    {
        if (reflectionAtlas.Id != 0)
            DeleteTextures([reflectionAtlas, reflectionCapture]);
        if (reflectionAtlasFramebuffer.Id != 0)
            DeleteFramebuffers([reflectionAtlasFramebuffer, reflectionCaptureFramebuffer]);
        if (reflectionCaptureDepth.Id != 0)
            DeleteRenderbuffers([reflectionCaptureDepth]);
        if (reflectionProgram.Id != 0)
            reflectionProgram.Dispose();
    }
}
