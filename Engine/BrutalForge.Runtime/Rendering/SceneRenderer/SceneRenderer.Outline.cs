using System.Runtime.CompilerServices;
using Brutal.Numerics;
using BrutalForge.Graphics;
using BrutalForge.Runtime.Assets;
using BrutalForge.Runtime.Documents;
using BrutalForge.Runtime.Logging;
using BrutalForge.Runtime.Scenes;
using BrutalForge.Runtime.Text;
using static BrutalForge.Graphics.Gpu;
namespace BrutalForge.Runtime.Rendering;

/// <summary>
/// Pixel-perfect outlines from the level's first visible, enabled <see cref="PixelOutline"/> component, read from the
/// scene each frame. After the opaque level geometry is drawn, each of its meshes is drawn again with <c>outline.glsl</c>:
/// faces turned towards the camera discarded, vertices pushed along their normals in clip space by a fixed number of pixels, flat colour, depth
/// tested and written. Only the hull's back faces outside the original silhouette (and creases) stay visible.
/// </summary>
public sealed partial class SceneRenderer
{
    /// <summary>Active outline for this frame, or null.</summary>
    internal readonly record struct OutlineSettings(float3 Color, float Width, bool SmoothNormals, bool Viewmodel);
    /// <summary>The outline of the scene last drawn (set by DrawScene), for what is drawn after it: the weapon and hands.</summary>
    internal OutlineSettings? frameOutline;

    internal SceneGeometry? outlineMap;
    internal (string Id, AssetNode Component)[] outlineCandidates = [];
    internal long nextOutlineScan;
    internal GpuProgram outlineProgram;
    internal bool outlineProgramFailed;
    internal readonly Dictionary<string, int> outlineUniforms = new(StringComparer.Ordinal);

    internal static bool IsPixelOutlineComponent(AssetNode component) => (string?)component.Property("type") is { } type
        && (type == nameof(PixelOutline) || type == typeof(PixelOutline).FullName);

    /// <summary>The level's active outline settings, or null when it has no visible, enabled <see cref="PixelOutline"/>.</summary>
    internal OutlineSettings? Outline(IRenderWorld world)
    {
        var map = world.Scene;
        // Rescan for a new map, for edited (replaced) nodes, and a few times a second for components added in place.
        if (!ReferenceEquals(map, outlineMap) || Environment.TickCount64 >= nextOutlineScan
            || outlineCandidates.Any(candidate => Detached(candidate.Component, map?.GameData)))
        {
            outlineMap = map;
            nextOutlineScan = Environment.TickCount64 + 250;
            outlineCandidates = map?.GameData == null ? [] : map.GameData.Descendants("entity")
                .SelectMany(e => e.Children("component").Where(IsPixelOutlineComponent).Select(c => ((string)e.Property("id")!, c))).ToArray();
        }
        var state = map?.RuntimeState;
        foreach (var (id, component) in outlineCandidates)
        {
            if ((bool?)component.Property("enabled") == false)
                continue;
            if (state != null ? !state.Visible(id) : component.Parent?.AncestorsAndSelf("entity").Any(e => (bool?)e.Property("active") == false) == true)
                continue;
            var settings = new PixelOutline();
            try
            {
                ComponentAuthoring.Apply(settings, component, static (_, _) => null);
            }
            catch (System.Text.Json.JsonException)
            {
                continue; // A half-typed value in the inspector; keep the scene drawing.
            }
            if (!float.IsFinite(settings.Width) || settings.Width <= 0)
                return null;
            static float Channel(float value) => float.IsFinite(value) ? Math.Clamp(value, 0, 1) : 0;
            return new(new(Channel(settings.Color.R), Channel(settings.Color.G), Channel(settings.Color.B)), settings.Width, settings.SmoothNormals, settings.Viewmodel);
        }
        return null;
    }

    internal int OutlineUniform(string name)
    {
        if (!outlineUniforms.TryGetValue(name, out var location))
            outlineUniforms[name] = location = outlineProgram.GetUniformLocation(U8.Get(name, stackalloc byte[256]));
        return location;
    }

    internal void DisposeOutlineProgram()
    {
        if (outlineProgram.Id != 0)
            outlineProgram.Dispose();
        outlineProgram = default;
        outlineProgramFailed = false;
        outlineUniforms.Clear();
    }

    /// <summary>
    /// Compiles the outline program on first use and sets the view's uniforms; leaves the outline program in use.
    /// <paramref name="fogged"/> applies this frame's fog (world geometry, not the viewmodel). False when the shader is
    /// unavailable.
    /// </summary>
    internal bool SetOutlineView(OutlineSettings outline, float3 eye, float3 forward, bool orthographic, float4x4 viewProjection,
        float4 clip, int2 size, bool fogged)
    {
        if (size.X <= 0 || size.Y <= 0)
            return false;
        if (outlineProgram.Id == 0)
        {
            if (outlineProgramFailed)
                return false;
            try
            {
                outlineProgram = Compile("outline");
            }
            catch (Exception e)
            {
                outlineProgramFailed = true;
                DebugConsole.Renderer.Warning($"Pixel outline shader failed to compile: {e.Message}");
                return false;
            }
        }
        outlineProgram.Use();
        outlineProgram.Uniform(OutlineUniform("uViewProjection"), viewProjection);
        outlineProgram.Uniform(OutlineUniform("uEye"), eye);
        outlineProgram.Uniform(OutlineUniform("uForward"), forward);
        outlineProgram.Uniform(OutlineUniform("uOrthographic"), orthographic ? 1 : 0);
        // The view's fog (set by DrawScene this frame), so distant outlines fade with the surfaces they border.
        outlineProgram.Uniform(OutlineUniform("uFogMode"), fogged ? fog.Mode : 0);
        outlineProgram.Uniform(OutlineUniform("uFogParams"), new float3(fog.Start, fog.End, fog.Density));
        outlineProgram.Uniform(OutlineUniform("uFogColor"), renderingPostWorld ? PostProcessInput(fog.Color) : fog.Color);
        outlineProgram.Uniform(OutlineUniform("uPixelScale"), new float2(2 * outline.Width / size.X, 2 * outline.Width / size.Y));
        outlineProgram.Uniform(OutlineUniform("uClipPlane"), clip);
        // Post-processing tone maps the world; the authored colour is what shows on screen.
        outlineProgram.Uniform(OutlineUniform("uColor"), renderingPostWorld ? PostProcessInput(outline.Color) : outline.Color);
        return true;
    }

    /// <summary>GL state for drawing hulls; <see cref="EndOutlineState"/> restores the world's.</summary>
    private static void BeginOutlineState(OutlineSettings outline)
    {
        Enable(Capability.DepthTest);
        DepthMask(true);
        Disable(Capability.Blend);
        // Front faces are discarded in the shader; winding is not reliable for double-sided level surfaces.
        Disable(Capability.CullFace);
        // The hull is shifted sideways on screen, so at any pixel its depth is that of a surface point up to Width pixels
        // away. Pushing it back by its depth slope times that distance keeps it behind the surface it came from (the
        // visible back faces of double-sided walls, rooms and enclosures) while it still shows against what lies behind.
        Enable(Capability.PolygonOffsetFill);
        PolygonOffset(outline.Width + 1, 4);
        // The offset can push a steep hull past the far plane, where its depth clamps to 1: equal still passes against
        // empty background (cleared to 1), so edges against the sky or behind the viewmodel are kept.
        DepthFunc(CompareFunc.LessEqual);
    }

    private static void EndOutlineState()
    {
        PolygonOffset(0, 0);
        Disable(Capability.PolygonOffsetFill);
        DepthFunc(CompareFunc.Less);
    }

    /// <summary>Draws the outline hulls of this view's opaque level geometry; leaves the world program in use.</summary>
    internal void DrawPixelOutlines(IRenderWorld world, float alpha, float3 eye, float3 forward, float4x4 projection, float4x4 viewProjection,
        float4 clip, int2 size, ViewFrustum frustum)
    {
        frameOutline = Outline(world);
        outlineView = (eye, forward, projection.M44 != 0, viewProjection, clip, size);
        if (frameOutline is not { } outline || !SetOutlineView(outline, eye, forward, projection.M44 != 0, viewProjection, clip, size, fogged: true))
            return;
        BeginOutlineState(outline);
        foreach (var mesh in opaqueDrawOrder)
            DrawMeshOutline(mesh, world, alpha, frustum, outline.SmoothNormals);
        EndOutlineState();
        worldProgram.Use();
    }

    /// <summary>The outline applied to each opaque part <see cref="DrawSourceVisual"/> draws, between
    /// <see cref="BeginOutlineScope"/> and <see cref="EndOutlineScope"/>.</summary>
    private OutlineSettings? outlineScope;
    /// <summary>True while models drawn now get outlines (and so skip rigid-part instancing, which has no per-part draw).</summary>
    internal bool OutliningParts => outlineScope != null;

    /// <summary>
    /// Outlines the models drawn until <see cref="EndOutlineScope"/> (enemies, pickups, the weapon and hands), in the view
    /// described here. Each part's hull is drawn right after the part, because one model's meshes are re-posed for every
    /// actor that shares it. False (and nothing outlined) when <paramref name="outline"/> is null.
    /// </summary>
    internal bool BeginOutlineScope(OutlineSettings? outline, float3 eye, float3 forward, bool orthographic, float4x4 viewProjection,
        float4 clip, int2 size, bool fogged)
    {
        outlineScope = null;
        if (outline is not { } settings || !SetOutlineView(settings, eye, forward, orthographic, viewProjection, clip, size, fogged))
            return false;
        worldProgram.Use();
        outlineScope = settings;
        return true;
    }

    internal void EndOutlineScope() => outlineScope = null;

    /// <summary>The view DrawScene is drawing (recorded by <see cref="DrawPixelOutlines"/>), for <see cref="BeginWorldOutlineScope"/>.</summary>
    private (float3 Eye, float3 Forward, bool Orthographic, float4x4 ViewProjection, float4 Clip, int2 Size) outlineView;

    /// <summary>Outlines the models drawn next in the current scene view (enemies, pickups), with its fog; nothing in
    /// shadow maps or without a level outline.</summary>
    internal bool BeginWorldOutlineScope()
    {
        if (renderingShadowMap || frameOutline == null)
            return false;
        var view = outlineView;
        return BeginOutlineScope(frameOutline, view.Eye, view.Forward, view.Orthographic, view.ViewProjection, view.Clip, view.Size, fogged: true);
    }

    /// <summary>
    /// Draws the hull of a part <see cref="DrawSourceVisual"/> (or a plain mesh draw) just drew with the world program, at
    /// the current model matrix. Averaged normals follow its current pose: GPU-skinned parts skin averaged rest normals
    /// (<see cref="ComputeSkinning.DispatchOutlineNormals"/>), CPU-posed parts average <paramref name="posed"/>, unposed
    /// meshes use their static averaged normals; <paramref name="ownNormals"/> forces the mesh's own (pose caches).
    /// </summary>
    internal void DrawOutlineHull(SceneMeshBuffer mesh, GameMaterial material, GameModel.SkinPart? skin = null,
        ComputeSkinning.StorageBuffers? skinBuffers = null, ReadOnlySpan<SceneVertex> posed = default, bool ownNormals = false)
    {
        if (outlineScope is not { } outline || material.Transparent || material.AlphaCutoff >= 0 || outlineProgram.Id == 0)
            return;
        // Inside-out meshes (normals pointing inwards) are outlined with their normals reversed.
        if (skin != null && !ownNormals)
            mesh.SetOutlineShell(OutlineShell(skin));
        var flip = !ownNormals && mesh.IsOutlineShell(skin == null && mesh.PosedInInputOrder ? posed : default);
        var smooth = false;
        if (outline.SmoothNormals && !ownNormals)
        {
            if (skin != null && skinBuffers != null && skinningKernel != null)
            {
                mesh.UseOutlineNormals(skinningKernel.DispatchOutlineNormals(skin, skinBuffers), ComputeSkinning.OutputStride, 12);
                smooth = true;
            }
            else
                smooth = mesh.PosedInInputOrder ? mesh.UploadOutlineNormals(posed) : mesh.BindOutlineNormals();
        }
        var cull = IsEnabled(Capability.CullFace);
        outlineProgram.Use();
        outlineProgram.Uniform(OutlineUniform("uModel"), currentModel);
        outlineProgram.Uniform(OutlineUniform("uOutlineBounds"), OutlineBounds(mesh, currentModel));
        outlineProgram.Uniform(OutlineUniform("uVertexResolution"), RetroEffects ? material.VertexResolution : 0f);
        outlineProgram.Uniform(OutlineUniform("uSmoothNormals"), smooth ? 1 : 0);
        outlineProgram.Uniform(OutlineUniform("uFlipNormals"), flip ? 1 : 0);
        BeginOutlineState(outline);
        mesh.Draw();
        EndOutlineState();
        if (cull)
            Enable(Capability.CullFace);
        worldProgram.Use();
    }

    /// <summary>
    /// World centre and bounding radius of <paramref name="mesh"/> at <paramref name="pose"/>, for outline.glsl to thin the
    /// hull of an object that covers only a few pixels; zero (full width) when the mesh has no bounds.
    /// </summary>
    private static float4 OutlineBounds(SceneMeshBuffer mesh, float4x4 pose)
    {
        float3 min, max;
        if (mesh.Chunked is { } chunked)
            (min, max) = (chunked.Min, chunked.Max);
        else if (mesh is GpuMesh gpu && gpu.boundsMin.X <= gpu.boundsMax.X)
            (min, max) = (gpu.boundsMin, gpu.boundsMax);
        else
            return float4.Zero;
        var scale = MathF.Sqrt(MathF.Max(new float3(pose.M11, pose.M12, pose.M13).LengthSquared(),
            MathF.Max(new float3(pose.M21, pose.M22, pose.M23).LengthSquared(), new float3(pose.M31, pose.M32, pose.M33).LengthSquared())));
        var radius = (max - min).Length() * .5f * scale;
        return float.IsFinite(radius) && radius > 0 ? new(float3.Transform((min + max) * .5f, pose), radius) : float4.Zero;
    }

    private readonly ConditionalWeakTable<GameModel.SkinPart, StrongBox<bool>> skinShells = new();
    /// <summary><see cref="SceneMeshBuffer.IsShell(ReadOnlySpan{float3}, ReadOnlySpan{float3})"/> of a skinned part's rest vertices, once per part.</summary>
    private bool OutlineShell(GameModel.SkinPart skin) => skinShells.GetValue(skin, static part =>
    {
        var positions = new float3[part.Vertices.Length];
        var normals = new float3[part.Vertices.Length];
        for (var i = 0; i < positions.Length; i++)
        {
            var vertex = part.Vertices[i];
            positions[i] = new(vertex.Position.X, vertex.Position.Y, vertex.Position.Z);
            normals[i] = new(vertex.Normal.X, vertex.Normal.Y, vertex.Normal.Z);
        }
        return new(SceneMeshBuffer.IsShell(positions, normals, null));
    }).Value;

    private void DrawMeshOutline(GpuMesh mesh, IRenderWorld world, float alpha, ViewFrustum frustum, bool smooth)
    {
        if (mesh.Unbatched != null || !BatchUnchanged(mesh, world))
        {
            if (world.Scene is { } map)
            foreach (var child in Unbatch(mesh, map))
                DrawMeshOutline(child, world, alpha, frustum, smooth);
            return;
        }
        if (mesh.Billboard != null || mesh.MorphDeltas != null || mesh.Entity is { } sprite && sceneSpriteControllers.ContainsKey(sprite))
            return;
        if (mesh.Entity is { } entity && (world.Scene?.RuntimeState?.Visible(entity) == false || world.Scene?.HiddenEntities.Contains(entity) == true))
            return;
        var material = gameMaterials.GetValueOrDefault(mesh.Material, defaultMaterial);
        // Cut-out and see-through surfaces would outline their whole quads; special surfaces (e.g. another view) too. Foliage
        // (grass blades) would bury itself in outline and its hull would not sway with it.
        if (material.Transparent || material.AlphaCutoff >= 0 || material.Shader == "Native/Foliage" || MaterialShaderNames.Find(material.Shader)?.Outlined == false)
            return;
        float4x4 pose = MeshTransform(mesh, world, alpha);
        if (FrustumCulling && !mesh.InView(frustum, pose))
            return;
        mesh.SelectChunks(chunkLodView, FrustumCulling ? frustum : null, pose);
        if (mesh.PendingDraws == 0)
            return;
        outlineProgram.Uniform(OutlineUniform("uModel"), pose);
        outlineProgram.Uniform(OutlineUniform("uOutlineBounds"), OutlineBounds(mesh, pose));
        outlineProgram.Uniform(OutlineUniform("uVertexResolution"), RetroEffects ? material.VertexResolution : 0f);
        outlineProgram.Uniform(OutlineUniform("uSmoothNormals"), smooth && mesh.BindOutlineNormals() ? 1 : 0);
        // Inside-out meshes (normals pointing inwards: imports with mirrored winding, rooms) are outlined with their normals
        // reversed; otherwise their near side would count as facing away and its hull would cover the whole object.
        outlineProgram.Uniform(OutlineUniform("uFlipNormals"), mesh.BatchEntities is not { Length: > 1 } && mesh.IsOutlineShell() ? 1 : 0);
        mesh.Draw();
    }
}
