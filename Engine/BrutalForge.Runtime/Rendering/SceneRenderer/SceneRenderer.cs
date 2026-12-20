using BrutalForge.Runtime.Text;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Brutal.GlfwApi;
using Brutal.Numerics;
using BrutalForge.Graphics;
using Brutal.TextureApi;
using BrutalForge.Runtime.Assets;
using BrutalForge.Runtime.Diagnostics;
using BrutalForge.Runtime.Documents;
using BrutalForge.Runtime.Logging;
using BrutalForge.Runtime.Physics;
using BrutalForge.Runtime.Scenes;
using static BrutalForge.Graphics.Gpu;
namespace BrutalForge.Runtime.Rendering;

/// <summary>
/// The engine's scene renderer: the shared pipeline (uniform caching, meshes, lighting, shadows, particles, post-processing). A
/// game adds the drawing of its own objects as <see cref="SceneRenderFeature"/>s; it does not derive from the renderer.
/// </summary>
public sealed partial class SceneRenderer
{
    internal GpuProgram worldProgram, hudProgram;
    internal readonly record struct ScenePass(float4x4 View, float4x4 CullViewProjection, float4x4 SkyProjection, GameMaterial? Sky);
    /// <summary>
    /// The project's render pipeline asset id from Player Settings, set by the host (game session, scene-only player, editor
    /// Scene view) before maps load. Empty: <see cref="BuiltinPipeline"/>.
    /// </summary>
    public static string ProjectRenderPipeline { get; set; } = "";
    /// <summary>Projects without a pipeline: forward shading, built-in Lambert, default light limit.</summary>
    public static RenderPipelineAsset BuiltinPipeline { get; } = new();
    /// <summary>Replaces the scene's pipeline (checks and tools); null uses the scene's.</summary>
    public RenderPipelineAsset? PipelineOverride { get; set; }
    internal RenderPipelineAsset? scenePipeline;
    /// <summary>The pipeline in use (the project's, unless overridden).</summary>
    public RenderPipelineAsset Pipeline => PipelineOverride ?? scenePipeline ?? BuiltinPipeline;
    internal int drawCalls;
    public int DrawCalls => drawCalls;
    internal void DrawArrays(Topology topology, int count)
    {
        drawCalls++;
        BeforeWorldDraw();
        Gpu.Draw(topology, count, 1, 0, 0);
    }
    internal void Matrix(string name, float4x4 value)
    {
        if (name == "uModel")
        {
            mirroredModel = value.GetDeterminant() < 0;
            currentModel = value;
        }
        var converted = (value);
        WorldUniform(Uniform(name), converted);
    }
    internal bool mirroredModel;
    internal float4x4 currentModel = float4x4.Identity;
    /// <summary>
    /// Whether a cached component node is no longer part of the loaded scene: the editor's Scene view applies edits by
    /// replacing an object's nodes with fresh copies, so a cache must be rebuilt when its nodes are detached.
    /// </summary>
    internal static bool Detached(AssetNode node, AssetNode? root) => node.Parent == null || node.Root != root;
    public bool RetroEffects = true;
    internal readonly SceneVisualFrame sceneVisualFrame = new();
    public float Ambient = 0.45f, Exposure = 1.25f;
    /// <summary>
    /// The file a renderer shader comes from: the game's shader folder (<see cref="ShaderDirectory"/>) when it has one of
    /// that name, otherwise the engine's.
    /// </summary>
    internal static string ShaderFile(string name)
    {
        var game = Path.Combine(ShaderDirectory(), name);
        return File.Exists(game) ? game : Path.Combine(EnginePaths.Shaders, name);
    }
    /// <summary>
    /// Includes the game's shader folder overrides by name (e.g. <c>surface-effects.glsl</c>, the engine world shader's
    /// hooks for a game's own surface modes), on top of <paramref name="includes"/>, which win.
    /// </summary>
    internal static IReadOnlyDictionary<string, string>? GameShaderIncludes(IReadOnlyDictionary<string, string>? includes)
    {
        var folder = ShaderDirectory();
        if (!Directory.Exists(folder) || string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder)), Path.TrimEndingDirectorySeparator(Path.GetFullPath(EnginePaths.Shaders)), StringComparison.OrdinalIgnoreCase))
            return includes;
        var merged = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in Directory.EnumerateFiles(folder, "*.glsl"))
            merged[Path.GetFileName(file)] = file;
        if (includes != null)
            foreach (var (name, path) in includes)
                merged[name] = path;
        return merged;
    }
    internal static GpuProgram Compile(string stem, IReadOnlyDictionary<string, string>? includes = null)
    {
        using var vertex = CreateShader(ShaderType.Vertex);
        var source = ShaderFile(stem + ".glsl");
        includes = GameShaderIncludes(includes);
        ShaderSourceLoader.Compile(vertex, source, ShaderStage.Vertex, includes);
        using var fragment = CreateShader(ShaderType.Fragment);
        ShaderSourceLoader.Compile(fragment, source, ShaderStage.Fragment, includes);
        var program = CreateProgram();
        try
        {
            return program.Attach(vertex).Attach(fragment).Link();
        }
        catch { program.Dispose(); throw; }
    }
    /// <summary>
    /// The game's shader folder: files there replace the engine's renderer shaders and includes of the same name (see
    /// <see cref="ShaderFile"/>); the engine's are used for the rest.
    /// </summary>
    /// <summary>The game folder whose .cache holds baked data (ambient occlusion); null skips caching.</summary>
    public static Func<string?> ProjectRoot { get; set; } = () => null;
    public static Func<string> ShaderDirectory { get; set; } = () => EnginePaths.Shaders;
    internal readonly Stopwatch visualClock = Stopwatch.StartNew();
    [StructLayout(LayoutKind.Sequential)] internal readonly record struct HudVertex(float4 Position, float3 Color, float Alpha = 1);
    internal sealed class GpuMesh : SceneMeshBuffer, IDisposable
    {
        public string Material
        {
            get;
        }
        public bool BakedLighting
        {
            get; init;
        }
        public string? Entity
        {
            get; init;
        }
        public string[]? BatchEntities
        {
            get; init;
        }
        public GpuMesh[]? Unbatched;
        /// <summary><see cref="BatchUnchanged"/>'s answer for <see cref="changedEntitiesVersion"/> <see cref="UnchangedVersion"/>.</summary>
        internal bool Unchanged;
        internal int UnchangedVersion = -1;
        /// <summary>The billboard LOD cell this billboard is merged into while the cell is far (<see cref="BillboardLodCell"/>).</summary>
        internal BillboardLodCell? LodCell;
        /// <summary>The merged mesh that casts this billboard's shadow while active (<see cref="billboardShadowGroups"/>).</summary>
        internal BillboardLodCell? ShadowGroup;
        /// <summary>Drawn instead of this mesh's own buffer: a GPU-driven group's indirect draw (<see cref="StaticGeometryPool"/>).</summary>
        internal Action? DrawOverride;
        /// <summary>Part of the GPU-driven static pool, which draws it while its batch is unchanged.</summary>
        internal int PoolBatch = -1;
        public SourceBillboard? Billboard
        {
            get; init;
        }
        /// <summary>Its renderer's Cast Shadows (see <see cref="MapSurface.CastShadows"/>).</summary>
        public RendererShadowCasting CastShadows
        {
            get; init;
        } = RendererShadowCasting.On;
        /// <summary>Ignore the material's cull mode (see <see cref="MapSurface.DoubleSided"/>).</summary>
        public bool DoubleSided
        {
            get; init;
        }
        /// <summary>Blended over the opaque pass with per-vertex opacity (see <see cref="MapSurface.VertexOpacity"/>).</summary>
        public bool VertexOpacity
        {
            get; init;
        }
        /// <summary>Rest vertices of a morphing surface (see <see cref="MapSurface.Morph"/>).</summary>
        public SceneVertex[]? MorphRest
        {
            get; init;
        }
        /// <summary>Per-vertex morph offsets at full weight.</summary>
        public float3[]? MorphDeltas
        {
            get; init;
        }
        /// <summary>The morph weight the uploaded vertices show; -1 before the first pose.</summary>
        public float MorphWeight = -1;
        internal SceneVertex[]? MorphPose;
        internal float3 boundsMin, boundsMax;
        internal readonly SceneRenderer renderer;
        public GpuMesh(SceneRenderer renderer, SceneVertex[] vertices, string material) : this(renderer, vertices, material, true) { }
        /// <summary>A chunked surface, drawn chunk by chunk with per-view culling and level of detail.</summary>
        public GpuMesh(SceneRenderer renderer, MapSurface surface) : base(surface.Vertices, surface.Indices, surface.Chunks!)
        {
            this.renderer = renderer;
            Material = surface.Material.ToLowerInvariant();
            Source = surface;
        }
        /// <summary>The chunked surface this mesh draws; editor previews overwrite its vertices in place.</summary>
        public MapSurface? Source
        {
            get;
        }
        public GpuMesh(SceneRenderer renderer, SceneVertex[] vertices, string material, bool reorderTriangles) : base(vertices, reorderTriangles)
        {
            this.renderer = renderer;
            Material = material;
            Bounds(vertices);
        }
        /// <summary>Already posed in input order (see <see cref="SceneMeshBuffer(SceneVertex[], InputOrder)"/>); counts as a pose upload.</summary>
        internal GpuMesh(SceneRenderer renderer, SceneVertex[] vertices, string material, InputOrder layout) : base(vertices, layout)
        {
            this.renderer = renderer;
            Material = material;
            renderer.PoseUploads++;
            Bounds(vertices);
        }
        private void Bounds(SceneVertex[] vertices)
        {
            boundsMin = new(float.PositiveInfinity);
            boundsMax = new(float.NegativeInfinity);
            foreach (var vertex in vertices)
            {
                boundsMin = float3.Min(boundsMin, vertex.Position);
                boundsMax = float3.Max(boundsMax, vertex.Position);
            }
        }
        internal float3 Center => Chunked is { } chunked ? (chunked.Min + chunked.Max) * .5f : (boundsMin + boundsMax) * .5f;
        internal bool DynamicSkin;
        public bool InView(ViewFrustum frustum, float4x4 pose) => DynamicSkin || MorphDeltas != null
            || (Chunked is { } chunked ? frustum.Intersects(chunked.Min, chunked.Max, pose) : frustum.Intersects(boundsMin, boundsMax, pose));
        public new void UpdatePose(SceneVertex[] vertices)
        {
            renderer.PoseUploads++;
            base.UpdatePose(vertices);
            // Editor previews move geometry (e.g. CSG edits); stale bounds would cull it wrongly.
            if (MorphDeltas == null)
            {
                boundsMin = new(float.PositiveInfinity);
                boundsMax = new(float.NegativeInfinity);
                foreach (var vertex in vertices)
                {
                    boundsMin = float3.Min(boundsMin, vertex.Position);
                    boundsMax = float3.Max(boundsMax, vertex.Position);
                }
            }
        }
        public new void UpdatePoseRange(ReadOnlySpan<SceneVertex> vertices, int offset)
        {
            base.UpdatePoseRange(vertices, offset);
            foreach (var vertex in vertices)
            {
                boundsMin = float3.Min(boundsMin, vertex.Position);
                boundsMax = float3.Max(boundsMax, vertex.Position);
            }
        }
        public new void UpdateChunkVertices(SceneVertex[] vertices, int first, int length)
        {
            renderer.PoseUploads++;
            base.UpdateChunkVertices(vertices, first, length);
        }

        public override void Draw()
        {
            renderer.drawCalls += PendingDraws;
            if (DrawOverride != null)
            {
                DrawOverride();
                return;
            }
            base.Draw();
        }
        public new void Dispose()
        {
            if (Unbatched != null)
            foreach (var mesh in Unbatched)
                mesh.Dispose();
            base.Dispose();
        }
    }
    internal int PoseUploads
    {
        get; set;
    }
    internal bool FrustumCulling = true;
    private static readonly bool NoCulling = Environment.GetEnvironmentVariable("BRUTALFORGE_NO_CULLING") == "1";
    internal ChunkLodView chunkLodView;
    internal readonly List<GpuMesh> mapMeshes = [];
    internal readonly Dictionary<string, uint> textures = new(StringComparer.OrdinalIgnoreCase);
    internal readonly Dictionary<string, MaterialBlend> materialBlends = new(StringComparer.OrdinalIgnoreCase);
    internal readonly Dictionary<string, GameMaterial> gameMaterials = new(StringComparer.OrdinalIgnoreCase);
    internal static readonly GameMaterial defaultMaterial = new();
    internal readonly Dictionary<string, SpriteController> sceneSpriteControllers = [];
    internal void DrawSceneMesh(GpuMesh mesh, uint texture)
    {
        if (mesh.Entity is { } entity && sceneSpriteControllers.TryGetValue(entity, out var sprite))
        {
            var color = gameMaterials.GetValueOrDefault(mesh.Material, defaultMaterial).Color;
            color.W *= sprite.AlphaMultiplier;
            DrawMesh(mesh, texture, color);
        }
        else
            DrawMesh(mesh, texture);
    }
    internal float4x4 CameraFacingMeshTransform(GpuMesh mesh, IRenderWorld world, float alpha, float3 eye, float3 forward)
    {
        var pose = MeshTransform(mesh, world, alpha);
        return pose * (mesh.Billboard?.Transform(eye, forward, pose) ?? float4x4.Identity);
    }
    internal float4x4 MeshTransform(GpuMesh mesh, IRenderWorld world, float alpha) => SpriteTransform(mesh)
        * (mesh.Entity is { } entity ? world.Scene?.RuntimeState?.RenderTransform(entity) ?? float4x4.Identity : float4x4.Identity);
    internal void DrawMesh(GpuMesh mesh, uint texture)
        => DrawMesh(mesh, texture, null);
    internal void DrawMesh(GpuMesh mesh, uint texture, float4? colorOverride)
    {
        var material = gameMaterials.GetValueOrDefault(mesh.Material, defaultMaterial);
        if (mesh.Entity is { } entity && selectionMap?.RuntimeState?.MaterialOverrides.TryGetValue(entity, out var replacement) == true)
        {
            material = RuntimeMaterial(replacement);
            texture = MaterialTexture(material);
        }
        // Surfaces with a game's or plugin's shader: render features may hide them (e.g. a closed doorway's opening).
        var custom = mesh.Entity != null ? CustomShader(material) : null;
        if (custom != null)
            foreach (var feature in features)
                if (!feature.DrawsSurface(mesh, material))
                    return;
        var entityAlpha = mesh.Entity is { } opacityId
            ? selectionMap?.RuntimeState?.EntityOpacity.GetValueOrDefault(opacityId, 1) ?? 1 : 1;
        var desaturation = mesh.Entity is { } greyId
            ? selectionMap?.RuntimeState?.EntityDesaturation.GetValueOrDefault(greyId, 0) ?? 0 : 0;
        var tint = colorOverride ?? material.Color;
        tint.W *= entityAlpha;
        ApplyGameMaterial(material, tint);
        if (mesh.DoubleSided)
            Disable(Capability.CullFace);
        if (entityAlpha < 1 && !material.Transparent)
        {
            Enable(Capability.Blend);
            BlendFunc(BlendFactor.SrcAlpha, BlendFactor.OneMinusSrcAlpha);
            DepthMask(false);
        }
        ApplySourceSurface(mesh, material, custom);
        WorldUniform(Uniform("uBakedLighting"), mesh.BakedLighting ? 1 : 0);
        if (overrideTexture != 0)
            texture = overrideTexture;
        WorldUniform(Uniform("uAlphaCutoff"), entityAlpha < 1 ? -1 : material.AlphaCutoff);
        WorldUniform(Uniform("uDesaturate"), desaturation);
        WorldUniform(Uniform("uHasTexture"), SampleTextures && texture != 0 ? 1 : 0);
        BindTexture(TextureTarget.Texture2D, texture);
        mesh.Draw();
        if (custom != null)
            foreach (var feature in features)
                feature.SurfaceDrawn(mesh, material);
        if (entityAlpha < 1 && !material.Transparent) { DepthMask(true); Disable(Capability.Blend); }
        // Other world draws never set it, so a greyed surface puts it back.
        if (desaturation > 0)
            WorldUniform(Uniform("uDesaturate"), 0f);
    }
    internal SceneGeometry? selectionMap;
    /// <summary>
    /// The scene the last <see cref="SetMap"/> prepared. A loading player that has loaded a world's scene before preparing the
    /// renderer for it (a load spread over frames) draws the loading frame until they match.
    /// </summary>
    public SceneGeometry? PreparedScene => selectionMap;
    internal uint overrideTexture;
    public bool UseTextures = true, Lighting = true, Headlamp = false;
    internal float4x4 SpriteTransform(GpuMesh mesh)
    {
        if (mesh.Entity is not { } entity || !sceneSpriteControllers.TryGetValue(entity, out var sprite))
            return float4x4.Identity;
        float4x4 frame = SceneRuntimeState.NativeWorld(sprite.Entity);
        return float4x4.Invert(frame, out float4x4 inverse) ? inverse * sprite.LocalEffect * frame : float4x4.Identity;
    }
    internal GameMaterial RuntimeMaterial(string reference)
    {
        if (gameMaterials.TryGetValue(reference, out var material))
            return material;
        return gameMaterials[reference] = gameAssets == null || string.IsNullOrEmpty(reference) ? defaultMaterial : GameMaterial.Load(gameAssets, reference);
    }
    internal uint MaterialTexture(GameMaterial material)
        => MaterialTexturePath(material.Diffuse);
    internal void ApplyGameMaterial(GameMaterial material) => ApplyGameMaterial(material, material.Color);
    internal void ApplyGameMaterial(GameMaterial material, float4 color)
    {
        WorldUniform(Uniform("uSmoothness"), material.Smoothness);
        ApplyMaterialOcclusion(material);
        WorldUniform(Uniform("uTrail"), 0);
        WorldUniform(Uniform("uRandomTrailColor"), 0);
        // A wireframe view shows hidden edges too, so back faces are drawn.
        if (material.CullMode == 0 || renderingShadowMap || WireframeView || DiagnosticNoCull)
            Disable(Capability.CullFace);
        else
        {
            Enable(Capability.CullFace);
            // Mirror views flip screen winding, so the culled side flips with them.
            CullFace(material.CullMode == 1 ^ mirroredView ? PolygonFace.Front : PolygonFace.Back);
        }
        WorldUniform(Uniform("uSurfaceMode"), material.ObjectCubemap ? 4 : material.Shader.Contains("Parallax", StringComparison.Ordinal) ? 1 : CustomShader(material)?.SurfaceMode ?? 0);
        // Render features set the uniforms of games' and plugins' material inputs (MaterialShaderNames.RegisterReader).
        var custom = CustomShader(material);
        foreach (var feature in features)
            feature.ApplyMaterial(material, custom);
        WorldUniform(Uniform("uUnlit"), material.Unlit ? 1 : 0);
        ActiveTexture(2);
        BindTexture(TextureTarget.CubeMap, CubeTexture(material.Cube));
        ActiveTexture(0);
        WorldUniform(Uniform("uRoomTiling"), new float2(material.RoomTiling.X, material.RoomTiling.Y));
        WorldUniform(Uniform("uRetroLighting"), RetroEffects && material.Retro ? 1 : 0);
        WorldUniform(Uniform("uVertexResolution"), RetroEffects ? material.VertexResolution : 0);
        WorldUniform(Uniform("uAffineSharpness"), RetroEffects ? material.AffineSharpness : -1);
        WorldUniform(Uniform("uTextureResolution"), RetroEffects ? material.TextureResolution : 0);
        WorldUniform(Uniform("uLightingSteps"), Math.Max(1, material.LightingSteps));
        WorldUniform(Uniform("uTriplanarTiling"), material.TriplanarTiling);
        WorldUniform(Uniform("uWindSway"), material.WindSway);
        if (WireframeView)
            color = WireframeColor;
        WorldUniform(Uniform("uMaterialColor"), new float4(color.X, color.Y, color.Z, color.W));
        WorldUniform(Uniform("uEmission"), WireframeView ? float3.Zero : material.Emission);
        var emissionTexture = MaterialTexturePath(material.EmissionMap);
        WorldUniform(Uniform("uHasEmissionMap"), SampleTextures && emissionTexture != 0 ? 1 : 0);
        WorldUniform(Uniform("uEmissionMap"), 5);
        WorldUniform(Uniform("uEmissionTextureST"), new float4(material.EmissionTextureST.X, material.EmissionTextureST.Y, material.EmissionTextureST.Z, material.EmissionTextureST.W));
        ActiveTexture(5);
        BindTexture(TextureTarget.Texture2D, emissionTexture);
        ActiveTexture(0);
        WorldUniform(Uniform("uTextureST"), new float4(material.TextureST.X, material.TextureST.Y, material.TextureST.Z, material.TextureST.W));
    }
    /// <summary>The material's AO shading for the world shader; off for non-Retro materials and Off style.</summary>
    internal void ApplyMaterialOcclusion(GameMaterial material)
    {
        var settings = material.Occlusion;
        var enabled = OcclusionEnabled(material);
        WorldUniform(Uniform("uOcclusion"), enabled
            ? new float3(settings.Strength, settings.Contrast, settings.Style == VertexOcclusionStyle.Blocky ? settings.Levels : 0)
            : float3.Zero);
        WorldUniform(Uniform("uOcclusionTint"), settings.Tint);
    }
    /// <summary>True while drawing shadow casters: materials draw both faces (single-sided level planes still cast).</summary>
    internal bool renderingShadowMap;
    internal GameAssetCatalog? gameAssets;
    internal uint MaterialTexturePath(string? diffuse)
    {
        if (diffuse == null || gameAssets == null)
            return 0;
        if (!textures.TryGetValue(diffuse, out var texture))
            textures[diffuse] = texture = Upload(TextureImage.Decode(File.ReadAllBytes(gameAssets.ResolveExisting(diffuse))));
        return texture;
    }
    internal static bool OcclusionEnabled(GameMaterial material)
        => material.Shader == "Native/Retro" && material.Occlusion.Style != VertexOcclusionStyle.Off && material.Occlusion.Strength > 0;
    // Albedo textures get a full mip chain: cooked DDS files carry their own levels, plain images
    // are mipped by the driver. Nearest-mip-nearest keeps the point-sampled look. Retro materials
    // texelFetch level 0 and are unaffected. Lightmaps opt out because mips bleed across charts.
    internal static unsafe uint Upload(TextureImage image, bool mipmaps = true)
    {
        Span<GpuTexture> ids = stackalloc GpuTexture[1];
        GenTextures(ids);
        var id = ids[0].Id;
        try
        {
            ActiveTexture(0);
            BindTexture(TextureTarget.Texture2D, id);
            var maxLevel = 0;
            if (image.IsCompressed)
            {
                var format = (GpuFormat)(image.Format switch
                {
                    TextureFormat.BC1Rgb_UNorm_Block => 0x83F0u,
                    TextureFormat.BC1Rgba_UNorm_Block => 0x83F1u,
                    TextureFormat.BC2_UNorm_Block => 0x83F2u,
                    TextureFormat.BC3_UNorm_Block => 0x83F3u,
                    _ => throw new NotSupportedException($"Unsupported compressed format: {image.Format}")
                });
                fixed (byte* pixels = image.Pixels)
                    CompressedTexImage2D(TextureTarget.Texture2D, 0, format, image.Width, image.Height, 0, image.Pixels.Length, pixels);
                // Compressed images are only mipmapped when the file stored levels; the driver cannot regenerate BC data.
                if (mipmaps)
                    for (var level = 1; level <= image.MipLevels.Count; level++)
                    {
                        var data = image.MipLevels[level - 1];
                        fixed (byte* pixels = data)
                            CompressedTexImage2D(TextureTarget.Texture2D, level, format, Math.Max(1, image.Width >> level), Math.Max(1, image.Height >> level), 0, data.Length, pixels);
                        maxLevel = level;
                    }
            }
            else
            {
                fixed (byte* pixels = image.Pixels)
                    TexImage2D(TextureTarget.Texture2D, 0, GpuFormat.Rgba8, image.Width, image.Height, 0, PixelLayout.Rgba, PixelType.UnsignedByte, pixels);
                if (mipmaps)
                {
                    GenerateMipmap(TextureTarget.Texture2D);
                    maxLevel = 1000;
                }
            }
            // A stored chain may stop before 1x1; clamp so the texture stays mip-complete.
            TexParameter(TextureTarget.Texture2D, TextureParameter.MaxLevel, maxLevel);
            TexParameter(TextureTarget.Texture2D, TextureParameter.MinFilter, maxLevel > 0 ? TextureFilterMode.NearestMipmapNearest : TextureFilterMode.Nearest);
            TexParameter(TextureTarget.Texture2D, TextureParameter.MagFilter, TextureFilterMode.Nearest);
            TexParameter(TextureTarget.Texture2D, TextureParameter.WrapS, TextureWrap.Repeat);
            TexParameter(TextureTarget.Texture2D, TextureParameter.WrapT, TextureWrap.Repeat);
            return id;
        }
        catch { DeleteTextures([new GpuTexture(id)]); throw; }
    }
    internal const int GlNearestMipmapNearest = 0x2700;
    internal const uint GlTextureMaxLevel = 0x813D;
    internal uint CubeTexture(string? path)
    {
        if (path == null || gameAssets == null || !UseTextures)
            return 0;
        if (cubeTextures.TryGetValue(path, out var texture))
            return texture;
        return cubeTextures[path] = UploadCube(TextureImage.Decode(File.ReadAllBytes(gameAssets.ResolveExisting(path))));
    }
    internal void ApplySourceSurface(GpuMesh mesh, GameMaterial material, MaterialShader? custom)
    {
        if (material.ObjectCubemap)
        {
            // Imported vertices are baked in world space. Undo the current object
            // transform so one continuous cubemap covers all six interior faces.
            var entity = mesh.Entity == null ? null : sourceState?.Resolve(mesh.Entity);
            float4x4 inverse = float4x4.Identity;
            if (entity != null)
                float4x4.Invert(SceneRuntimeState.NativeWorld(entity), out inverse);
            Matrix("uCubeWorldToLocal", inverse);
        }
        if (mesh.Entity is not { } id)
            return;
        // Morphing surfaces follow the weight the scene's state gives them, re-uploaded only when it changes.
        if (mesh.MorphRest is { } rest && mesh.MorphDeltas is { } deltas && sourceState?.SurfaceMorph(id) is { } weight
            && Math.Abs(mesh.MorphWeight - weight) > .00001f)
        {
            var pose = mesh.MorphPose ??= new SceneVertex[rest.Length];
            for (var i = 0; i < pose.Length; i++)
                pose[i] = rest[i] with { Position = rest[i].Position + deltas[i] * weight };
            mesh.UpdatePose(pose);
            mesh.MorphWeight = weight;
        }
        if (custom != null)
            foreach (var feature in features)
                feature.BindSurface(mesh, material);
    }
    /// <summary>True while drawing the image of a mirror view: screen winding flips, so the culled side flips too.</summary>
    internal bool mirroredView;
    /// <summary>Screen pixel of the image's lower left corner while drawing a view into a texture (see
    /// <see cref="SceneRenderFeature.RenderViews"/>), else null.</summary>
    internal int2? offscreenOrigin;
    /// <summary>Counts world views drawn (<see cref="RenderWorldView"/>); per-view caches key on it.</summary>
    internal int viewFrame;
    internal readonly Dictionary<string, MaterialShader?> customShaders = new(StringComparer.Ordinal);
    /// <summary>The registered (game or plugin) shader a material uses, if any (<see cref="MaterialShaderNames.Find"/>).</summary>
    internal MaterialShader? CustomShader(GameMaterial material)
    {
        if (MaterialShaderNames.Registered.Count == 0)
            return null;
        if (!customShaders.TryGetValue(material.Shader, out var shader))
            customShaders[material.Shader] = shader = MaterialShaderNames.Find(material.Shader);
        return shader;
    }
    internal readonly Dictionary<string, uint> cubeTextures = [];
    internal SceneRuntimeState? sourceState;
    internal static unsafe uint UploadCube(TextureImage atlas)
    {
        var size = atlas.Height;
        if (atlas.Width != size * 6 || atlas.IsCompressed)
            throw new InvalidDataException("Expected six RGBA cubemap faces.");
        Span<GpuTexture> t = stackalloc GpuTexture[1];
        GenTextures(t);
        var id = t[0].Id;
        try
        {
            BindTexture(TextureTarget.CubeMap, id);
            var pixels = new byte[size * size * 4];
            for (var face = 0; face < 6; face++)
            {
                for (var y = 0; y < size; y++)
                    atlas.Pixels.AsSpan(((size - 1 - y) * atlas.Width + face * size) * 4, size * 4).CopyTo(pixels.AsSpan(y * size * 4));
                fixed (byte* p = pixels)
                    TexImage2D(TextureTarget.CubeMapPositiveX + (uint)face, 0, GpuFormat.Rgba8, size, size, 0, PixelLayout.Rgba, PixelType.UnsignedByte, p);
            }
            TexParameter(TextureTarget.CubeMap, TextureParameter.MinFilter, TextureFilterMode.Nearest);
            TexParameter(TextureTarget.CubeMap, TextureParameter.MagFilter, TextureFilterMode.Nearest);
            TexParameter(TextureTarget.CubeMap, TextureParameter.WrapS, TextureWrap.ClampToEdge);
            TexParameter(TextureTarget.CubeMap, TextureParameter.WrapT, TextureWrap.ClampToEdge);
            TexParameter(TextureTarget.CubeMap, TextureParameter.WrapR, TextureWrap.ClampToEdge);
            Enable((Capability)0x884F); // GL_TEXTURE_CUBE_MAP_SEAMLESS: filter across actual neighbouring faces.
            return id;
        }
        catch { DeleteTextures([new GpuTexture(id)]); throw; }
    }
    public int SourceVertexCount
    {
        get; set;
    }
    public int UploadedVertexCount
    {
        get; set;
    }
    /// <summary>GPU meshes for the map's surfaces (chunked surfaces, static batches and per-entity meshes), with the
    /// ambient occlusion baked so far.</summary>
    internal List<GpuMesh> BuildMapMeshes(SceneGeometry? scene, AssetMounts? assets)
    {
        var next = new List<GpuMesh>();
        try
        {
            if (scene != null)
            {
                var staticEntities = new Dictionary<string, bool>(StringComparer.Ordinal);
                var staticCells = new Dictionary<string, (int X, int Y, int Z)>(StringComparer.Ordinal);
                var surfaces = scene.Surfaces;
                foreach (var surface in surfaces.Where(s => s.Chunks != null))
                    next.Add(new(this, surface)
                    {
                        BakedLighting = scene.LightmapLit(surface),
                        Entity = surface.Entity,
                        Clockwise = surface.Clockwise,
                        DoubleSided = surface.DoubleSided,
                        VertexOpacity = surface.VertexOpacity,
                        CastShadows = surface.CastShadows
                    });
                foreach (var group in surfaces.Where(s => s.Chunks == null).GroupBy(s =>
                {
                    var batch = assets?.BlendFor(s.Material) is null or MaterialBlend.Opaque && BatchEligible(scene, s, staticEntities);
                    var cell = default((int X, int Y, int Z));
                    if (batch && !staticCells.TryGetValue(s.Entity!, out cell))
                        staticCells.Add(s.Entity!, cell = BatchCell(s));
                    return (Material: s.Material.ToLowerInvariant(), Entity: batch ? null : s.Entity, s.Clockwise, s.DoubleSided,
                        Cell: cell, Batched: batch, s.CastShadows, BakedLight: scene.LightmapLit(s));
                }))
                {
                    var vertices = Flatten(group.ToArray());
                    var morph = group.Any(s => s.Morph != null) ? group.SelectMany(s => s.Indices.Select(i =>
                        s.Morph is { } deltas && i < deltas.Length ? deltas[(int)i] : float3.Zero)).ToArray() : null;
                    next.Add(new(this, vertices, group.Key.Material, assets?.BlendFor(group.Key.Material) is null or MaterialBlend.Opaque)
                    {
                        BakedLighting = scene.BakedLighting && group.Key.BakedLight && group.First().Billboard == null,
                        Entity = group.Key.Entity,
                        Billboard = group.First().Billboard,
                        MorphRest = morph == null ? null : vertices,
                        MorphDeltas = morph,
                        Clockwise = group.Key.Clockwise,
                        DoubleSided = group.Key.DoubleSided,
                        CastShadows = group.Key.CastShadows,
                        BatchEntities = group.Key.Batched ? group.Select(s => s.Entity).OfType<string>().Distinct(StringComparer.Ordinal).ToArray() : null
                    });
                }
            }
        }
        catch { foreach (var mesh in next) mesh.Dispose(); throw; }
        return next;
    }
    /// <summary>Draws the scene from one eye. <paramref name="pass"/> overrides the camera for a view drawn into a texture
    /// (portal, mirror, reflection probe): its world-to-view matrix (may mirror), the narrowed culling view-projection,
    /// the projection the sky is unprojected with, and an optional sky material.</summary>
    internal void DrawScene(IRenderWorld world, float3 eye, float3 forward, float3 up, float4x4 projection, float alpha, int2 size, float4 clip, bool grid = false, ScenePass? pass = null)
    {
        UpdateMapDrawLists();
        batchStateStamp++;
        sceneSpriteControllers.Clear();
        if (!ReferenceEquals(spriteControllerWorld, world) || spriteControllerGeneration != world.ScriptGeneration)
        {
            cachedSpriteControllers = world.FindScripts<SpriteController>(includeInactive: true);
            spriteControllerGeneration = world.ScriptGeneration;
            spriteControllerWorld = world;
        }
        foreach (var sprite in cachedSpriteControllers)
        if (sprite.IsActiveAndEnabled)
            sceneSpriteControllers[sprite.Id] = sprite;
        float3 billboardEye = hasRuntimePreviewCamera ? runtimePreviewCameraEye : eye;
        float3 billboardForward = hasRuntimePreviewCamera ? runtimePreviewCameraForward : forward;
        UpdateBillboardLod(world, alpha, billboardEye, billboardForward, pass == null);
        EnsureShadingModel();
        float4x4 view = pass?.View ?? float4x4.CreateLookAt(eye, eye + forward, up);
        fog = Fog(world);
        // The main forward view draws its sky after the opaque level geometry, depth tested, so the pixels the level covers
        // are not shaded twice (the cloud roof is costly); other passes draw it first.
        var skyLast = pass == null && !WireframeView && !DeferredShading;
        if (!WireframeView && !skyLast)
            DrawSkybox(world, eye, view, pass?.SkyProjection ?? projection, pass?.Sky);
        worldProgram.Use();
        WorldUniform(Uniform("uClipPlane"), new float4(clip.X, clip.Y, clip.Z, clip.W));
        WorldUniform(Uniform("uViewport"), new float2(size.X, size.Y));
        var viewOrigin = offscreenOrigin ?? int2.Zero;
        WorldUniform(Uniform("uViewOrigin"), new float2(viewOrigin.X, viewOrigin.Y));
        WorldUniform(Uniform("uTime"), (float)visualClock.Elapsed.TotalSeconds);
        // Set before the shadow maps draw, so swaying foliage casts swaying shadows.
        wind = Wind(world);
        ApplyWind();
        WorldUniform(Uniform("uLodDistance"), Math.Max(0, Pipeline.LodDistance));
        WorldUniform(Uniform("uCube"), 2);
        WorldUniform(Uniform("uViewmodel"), 0);
        WorldUniform(Uniform("uPostProcessHdr"), renderingPostWorld ? 1 : 0);
        float4x4 viewProjection = view * projection;
        if (NoCulling)
        {
            // BRUTALFORGE_NO_CULLING=1: everything is drawn, to tell culling mistakes from missing geometry.
            (FrustumCulling, ConeCulling, ChunkLodPixelError) = (false, false, 0);
            Pipeline.OcclusionCulling = false;
        }
        var frustum = new ViewFrustum(pass?.CullViewProjection ?? viewProjection);
        chunkLodView = ChunkLodView.From(eye, projection, size.Y, ChunkLodPixelError);
        // The main view and each view into a texture (portal, mirror) render their own map; reflection probes reuse the last one.
        // Drawn before the rest of the view's uniforms are set, so casters' per-draw state cannot leak into the view.
        // Cascades fit the view's ordinary projection: an offscreen view's oblique one (near plane on the exit) can stretch a
        // cascade over the whole map, so it culls nothing.
        if (pass == null || offscreenOrigin != null && !bakingReflections)
            RenderSunShadows(world, alpha, eye, forward, view, pass?.SkyProjection ?? projection, clip, size);
        Matrix("uViewProjection", viewProjection);
        WorldUniform(Uniform("uEye"), (eye));
        WorldUniform(Uniform("uForward"), (forward));
        WorldUniform(Uniform("uOrthographic"), projection.M34 == 0 ? 1 : 0);
        WorldUniform(Uniform("uLighting"), Lighting ? 1 : 0);
        // Lightmaps hold full-strength sun shadows; the world shader lightens them to the pipeline's strength.
        WorldUniform(Uniform("uBakedShadowStrength"), float.IsFinite(Pipeline.ShadowStrength) ? Math.Clamp(Pipeline.ShadowStrength, 0, 1) : 1);
        WorldUniform(Uniform("uHeadlamp"), 0);
        WorldUniform(Uniform("uAmbient"), Ambient);
        WorldUniform(Uniform("uExposure"), Exposure);
        WorldUniform(Uniform("uAlbedo"), 0);
        ActiveTexture(0);
        WorldUniform(Uniform("uLightmap"), 1);
        WorldUniform(Uniform("uHasLightmap"), lightmapTexture != 0 ? 1 : 0);
        ActiveTexture(1);
        BindTexture(TextureTarget.Texture2D, lightmapTexture);
        ActiveTexture(0);
        Matrix("uModel", float4x4.Identity);
        WorldUniform(Uniform("uTint"), new float3(1));
        WorldUniform(Uniform("uBlendMode"), 0);
        WorldUniform(Uniform("uRevealProgress"), 1f);
        ApplyGameLighting(world);
        ApplySun(world);
        ApplyLights(world, eye);
        ApplyLightClusters(view, pass?.SkyProjection ?? projection, enabled: pass == null && !bakingReflections);
        ApplyFog();
        ApplyShadingModel();
        ApplyReflections();
        BeginGameSurfaces(world);
        // Deferred shading: opaque level geometry goes to the G-buffer and is lit in one pass; the rest stays forward.
        var deferred = BeginDeferredGeometry(pass);
        geometryFramebuffer = deferred != null ? gBuffer.Framebuffer.Id : sceneTarget.Framebuffer;
        // A wireframe view draws the world's geometry passes as triangle edges; full-screen passes stay filled.
        WireframeEdges(true);
        BeginGeometryDiagnostics(pass == null && !bakingReflections);
        DrawOpaqueMapMeshes(world, alpha, eye, billboardEye, billboardForward, frustum, viewProjection, size, cones: true,
            mainView: pass == null && !bakingReflections);
        EndGeometryDiagnostics(size, pass == null && !bakingReflections);
        WireframeEdges(false);
        if (skyLast)
        {
            DrawSkybox(world, eye, view, projection, null, depthTested: true);
            worldProgram.Use();
            // The sky bound its panorama on unit 1, where the world shader reads the lightmap.
            ActiveTexture(1);
            BindTexture(TextureTarget.Texture2D, lightmapTexture);
            ActiveTexture(0);
        }
        FinishGeometryDiagnostics(size);
        if (deferred is { } geometry)
            ResolveDeferred(geometry);
        // Pixel outlines (a PixelOutline component in the level): hulls behind the finished opaque geometry.
        if (!bakingReflections && !WireframeView)
            DrawPixelOutlines(world, alpha, eye, forward, pass?.SkyProjection ?? projection, viewProjection, clip, size, frustum);
        WireframeEdges(true);
        DrawVertexOpacityMeshes(world, alpha, billboardEye, billboardForward, frustum);
        WireframeEdges(false);
        EndGameSurfaces(world);
        // Reflection probes capture static level geometry and sky only.
        if (bakingReflections)
            return;
        // Draw the editor grid before transparent materials so it remains
        // behind translucent billboards instead of appearing through them.
        if (grid)
            DrawSceneGrid(new(eye, forward, up, 80), projection);
        WireframeEdges(true);
        DrawGameOpaque(world, eye, forward, up, alpha, clip, viewProjection, billboardEye, billboardForward, size);
        if (AuthoringCamera != null && prefabPlacementPreview is { } placement) DrawPrefabPlacementPreview(placement.PrefabId, placement.Position);
        particleEye = eye;
        particleForward = forward;
        DrawGameTransparent(world, eye, forward, alpha, clip, viewProjection, billboardEye, billboardForward, frustum);
        WireframeEdges(false);
        foreach (var feature in features)
            feature.SceneDrawn(viewProjection);
        DrawDebugGizmos(viewProjection);
    }
    internal float3 particleEye, particleForward;
    internal void DrawDebugGizmos(float4x4 viewProjection)
    {
        if (!DebugGizmos.Enabled)
            return;
        var lines = DebugGizmos.Snapshot();
        if (lines.Length == 0)
            return;
        var vertices = debugGizmoVertices;
        vertices.Clear();
        foreach (var line in lines)
        {
            var color = line.Color;
            vertices.Add(new(float4.Transform(new float4(line.Start, 1), viewProjection), new(color.X, color.Y, color.Z), color.W));
            vertices.Add(new(float4.Transform(new float4(line.End, 1), viewProjection), new(color.X, color.Y, color.Z), color.W));
        }
        Enable(Capability.Blend);
        BlendFunc(BlendFactor.SrcAlpha, BlendFactor.OneMinusSrcAlpha);
        if (AuthoringCamera != null) Disable(Capability.DepthTest);
        else Enable(Capability.DepthTest);
        DepthMask(false);
        hudProgram.Use();
        hudVao.Bind();
        hudBuffer.Bind(BufferTarget.Vertex);
        BufferData<HudVertex>(BufferTarget.Vertex, CollectionsMarshal.AsSpan(vertices), BufferUsageHint.StreamDraw);
        DrawArrays(Topology.Lines, vertices.Count);
        DepthMask(true);
        Enable(Capability.DepthTest);
        Disable(Capability.Blend);
        worldProgram.Use();
    }
    /// <summary>Rebuilds the world shader when the pipeline's shading model changed; a model that fails to compile falls back to Lambert.</summary>
    internal void EnsureShadingModel()
    {
        RefreshPipelineFromDisk();
        var path = ShadingModelPath();
        if (path == compiledShadingModel && worldProgram.Id != 0)
            return;
        compiledShadingModel = path;
        if (ReloadShaders() || path.Length == 0)
            return;
        DebugConsole.Renderer.Warning($"Shading model '{Path.GetFileName(path)}' failed to compile; using the built-in Lambert model. {ShaderStatus}");
        compiledShadingModel = "";
        ReloadShaders();
    }
    internal void ApplyShadingModel()
    {
        var model = Pipeline.ShadingModel;
        WorldUniform(Uniform("uShininess"), Math.Max(1, model?.Shininess ?? 32));
        WorldUniform(Uniform("uSpecularStrength"), Math.Max(0, model?.SpecularStrength ?? 0));
    }
    /// <summary>Uploads the nearest enabled, visible point and spot lights, in the same space and convention as the sun.</summary>
    internal void ApplyLights(IRenderWorld world, float3 eye)
    {
        var map = world.Scene;
        var root = map?.GameData;
        var rescan = !ReferenceEquals(map, lightMap);
        if (!rescan)
            foreach (var candidate in lightCandidates)
                if (Detached(candidate.Component, root))
                {
                    rescan = true;
                    break;
                }
        if (rescan)
        {
            lightMap = map;
            lightCandidates = root == null ? [] : root.Descendants("entity")
                .SelectMany(e => e.Children("component").Where(c => (string?)c.Property("type") == "Engine.Light")
                    .Select(c => ((string)e.Property("id")!, e, c, PlayerCameraFor(e)))).ToArray();
        }
        visibleLights.Clear();
        // While playing, the player's camera is posed by the player controller (position and look), not by its scene transform.
        float4x4? liveCamera = world.Viewer is { Active: true } player
            && float4x4.Invert(float4x4.CreateLookAt(player.EyePosition, player.EyePosition + player.Forward,
                MathF.Abs(player.Forward.Y) > .999f ? -float3.UnitZ : float3.UnitY), out float4x4 cameraWorld)
            ? cameraWorld : null;
        var limit = Math.Clamp(Pipeline.MaxLights, 0, RenderPipelineAsset.LightLimit);
        var state = map?.RuntimeState;
        if (limit > 0)
            foreach (var (id, entity, component, playerCamera) in lightCandidates)
            {
                if ((bool?)component.Property("enabled") == false)
                    continue;
                var light = AuthoredLight(component);
                if (light.Kind is not (LightKind.Point or LightKind.Spot) || light.Intensity <= 0 || light.Range <= 0)
                    continue;
                // Levels with a lighting bake hold Baked lights in their lightmaps alone; Mixed lights also shine in real
                // time, but not on lightmapped surfaces (a negative range tells the world shader, see lights.glsl).
                var bakedIntoStatic = map is { BakedLighting: true, LegacyBakedLighting: false } && light.BakedIntoStatic
                    && StaticLighting.AuthoredInBake(entity, component);
                if (bakedIntoStatic && light.Mode == LightMode.Baked)
                    continue;
                if (state != null ? !state.Visible(id) : !AuthoredActive(entity))
                    continue;
                var transform = AuthoredRenderWorld(entity);
                if (playerCamera != null && liveCamera is { } live
                    && float4x4.Invert(AuthoredRenderWorld(playerCamera), out float4x4 fromCamera))
                    // Keep the light's authored offset from the camera, carried by the live view.
                    transform = transform * fromCamera * live;
                else if (state != null && state.RenderTransform(id) != float4x4.Identity)
                    transform = state.RuntimeWorld(id);
                var position = transform.Translation;
                var distance = float3.Distance(position, eye) - light.Range;
                var colour = new float3(light.Color.R, light.Color.G, light.Color.B) * light.Intensity;
                // Shine direction: the opposite of the sun's "towards the light" axis.
                var shine = -float3.TransformNormal(float3.UnitZ, transform);
                shine = shine.LengthSquared() > 1e-10f ? float3.Normalize(shine) : -float3.UnitY;
                var half = Math.Clamp(light.SpotAngle, 1, 179) * MathF.PI / 360;
                var spot = light.Kind == LightKind.Spot;
                visibleLights.Add((distance, new(position, bakedIntoStatic ? -light.Range : light.Range), new(colour, spot ? MathF.Cos(half) : -2),
                    new(shine, spot ? MathF.Cos(half * .75f) : 1), -1));
            }
        apertureOpenings.Clear();
        if (limit > 0 && state != null)
            foreach (var feature in features)
                feature.AddLights(state, eye);
        visibleLights.Sort((a, b) => a.Distance.CompareTo(b.Distance));
        // The nearest lights, at most MaxApertureLights of them through apertures; plain lights first, then aperture lights.
        uploadedLights.Clear();
        var apertures = 0;
        foreach (var (_, placement, colour, spot, aperture) in visibleLights)
        {
            if (uploadedLights.Count >= limit)
                break;
            if (aperture >= 0 && apertures >= MaxApertureLights)
                continue;
            if (aperture >= 0)
                apertures++;
            uploadedLights.Add((placement, colour, spot, aperture));
        }
        // Stable: keeps nearest-first order within each group.
        var count = uploadedLights.Count;
        var apertureStart = count - apertures;
        uploadedLightCount = count;
        WorldUniform(Uniform("uLightCount"), count);
        WorldUniform(Uniform("uApertureLightStart"), apertureStart);
        var directIndex = 0;
        var apertureIndex = apertureStart;
        foreach (var (placement, colour, spot, aperture) in uploadedLights)
        {
            var i = aperture < 0 ? directIndex++ : apertureIndex++;
            uploadedLightSpheres[i] = new(placement.XYZ, MathF.Abs(placement.W));
            WorldUniform(Uniform(lightNames[i * 3]), new float4((placement.XYZ), placement.W));
            WorldUniform(Uniform(lightNames[i * 3 + 1]), colour);
            WorldUniform(Uniform(lightNames[i * 3 + 2]), new float4((spot.XYZ), spot.W));
            if (aperture < 0)
                continue;
            var (plane, opening, across) = apertureOpenings[aperture];
            var slot = (i - apertureStart) * 3;
            WorldUniform(Uniform(apertureLightNames[slot]), plane);
            WorldUniform(Uniform(apertureLightNames[slot + 1]), opening);
            WorldUniform(Uniform(apertureLightNames[slot + 2]), across);
        }
    }
    /// <summary>Largest on-screen error, in pixels, that chunked surfaces (e.g. terrain) may show at reduced detail. Zero draws full detail.</summary>
    internal float ChunkLodPixelError = 1.5f;
    internal RenderCamera? AuthoringCamera { get; set; }
    internal bool hasRuntimePreviewCamera;
    internal float3 runtimePreviewCameraEye, runtimePreviewCameraForward;
    internal (string PrefabId, float3 Position)? prefabPlacementPreview;
    internal GpuMesh cube;
    internal uint checker;
    internal uint lightmapTexture;
    internal void DrawSceneGrid(RenderCamera camera, float4x4 projection)
    {
        float4x4 view = float4x4.CreateLookAt(camera.Eye, camera.Eye + camera.Forward, camera.Up);
        float4x4 viewProjection = view * projection;
        if (sceneGridVertexCount < 0 || viewProjection != sceneGridViewProjection || camera.Eye != sceneGridEye)
        {
            BuildSceneGrid(camera, viewProjection);
            sceneGridViewProjection = viewProjection;
            sceneGridEye = camera.Eye;
        }
        if (sceneGridVertexCount == 0)
            return;
        Enable(Capability.Blend);
        BlendFunc(BlendFactor.SrcAlpha, BlendFactor.OneMinusSrcAlpha);
        DepthMask(false);
        Enable(Capability.DepthTest);
        hudProgram.Use();
        sceneGridVao.Bind();
        DrawArrays(Topology.Lines, sceneGridVertexCount);
        // Leave the bindings the shared HUD path expects.
        hudVao.Bind();
        hudBuffer.Bind(BufferTarget.Vertex);
        DepthMask(true);
        Disable(Capability.Blend);
        worldProgram.Use();
    }
    internal SpriteController[] cachedSpriteControllers = [];
    internal long spriteControllerGeneration = -1;
    internal IRenderWorld? spriteControllerWorld;
    internal void DrawPrefabPlacementPreview(string prefabId, float3 position)
    {
        if (gameAssets == null || failedPlacementPreviews.Contains(prefabId))
            return;
        Visual visual;
        try
        {
            visual = SourceModel(prefabId);
        }
        catch (Exception error) when (error is InvalidDataException or FileNotFoundException or KeyNotFoundException)
        {
            // A dragged prefab that is not in the asset catalog (or is broken) must not take the editor down.
            failedPlacementPreviews.Add(prefabId);
            DebugConsole.Renderer.Warning($"Prefab placement preview skipped for '{prefabId}': {error.Message}");
            return;
        }
        visual.Model.Sample(null, 0);
        if (!float4x4.Invert(visual.Model.RootTransform, out float4x4 rootInverse))
            return;
        float4x4 placement = float4x4.CreateScale(visual.Model.RootScale) * visual.Model.RootOrientation * float4x4.CreateTranslation(position);
        float4x4 transform = rootInverse * placement;
        if (!float4x4.Invert(transform, out float4x4 inverse))
            return;
        WorldUniform(Uniform("uRevealProgress"), .85f);
        Matrix("uRevealSpace", inverse * float4x4.CreateScale(2));
        Matrix("uModel", transform);
        WorldUniform(Uniform("uTint"), new float3(.72f, .9f, 1));
        try
        {
            DrawSourceVisual(visual);
        }
        finally
        {
            WorldUniform(Uniform("uRevealProgress"), 1f);
            WorldUniform(Uniform("uTint"), new float3(1));
            Matrix("uModel", float4x4.Identity);
        }
    }
    /// <summary>Draws the sky for a world-to-view matrix (its translation is ignored). A view into a texture may override the sky material.</summary>
    internal void DrawSkybox(IRenderWorld world, float3 eye, float4x4 view, float4x4 projection, GameMaterial? overrideSky = null, bool depthTested = false)
    {
        if (SkyDisabled)
            return;
        var roof = world.RoofSky;
        var sky = overrideSky?.Cube != null ? overrideSky : skyMaterial;
        var panorama = overrideSky?.Cube != null ? 0 : skyPanorama;
        var skyFog = SkyFog();
        // Without a sky the clear colour shows; sky fog still covers it.
        if (roof == null && sky?.Cube == null && panorama == 0 && skyFog.W <= 0)
            return;
        ref var skyProgram = ref roof != null ? ref skyRoofProgram : ref this.skyProgram;
        ref var skyUniforms = ref roof != null ? ref skyRoofUniforms : ref this.skyUniforms;
        if (skyProgram.Id == 0)
        {
            var includes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (roof == null)
                includes["sky-roof.glsl"] = ShaderFile("sky-roof-off.glsl");
            AddGpuTierInclude(includes);
            skyProgram = Compile("sky", includes);
            skyUniforms = new(
                skyProgram.GetUniformLocation("uInverseViewProjection"u8),
                skyProgram.GetUniformLocation("uRoofSky"u8),
                skyProgram.GetUniformLocation("uHasSky"u8),
                skyProgram.GetUniformLocation("uRoofColor"u8),
                skyProgram.GetUniformLocation("uRoofBackground"u8),
                skyProgram.GetUniformLocation("uRoofSettings"u8),
                skyProgram.GetUniformLocation("uRoofEye"u8),
                skyProgram.GetUniformLocation("uRoofOpacity"u8),
                skyProgram.GetUniformLocation("uAtlas"u8),
                skyProgram.GetUniformLocation("uPanorama"u8),
                skyProgram.GetUniformLocation("uUsePanorama"u8),
                skyProgram.GetUniformLocation("uRotation"u8),
                skyProgram.GetUniformLocation("uTint"u8),
                skyProgram.GetUniformLocation("uFogSky"u8),
                skyProgram.GetUniformLocation("uWeatherShade"u8),
                skyProgram.GetUniformLocation("uWeatherFlash"u8));
        }
        if (skyVao.Id == 0)
            skyVao = GenVertexArray();
        view.M41 = view.M42 = view.M43 = 0;
        // An orthographic view casts parallel rays, so every pixel would sample one sky direction: look up the sky as a
        // perspective view of the same aspect instead.
        if (projection.M34 == 0 && projection.M11 != 0)
        {
            projection = float4x4.CreatePerspectiveFieldOfView(60 * MathF.PI / 180, projection.M22 / projection.M11, .04f, 3000);
            projection.M33 = 2 * projection.M33 - projection.M34;
            projection.M43 = 2 * projection.M43 - projection.M44;
        }
        float4x4.Invert(view * projection, out float4x4 inverse);
        skyProgram.Use();
        skyProgram.Uniform(skyUniforms.InverseViewProjection, (inverse));
        skyProgram.Uniform(skyUniforms.RoofSky, roof != null ? 1 : 0);
        skyProgram.Uniform(skyUniforms.HasSky, sky?.Cube != null || panorama != 0 ? 1 : 0);
        if (roof != null)
        {
            float Setting(float value, float fallback, float min, float max) => float.IsFinite(value) ? Math.Clamp(value, min, max) : fallback;
            float3 Color(float3 value, float3 fallback) => float.IsFinite(value.LengthSquared()) ? float3.Clamp(value, float3.Zero, float3.One) : fallback;
            skyProgram.Uniform(skyUniforms.RoofColor, (Color(roof.Color, new(0.02f, 0.85f, 0.78f))));
            skyProgram.Uniform(skyUniforms.RoofBackground, (Color(roof.BackgroundColor, new(0.002f, 0.006f, 0.012f))));
            var cloudTime = MathF.Floor(world.Time * 12) / 12 * Setting(roof.DriftSpeed, 0.12f, 0, 3);
            skyProgram.Uniform(skyUniforms.RoofSettings, new float4(Setting(roof.CloudScale, 1, 0.1f, 10), roof.WorldHeight, cloudTime, Setting(roof.Brightness, 0.8f, 0, 2)));
            skyProgram.Uniform(skyUniforms.RoofEye, (eye));
            skyProgram.Uniform(skyUniforms.RoofOpacity, Setting(roof.Opacity, 0.85f, 0, 1));
        }
        else if (sky?.Cube == null && panorama == 0)
        {
            // Drawn only for sky fog: the shader's no-sky colour is the view's clear colour.
            skyProgram.Uniform(skyUniforms.RoofBackground, (new float3(0.035f, 0.045f, 0.065f)));
            skyProgram.Uniform(skyUniforms.RoofSettings, new float4(1, 0, 0, 1));
        }
        skyProgram.Uniform(skyUniforms.FogSky, skyFog);
        skyProgram.Uniform(skyUniforms.Atlas, 0);
        skyProgram.Uniform(skyUniforms.Panorama, 1);
        skyProgram.Uniform(skyUniforms.UsePanorama, panorama != 0 ? 1 : 0);
        skyProgram.Uniform(skyUniforms.Rotation, (sky?.SkyRotation ?? 0) * MathF.PI / 180);
        skyProgram.Uniform(skyUniforms.Tint, (sky?.SkyTint ?? float3.One));
        var weather = world.Weather;
        skyProgram.Uniform(skyUniforms.WeatherShade, weather.Active ? float3.One - weather.Light : float3.Zero);
        skyProgram.Uniform(skyUniforms.WeatherFlash, weather.Active ? weather.Flash : float3.Zero);
        ActiveTexture(0);
        BindTexture(TextureTarget.CubeMap, CubeTexture(sky?.Cube));
        ActiveTexture(1);
        BindTexture(TextureTarget.Texture2D, panorama);
        ActiveTexture(0);
        // The sky shader generates its triangle from gl_VertexID. Keep it away
        // from HUD attributes whose streaming buffer may still be empty.
        Disable(Capability.Blend);
        if (depthTested)
        {
            Enable(Capability.DepthTest);
            DepthFunc(CompareFunc.LessEqual);
        }
        else
            Disable(Capability.DepthTest);
        DepthMask(false);
        Disable(Capability.CullFace);
        skyVao.Bind();
        DrawArrays(Topology.Triangles, 3);
        DepthFunc(CompareFunc.Less);
        DepthMask(true);
        Enable(Capability.DepthTest);
    }
    internal readonly List<HudVertex> debugGizmoVertices = [];
    /// <summary>Full path of the shading model GLSL the world shader was built with; empty for the built-in model.</summary>
    internal string compiledShadingModel = "";
    /// <summary>Reloads the pipeline when one of its files was saved since it was loaded (checked twice a second).</summary>
    internal void RefreshPipelineFromDisk()
    {
        if (!WatchPipelineAssets || pipelineCatalog == null || Environment.TickCount64 < nextPipelineCheck)
            return;
        nextPipelineCheck = Environment.TickCount64 + 500;
        if (pipelineSources.All(source => File.GetLastWriteTimeUtc(source.Path) == source.Written))
            return;
        ProjectRenderPipeline = BrutalForge.Runtime.Projects.PlayerSettings.ReadRenderPipeline(PipelineProjectRoot!);
        // A fork has an empty loaded-asset cache, so the saved pipeline and shading model are read again.
        ResolveScenePipeline(pipelineCatalog.Fork());
        // Rebuild the world shader even when the model's path is unchanged (its GLSL may have been edited).
        compiledShadingModel = "\0";
        shadingModelLookup = null;
    }
    // Every scene draw (main view, each view into a texture, each reflection probe face) asks for the path; resolving it
    // searched the disk each time, about a millisecond a frame with a few offscreen views. Re-resolved when the shader, the catalog or
    // the pipeline on disk changes.
    internal (string Shader, GameAssetCatalog? Catalog, string Path)? shadingModelLookup;
    internal string ShadingModelPath()
    {
        if (Pipeline.ShadingModel?.Shader is not { Length: > 0 } shader)
            return "";
        if (shadingModelLookup is { } cached && cached.Shader == shader && ReferenceEquals(cached.Catalog, gameAssets))
            return cached.Path;
        // A workshop or mod level's catalog sits on top of the game's; its shading models live in the game.
        var path = gameAssets?.ResolveExisting(shader) ?? Path.Combine(ProjectRoot() ?? "", "Assets", "Game", shader);
        if (!File.Exists(path))
        {
            DebugConsole.Renderer.Warning($"Shading model shader '{shader}' was not found; using the built-in Lambert model.");
            path = "";
        }
        shadingModelLookup = (shader, gameAssets, path);
        return path;
    }
    internal SceneGeometry? lightMap;
    // PlayerCamera: the player's camera object when the light sits on it or below it, so the light follows the live view.
    internal (string Id, AssetNode Entity, AssetNode Component, AssetNode? PlayerCamera)[] lightCandidates = [];
    /// <summary>The player's camera entity holding or containing <paramref name="entity"/>, if it belongs to a player.</summary>
    internal static AssetNode? PlayerCameraFor(AssetNode entity)
    {
        var camera = entity.AncestorsAndSelf("entity").FirstOrDefault(e => e.Children("component").Any(c => (string?)c.Property("type") == "Engine.Camera"));
        return camera != null && camera.AncestorsAndSelf("entity").Any(e => e.Children("component").Any(c => (string?)c.Property("type") == "PlayerController"))
            ? camera : null;
    }
    /// <summary>An entity's authored world transform in render space (the sun's and gizmos' convention: it faces -Z).</summary>
    internal static float4x4 AuthoredRenderWorld(AssetNode entity)
    {
        var transform = SceneDocument.World(entity);
        if ((bool?)entity.Child("transform")?.Property("native") == true)
            return transform;
        var reflect = float4x4.CreateScale(1, 1, -1);
        return reflect * transform * reflect;
    }
    internal readonly List<(float Distance, float4 Placement, float4 Colour, float4 Spot, int Aperture)> visibleLights = [];
    internal static readonly string[] lightNames = Enumerable.Range(0, RenderPipelineAsset.LightLimit * 3).Select(i => $"uLights[{i}]").ToArray();
    internal const int MaxApertureLights = 8;
    internal static readonly string[] apertureLightNames = Enumerable.Range(0, MaxApertureLights * 3).Select(i => $"uApertureLights[{i}]").ToArray();
    // Each aperture light's lit-side plane, opening centre and half width, and width axis and half height.
    internal readonly List<(float4 Plane, float4 Opening, float4 Across)> apertureOpenings = [];
    internal readonly List<(float4 Placement, float4 Colour, float4 Spot, int Aperture)> uploadedLights = [];
    /// <summary>The scene's plain point and spot lights gathered so far for this view (render features read them in
    /// <see cref="SceneRenderFeature.AddLights"/>): placement (position, range), colour, spot (direction, cone).</summary>
    internal IEnumerable<(float4 Placement, float4 Colour, float4 Spot)> PlainLights
        => visibleLights.Where(light => light.Aperture < 0).Select(light => (light.Placement, light.Colour, light.Spot));
    /// <summary>
    /// Adds a light that reaches the scene only through a rectangular aperture, for render features in
    /// <see cref="SceneRenderFeature.AddLights"/> (e.g. light shining through a portal). <paramref name="plane"/> is the
    /// lit side's plane; <paramref name="opening"/> the aperture centre and half width; <paramref name="across"/> its
    /// width axis and half height. At most <see cref="MaxApertureLights"/> such lights are uploaded, nearest first.
    /// </summary>
    internal void AddApertureLight(float3 eye, float4 placement, float4 colour, float4 spot, float4 plane, float4 opening, float4 across)
    {
        apertureOpenings.Add((plane, opening, across));
        visibleLights.Add((float3.Distance(placement.XYZ, eye) - placement.W, placement, colour, spot, apertureOpenings.Count - 1));
    }
    internal GpuVertexArray hudVao;
    internal GpuBuffer hudBuffer;
    internal sealed class Visual(GameModel model, (GpuMesh Mesh, uint Texture)[] parts, Dictionary<string, uint> textures)
    {
        public bool AtRest = true;
        public bool RigidUploaded = true;
        public GameModel.RigidPose? Rigid { get; } = model.Clips.Count > 0 ? model.CreateRigidPose() : null;
        public GameModel Model { get; } = model;
        public (GpuMesh Mesh, uint Texture)[] Parts { get; } = parts;
        public string?[] TexturePaths { get; } = model.Parts.Select(p => p.Texture).ToArray();
        public Dictionary<string, uint> Textures { get; } = textures;
        public readonly Dictionary<int, ParticleInstanceBuffer> RigidInstances = [];
        public ParticleInstanceBuffer? ProjectileInstances;
        public int ProjectileInstancePart = -1;
        public readonly Dictionary<int, RigidPartBatch> RigidPartBatches = [];
        public readonly Dictionary<int, SkinMeshCache> SkinPoseCaches = [];
        public readonly HashSet<int> DrawnInstanceGroups = [];
        public readonly GameModel.SkinPose? Skin = model.CreateSkinPose();
        public readonly Dictionary<int, BrutalForge.Runtime.Rendering.ComputeSkinning.StorageBuffers> SkinBuffers = [];
    }
    public string ShaderStatus { get; set; } = "";
    public bool ReloadShaders()
    {
        GpuProgram nextWorld = default, nextHud = default;
        try
        {
            nextWorld = Compile("world", WorldVariantIncludes(0));
            nextHud = Compile("hud");
            DisposeWorldVariants();
            if (hudProgram.Id != 0)
                hudProgram.Dispose();
            UseWorldVariant(AddWorldVariant(0, nextWorld));
            hudProgram = nextHud;
            ClearWorldUniforms();
            // A sampler left on unit 0 would clash with the albedo sampler's type there and fail every draw.
            worldProgram.Use();
            WorldUniform(Uniform("uLightClusters"), LightClusterUnit);
            DisposeSkyPrograms();
            if (postProgram.Id != 0)
                postProgram.Dispose();
            postProgram = default;
            postUniforms.Clear();
            DisposeOutlineProgram();
            postHistoryValid = false;
            ShadersReloaded();
            PrewarmWorldVariants();
            ShaderStatus = "Shaders compiled successfully.";
            return true;
        }
        catch (Exception e)
        {
            if (nextWorld.Id != 0)
                nextWorld.Dispose();
            if (nextHud.Id != 0)
                nextHud.Dispose();
            ShaderStatus = e.Message;
            // Desktop editors show ShaderStatus; a phone shows nothing but missing geometry, so tell the player why.
            if (ShaderSourceLoader.IsEs)
                Platform.ProblemReports.Report("A world shader did not compile", $"{e.Message}\n{GlesCompatibility.DeviceDescription}");
            return false;
        }
    }
    // The grid is ~36k pre-transformed vertices: rebuild and upload them only when the view changes, not every frame.
    internal GpuVertexArray sceneGridVao;
    internal float4x4 sceneGridViewProjection;
    internal float3 sceneGridEye;
    internal int sceneGridVertexCount = -1;
    internal void BuildSceneGrid(RenderCamera camera, float4x4 viewProjection)
    {
        var vertices = sceneGridVertices;
        vertices.Clear();
        // Keep the grid centered around the camera and fade its edges before they can be seen.
        var centerX = MathF.Floor(camera.Eye.X / 10) * 10;
        var centerZ = MathF.Floor(camera.Eye.Z / 10) * 10;
        const int radius = 150, segmentLength = 10;
        for (var i = -radius; i <= radius; i++)
        {
            var x = centerX + i;
            var z = centerZ + i;
            var major = i % 10 == 0;
            var axis = i == 0;
            float3 color = axis ? new float3(.45f, .48f, .52f) : major ? new float3(.29f, .32f, .36f) : new float3(.19f, .21f, .24f);
            float Opacity(float3 point)
            {
                var t = Math.Clamp((float3.Distance(point, camera.Eye) - 30) / 110, 0, 1);
                return .6f * (1 - t * t * (3 - 2 * t));
            }
            void Add(float3 a, float3 b)
            {
                var alphaA = Opacity(a);
                var alphaB = Opacity(b);
                if (Math.Max(alphaA, alphaB) < .001f)
                    return;
                vertices.Add(new(float4.Transform(new float4(a, 1), viewProjection), color, alphaA));
                vertices.Add(new(float4.Transform(new float4(b, 1), viewProjection), color, alphaB));
            }
            for (var start = -radius; start < radius; start += segmentLength)
            {
                var end = Math.Min(start + segmentLength, radius);
                Add(new(x, .01f, centerZ + start), new(x, .01f, centerZ + end));
                Add(new(centerX + start, .01f, z), new(centerX + end, .01f, z));
            }
        }
        sceneGridVertexCount = vertices.Count;
        if (vertices.Count == 0)
            return;
        if (sceneGridVao.Id == 0)
        {
            sceneGridVao = GenVertexArray().Bind();
            sceneGridBuffer = GenBuffer().Bind(BufferTarget.Vertex);
            VertexAttribute(new(0, 4, PixelType.Float, AttributeScaling.Float, 32, 0));
            VertexAttribute(new(1, 3, PixelType.Float, AttributeScaling.Float, 32, 16));
            VertexAttribute(new(2, 1, PixelType.Float, AttributeScaling.Float, 32, 28));
            EnableVertexAttribArray(0);
            EnableVertexAttribArray(1);
            EnableVertexAttribArray(2);
        }
        else
            sceneGridVao.Bind();
        sceneGridBuffer.Bind(BufferTarget.Vertex);
        BufferData<HudVertex>(BufferTarget.Vertex, CollectionsMarshal.AsSpan(vertices), BufferUsageHint.DynamicDraw);
    }
    // Source models loading on workers (PrepareSourceModelAsync), by resolved id, with the catalog they load from.
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, (GameAssetCatalog Catalog, Task<GameModel> Task)> loadingSourceModels = new();
    private (GameAssetCatalog Catalog, Lazy<GameAssetCatalog> Fork, Task Chain)? sourceModelWorker;

    /// <summary>
    /// Starts reading <paramref name="id"/>'s model on a worker so a later <see cref="SourceModel"/> only uploads it to the
    /// GPU (games load weapons this way while a level starts). True once it is ready to take without waiting.
    /// </summary>
    internal bool PrepareSourceModelAsync(string id)
    {
        if (gameAssets is not { } catalog)
            return true;
        var resolved = sourceVisualAliases.GetValueOrDefault(id) ?? SourceModelCatalog.ResolvePrefab(catalog, id) ?? id;
        if (sourceVisuals.ContainsKey(resolved) || preparedEnemyModels?.ContainsKey(resolved) == true)
            return true;
        if (loadingSourceModels.TryGetValue(resolved, out var started))
            return started.Task.IsCompleted;
        // One worker per catalog, loading in turn from one fork that it makes itself: forking rescans the catalog's imports
        // on disk (hundreds of ms), far too slow for the main thread or once per model.
        if (sourceModelWorker is not { } worker || !ReferenceEquals(worker.Catalog, catalog))
            worker = (catalog, new Lazy<GameAssetCatalog>(catalog.Fork, LazyThreadSafetyMode.ExecutionAndPublication), Task.CompletedTask);
        var fork = worker.Fork;
        var task = worker.Chain.ContinueWith(_ => GameModel.Load(fork.Value, resolved), CancellationToken.None,
            TaskContinuationOptions.None, TaskScheduler.Default);
        sourceModelWorker = worker with { Chain = task };
        loadingSourceModels[resolved] = (catalog, task);
        return false;
    }

    internal Visual SourceModel(string id)
    {
        if (sourceVisualAliases.TryGetValue(id, out var resolved))
            return sourceVisuals[resolved];
        var requested = id;
        if (gameAssets != null)
            id = SourceModelCatalog.ResolvePrefab(gameAssets, id) ?? id;
        if (sourceVisuals.TryGetValue(id, out var visual))
        {
            sourceVisualAliases[requested] = id;
            return visual;
        }
        var model = preparedEnemyModels is { } preparedModels && preparedModels.TryGetValue(id, out var preparedModel)
            ? preparedModel
            // Finished by PrepareSourceModelAsync's worker. Never wait for one still loading: a forked catalog reads cold,
            // so loading here (the warm main catalog) is quicker than waiting.
            : loadingSourceModels.TryGetValue(id, out var loading) && loading.Catalog == gameAssets && loading.Task.IsCompletedSuccessfully
                && loadingSourceModels.TryRemove(id, out _)
                ? loading.Task.Result : GameModel.Load(gameAssets!, id);
        visual = CreateVisual(model);
        sourceVisuals[id] = visual;
        sourceVisualAliases[requested] = id;
        return visual;
    }
    internal string? SourcePrefab(params string[] names)
    {
        if (gameAssets == null)
            return null;
        foreach (var name in names)
        if (SourceModelCatalog.ResolvePrefab(gameAssets, name) is { } sourceModel)
            return sourceModel;
        foreach (var name in names)
        {
            var prefab = gameAssets.ModelPrefabByName(name);
            if (prefab != null)
                return prefab.Id;
        }
        return null;
    }
    internal void DrawSourceVisual(Visual visual, bool updatePose = true, GameMaterial? materialOverride = null)
        => DrawSourceVisual(visual, updatePose, materialOverride, null);
    internal bool SampleGpuVisual(Visual visual, string? clip, float time)
    {
        var compute = UseComputeSkinning() && visual.Skin != null;
        if (compute)
            visual.Skin!.Sample(clip, time, null);
        else
            visual.Model.Sample(clip, time);
        return compute;
    }
    internal void DrawSourceVisual(Visual visual, bool updatePose, GameMaterial? materialOverride, IReadOnlyDictionary<int, GameMaterial>? partMaterials, float4x4? rigidWorld = null, bool computeSkin = false, bool cacheSkin = false, bool depthWriteTransparent = false)
    {
        visual.DrawnInstanceGroups.Clear();
        if (updatePose)
            visual.AtRest = false;
        if (updatePose && rigidWorld == null)
            visual.RigidUploaded = false;
        if (rigidWorld != null)
        {
            visual.AtRest = false;
            if (!visual.RigidUploaded)
            for (var i = 0; i < visual.Parts.Length; i++)
                if (visual.Rigid!.IsRigid(i))
                    visual.Parts[i].Mesh.UpdatePose(visual.Rigid.RestVertices[i]);
            visual.RigidUploaded = true;
        }
        for (var transparent = 0; transparent < 2; transparent++)
        for (var i = 0; i < visual.Parts.Length; i++)
        {
            var source = visual.Model.Parts[i];
            var part = visual.Parts[i];
            var drawMesh = part.Mesh;
            var material = materialOverride ?? partMaterials?.GetValueOrDefault(i) ?? source.Settings;
            if (material.Transparent != (transparent == 1))
                continue;
            if (!source.Visible)
                continue;
            if (InstanceRigidParts && !OutliningParts && rigidWorld is { } batchWorld && materialOverride == null
                && (partMaterials == null || partMaterials.Count == 0)
                && TryDrawRigidPartBatch(visual, i, batchWorld, out var lastBatchedPart))
            {
                i = lastBatchedPart;
                continue;
            }
            if (InstanceRigidParts && !OutliningParts && rigidWorld is { } instanceWorld && !material.Transparent && materialOverride == null
                && (partMaterials == null || partMaterials.Count == 0) && visual.Rigid!.InstanceGroup(i) >= 0
                && TryDrawRigidInstances(visual, i, instanceWorld))
                continue;
            if (part.Mesh.InputVertexCount != source.Vertices.Length)
            {
                part.Mesh.Dispose();
                part.Mesh = new(this, source.Vertices, source.Material);
            }
            if (visual.TexturePaths[i] != source.Texture)
            {
                part.Texture = 0;
                if (source.Texture is { } path && !visual.Textures.TryGetValue(path, out part.Texture))
                    visual.Textures[path] = part.Texture = Upload(TextureImage.Decode(File.ReadAllBytes(path)));
                visual.TexturePaths[i] = source.Texture;
            }
            visual.Parts[i] = part;
            drawMesh = part.Mesh;
            var texture = part.Texture;
            if (materialOverride != null || partMaterials?.ContainsKey(i) == true)
                texture = MaterialTexture(material);
            ApplyGameMaterial(material);
            var spriteAlpha = visual.Model.SpriteAlpha(i);
            if (spriteAlpha != 1)
                WorldUniform(Uniform("uMaterialColor"), new float4(material.Color.X, material.Color.Y, material.Color.Z, material.Color.W * spriteAlpha));
            if (material.Transparent && !material.CutoutOnly)
            {
                Enable(Capability.Blend);
                BlendFunc(BlendFactor.SrcAlpha, material.Additive ? BlendFactor.One : BlendFactor.OneMinusSrcAlpha);
                DepthMask(depthWriteTransparent);
            }
            WorldUniform(Uniform("uBakedLighting"), 0);
            WorldUniform(Uniform("uAlphaCutoff"), material.AlphaCutoff);
            WorldUniform(Uniform("uHasTexture"), SampleTextures && texture != 0 ? 1 : 0);
            part.Mesh.Clockwise = source.Clockwise ^ mirroredModel;
            GameModel.SkinPart? outlineSkin = null;
            ComputeSkinning.StorageBuffers? outlineSkinBuffers = null;
            var rigidPart = rigidWorld != null && visual.Rigid!.IsRigid(i);
            if (rigidWorld is { } world && visual.Rigid!.IsRigid(i))
            {
                Matrix("uModel", visual.Rigid!.Transform(i) * world);
            }
            else
            {
                if (rigidWorld is { } hybridWorld)
                    Matrix("uModel", hybridWorld);
                if (computeSkin && visual.Skin!.Parts[i] is { } skinPart)
                {
                    if (!visual.SkinBuffers.TryGetValue(i, out var skinBuffers))
                    {
                        part.Mesh.UpdatePose(source.Vertices);
                        visual.SkinBuffers[i] = skinBuffers = new(skinPart);
                    }
                    if (cacheSkin && source.Vertices.Length * 56L <= 2 * 1024 * 1024)
                    {
                        if (!visual.SkinPoseCaches.TryGetValue(i, out var cache))
                        {
                            var bytes = visual.Model.Parts.Sum(part => part.Vertices.Length * 56L);
                            var capacity = (int)Math.Clamp(16 * 1024 * 1024 / Math.Max(1L, bytes), 1, 128);
                            visual.SkinPoseCaches[i] = cache = new(this, source, skinPart, capacity);
                        }
                        drawMesh = cache.Resolve(skinPart, skinBuffers, skinningKernel!);
                        drawMesh.Clockwise = part.Mesh.Clockwise;
                    }
                    else
                    {
                        if (updatePose)
                            skinningKernel!.Dispatch(skinPart, skinBuffers, part.Mesh, worldProgram);
                        outlineSkin = skinPart;
                        outlineSkinBuffers = skinBuffers;
                    }
                }
                else if (updatePose)
                    part.Mesh.UpdatePose(source.Vertices);
            }
            BindTexture(TextureTarget.Texture2D, texture);
            drawMesh.Draw();
            // Pixel outlines (enemies, pickups, the weapon and hands): the hull right after the part, in this part's pose.
            if (OutliningParts)
                DrawOutlineHull(drawMesh, material, outlineSkin, outlineSkinBuffers,
                    rigidPart ? visual.Rigid!.RestVertices[i] : source.Vertices, ownNormals: !ReferenceEquals(drawMesh, part.Mesh));
            if (material.Transparent)
            {
                DepthMask(true);
                Disable(Capability.Blend);
            }
        }
        if (rigidWorld is { } restoredWorld)
        {
            visual.RigidUploaded = true;
            Matrix("uModel", restoredWorld);
        }
    }
    /// <summary>Prefabs the placement preview could not load; they are skipped (with one warning) instead of failing every frame.</summary>
    internal readonly HashSet<string> failedPlacementPreviews = new(StringComparer.Ordinal);
    internal void DrawSourceEffect(string prefab, float3 position, float3 forward, float time, float3? tint = null, float scale = 1)
    {
        var visual = SourceModel(prefab);
        var animated = visual.Model.Clips.Count > 0;
        // Rigid projectiles share their uploaded mesh; only their world matrix changes.
        if (animated)
            visual.Model.Sample(visual.Model.FindClip("idle"), time);
        float4x4.Invert(visual.Model.RootTransform, out float4x4 inverse);
        float3 up = Math.Abs(forward.Y) > .99f ? float3.UnitX : float3.UnitY;
        Matrix("uModel", inverse * float4x4.CreateScale(visual.Model.RootScale * scale) * float4x4.CreateWorld(position, forward, up));
        float3 color = tint ?? float3.One;
        WorldUniform(Uniform("uTint"), new float3(color.X, color.Y, color.Z));
        DrawSourceVisual(visual, materialOverride: null, updatePose: animated);
    }
    internal GameMaterial? skyMaterial;
    // Without and with the cloud roof (see sky-roof.glsl).
    internal GpuProgram skyProgram, skyRoofProgram;
    internal SkyUniformLocations skyUniforms, skyRoofUniforms;
    internal void DisposeSkyPrograms()
    {
        if (skyProgram.Id != 0)
            skyProgram.Dispose();
        if (skyRoofProgram.Id != 0)
            skyRoofProgram.Dispose();
        skyProgram = skyRoofProgram = default;
    }
    internal GpuVertexArray skyVao;
    internal uint skyPanorama;
    internal readonly record struct SkyUniformLocations(
        int InverseViewProjection, int RoofSky, int HasSky, int RoofColor, int RoofBackground,
        int RoofSettings, int RoofEye, int RoofOpacity, int Atlas, int Panorama,
        int UsePanorama, int Rotation, int Tint, int FogSky, int WeatherShade, int WeatherFlash);
    /// <summary>
    /// Editor views set this so saving the pipeline asset, its shading model asset or the model's GLSL applies at once,
    /// without reopening the scene. Players leave it off: their pipeline files do not change while running.
    /// </summary>
    public bool WatchPipelineAssets => PipelineProjectRoot != null;
    /// <summary>Game folder whose Player Settings select the pipeline; set by editor views to watch it (see above).</summary>
    public string? PipelineProjectRoot { get; set; }
    internal GameAssetCatalog? pipelineCatalog;
    internal (string Path, DateTime Written)[] pipelineSources = [];
    internal long nextPipelineCheck;
    internal void ResolveScenePipeline(SceneGeometry? scene) => ResolveScenePipeline(scene?.GameAssets ?? gameAssets);
    internal void ResolveScenePipeline(GameAssetCatalog? assets)
    {
        scenePipeline = null;
        pipelineCatalog = assets;
        pipelineSources = [];
        if (ProjectRenderPipeline.Length == 0 || assets == null)
            return;
        try
        {
            scenePipeline = assets.Load<RenderPipelineAsset>(ProjectRenderPipeline);
        }
        catch (Exception error) when (error is InvalidDataException or KeyNotFoundException or FileNotFoundException)
        {
            DebugConsole.Renderer.Warning($"Render pipeline could not be loaded; using the built-in pipeline: {error.Message}");
        }
        if (WatchPipelineAssets)
            pipelineSources = PipelineSourceFiles(assets).Select(path => (path, File.GetLastWriteTimeUtc(path))).ToArray();
    }
    internal IReadOnlyDictionary<string, string>? ShadingModelIncludes()
    {
        var includes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (compiledShadingModel.Length > 0)
            includes["shading-model.glsl"] = compiledShadingModel;
        AddGpuTierInclude(includes);
        return includes.Count == 0 ? null : includes;
    }
    /// <summary>Low-end GPUs get the world and sky shaders without their costliest paths (see gpu-tier.glsl).</summary>
    internal static void AddGpuTierInclude(Dictionary<string, string> includes)
    {
        if (DeviceClass.Tier == DeviceTier.Low)
            includes["gpu-tier.glsl"] = ShaderFile("gpu-tier-low.glsl");
        if (DiagnosticShader)
            includes["gpu-tier.glsl"] = DiagnosticTierInclude(includes.GetValueOrDefault("gpu-tier.glsl") ?? ShaderFile("gpu-tier.glsl"));
    }
    internal readonly List<HudVertex> sceneGridVertices = new(36120);
    internal BrutalForge.Runtime.Rendering.ComputeSkinning? skinningKernel;
    internal bool SupportsComputeSkinning => UseComputeSkinning();
    internal bool UseComputeSkinning()
    {
        if (!ComputeSkinningEnabled)
            return false;
        if (!skinningChecked)
        {
            skinningChecked = true;
            try
            {
                skinningKernel = BrutalForge.Runtime.Rendering.ComputeSkinning.TryCreate();
            }
            catch (Exception error) { DebugConsole.Renderer.Warning($"Compute skinning unavailable; using CPU animation: {error.Message}"); }
        }
        return skinningKernel != null;
    }
    internal readonly Dictionary<string, Visual> sourceVisuals = [];
    internal readonly Dictionary<string, string> sourceVisualAliases = [];
    internal IReadOnlyDictionary<string, GameModel>? preparedEnemyModels;
    internal GpuBuffer sceneGridBuffer;
    internal Visual CreateVisual(GameModel model)
    {
        var sharedTextures = new Dictionary<string, uint>(StringComparer.OrdinalIgnoreCase);
        uint Texture(string? path)
        {
            if (path == null)
                return 0;
            if (!sharedTextures.TryGetValue(path, out var texture))
                sharedTextures[path] = texture = Upload(TextureImage.Decode(File.ReadAllBytes(path)));
            return texture;
        }
        var parts = model.Parts.Select(p => (new GpuMesh(this, p.Vertices, p.Material), Texture(p.Texture))).ToArray();
        return new(model, parts, sharedTextures);
    }
    internal const uint AnySamplesPassed = 0x8C2F, QueryResult = 0x8866, QueryResultAvailable = 0x8867;
    // The files a pipeline is read from: Player Settings (which pipeline), its asset, its shading model asset and that model's GLSL.
    internal IEnumerable<string> PipelineSourceFiles(GameAssetCatalog assets)
    {
        if (PipelineProjectRoot != null && BrutalForge.Runtime.Documents.AssetDocument.ResolvePath(
                Path.Combine(PipelineProjectRoot, "ProjectSettings", "Player.json")) is { } settings && File.Exists(settings))
            yield return settings;
        string? Asset(string? id)
        {
            try { return string.IsNullOrEmpty(id) || !assets.Assets.ContainsKey(id) ? null : assets.PathFor(id); }
            catch (Exception error) when (error is InvalidDataException or KeyNotFoundException) { return null; }
        }
        if (Asset(ProjectRenderPipeline) is { } pipeline)
            yield return pipeline;
        if (Asset(scenePipeline?.ShadingModel?.Id) is { } model)
            yield return model;
        if (scenePipeline?.ShadingModel?.Shader is { Length: > 0 } shader && assets.Resolve(shader) is { } glsl && File.Exists(glsl))
            yield return glsl;
    }
    internal bool ComputeSkinningEnabled { get; set; } = true;
    internal bool skinningChecked;
    public sealed record PreparedMaterialTexture(TextureImage? Image, Exception? Error);
    public sealed class PreparedMaterialTextures(Dictionary<string, PreparedMaterialTexture> entries)
    {
        internal bool TryGet(string material, out PreparedMaterialTexture prepared) => entries.TryGetValue(material, out prepared!);
        internal void Clear() => entries.Clear();
    }
    internal static PreparedMaterialTextures PrepareMaterialTextures(SceneGeometry scene, AssetMounts assets, Action<string>? startupTrace = null)
    {
        var timer = startupTrace == null ? null : System.Diagnostics.Stopwatch.StartNew();
        var entries = new Dictionary<string, PreparedMaterialTexture>(StringComparer.OrdinalIgnoreCase);
        var decoded = 0;
        var materials = scene.Surfaces.Select(s => s.Material).Distinct(StringComparer.OrdinalIgnoreCase);
        foreach (var material in materials)
        {
            try
            {
                var asset = assets.Diffuse(material);
                if (asset is null)
                {
                    entries[material] = new(null, null);
                    continue;
                }
                try
                {
                    entries[material] = new(TextureImage.Decode(asset.Value.Bytes), null);
                    decoded++;
                }
                catch (Exception error) { entries[material] = new(null, error); }
            }
            catch (Exception error) { entries[material] = new(null, error); }
        }
        if (timer != null)
            startupTrace?.Invoke($"map material texture images prepared ({decoded}/{entries.Count} decoded; {timer.ElapsedMilliseconds} ms)");
        return new(entries);
    }
    public void BeginDrawFrame()
    {
        // Native code (ImGui's backend) may have bound its own program since: wait for the next tracked bind.
        Gpu.Api.ForgetCurrentProgram();
        drawCalls = 0;
        PoseUploads = 0;
        UniformUploads = 0;
        ParticleInstanceDrawCalls = 0;
        ParticleInstanceCount = 0;
        ClearWorldUniforms();
        CompileQueuedVariants(WarmUpBudgetMilliseconds);
    }
    internal void DrawLoadingFrame(int2 size)
    {
        BindFramebuffer(FramebufferTarget.Framebuffer, default);
        Viewport(0, 0, size.X, size.Y);
        Disable(Capability.ScissorTest);
        Disable(Capability.Blend);
        Disable(Capability.CullFace);
        Enable(Capability.DepthTest);
        ClearColor(new float4(0.035f, 0.045f, 0.065f, 1));
        Clear(ClearMask.Color | ClearMask.Depth);
    }
    /// <summary>
    /// Resolution the game's world is drawn at before it is scaled to the window: 0 half (37.5% on a
    /// <see cref="DeviceTier.Low"/> device, whose GPU pays for every pixel), 1 three quarters, 2 full.
    /// </summary>
    public int Quality { get; set; } = 2;
    /// <summary>The player's caps on shadows and reflections (see <see cref="GraphicsSettings"/>); starts at this platform's defaults.</summary>
    public GraphicsSettings Graphics { get; set; } = GraphicsSettings.PlatformDefaults();
    internal int2 LastGameRenderSize
    {
        get; set;
    }
    public uint SceneViewTexture => sceneViewTarget.Texture.Id;
    public uint GameViewTexture => gameViewTarget.Texture.Id;
    public int TexturedMaterials
    {
        get; set;
    }
    public List<string> MissingMaterials { get; } = [];
    public List<string> TextureErrors { get; } = [];
    public void UpdateEditorGeometry(SceneGeometry scene, ISet<string> entities)
    {
        InvalidateEditorGeometry();
        foreach (var batch in mapMeshes.Where(mesh => mesh.BatchEntities?.Any(entities.Contains) == true))
            Unbatch(batch, scene);
        foreach (var mesh in mapMeshes.SelectMany(mesh => mesh.Unbatched ?? [mesh]).Where(mesh => mesh.Entity != null && entities.Contains(mesh.Entity)))
        {
            if (mesh.Source != null)
            {
                if (mesh.Source.Vertices.Length == mesh.VertexCount)
                    mesh.UpdateChunkVertices(mesh.Source.Vertices, 0, mesh.VertexCount);
                mesh.Clockwise = mesh.Source.Clockwise;
                continue;
            }
            var surfaces = scene.Surfaces.Where(s => s.Entity == mesh.Entity && s.Material.Equals(mesh.Material, StringComparison.OrdinalIgnoreCase)).ToArray();
            var vertices = surfaces.SelectMany(s => s.Indices.Select(i => s.Vertices[i])).ToArray();
            if (vertices.Length != mesh.InputVertexCount)
                continue;
            if (!TryUpdatePreviewSkin(mesh, scene, surfaces, vertices))
                mesh.UpdatePose(vertices);
            if (surfaces.Length > 0)
                mesh.Clockwise = surfaces[0].Clockwise;
        }
    }
    /// <summary>Re-uploads only the changed part of one entity's single surface (same topology): its vertex range for chunked
    /// surfaces, otherwise its index range, falling back to <see cref="UpdateEditorGeometry"/> the first time.</summary>
    public void UpdateEditorGeometryRange(SceneGeometry scene, string entity, MeshRange range)
    {
        var firstIndex = range.FirstIndex;
        var indexCount = range.IndexCount;
        GpuMesh? target = null;
        var batched = false;
        foreach (var group in mapMeshes)
        {
            // Still inside a spatial batch: the full path splits the batch first.
            if (group.Unbatched == null && group.BatchEntities?.Contains(entity) == true)
                batched = true;
            foreach (var mesh in group.Unbatched ?? [group])
                if (mesh.Entity == entity)
                    target = target == null ? mesh : null;
        }
        if (batched)
            target = null;
        MapSurface? surface = null;
        foreach (var candidate in scene.Surfaces)
            if (candidate.Entity == entity)
                surface = surface == null ? candidate : null;
        if (target?.Source != null && surface != null && ReferenceEquals(target.Source, surface) && surface.Vertices.Length == target.VertexCount)
        {
            InvalidateEditorGeometry();
            target.UpdateChunkVertices(surface.Vertices, range.FirstVertex, range.VertexCount);
            return;
        }
        if (target == null || surface == null || !target.PosedInInputOrder || target.DynamicSkin || target.InputVertexCount != surface.Indices.Length
            || !surface.Material.Equals(target.Material, StringComparison.OrdinalIgnoreCase))
        {
            UpdateEditorGeometry(scene, new HashSet<string> { entity });
            return;
        }
        firstIndex = Math.Clamp(firstIndex, 0, surface.Indices.Length);
        indexCount = Math.Clamp(indexCount, 0, surface.Indices.Length - firstIndex);
        if (indexCount == 0)
            return;
        if (editorRangeVertices.Length < indexCount)
            editorRangeVertices = new SceneVertex[Math.Max(indexCount, editorRangeVertices.Length * 2)];
        for (var i = 0; i < indexCount; i++)
            editorRangeVertices[i] = surface.Vertices[surface.Indices[firstIndex + i]];
        InvalidateEditorGeometry();
        target.UpdatePoseRange(editorRangeVertices.AsSpan(0, indexCount), firstIndex);
    }
    /// <summary>Re-uploads the vertex and index range of every chunked mesh drawing one entity's surfaces (e.g. painted terrain slots).</summary>
    public void UpdateEditorSurfaces(SceneGeometry scene, string entity, MeshRange range)
    {
        InvalidateEditorGeometry();
        foreach (var mesh in mapMeshes)
        {
            if (mesh.Source is not { } source || source.Entity != entity)
                continue;
            mesh.UpdateChunkVertices(source.Vertices, range.FirstVertex, range.VertexCount);
            if (source.Chunks?.All(c => !c.Grid) == true)
                mesh.UpdateChunkIndices(range.FirstIndex, range.IndexCount);
        }
    }
    public void SetOverrideTexture(string? path)
    {
        var next = string.IsNullOrWhiteSpace(path) ? 0 : Upload(TextureImage.Decode(File.ReadAllBytes(path)));
        if (overrideTexture != 0)
            DeleteTextures([new GpuTexture(overrideTexture)]);
        overrideTexture = next;
    }
    public void SetPrefabPlacementPreview(string? prefabId, float3 position) => prefabPlacementPreview =
        string.IsNullOrWhiteSpace(prefabId) ? null : (prefabId, position);
    /// <summary>
    /// Reads the window's frame as drawn so far as RGBA8 rows, bottom row first. Called from a frame-end service, after the
    /// world is drawn and before the UI is drawn over it, this is a clean in-game screenshot (such as a Workshop thumbnail).
    /// </summary>
    public unsafe byte[] ReadFramePixels(int2 size)
    {
        if (size.X <= 0 || size.Y <= 0)
            return [];
        var pixels = new byte[checked(size.X * size.Y * 4)];
        BindFramebuffer(FramebufferTarget.Read, default);
        fixed (byte* p = pixels)
            ReadPixels(0, 0, size.X, size.Y, PixelLayout.Rgba, PixelType.UnsignedByte, p);
        BindFramebuffer(FramebufferTarget.Framebuffer, default);
        return pixels;
    }
    public unsafe void VerifyFrame(int2 size)
    {
        var pixels = new byte[size.X * size.Y * 4];
        fixed (byte* p = pixels)
            ReadPixels(0, 0, size.X, size.Y, PixelLayout.Rgba, PixelType.UnsignedByte, p);
        var error = GetError();
        if (error != GpuError.None)
            throw new InvalidOperationException($"OpenGL error: {error}");
        var colors = new HashSet<int>();
        for (var i = 0; i < pixels.Length; i += 4)
            colors.Add(pixels[i] << 16 | pixels[i + 1] << 8 | pixels[i + 2]);
        if (colors.Count < 20)
            throw new InvalidOperationException($"Scene did not render: {colors.Count} colors.");
        var path = Path.Combine(Path.GetTempPath(), "HelloBrutal-smoke.ppm");
        using var output = File.Create(path);
        output.Write(System.Text.Encoding.ASCII.GetBytes($"P6\n{size.X} {size.Y}\n255\n"));
        for (var y = size.Y - 1; y >= 0; y--)
        for (var x = 0; x < size.X; x++)
            output.Write(pixels.AsSpan((y * size.X + x) * 4, 3));
        System.Console.WriteLine($"Verified rendered frame ({colors.Count} colors): {path}");
    }
    internal readonly Dictionary<string, List<SelectionEdge>> selectionEdges = new(StringComparer.Ordinal);
    internal readonly RenderTarget sceneViewTarget = new(), gameViewTarget = new(), qualityTarget = new();
    internal SceneVertex[] editorRangeVertices = [];
    internal sealed record SelectionEdge(float3 A, float3 B, List<float3> Normals);
    public void SetMap(SceneGeometry? scene, AssetMounts? assets, Action<string>? startupTrace = null, bool prepareEnemyVisuals = true,
        PreparedMaterialTextures? preparedMaterialTextures = null, IReadOnlyDictionary<string, GameModel>? preparedEnemyModels = null)
    {
        ClearPreviewSkins();
        var timer = startupTrace == null ? null : System.Diagnostics.Stopwatch.StartNew();
        void Trace(string phase)
        {
            if (timer == null)
                return;
            startupTrace?.Invoke($"{phase} ({timer.ElapsedMilliseconds} ms)");
            timer.Restart();
        }
        if (selectionMap != scene)
        {
            SceneUnloading();
        }
        prefabPlacementPreview = null;
        selectionMap = scene;
        InvalidateEditorGeometry();
        postHistoryValid = false;
        SetSourceEnvironment(scene);
        ResolveScenePipeline(scene);
        Trace("renderer environment prepared");
        var nextGameAssets = scene?.GameAssets ?? bundledGameAssets;
        if (gameAssets != nextGameAssets)
        {
            ClearSourceVisuals();
            gameAssets = nextGameAssets;
        }
        // Ambient occlusion bakes in the background; the meshes are rebuilt with it when it finishes.
        StartAmbientOcclusionBake(scene, assets);
        var next = BuildMapMeshes(scene, assets);
        Trace("renderer mesh buffers built");
        foreach (var mesh in mapMeshes)
            mesh.Dispose();
        mapMeshes.Clear();
        mapMeshes.AddRange(next);
        opaqueDrawOrderDirty = true;
        reflectionsDirty = true;
        SourceVertexCount = mapMeshes.Sum(m => m.InputVertexCount);
        UploadedVertexCount = mapMeshes.Sum(m => m.VertexCount);

        ClearFakeShadow();
        ClearMaterialTextures();
        gameMaterials.Clear();
        if (scene != null)
        foreach (var pair in scene.Materials)
            gameMaterials[pair.Key] = pair.Value;
        LoadFakeShadow(scene?.GameAssets);
        PrewarmWorldVariants();
        if (scene?.Lightmaps is { } atlas)
        {
            lightmapTexture = Upload(new(atlas.Width, atlas.Height, atlas.Pixels), mipmaps: false);
            // Smooth light between texels, and no wrapping across the atlas.
            TexParameter(TextureTarget.Texture2D, TextureParameter.MinFilter, TextureFilterMode.Linear);
            TexParameter(TextureTarget.Texture2D, TextureParameter.MagFilter, TextureFilterMode.Linear);
            TexParameter(TextureTarget.Texture2D, TextureParameter.WrapS, TextureWrap.ClampToEdge);
            TexParameter(TextureTarget.Texture2D, TextureParameter.WrapT, TextureWrap.ClampToEdge);
        }
        long decodeTicks = 0, uploadTicks = 0;
        var textureCount = 0;
        if (assets != null)
            foreach (var material in mapMeshes.Select(m => m.Material).Distinct(StringComparer.OrdinalIgnoreCase))
            {
                materialBlends[material] = assets.BlendFor(material);
                alphaCutoffs[material] = assets.AlphaCutoffFor(material);
                try
                {
                    TextureImage image;
                    if (preparedMaterialTextures?.TryGet(material, out var prepared) == true)
                    {
                        if (prepared.Error is { } error)
                            throw error;
                        if (prepared.Image is { } decoded)
                            image = decoded;
                        else
                        {
                            if (!gameMaterials.TryGetValue(material, out var gameMaterial) || gameMaterial.Diffuse != null)
                                MissingMaterials.Add(material);
                            continue;
                        }
                    }
                    else
                    {
                        var asset = assets.Diffuse(material);
                        if (asset is null)
                        {
                            if (!gameMaterials.TryGetValue(material, out var gameMaterial) || gameMaterial.Diffuse != null)
                                MissingMaterials.Add(material);
                            continue;
                        }
                        var decodeStarted = timer == null ? 0L : System.Diagnostics.Stopwatch.GetTimestamp();
                        image = TextureImage.Decode(asset.Value.Bytes);
                        if (timer != null)
                            decodeTicks += System.Diagnostics.Stopwatch.GetTimestamp() - decodeStarted;
                    }
                    var uploadStarted = timer == null ? 0L : System.Diagnostics.Stopwatch.GetTimestamp();
                    textures[material] = Upload(image);
                    if (timer != null)
                        uploadTicks += System.Diagnostics.Stopwatch.GetTimestamp() - uploadStarted;
                    textureCount++;
                    TexturedMaterials++;
                }
                catch (Exception e) { MissingMaterials.Add(material); TextureErrors.Add(material + ": " + e.Message); }
            }
        Trace($"renderer materials and textures prepared ({textureCount} textures; {decodeTicks * 1000 / System.Diagnostics.Stopwatch.Frequency} ms decode, {uploadTicks * 1000 / System.Diagnostics.Stopwatch.Frequency} ms upload)");
        this.preparedEnemyModels = preparedEnemyModels;
        try
        {
            PrepareGameVisuals(scene, prepareEnemyVisuals);
        }
        finally { this.preparedEnemyModels = null; }
        Trace("renderer enemy visuals prepared");
        if (scene?.PreviewSkinParts.Count > 0)
            UpdateEditorGeometry(scene, scene.PreviewSkinParts.Keys.Select(index => scene.Surfaces[index].Entity!).ToHashSet());
    }
    internal readonly Dictionary<string, float> alphaCutoffs = new(StringComparer.OrdinalIgnoreCase);
    internal GameAssetCatalog? bundledGameAssets;
    internal void ClearMaterialTextures()
    {
        if (lightmapTexture != 0)
        {
            DeleteTextures([new GpuTexture(lightmapTexture)]);
            lightmapTexture = 0;
        }
        foreach (var texture in textures.Values)
            DeleteTextures([new GpuTexture(texture)]);
        textures.Clear();
        materialBlends.Clear();
        alphaCutoffs.Clear();
        MissingMaterials.Clear();
        TextureErrors.Clear();
        TexturedMaterials = 0;
    }
    internal void LoadFakeShadow(GameAssetCatalog? catalog)
    {
        if (catalog is null)
            return;
        var playerAsset = catalog.Assets.Values.FirstOrDefault(asset => asset.Name.Equals("Player", StringComparison.OrdinalIgnoreCase)
            && asset.Type.Contains("GameObject", StringComparison.OrdinalIgnoreCase));
        if (playerAsset is null)
            return;
        var playerDocument = GameAssetCatalog.ReadDocument(catalog.Resolve(playerAsset.Path));
        var shadowElement = playerDocument.Descendants("component").FirstOrDefault(component =>
            ((string?)component.Property("type"))?.Contains("FakeShadow", StringComparison.OrdinalIgnoreCase) == true);
        if (shadowElement is null)
            return;
        var shadow = new GameComponentData(shadowElement);
        var materialAsset = AssetForReference(catalog, shadow.Reference("shadowDecalMaterial"));
        if (materialAsset is null)
            return;
        var materialDocument = GameAssetCatalog.ReadDocument(catalog.Resolve(materialAsset.Path));
        var properties = materialDocument.Children("property").ToDictionary(property => (string?)property.Property("name") ?? "", StringComparer.Ordinal);
        var textureReference = (string?)properties.GetValueOrDefault("Base_Map")?.Property("ref");
        var textureAsset = AssetForReference(catalog, textureReference ?? "");
        if (textureAsset is null)
            return;
        var maxDistance = shadow.Number("maxDistance", 40);
        if (maxDistance <= 0)
            return;
        fakeShadowMaxDistance = maxDistance;
        fakeShadowStartFalloffDistance = Math.Clamp(shadow.Number("startFalloffDistance", 1), 0, maxDistance);
        if (float.TryParse(properties.GetValueOrDefault("_Alpha")?.Value, System.Globalization.NumberStyles.Float,
            System.Globalization.CultureInfo.InvariantCulture, out var alpha) && float.IsFinite(alpha))
            fakeShadowAlpha = Math.Clamp(alpha, 0, 1);
        var projectorAsset = catalog.Assets.Values.FirstOrDefault(asset => asset.Name.Equals("Decal Projector", StringComparison.OrdinalIgnoreCase)
            && asset.Type.Contains("GameObject", StringComparison.OrdinalIgnoreCase));
        if (projectorAsset is not null)
        {
            var projectorDocument = GameAssetCatalog.ReadDocument(catalog.Resolve(projectorAsset.Path));
            var projectorElement = projectorDocument.Descendants("component").FirstOrDefault(component =>
                ((string?)component.Property("type"))?.Contains("DecalProjector", StringComparison.OrdinalIgnoreCase) == true);
            if (projectorElement is not null)
            {
                var sizeText = projectorElement.Children("field").FirstOrDefault(field =>
                    (string?)field.Property("name") is "m_Size" or "size")?.Value;
                if (!string.IsNullOrWhiteSpace(sizeText))
                {
                    float3 size = GameAssetCatalog.Vector(sizeText);
                    fakeShadowSize = new(Math.Max(.01f, size.X), Math.Max(.01f, size.Y));
                }
            }
        }
        try
        {
            fakeShadowTexture = Upload(TextureImage.Decode(File.ReadAllBytes(catalog.Resolve(textureAsset.Path))));
            BindTexture(TextureTarget.Texture2D, fakeShadowTexture);
            TexParameter(TextureTarget.Texture2D, TextureParameter.MinFilter, TextureFilterMode.Linear);
            TexParameter(TextureTarget.Texture2D, TextureParameter.MagFilter, TextureFilterMode.Linear);
            TexParameter(TextureTarget.Texture2D, TextureParameter.WrapS, TextureWrap.ClampToEdge);
            TexParameter(TextureTarget.Texture2D, TextureParameter.WrapT, TextureWrap.ClampToEdge);
            fakeShadowMesh = new(this, ShadowVertices(float3.Zero, float3.UnitY), FakeShadowMaterialKey, false);
            gameMaterials[FakeShadowMaterialKey] = new()
            {
                Shader = "Native/Unlit",
                Unlit = true,
                Transparent = true,
                CullMode = 0,
                Color = new(1, 1, 1, fakeShadowAlpha)
            };
        }
        catch (Exception exception)
        {
            if (fakeShadowTexture != 0)
                DeleteTextures([new GpuTexture(fakeShadowTexture)]);
            fakeShadowTexture = 0;
            fakeShadowMesh?.Dispose();
            fakeShadowMesh = null;
            MissingMaterials.Add("FakeShadow");
            TextureErrors.Add("FakeShadow: " + exception.Message);
        }
    }
    internal void ClearFakeShadow()
    {
        fakeShadowMesh?.Dispose();
        fakeShadowMesh = null;
        if (fakeShadowTexture != 0)
            DeleteTextures([new GpuTexture(fakeShadowTexture)]);
        fakeShadowTexture = 0;
    }
    internal void ClearSourceVisuals()
    {
        ClearGameVisuals();
        loadingSourceModels.Clear();
        sourceModelWorker = null;
        foreach (var visual in sourceVisuals.Values)
        {
            visual.ProjectileInstances?.Dispose();
            foreach (var batch in visual.RigidPartBatches.Values)
                batch.Buffer.Dispose();
            foreach (var cache in visual.SkinPoseCaches.Values)
                cache.Dispose();
            foreach (var instances in visual.RigidInstances.Values)
                instances.Dispose();
            foreach (var buffers in visual.SkinBuffers.Values)
                buffers.Dispose();
            foreach (var part in visual.Parts)
                part.Mesh.Dispose();
            foreach (var texture in visual.Textures.Values)
                DeleteTextures([new GpuTexture(texture)]);
        }
        sourceVisuals.Clear();
        sourceVisualAliases.Clear();
    }
    internal uint fakeShadowTexture;
    internal GpuMesh? fakeShadowMesh;
    internal const string FakeShadowMaterialKey = "runtime/fake-shadow";
    internal float fakeShadowMaxDistance = 40;
    internal float fakeShadowStartFalloffDistance = 1;
    internal float fakeShadowAlpha = 1;
    internal float2 fakeShadowSize = new(6);
    internal static GameAsset? AssetForReference(GameAssetCatalog catalog, string reference)
    {
        if (catalog.Assets.TryGetValue(reference, out var direct))
            return direct;
        var parts = reference.Split('-');
        if (parts.Length < 3 || parts[2].Length != 32)
            return null;
        var marker = "-" + parts[2] + "-";
        return catalog.Assets.Values.FirstOrDefault(asset => asset.Id.Contains(marker, StringComparison.OrdinalIgnoreCase));
    }
    internal SceneVertex[] ShadowVertices(float3 center, float3 normal)
    {
        float3 helper = MathF.Abs(float3.Dot(normal, float3.UnitZ)) > .95f ? float3.UnitX : float3.UnitZ;
        float3 axisX = float3.Normalize(float3.Cross(normal, helper));
        float3 axisZ = float3.Normalize(float3.Cross(axisX, normal));
        var halfX = fakeShadowSize.X * .5f;
        var halfZ = fakeShadowSize.Y * .5f;
        float3 a = center - axisX * halfX - axisZ * halfZ;
        float3 b = center + axisX * halfX - axisZ * halfZ;
        float3 c = center + axisX * halfX + axisZ * halfZ;
        float3 d = center - axisX * halfX + axisZ * halfZ;
        float3 tint = float3.One;
        shadowVertices[0] = new(a, normal, new(0, 0), tint);
        shadowVertices[1] = new(c, normal, new(1, 1), tint);
        shadowVertices[2] = new(b, normal, new(1, 0), tint);
        shadowVertices[3] = shadowVertices[0];
        shadowVertices[4] = new(d, normal, new(0, 1), tint);
        shadowVertices[5] = shadowVertices[1];
        return shadowVertices;
    }
    internal readonly SceneVertex[] shadowVertices = new SceneVertex[6];
}
