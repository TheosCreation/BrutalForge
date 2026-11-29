using System.Runtime.InteropServices;
using Brutal.GlfwApi;
using Brutal.TextureApi;
using BrutalForge.Runtime.Diagnostics;
using BrutalForge.Runtime.Documents;
using BrutalForge.Runtime.Physics;
using BrutalForge.Runtime.Text;
using BrutalForge.Runtime.Scenes;
using System.Diagnostics;
using Brutal.Numerics;
using System.Runtime.CompilerServices;
using Brutal.OpenGlApi;
using BrutalForge.Runtime.Assets;
using BrutalForge.Runtime.Logging;
using BrutalForge.Runtime.Rendering;
using static Brutal.OpenGlApi.OpenGl;

namespace BrutalForge.Runtime.Rendering;

public sealed partial class SceneRenderer
{
    internal readonly List<(int ViewKey, string RiftId)> expiredPortalTargets = [];
    public RenderCamera? CameraOverride
    {
        get; set;
    }
    public int PortalViewsRendered
    {
        get; set;
    }
    internal void SetSourceEnvironment(SceneGeometry? scene)
    {
        foreach (var target in portalTargets.Values)
            target.Dispose();
        portalTargets.Clear();
        foreach (var target in freePortalTargets)
            target.Dispose();
        freePortalTargets.Clear();
        portalSkies.Clear();
        ResetPortalOcclusion();
        portalRoot = null;
        foreach (var texture in cubeTextures.Values)
            DeleteTextures([new GlTexture(texture)]);
        cubeTextures.Clear();
        sourceState = scene?.RuntimeState;
        skyMaterial = null;
        SceneEnvironmentChanged(scene);
        if (skyPanorama != 0)
        {
            DeleteTextures([new GlTexture(skyPanorama)]);
            skyPanorama = 0;
        }
        if (scene?.GameData?.Child("environment")?.Property("skybox")?.Value is { Length: > 0 } id && scene.GameAssets != null)
            skyMaterial = GameMaterial.Load(scene.GameAssets, id);
        if (scene?.GameData?.Child("environment")?.Property("panorama")?.Value is { Length: > 0 } panorama && scene.GameAssets != null)
        {
            skyPanorama = Upload(TextureImage.Decode(File.ReadAllBytes(scene.GameAssets.Resolve(panorama))));
            BindTexture(GL_TEXTURE_2D, skyPanorama);
            TexParameterFloat(GL_TEXTURE_2D, GL_TEXTURE_WRAP_T, (int)GL_CLAMP_TO_EDGE);
        }
    }
    // Portal views form a tree: the camera (depth 0) sees rifts, whose views (depth 1) can see further rifts.
    // Every view shares the main camera's screen space, so an opening samples its child at gl_FragCoord.
    // Views are collected breadth first (nearest levels get the budget) and drawn children first.
    internal const int MaxPortalViewsPerFrame = 10, MaxPortalChildren = 4;
    internal const int PortalFallbackFrames = 30;
    internal const float MinPortalPixelArea = 4;
    internal readonly List<PortalView> portalViews = [];
    internal readonly List<PortalTarget> freePortalTargets = [];
    internal readonly Dictionary<string, GameMaterial?> portalSkies = [];
    internal readonly PortalRift?[] portalCandidates = new PortalRift?[MaxPortalChildren];
    internal readonly float[] portalCandidateDistances = new float[MaxPortalChildren];
    internal readonly float4[] portalCandidateRects = new float4[MaxPortalChildren];
    internal PortalView NextPortalView()
    {
        if (portalViewCount == portalViews.Count)
            portalViews.Add(new());
        var view = portalViews[portalViewCount++];
        view.Children.Clear();
        view.Target = null;
        return view;
    }
    internal void RenderPortals(IRenderWorld world, float3 eye, float3 forward, float3 up, float4x4 projection, int2 size, float alpha, int viewKey)
    {
        PortalViewsRendered = 0;
        PortalViewsOccluded = 0;
        portalRoot = null;
        portalQueries = null;
        portalQueryCandidates.Clear();
        portalFrame++;
        if (sourceState == null || sourceState.Portals.Count == 0)
            return;
        portalViewCount = 0;
        portalViewKey = viewKey;
        foreach (var (key, target) in portalTargets)
            if (portalFrame - target.Frame > PortalFallbackFrames)
                expiredPortalTargets.Add(key);
        foreach (var key in expiredPortalTargets)
        {
            portalTargets.Remove(key, out var target);
            target!.Dispose();
        }
        expiredPortalTargets.Clear();
        var root = NextPortalView();
        root.Rift = root.Exit = null;
        root.Depth = 0;
        root.View = float4x4.CreateLookAt(eye, eye + forward, up);
        (root.Eye, root.Forward, root.Up) = (eye, forward, up);
        root.Clip = float4.Zero;
        root.Rect = new(-1, -1, 1, 1);
        root.Mirrored = false;
        root.Scale = 1;
        root.Sky = null;
        var hidden = PreparePortalOcclusion(viewKey, eye, forward, up, projection, size);
        var budget = MaxPortalViewsPerFrame;
        for (var i = 0; i < portalViewCount && budget > 0; i++)
            CollectPortalChildren(portalViews[i], projection, size, hidden, ref budget);
        foreach (var child in root.Children)
            RenderPortalView(child, world, projection, size, alpha);
        portalRoot = root;
        var occlusion = portalOcclusion[viewKey];
        portalQueries = PortalOcclusionCulling && !occlusion.Pending ? occlusion : null;
    }
    internal void CollectPortalChildren(PortalView view, float4x4 projection, int2 size, HashSet<string> hidden, ref int budget)
    {
        var count = 0;
        float4x4 viewProjection = view.View * projection;
        var frustum = new ViewFrustum(CropProjection(viewProjection, view.Rect));
        foreach (var rift in sourceState!.Portals)
        {
            if (!rift.Open || !rift.Mirror && rift.Pair == null || ReferenceEquals(rift, view.Exit) || !sourceState.Visible(rift.Id)
                || view.Depth >= rift.MaxRecursions || view.Depth > 0 && !rift.AppearsInRecursions)
                continue;
            var toEye = view.Eye - rift.Position;
            var distance = toEye.LengthSquared();
            var range = rift.CameraActiveDistance;
            if (distance > range * range || rift.RequireFrontSide && float3.Dot(rift.Forward, toEye) <= 0)
                continue;
            // Rifts wholly behind the plane this view looks out of are removed by its clip.
            if (view.Clip != float4.Zero && float3.Dot(new(view.Clip.X, view.Clip.Y, view.Clip.Z), rift.Position) + view.Clip.W < -(rift.ApertureHalfWidth ?? 1) * 2)
                continue;
            if (!PortalScreenRect(rift, view, viewProjection, frustum, size, out var rect))
                continue;
            if (view.Depth == 0 && PortalOcclusionCulling)
            {
                portalQueryCandidates.Add(rift.Id);
                if (hidden.Contains(rift.Id))
                {
                    PortalViewsOccluded++;
                    continue;
                }
            }
            var index = count;
            while (index > 0 && distance < portalCandidateDistances[index - 1])
                index--;
            if (index >= MaxPortalChildren)
                continue;
            for (var move = Math.Min(count, MaxPortalChildren - 1); move > index; move--)
            {
                portalCandidates[move] = portalCandidates[move - 1];
                portalCandidateDistances[move] = portalCandidateDistances[move - 1];
                portalCandidateRects[move] = portalCandidateRects[move - 1];
            }
            portalCandidates[index] = rift;
            portalCandidateDistances[index] = distance;
            portalCandidateRects[index] = rect;
            count = Math.Min(count + 1, MaxPortalChildren);
        }
        for (var i = 0; i < count && budget > 0; i++, budget--)
        {
            var rift = portalCandidates[i]!;
            var child = NextPortalView();
            float4x4 map = rift.Mirror ? Reflection(rift.Forward, rift.Position) : rift.ToPair;
            float4x4.Invert(map, out float4x4 inverse);
            child.Rift = rift;
            child.Exit = rift.Mirror ? rift : rift.Pair;
            child.Depth = view.Depth + 1;
            child.View = inverse * view.View;
            child.ParentView = view.View;
            child.Eye = float3.Transform(view.Eye, map);
            child.Forward = float3.Normalize(float3.TransformNormal(view.Forward, map));
            child.Up = float3.Normalize(float3.TransformNormal(view.Up, map));
            child.Mirrored = view.Mirrored ^ rift.Mirror;
            // Seen through a coarser parent, a nested view gains nothing from more pixels than its parent has.
            child.Scale = Math.Min(view.Scale, PortalQuality(MathF.Sqrt(portalCandidateDistances[i])));
            // Keep only what lies beyond the exit, on the side the camera looks out of.
            var normal = (rift.Mirror ? rift.Forward : rift.Pair!.Forward) * rift.Side(view.Eye);
            var point = (rift.Mirror ? rift.Position : rift.Pair!.Position) + normal * .02f;
            child.Clip = new(normal, -float3.Dot(normal, point));
            child.Rect = portalCandidateRects[i];
            child.Sky = PortalSky(rift) ?? view.Sky;
            view.Children.Add(child);
        }
        Array.Clear(portalCandidates);
    }
    /// <summary>Projects the opening's bounds into this view; false when off screen or below the pixel threshold.</summary>
    internal bool PortalScreenRect(PortalRift rift, PortalView view, float4x4 viewProjection, ViewFrustum frustum, int2 size, out float4 rect)
    {
        rect = view.Rect;
        if (rift.OpeningMin is not { } min || rift.OpeningMax is not { } max)
            return float3.Dot(view.Forward, rift.Position - view.Eye) > -15;
        float4x4 pose = sourceState!.RenderTransform(rift.Id);
        if (!frustum.Intersects(min, max, pose))
            return false;
        float4x4 toClip = pose * viewProjection;
        float2 low = new(float.PositiveInfinity), high = new(float.NegativeInfinity);
        for (var corner = 0; corner < 8; corner++)
        {
            float3 p = new((corner & 1) == 0 ? min.X : max.X, (corner & 2) == 0 ? min.Y : max.Y, (corner & 4) == 0 ? min.Z : max.Z);
            float4 clip = float4.Transform(new float4(p, 1), toClip);
            // A corner behind the camera: keep the parent's whole rectangle.
            if (clip.W <= .0001f)
                return true;
            float2 ndc = new(clip.X / clip.W, clip.Y / clip.W);
            low = float2.Min(low, ndc);
            high = float2.Max(high, ndc);
        }
        rect = new(Math.Max(low.X, view.Rect.X), Math.Max(low.Y, view.Rect.Y), Math.Min(high.X, view.Rect.Z), Math.Min(high.Y, view.Rect.W));
        // A directly visible opening can cover a pixel even when its projected area is under one pixel.
        return rect.Z > rect.X && rect.W > rect.Y
            && (view.Depth == 0 || (rect.Z - rect.X) * (rect.W - rect.Y) * .25f * size.X * size.Y >= MinPortalPixelArea);
    }
    internal void RenderPortalView(PortalView view, IRenderWorld world, float4x4 projection, int2 size, float alpha)
    {
        foreach (var child in view.Children)
            RenderPortalView(child, world, projection, size, alpha);
        var left = Math.Clamp((int)MathF.Floor((view.Rect.X * .5f + .5f) * size.X) - 1, 0, size.X);
        var bottom = Math.Clamp((int)MathF.Floor((view.Rect.Y * .5f + .5f) * size.Y) - 1, 0, size.Y);
        var right = Math.Clamp((int)MathF.Ceiling((view.Rect.Z * .5f + .5f) * size.X) + 1, left, size.X);
        var top = Math.Clamp((int)MathF.Ceiling((view.Rect.W * .5f + .5f) * size.Y) + 1, bottom, size.Y);
        // Align the origin to the lighting shader's 4-pixel dither grid.
        left &= ~3;
        bottom &= ~3;
        // Distant views render a reduced copy of the screen: scaled pixels keep the same mapping from screen to image.
        int2 scaled = view.Scale >= 1 ? size : new(Math.Max(1, (int)MathF.Round(size.X * view.Scale)), Math.Max(1, (int)MathF.Round(size.Y * view.Scale)));
        var originX = (int)MathF.Floor((float)left * scaled.X / size.X) & ~3;
        var originY = (int)MathF.Floor((float)bottom * scaled.Y / size.Y) & ~3;
        var spanX = (int)MathF.Ceiling((float)right * scaled.X / size.X) - originX;
        var spanY = (int)MathF.Ceiling((float)top * scaled.Y / size.Y) - originY;
        var width = Math.Min(size.X, RoundPortalSize(spanX));
        var height = Math.Min(size.Y, RoundPortalSize(spanY));
        var target = view.Depth == 1 ? TopPortalTarget(view.Rift!.Id, width, height) : PooledPortalTarget(width, height);
        view.Target = target;
        target.Origin = new(originX, originY);
        target.TextureRect = new((float)originX / scaled.X, (float)originY / scaled.Y, (float)scaled.X / target.Width, (float)scaled.Y / target.Height);
        BindFramebuffer(GL_FRAMEBUFFER, target.Framebuffer);
        Viewport(-originX, -originY, scaled.X, scaled.Y);
        // Only the opening's screen rectangle is cleared, shaded and later sampled.
        Enable(GlCapability.ScissorTest);
        Scissor(0, 0, spanX, spanY);
        DepthMask(true);
        ClearColor(new float4(.035f, .045f, .065f, 1));
        Clear(GlClearBit.Color | GlClearBit.Depth);
        float4x4 viewProjection = view.View * projection;
        currentPortalView = view;
        mirroredView = view.Mirrored;
        try
        {
            DrawScene(world, view.Eye, view.Forward, view.Up, ObliqueProjection(projection, view.View, view.Clip), alpha, scaled, view.Clip,
                pass: new(view.View, CropProjection(viewProjection, view.Rect), projection, view.Sky));
        }
        finally
        {
            currentPortalView = null;
            mirroredView = false;
            Disable(GlCapability.ScissorTest);
        }
        // Screen pixels of this image match where the parent camera saw the opening.
        target.ViewProjection = view.ParentView * projection;
        target.Rect = view.Rect;
        target.Frame = portalFrame;
        // Nested images are consumed by this view's openings; return them for reuse.
        foreach (var child in view.Children)
            if (child.Depth > 1 && child.Target != null)
            {
                if (freePortalTargets.Count < MaxPortalViewsPerFrame)
                    freePortalTargets.Add(child.Target);
                else
                    child.Target.Dispose();
                child.Target = null;
            }
        PortalViewsRendered++;
    }
    /// <summary>Resolution cascade by distance from the viewing eye: full up close, stepping down to a quarter by 300 meters.</summary>
    internal static float PortalQuality(float distance) => distance switch
    {
        <= 40 => 1f,
        <= 90 => .75f,
        <= 150 => .5f,
        <= 220 => .375f,
        _ => .25f,
    };
    internal static int RoundPortalSize(int pixels) => (int)System.Numerics.BitOperations.RoundUpToPowerOf2((uint)Math.Max(16, pixels));

    internal PortalTarget TopPortalTarget(string id, int width, int height)
    {
        var key = (portalViewKey, id);
        if (portalTargets.TryGetValue(key, out var target) && target.Width >= width && target.Height >= height)
            return target;
        var replacement = PooledPortalTarget(width, height);
        portalTargets[key] = replacement;
        target?.Dispose();
        return replacement;
    }
    internal PortalTarget PooledPortalTarget(int width, int height)
    {
        var best = -1;
        var area = int.MaxValue;
        for (var i = 0; i < freePortalTargets.Count; i++)
        {
            var candidate = freePortalTargets[i];
            var pixels = candidate.Width * candidate.Height;
            if (candidate.Width < width || candidate.Height < height || pixels >= area)
                continue;
            best = i;
            area = pixels;
        }
        if (best < 0)
            return new(width, height);
        var target = freePortalTargets[best];
        freePortalTargets.RemoveAt(best);
        target.Frame = -1;
        return target;
    }
    internal GameMaterial? PortalSky(PortalRift rift)
    {
        var id = rift.SkyboxOverride;
        if (id.Length == 0 || gameAssets == null)
            return null;
        if (!portalSkies.TryGetValue(id, out var sky))
        {
            try { sky = GameMaterial.Load(gameAssets, id); }
            catch (Exception error) when (error is IOException or InvalidDataException or KeyNotFoundException)
            {
                DebugConsole.Renderer.Warning($"Rift skybox override '{id}' could not be loaded: {error.Message}");
            }
            portalSkies[id] = sky;
        }
        return sky;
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

    internal readonly Dictionary<int, PortalOcclusion> portalOcclusion = [];
    /// <summary>Rifts skipped by occlusion in the last portal pass.</summary>
    public int PortalViewsOccluded { get; set; }
    internal HashSet<string> PreparePortalOcclusion(int viewKey, float3 eye, float3 forward, float3 up, float4x4 projection, int2 size)
    {
        if (!portalOcclusion.TryGetValue(viewKey, out var state))
            portalOcclusion[viewKey] = state = new();
        state.Hidden.Clear();
        var stable = PortalOcclusionCulling && state.HasCamera && state.Size == size && state.Projection == projection
            && float3.DistanceSquared(state.Eye, eye) < .01f && float3.Dot(state.Forward, forward) > .9999f && float3.Dot(state.Up, up) > .9999f;
        Span<uint> value = stackalloc uint[1];
        if (stable && state.Pending)
            foreach (var queries in state.Issued.Values)
            foreach (var query in queries)
            {
                GetQueryObjectuiv(query.Id, (GlEnum)QueryResultAvailable, value);
                if (value[0] == 0)
                    return state.Hidden;
            }
        foreach (var (id, queries) in state.Issued)
        {
            var visible = !stable || queries.Count == 0;
            foreach (var query in queries)
            {
                if (!visible)
                {
                    GetQueryObjectuiv(query.Id, (GlEnum)QueryResult, value);
                    visible = value[0] != 0;
                }
                freePortalQueries.Push(query);
            }
            queries.Clear();
            if (!visible)
                state.Hidden.Add(id);
        }
        state.Pending = false;
        (state.Eye, state.Forward, state.Up, state.Projection, state.Size, state.HasCamera) = (eye, forward, up, projection, size, true);
        return state.Hidden;
    }
    internal void ResetPortalOcclusion()
    {
        foreach (var state in portalOcclusion.Values)
        foreach (var queries in state.Issued.Values)
        {
            foreach (var query in queries)
                freePortalQueries.Push(query);
            queries.Clear();
        }
        portalOcclusion.Clear();
        portalQueries = null;
        portalQueryRift = null;
        portalQueryDraws.Clear();
    }
    internal void DeletePortalQueries()
    {
        ResetPortalOcclusion();
        if (freePortalQueries.Count > 0)
            DeleteQueries(freePortalQueries.ToArray());
        freePortalQueries.Clear();
    }
    internal void DisposeSourceEnvironment()
    {
        SetSourceEnvironment(null);
        DeletePortalQueries();
        if (skyProgram.Id != 0)
            skyProgram.Dispose();
        DisposeOutlineProgram();
        if (skyVao.Id != 0)
            DeleteVertexArrays([skyVao]);
    }
}

