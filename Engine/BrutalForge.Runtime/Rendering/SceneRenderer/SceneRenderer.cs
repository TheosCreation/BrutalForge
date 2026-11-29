using BrutalForge.Runtime.Text;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Brutal.GlfwApi;
using Brutal.Numerics;
using Brutal.OpenGlApi;
using Brutal.TextureApi;
using BrutalForge.Runtime.Assets;
using BrutalForge.Runtime.Diagnostics;
using BrutalForge.Runtime.Documents;
using BrutalForge.Runtime.Logging;
using BrutalForge.Runtime.Physics;
using BrutalForge.Runtime.Scenes;
using static Brutal.OpenGlApi.OpenGl;
namespace BrutalForge.Runtime.Rendering;

/// <summary>
/// The engine's scene renderer: the shared pipeline (uniform caching, meshes, lighting, shadows, particles, post-processing). A
/// game adds the drawing of its own objects as <see cref="SceneRenderFeature"/>s; it does not derive from the renderer.
/// </summary>
public sealed partial class SceneRenderer
{
    internal GlProgram worldProgram, hudProgram, hurtProgram;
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
    internal void DrawArrays(GlTopology topology, int count)
    {
        drawCalls++;
        OpenGl.Draw(topology, count, 1, 0, 0);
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
    internal int Uniform(string name)
    {
        if (!uniformLocations.TryGetValue(name, out var location))
            uniformLocations[name] = location = worldProgram.GetUniformLocation(U8.Get(name, stackalloc byte[256]));
        return location;
    }
    internal readonly Dictionary<string, int> uniformLocations = new(StringComparer.Ordinal);
    internal bool mirroredModel;
    internal float4x4 currentModel = float4x4.Identity;
    /// <summary>
    /// Whether a cached component node is no longer part of the loaded scene: the editor's Scene view applies edits by
    /// replacing an object's nodes with fresh copies, so a cache must be rebuilt when its nodes are detached.
    /// </summary>
    internal static bool Detached(AssetNode node, AssetNode? root) => root == null || !ReferenceEquals(node.Ancestors().LastOrDefault(), root);
    public bool RetroEffects = true;
    internal readonly SceneVisualFrame sceneVisualFrame = new();
    public float Ambient = 0.45f, Exposure = 1.25f;
    internal static GlProgram Compile(string stem, IReadOnlyDictionary<string, string>? includes = null)
    {
        using var vertex = CreateShader(GlShaderType.Vertex);
        var source = Path.Combine(ShaderDirectory(), stem + ".glsl");
        vertex.SetSource(ShaderSourceLoader.ReadFile(source, ShaderStage.Vertex, includes)).Compile();
        using var fragment = CreateShader(GlShaderType.Fragment);
        fragment.SetSource(ShaderSourceLoader.ReadFile(source, ShaderStage.Fragment, includes)).Compile();
        var program = CreateProgram();
        try
        {
            return program.Attach(vertex).Attach(fragment).Link();
        }
        catch { program.Dispose(); throw; }
    }
    /// <summary>The folder the renderer's GLSL comes from; the game points it at its shaders before renderers are created.</summary>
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
        public SourceBillboard? Billboard
        {
            get; init;
        }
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
        public SceneVertex[]? RiftRest
        {
            get; init;
        }
        public float3[]? RiftDeltas
        {
            get; init;
        }
        public float RiftAmount = -1;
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
        public bool InView(ViewFrustum frustum, float4x4 pose) => DynamicSkin || RiftDeltas != null
            || (Chunked is { } chunked ? frustum.Intersects(chunked.Min, chunked.Max, pose) : frustum.Intersects(boundsMin, boundsMax, pose));
        public new void UpdatePose(SceneVertex[] vertices)
        {
            renderer.PoseUploads++;
            base.UpdatePose(vertices);
            // Editor previews move geometry (e.g. CSG edits); stale bounds would cull it wrongly.
            if (RiftDeltas == null)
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
        // Plain rift openings have no close blend shape to collapse them, so a closed one is simply not drawn.
        if (mesh.RiftDeltas == null && mesh.Entity is { } riftSurface && material.Shader.EndsWith("SH_RiftOpening", StringComparison.Ordinal)
            && selectionMap?.RuntimeState?.RiftFor(riftSurface) is { Open: false })
            return;
        var collectibleAlpha = mesh.Entity is { } collectibleId
            ? selectionMap?.RuntimeState?.CollectableOpacity.GetValueOrDefault(collectibleId, 1) ?? 1 : 1;
        var tint = colorOverride ?? material.Color;
        tint.W *= collectibleAlpha;
        ApplyGameMaterial(material, tint);
        if (mesh.DoubleSided)
            Disable(GlCapability.CullFace);
        if (collectibleAlpha < 1 && !material.Transparent)
        {
            Enable(GlCapability.Blend);
            BlendFunc(GL_SRC_ALPHA, GL_ONE_MINUS_SRC_ALPHA);
            DepthMask(false);
        }
        ApplySourceSurface(mesh, material);
        WorldUniform(Uniform("uBakedLighting"), mesh.BakedLighting ? 1 : 0);
        if (overrideTexture != 0)
            texture = overrideTexture;
        WorldUniform(Uniform("uAlphaCutoff"), collectibleAlpha < 1 ? -1 : material.AlphaCutoff);
        WorldUniform(Uniform("uHasTexture"), SampleTextures && texture != 0 ? 1 : 0);
        BindTexture(GL_TEXTURE_2D, texture);
        if (portalQueryRift is { } queried)
            portalQueryDraws.Add((queried, mesh, currentModel));
        portalQueryRift = null;
        mesh.Draw();
        if (collectibleAlpha < 1 && !material.Transparent) { DepthMask(true); Disable(GlCapability.Blend); }
    }
    internal SceneGeometry? selectionMap;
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
        WorldUniform(Uniform("uChainsawTeeth"), material.ChainsawTeeth ? 1 : 0);
        WorldUniform(Uniform("uSmoothness"), material.Smoothness);
        ApplyMaterialOcclusion(material);
        WorldUniform(Uniform("uChainsawPhase"), chainsawTexturePhase);
        WorldUniform(Uniform("uChainsawMask"), 6);
        ActiveTexture(GL_TEXTURE6);
        BindTexture(GL_TEXTURE_2D, MaterialTexturePath(material.AlphaMask));
        ActiveTexture(GL_TEXTURE0);
        WorldUniform(Uniform("uTrail"), 0);
        WorldUniform(Uniform("uRandomTrailColor"), 0);
        // A wireframe view shows hidden edges too, so back faces are drawn.
        if (material.CullMode == 0 || renderingShadowMap || WireframeView)
            Disable(GlCapability.CullFace);
        else
        {
            Enable(GlCapability.CullFace);
            // Mirror views flip screen winding, so the culled side flips with them.
            CullFace(material.CullMode == 1 ^ mirroredView ? GlFace.Front : GlFace.Back);
        }
        WorldUniform(Uniform("uSurfaceMode"), material.ObjectCubemap ? 4 : material.Shader == "Native/Face" ? 9 : material.Shader.Contains("Parallax", StringComparison.Ordinal) ? 1 : material.Shader.EndsWith("SH_RiftEdge", StringComparison.Ordinal) ? 2 : material.Shader.EndsWith("StaticShader", StringComparison.Ordinal) ? 3 : material.Shader.EndsWith("StaticCrackedShader", StringComparison.Ordinal) ? 8 : material.Shader.EndsWith("ForgottenShaderGrey", StringComparison.Ordinal) ? 5 : material.Shader.EndsWith("ForgottenShaderPink", StringComparison.Ordinal) ? 6 : material.Shader.EndsWith("ForgottenShader", StringComparison.Ordinal) ? 7 : 0);
        WorldUniform(Uniform("uForgottenParams"), new float2(material.ForgottenNoiseScale, material.ForgottenSpikes));
        WorldUniform(Uniform("uForgottenCrackIntensity"), material.ForgottenCrackIntensity);
        WorldUniform(Uniform("uFaceParams"), new float4(material.FaceWiggleSpeed, material.FaceDarkness, material.FaceFrontStrength, material.FaceSideStrength));
        WorldUniform(Uniform("uFaceCenter"), material.FaceCenter);
        WorldUniform(Uniform("uStaticParams"), new float2(material.StaticSpeed, material.StaticScale));
        WorldUniform(Uniform("uStaticUseUVs"), material.StaticUseUVs ? 1 : 0);
        WorldUniform(Uniform("uStaticCrackIntensity"), material.StaticCrackIntensity);
        WorldUniform(Uniform("uStaticRimParams"), new float4(material.StaticRimWidthFraction, material.StaticRimNoiseAmplitude, material.StaticRimNoiseScale, material.StaticSphereRadius));
        WorldUniform(Uniform("uPortalView"), 0);
        WorldUniform(Uniform("uUnlit"), material.Unlit ? 1 : 0);
        ActiveTexture(GL_TEXTURE2);
        BindTexture(GL_TEXTURE_CUBE_MAP, CubeTexture(material.Cube));
        ActiveTexture(GL_TEXTURE0);
        WorldUniform(Uniform("uRoomTiling"), new float2(material.RoomTiling.X, material.RoomTiling.Y));
        WorldUniform(Uniform("uRetroLighting"), RetroEffects && material.Retro ? 1 : 0);
        WorldUniform(Uniform("uVertexResolution"), RetroEffects ? material.VertexResolution : 0);
        WorldUniform(Uniform("uAffineSharpness"), RetroEffects ? material.AffineSharpness : -1);
        WorldUniform(Uniform("uTextureResolution"), RetroEffects ? material.TextureResolution : 0);
        WorldUniform(Uniform("uLightingSteps"), Math.Max(1, material.LightingSteps));
        WorldUniform(Uniform("uTriplanarTiling"), material.TriplanarTiling);
        if (WireframeView)
            color = WireframeColor;
        WorldUniform(Uniform("uMaterialColor"), new float4(color.X, color.Y, color.Z, color.W));
        WorldUniform(Uniform("uEmission"), WireframeView ? float3.Zero : material.Emission);
        var emissionTexture = MaterialTexturePath(material.EmissionMap);
        WorldUniform(Uniform("uHasEmissionMap"), SampleTextures && emissionTexture != 0 ? 1 : 0);
        WorldUniform(Uniform("uEmissionMap"), 5);
        WorldUniform(Uniform("uEmissionTextureST"), new float4(material.EmissionTextureST.X, material.EmissionTextureST.Y, material.EmissionTextureST.Z, material.EmissionTextureST.W));
        ActiveTexture(GL_TEXTURE5);
        BindTexture(GL_TEXTURE_2D, emissionTexture);
        ActiveTexture(GL_TEXTURE0);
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
    internal float chainsawTexturePhase;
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
        Span<GlTexture> ids = stackalloc GlTexture[1];
        GenTextures(ids);
        var id = ids[0].Id;
        try
        {
            ActiveTexture(GL_TEXTURE0);
            BindTexture(GL_TEXTURE_2D, id);
            var maxLevel = 0;
            if (image.IsCompressed)
            {
                var format = (GlEnum)(image.Format switch
                {
                    TextureFormat.BC1Rgb_UNorm_Block => 0x83F0u,
                    TextureFormat.BC1Rgba_UNorm_Block => 0x83F1u,
                    TextureFormat.BC2_UNorm_Block => 0x83F2u,
                    TextureFormat.BC3_UNorm_Block => 0x83F3u,
                    _ => throw new NotSupportedException($"Unsupported compressed format: {image.Format}")
                });
                fixed (byte* pixels = image.Pixels)
                    CompressedTexImage2D(GL_TEXTURE_2D, 0, format, image.Width, image.Height, 0, image.Pixels.Length, pixels);
                // Compressed images are only mipmapped when the file stored levels; the driver cannot regenerate BC data.
                if (mipmaps)
                    for (var level = 1; level <= image.MipLevels.Count; level++)
                    {
                        var data = image.MipLevels[level - 1];
                        fixed (byte* pixels = data)
                            CompressedTexImage2D(GL_TEXTURE_2D, level, format, Math.Max(1, image.Width >> level), Math.Max(1, image.Height >> level), 0, data.Length, pixels);
                        maxLevel = level;
                    }
            }
            else
            {
                fixed (byte* pixels = image.Pixels)
                    TexImage2D(GL_TEXTURE_2D, 0, (int)GL_RGBA8, image.Width, image.Height, 0, GL_RGBA, GL_UNSIGNED_BYTE, pixels);
                if (mipmaps)
                {
                    GenerateMipmap(GL_TEXTURE_2D);
                    maxLevel = 1000;
                }
            }
            // A stored chain may stop before 1x1; clamp so the texture stays mip-complete.
            TexParameterFloat(GL_TEXTURE_2D, (GlEnum)GlTextureMaxLevel, maxLevel);
            TexParameterFloat(GL_TEXTURE_2D, GL_TEXTURE_MIN_FILTER, maxLevel > 0 ? GlNearestMipmapNearest : (int)GL_NEAREST);
            TexParameterFloat(GL_TEXTURE_2D, GL_TEXTURE_MAG_FILTER, (int)GL_NEAREST);
            TexParameterFloat(GL_TEXTURE_2D, GL_TEXTURE_WRAP_S, (int)GL_REPEAT);
            TexParameterFloat(GL_TEXTURE_2D, GL_TEXTURE_WRAP_T, (int)GL_REPEAT);
            return id;
        }
        catch { DeleteTextures([new GlTexture(id)]); throw; }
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
    internal void ApplySourceSurface(GpuMesh mesh, GameMaterial material)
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
        var rift = mesh.Entity == null ? null : sourceState?.RiftFor(mesh.Entity);
        if (rift == null)
            return;
        if (mesh.RiftRest != null && mesh.RiftDeltas != null && Math.Abs(mesh.RiftAmount - rift.Amount) > .00001f)
        {
            // Source animation: closed blendShape.Rift=100, open=0 over 1/6 second.
            var closed = 1 - rift.Amount;
            closed = closed * closed * (3 - 2 * closed);
            mesh.UpdatePose(mesh.RiftRest.Select((v, i) => v with { Position = v.Position + mesh.RiftDeltas[i] * closed }).ToArray());
            mesh.RiftAmount = rift.Amount;
        }
        if (material.Shader.EndsWith("SH_RiftOpening", StringComparison.Ordinal))
        {
            var (target, fallback) = rift.Open && !renderingShadowMap ? PortalTexture(rift) : (null, false);
            var texture = target?.Texture ?? 0;
            WorldUniform(Uniform("uPortalView"), texture != 0 ? 1 : 0);
            WorldUniform(Uniform("uPortalFallback"), fallback ? 1 : 0);
            if (target != null)
            {
                WorldUniform(Uniform("uPortalTextureRect"), target.TextureRect);
                if (fallback)
                {
                    Matrix("uPortalFallbackViewProjection", target.ViewProjection);
                    var r = target.Rect;
                    WorldUniform(Uniform("uPortalFallbackRect"), r * .5f + new float4(.5f));
                }
            }
            WorldUniform(Uniform("uUnlit"), 1);
            ActiveTexture(GL_TEXTURE3);
            BindTexture(GL_TEXTURE_2D, texture);
            ActiveTexture(GL_TEXTURE0);
            if (!renderingShadowMap && currentPortalView == null && portalQueries != null && rift.Open
                && portalQueryCandidates.Contains(rift.Id))
                portalQueryRift = rift;
        }
    }
    internal bool mirroredView;
    internal PortalRift? portalQueryRift;
    internal readonly List<(PortalRift Rift, GpuMesh Mesh, float4x4 Model)> portalQueryDraws = [];
    internal readonly Dictionary<string, uint> cubeTextures = [];
    internal SceneRuntimeState? sourceState;
    internal static unsafe uint UploadCube(TextureImage atlas)
    {
        var size = atlas.Height;
        if (atlas.Width != size * 6 || atlas.IsCompressed)
            throw new InvalidDataException("Expected six RGBA cubemap faces.");
        Span<GlTexture> t = stackalloc GlTexture[1];
        GenTextures(t);
        var id = t[0].Id;
        try
        {
            BindTexture(GL_TEXTURE_CUBE_MAP, id);
            var pixels = new byte[size * size * 4];
            for (var face = 0; face < 6; face++)
            {
                for (var y = 0; y < size; y++)
                    atlas.Pixels.AsSpan(((size - 1 - y) * atlas.Width + face * size) * 4, size * 4).CopyTo(pixels.AsSpan(y * size * 4));
                fixed (byte* p = pixels)
                    TexImage2D((GlEnum)((uint)GL_TEXTURE_CUBE_MAP_POSITIVE_X + face), 0, (int)GL_RGBA8, size, size, 0, GL_RGBA, GL_UNSIGNED_BYTE, p);
            }
            TexParameterFloat(GL_TEXTURE_CUBE_MAP, GL_TEXTURE_MIN_FILTER, (int)GL_NEAREST);
            TexParameterFloat(GL_TEXTURE_CUBE_MAP, GL_TEXTURE_MAG_FILTER, (int)GL_NEAREST);
            TexParameterFloat(GL_TEXTURE_CUBE_MAP, GL_TEXTURE_WRAP_S, (int)GL_CLAMP_TO_EDGE);
            TexParameterFloat(GL_TEXTURE_CUBE_MAP, GL_TEXTURE_WRAP_T, (int)GL_CLAMP_TO_EDGE);
            TexParameterFloat(GL_TEXTURE_CUBE_MAP, GL_TEXTURE_WRAP_R, (int)GL_CLAMP_TO_EDGE);
            Enable((GlCapability)0x884F); // GL_TEXTURE_CUBE_MAP_SEAMLESS: filter across actual neighbouring faces.
            return id;
        }
        catch { DeleteTextures([new GlTexture(id)]); throw; }
    }
    /// <summary>The texture an opening shows in the view being drawn: its live child view (sampled in screen space),
    /// or a recent top-level image re-projected onto the opening when recursion or the view budget ran out.</summary>
    internal (PortalTarget? Target, bool Fallback) PortalTexture(PortalRift rift)
    {
        var view = currentPortalView ?? portalRoot;
        if (view == null)
            return (null, false);
        foreach (var child in view.Children)
            if (ReferenceEquals(child.Rift, rift) && child.Target != null)
                return (child.Target, false);
        if (portalTargets.TryGetValue((portalViewKey, rift.Id), out var stored) && stored.Frame >= 0 && !ReferenceEquals(stored, view.Target))
            return (stored, true);
        return (null, false);
    }
    internal readonly HashSet<string> portalQueryCandidates = [];
    internal PortalView? portalRoot, currentPortalView;
    internal PortalOcclusion? portalQueries;
    internal sealed class PortalView
    {
        public PortalRift? Rift, Exit;
        public int Depth;
        public float4x4 View, ParentView;
        public float3 Eye, Forward, Up;
        public float4 Clip, Rect;
        public bool Mirrored;
        /// <summary>Resolution of this view's image relative to the screen (1 = full); see <see cref="PortalQuality"/>.</summary>
        public float Scale = 1;
        public GameMaterial? Sky;
        public PortalTarget? Target;
        public readonly List<PortalView> Children = [];
    }
    // Occlusion: each opening drawn by the camera pass runs an any-samples query. Later frames read
    // finished results without waiting. Unfinished queries and changes to the camera count as visible.
    internal sealed class PortalOcclusion
    {
        public readonly Dictionary<string, List<GlQuery>> Issued = [];
        public readonly HashSet<string> Hidden = [];
        public float3 Eye, Forward, Up;
        public float4x4 Projection;
        public int2 Size;
        public bool HasCamera;
        public bool Pending;
    }
    internal sealed class PortalTarget : IDisposable
    {
        public GlFramebuffer Framebuffer
        {
            get;
        }
        internal readonly GlRenderbuffer depth;
        public uint Texture
        {
            get;
        }
        /// <summary>View-projection, NDC rectangle and frame of the last image, for re-projecting it as a recursion fallback.</summary>
        public float4x4 ViewProjection;
        public float4 Rect;
        public int2 Origin;
        public float4 TextureRect;
        public int Frame = -1;
        public int Width
        {
            get;
        }
        public int Height
        {
            get;
        }
        public unsafe PortalTarget(int width, int height)
        {
            Width = width;
            Height = height;
            Span<GlFramebuffer> f = stackalloc GlFramebuffer[1];
            GenFramebuffers(f);
            Framebuffer = f[0];
            Span<GlRenderbuffer> d = stackalloc GlRenderbuffer[1];
            GenRenderbuffers(d);
            depth = d[0];
            Span<GlTexture> t = stackalloc GlTexture[1];
            GenTextures(t);
            Texture = t[0].Id;
            try
            {
                ActiveTexture(GL_TEXTURE0);
                BindTexture(GL_TEXTURE_2D, Texture);
                TexImage2D(GL_TEXTURE_2D, 0, (int)GL_RGBA8, width, height, 0, GL_RGBA, GL_UNSIGNED_BYTE, null);
                TexParameterFloat(GL_TEXTURE_2D, GL_TEXTURE_MIN_FILTER, (int)GL_NEAREST);
                TexParameterFloat(GL_TEXTURE_2D, GL_TEXTURE_MAG_FILTER, (int)GL_NEAREST);
                TexParameterFloat(GL_TEXTURE_2D, GL_TEXTURE_WRAP_S, (int)GL_CLAMP_TO_EDGE);
                TexParameterFloat(GL_TEXTURE_2D, GL_TEXTURE_WRAP_T, (int)GL_CLAMP_TO_EDGE);
                BindFramebuffer(GL_FRAMEBUFFER, Framebuffer);
                FramebufferTexture2D(GL_FRAMEBUFFER, GL_COLOR_ATTACHMENT0, GL_TEXTURE_2D, Texture, 0);
                BindRenderbuffer(GL_RENDERBUFFER, depth);
                RenderbufferStorage(GL_RENDERBUFFER, GL_DEPTH_COMPONENT24, width, height);
                FramebufferRenderbuffer(GL_FRAMEBUFFER, GL_DEPTH_ATTACHMENT, GL_RENDERBUFFER, depth);
                if (CheckFramebufferStatus(GL_FRAMEBUFFER) != GL_FRAMEBUFFER_COMPLETE)
                    throw new InvalidOperationException("Portal framebuffer is incomplete.");
            }
            catch { Dispose(); throw; }
            finally { BindFramebuffer(GL_FRAMEBUFFER, default); }
        }
        public void Dispose()
        {
            DeleteFramebuffers([Framebuffer]);
            DeleteRenderbuffers([depth]);
            DeleteTextures([new GlTexture(Texture)]);
        }
    }
    internal readonly Dictionary<(int ViewKey, string RiftId), PortalTarget> portalTargets = [];
    internal int portalViewCount, portalFrame, portalViewKey;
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
                        BakedLighting = scene.BakedLighting,
                        Entity = surface.Entity,
                        Clockwise = surface.Clockwise,
                        DoubleSided = surface.DoubleSided,
                        VertexOpacity = surface.VertexOpacity
                    });
                foreach (var group in surfaces.Where(s => s.Chunks == null).GroupBy(s =>
                {
                    var batch = assets?.BlendFor(s.Material) is null or MaterialBlend.Opaque && BatchEligible(scene, s, staticEntities);
                    var cell = default((int X, int Y, int Z));
                    if (batch && !staticCells.TryGetValue(s.Entity!, out cell))
                        staticCells.Add(s.Entity!, cell = BatchCell(s));
                    return (Material: s.Material.ToLowerInvariant(), Entity: batch ? null : s.Entity, s.Clockwise, s.DoubleSided,
                        Cell: cell, Batched: batch);
                }))
                {
                    var vertices = Flatten(group.ToArray());
                    var morph = group.Any(s => s.RiftMorph != null) ? group.SelectMany(s => s.Indices.Select(i =>
                        s.RiftMorph is { } deltas && i < deltas.Length ? deltas[(int)i] : float3.Zero)).ToArray() : null;
                    next.Add(new(this, vertices, group.Key.Material, assets?.BlendFor(group.Key.Material) is null or MaterialBlend.Opaque)
                    {
                        BakedLighting = scene.BakedLighting && group.First().Billboard == null,
                        Entity = group.Key.Entity,
                        Billboard = group.First().Billboard,
                        RiftRest = morph == null ? null : vertices,
                        RiftDeltas = morph,
                        Clockwise = group.Key.Clockwise,
                        DoubleSided = group.Key.DoubleSided,
                        BatchEntities = group.Key.Batched ? group.Select(s => s.Entity).OfType<string>().Distinct(StringComparer.Ordinal).ToArray() : null
                    });
                }
            }
        }
        catch { foreach (var mesh in next) mesh.Dispose(); throw; }
        return next;
    }
    /// <summary>Camera overrides for a portal view: its world-to-view matrix (may mirror), the narrowed culling
    /// view-projection, the projection the sky is unprojected with, and an optional sky material.</summary>
    internal void DrawScene(IRenderWorld world, float3 eye, float3 forward, float3 up, float4x4 projection, float alpha, int2 size, float4 clip, bool grid = false, ScenePass? pass = null)
    {
        UpdateMapDrawLists();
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
        EnsureShadingModel();
        float4x4 view = pass?.View ?? float4x4.CreateLookAt(eye, eye + forward, up);
        fog = Fog(world);
        if (!WireframeView)
            DrawSkybox(world, eye, view, pass?.SkyProjection ?? projection, pass?.Sky);
        worldProgram.Use();
        WorldUniform(Uniform("uClipPlane"), new float4(clip.X, clip.Y, clip.Z, clip.W));
        WorldUniform(Uniform("uViewport"), new float2(size.X, size.Y));
        var portalOrigin = currentPortalView?.Target?.Origin ?? int2.Zero;
        WorldUniform(Uniform("uPortalOrigin"), new float2(portalOrigin.X, portalOrigin.Y));
        WorldUniform(Uniform("uTime"), (float)visualClock.Elapsed.TotalSeconds);
        WorldUniform(Uniform("uCube"), 2);
        WorldUniform(Uniform("uPortal"), 3);
        WorldUniform(Uniform("uViewmodel"), 0);
        WorldUniform(Uniform("uPostProcessHdr"), renderingPostWorld ? 1 : 0);
        float4x4 viewProjection = view * projection;
        var frustum = new ViewFrustum(pass?.CullViewProjection ?? viewProjection);
        chunkLodView = ChunkLodView.From(eye, projection, size.Y, TerrainLodPixelError);
        // The main view and each portal or mirror view render their own map; reflection probes reuse the last one.
        // Drawn before the rest of the view's uniforms are set, so casters' per-draw state cannot leak into the view.
        // Cascades fit the view's ordinary projection: a portal view's oblique one (near plane on the exit) can stretch a
        // cascade over the whole map, so it culls nothing.
        if (pass == null || currentPortalView != null && !bakingReflections)
            RenderSunShadows(world, alpha, eye, forward, view, pass?.SkyProjection ?? projection, clip, size);
        Matrix("uViewProjection", viewProjection);
        WorldUniform(Uniform("uEye"), (eye));
        WorldUniform(Uniform("uForward"), (forward));
        WorldUniform(Uniform("uLighting"), Lighting ? 1 : 0);
        WorldUniform(Uniform("uHeadlamp"), 0);
        WorldUniform(Uniform("uAmbient"), Ambient);
        WorldUniform(Uniform("uExposure"), Exposure);
        WorldUniform(Uniform("uAlbedo"), 0);
        ActiveTexture(GL_TEXTURE0);
        WorldUniform(Uniform("uLightmap"), 1);
        WorldUniform(Uniform("uHasLightmap"), lightmapTexture != 0 ? 1 : 0);
        ActiveTexture(GL_TEXTURE1);
        BindTexture(GL_TEXTURE_2D, lightmapTexture);
        ActiveTexture(GL_TEXTURE0);
        Matrix("uModel", float4x4.Identity);
        WorldUniform(Uniform("uTint"), new float3(1));
        WorldUniform(Uniform("uBlendMode"), 0);
        WorldUniform(Uniform("uFabricationProgress"), 1f);
        ApplyGameLighting(world);
        ApplySun(world);
        ApplyLights(world, eye);
        ApplyFog();
        ApplyShadingModel();
        ApplyReflections();
        float3 billboardEye = hasRuntimePreviewCamera ? runtimePreviewCameraEye : eye;
        float3 billboardForward = hasRuntimePreviewCamera ? runtimePreviewCameraForward : forward;
        BeginGameSurfaces(world);
        // Deferred shading: opaque level geometry goes to the G-buffer and is lit in one pass; the rest stays forward.
        var deferred = BeginDeferredGeometry(pass);
        // A wireframe view draws the world's geometry passes as triangle edges; full-screen passes stay filled.
        WireframeEdges(true);
        foreach (var mesh in opaqueDrawOrder)
            DrawOpaqueMapMesh(mesh, world, alpha, billboardEye, billboardForward, frustum);
        WireframeEdges(false);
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
        FlushPortalQueries(viewProjection);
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
        Enable(GlCapability.Blend);
        BlendFunc(GL_SRC_ALPHA, GL_ONE_MINUS_SRC_ALPHA);
        if (AuthoringCamera != null) Disable(GlCapability.DepthTest);
        else Enable(GlCapability.DepthTest);
        DepthMask(false);
        hudProgram.Use();
        hudVao.Bind();
        hudBuffer.Bind(GlBindTarget.ArrayBuffer);
        BufferData<HudVertex>(GlBindTarget.ArrayBuffer, CollectionsMarshal.AsSpan(vertices), GlBufferUsage.StreamDraw);
        DrawArrays(GlTopology.Lines, vertices.Count);
        DepthMask(true);
        Enable(GlCapability.DepthTest);
        Disable(GlCapability.Blend);
        worldProgram.Use();
    }
    internal void DrawLevelBoundary(BoundaryVisual boundary, float3 eye, float time, float4 clip, float4x4 viewProjection)
    {
        if (boundary.Radius <= 0 || boundary.CloudScale <= 0)
            return;
        levelBoundaryMesh ??= new(this,
        [
            new(new(-1,0,-1),float3.UnitY,new(0,0),float3.One),
            new(new(-1,0, 1),float3.UnitY,new(0,1),float3.One),
            new(new( 1,0, 1),float3.UnitY,new(1,1),float3.One),
            new(new(-1,0,-1),float3.UnitY,new(0,0),float3.One),
            new(new( 1,0, 1),float3.UnitY,new(1,1),float3.One),
            new(new( 1,0,-1),float3.UnitY,new(1,0),float3.One)
        ], "runtime/level-boundary");

        levelBoundaryProgram.Use();
        levelBoundaryProgram.Uniform(LevelBoundaryUniform("uConsumptionPass"), 0);
        levelBoundaryProgram.Uniform(LevelBoundaryUniform("uStyle"), (int)boundary.Style);
        levelBoundaryProgram.Uniform(LevelBoundaryUniform("uViewProjection"), (viewProjection));
        levelBoundaryProgram.Uniform(LevelBoundaryUniform("uCenterHeightRadius"), new float4(eye.X, boundary.Height, eye.Z, boundary.Radius));
        levelBoundaryProgram.Uniform(LevelBoundaryUniform("uCloudMotion"), new float4(boundary.CloudScale, boundary.DriftSpeed, time, MathF.Max(1, boundary.Radius)));
        levelBoundaryProgram.Uniform(LevelBoundaryUniform("uColor"), new float3(boundary.Color.X, boundary.Color.Y, boundary.Color.Z));
        levelBoundaryProgram.Uniform(LevelBoundaryUniform("uEyePosition"), new float3(eye.X, eye.Y, eye.Z));
        levelBoundaryProgram.Uniform(LevelBoundaryUniform("uClipPlane"), new float4(clip.X, clip.Y, clip.Z, clip.W));
        Enable(GlCapability.DepthTest);
        Enable(GlCapability.Blend);
        BlendFunc(GL_SRC_ALPHA, GL_ONE_MINUS_SRC_ALPHA);
        Disable(GlCapability.CullFace);
        DepthMask(false);
        levelBoundaryMesh.Draw();
        DepthMask(true);
        Disable(GlCapability.Blend);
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
        if (!ReferenceEquals(map, lightMap) || lightCandidates.Any(candidate => Detached(candidate.Component, map?.GameData)))
        {
            lightMap = map;
            lightCandidates = map?.GameData == null ? [] : map.GameData.Descendants("entity")
                .SelectMany(e => e.Children("component").Where(c => (string?)c.Property("type") == "Engine.Light" && (bool?)c.Property("enabled") != false)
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
                var light = ComponentDocument.Load<Light>(component);
                if (light.Kind is not (LightKind.Point or LightKind.Spot) || light.Intensity <= 0 || light.Range <= 0)
                    continue;
                if (state != null ? !state.Visible(id) : entity.AncestorsAndSelf("entity").Any(e => (bool?)e.Property("active") == false))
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
                visibleLights.Add((distance, new(position, light.Range), new(colour, spot ? MathF.Cos(half) : -2),
                    new(shine, spot ? MathF.Cos(half * .75f) : 1), -1));
            }
        if (limit > 0 && state != null)
            AddPortalLights(state, eye);
        visibleLights.Sort((a, b) => a.Distance.CompareTo(b.Distance));
        // The nearest lights, at most MaxPortalLights of them through portals; plain lights first, then portal lights.
        uploadedLights.Clear();
        var portals = 0;
        foreach (var (_, placement, colour, spot, portal) in visibleLights)
        {
            if (uploadedLights.Count >= limit)
                break;
            if (portal >= 0 && portals >= MaxPortalLights)
                continue;
            if (portal >= 0)
                portals++;
            uploadedLights.Add((placement, colour, spot, portal));
        }
        // Stable: keeps nearest-first order within each group.
        var ordered = uploadedLights.Where(l => l.Portal < 0).Concat(uploadedLights.Where(l => l.Portal >= 0)).ToArray();
        var count = ordered.Length;
        var portalStart = count - portals;
        WorldUniform(Uniform("uLightCount"), count);
        WorldUniform(Uniform("uPortalLightStart"), portalStart);
        for (var i = 0; i < count; i++)
        {
            var (placement, colour, spot, portal) = ordered[i];
            WorldUniform(Uniform(lightNames[i * 3]), new float4((placement.XYZ), placement.W));
            WorldUniform(Uniform(lightNames[i * 3 + 1]), colour);
            WorldUniform(Uniform(lightNames[i * 3 + 2]), new float4((spot.XYZ), spot.W));
            if (portal < 0)
                continue;
            var (plane, opening, across) = portalOpenings[portal];
            var slot = (i - portalStart) * 3;
            WorldUniform(Uniform(portalLightNames[slot]), plane);
            WorldUniform(Uniform(portalLightNames[slot + 1]), opening);
            WorldUniform(Uniform(portalLightNames[slot + 2]), across);
        }
    }
    /// <summary>Largest on-screen error, in pixels, that chunked terrain may show at reduced detail. Zero draws full detail.</summary>
    internal float TerrainLodPixelError = 1.5f;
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
        Enable(GlCapability.Blend);
        BlendFunc(GL_SRC_ALPHA, GL_ONE_MINUS_SRC_ALPHA);
        DepthMask(false);
        Enable(GlCapability.DepthTest);
        hudProgram.Use();
        sceneGridVao.Bind();
        DrawArrays(GlTopology.Lines, sceneGridVertexCount);
        // Leave the bindings the shared HUD path expects.
        hudVao.Bind();
        hudBuffer.Bind(GlBindTarget.ArrayBuffer);
        DepthMask(true);
        Disable(GlCapability.Blend);
        worldProgram.Use();
    }
    internal void DrawRuntimeScenePreview()
    {
        foreach (var item in runtimePreviewVisuals)
        {
            if (!item.Active)
                continue;
            if (item.IsEnemy)
            {
                var rotation = item.RotationText is { } rotationText ? GameAssetCatalog.Matrix(rotationText) : float4x4.CreateRotationY(-item.Yaw);
                var transform = rotation * float4x4.CreateTranslation(item.Position);
                var prefab = item.PrefabId;
                bool sourceEnemy = prefab != null;
                if (prefab != null && gameAssets != null)
                {
                    var visual = SourceModel(prefab);
                    var animation = item.Animation ?? "";
                    var clip = animation.Length > 0 ? visual.Model.FindClip(animation) : visual.Model.FindClip("idle", "fly", "walk");
                    visual.Model.SpriteTime = item.AnimationTime;
                    if (item.EyeAimBonePath is { Length: > 0 } eyeAimBonePath
                        && !PoseEyeball(visual.Model, item.AimDirection, item.Yaw, eyeAimBonePath))
                        throw new InvalidDataException($"Enemy prefab '{prefab}' is missing its configured eye aim bone '{eyeAimBonePath}' or a wing child.");
                    var computePreview = SampleGpuVisual(visual, clip, item.AnimationTime);
                    float4x4 rootInverse = float4x4.Identity;
                    if (sourceEnemy && item.IsBoss && !float4x4.Invert(visual.Model.RootTransform, out rootInverse))
                        rootInverse = float4x4.Identity;
                    var modelWorld = sourceEnemy
                        ? rootInverse * float4x4.CreateScale(item.Scale) * float4x4.CreateTranslation(-item.CenterOffset) * transform
                        : (item.Dead ? float4x4.CreateScale(1, .15f, 1) : float4x4.Identity) * float4x4.CreateTranslation(0, -.9f, 0) * transform;
                    Matrix("uModel", modelWorld);
                    WorldUniform(Uniform("uTint"), new float3(item.HitFlash ? 1.6f : item.Dead && !sourceEnemy ? .4f : 1));
                    DrawSourceVisual(visual, true, null, null, computeSkin: computePreview);
                }
                else
                {
                    ApplyGameMaterial(defaultMaterial);
                    Matrix("uModel", (item.Dead ? float4x4.CreateScale(1, .15f, 1) : float4x4.Identity) * float4x4.CreateScale(.35f, .7f, .35f) * float4x4.CreateTranslation(0, .1f, 0) * transform);
                    WorldUniform(Uniform("uTint"), new float3(.65f, .35f, .2f) * (item.Dead ? .4f : 1));
                    DrawMesh(cube, 0);
                }
                continue;
            }
            if (item.PrefabId is { Length: > 0 } projectilePrefab && gameAssets != null)
            {
                var direction = item.Direction.LengthSquared() > .000001f ? float3.Normalize(item.Direction) : -float3.UnitZ;
                DrawSourceEffect(projectilePrefab, item.Position, direction, item.Age, item.Color);
            }
            else
            {
                ApplyGameMaterial(defaultMaterial);
                Matrix("uModel", float4x4.CreateScale(.07f) * float4x4.CreateTranslation(item.Position));
                WorldUniform(Uniform("uTint"), new float3(1, .5f, .08f) * item.Color);
                DrawMesh(cube, 0);
            }
        }
        if (runtimePreviewWeapon is { } weapon && gameAssets != null)
        {
            var visual = SourceModel(weapon.PrefabId);
            var computePreviewWeapon = SampleGpuVisual(visual, visual.Model.FindClip(weapon.Animation ?? ""), weapon.AnimationTime);
            Matrix("uModel", weapon.Transform);
            WorldUniform(Uniform("uTint"), new float3(1));
            DrawSourceVisual(visual, true, null, null, computeSkin: computePreviewWeapon);
        }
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
        WorldUniform(Uniform("uFabricationProgress"), .85f);
        Matrix("uFabricationSpace", inverse * float4x4.CreateScale(2));
        Matrix("uModel", transform);
        WorldUniform(Uniform("uTint"), new float3(.72f, .9f, 1));
        try
        {
            DrawSourceVisual(visual);
        }
        finally
        {
            WorldUniform(Uniform("uFabricationProgress"), 1f);
            WorldUniform(Uniform("uTint"), new float3(1));
            Matrix("uModel", float4x4.Identity);
        }
    }
    /// <summary>Draws the sky for a world-to-view matrix (its translation is ignored). A portal may override the sky material.</summary>
    internal void DrawSkybox(IRenderWorld world, float3 eye, float4x4 view, float4x4 projection, GameMaterial? overrideSky = null)
    {
        var roof = world.RoofSky;
        var sky = overrideSky?.Cube != null ? overrideSky : skyMaterial;
        var panorama = overrideSky?.Cube != null ? 0 : skyPanorama;
        var skyFog = SkyFog();
        // Without a sky the clear colour shows; sky fog still covers it.
        if (roof == null && sky?.Cube == null && panorama == 0 && skyFog.W <= 0)
            return;
        if (skyProgram.Id == 0)
        {
            skyProgram = Compile("sky");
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
        ActiveTexture(GL_TEXTURE0);
        BindTexture(GL_TEXTURE_CUBE_MAP, CubeTexture(sky?.Cube));
        ActiveTexture(GL_TEXTURE1);
        BindTexture(GL_TEXTURE_2D, panorama);
        ActiveTexture(GL_TEXTURE0);
        // The sky shader generates its triangle from gl_VertexID. Keep it away
        // from HUD attributes whose streaming buffer may still be empty.
        Disable(GlCapability.Blend);
        Disable(GlCapability.DepthTest);
        DepthMask(false);
        Disable(GlCapability.CullFace);
        skyVao.Bind();
        DrawArrays(GlTopology.Triangles, 3);
        DepthMask(true);
        Enable(GlCapability.DepthTest);
    }
    /// <summary>After the camera pass, redraws each opening depth-only against the finished depth buffer,
    /// so every occluder counts whatever order it was drawn in.</summary>
    internal void FlushPortalQueries(float4x4 viewProjection)
    {
        if (currentPortalView != null)
            return;
        // Queries belong to the one camera pass that follows RenderPortals. Later draws without
        // RenderPortals (previews, thumbnails) must not keep adding queries nothing will recycle.
        if (portalQueries != null && PortalOcclusionCulling && portalQueryDraws.Count > 0)
        {
            // Transparent and particle drawing may leave other programs or vertex modes active; reset to plain world meshes.
            worldProgram.Use();
            Matrix("uViewProjection", viewProjection);
            WorldUniform(Uniform("uClipPlane"), float4.Zero);
            WorldUniform(Uniform("uViewmodel"), 0);
            WorldUniform(Uniform("uParticleMode"), 0);
            WorldUniform(Uniform("uRigidInstances"), 0);
            WorldUniform(Uniform("uRigidPartBatch"), 0);
            ColorMask(false, false, false, false);
            DepthMask(false);
            DepthFunc(GlFunc.LessEqual);
            Disable(GlCapability.Blend);
            Disable(GlCapability.CullFace);
            WorldUniform(Uniform("uAlphaCutoff"), -1f);
            WorldUniform(Uniform("uPortalView"), 0);
            WorldUniform(Uniform("uSurfaceMode"), 0);
            WorldUniform(Uniform("uFabricationProgress"), 1f);
            WorldUniform(Uniform("uPickupHologram"), 0f);
            WorldUniform(Uniform("uPortalOcclusionQuery"), 1);
            foreach (var (rift, mesh, model) in portalQueryDraws)
            {
                Matrix("uModel", model);
                var query = BeginPortalQuery(rift);
                mesh.Draw();
                EndPortalQuery(query);
            }
            WorldUniform(Uniform("uPortalOcclusionQuery"), 0);
            DepthFunc(GlFunc.Less);
            DepthMask(true);
            ColorMask(true, true, true, true);
        }
        portalQueries = null;
        portalQueryDraws.Clear();
    }
    internal readonly List<HudVertex> debugGizmoVertices = [];
    internal GlProgram levelBoundaryProgram;
    internal GpuMesh? levelBoundaryMesh;
    internal int LevelBoundaryUniform(string name)
    {
        if (!levelBoundaryUniforms.TryGetValue(name, out var location))
            levelBoundaryUniforms[name] = location = levelBoundaryProgram.GetUniformLocation(U8.Get(name, stackalloc byte[256]));
        return location;
    }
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
    // Every scene draw (main view, each portal view, each reflection probe face) asks for the path; resolving it searched
    // the disk each time, about a millisecond a frame with a few rifts open. Re-resolved when the shader, the catalog or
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
    internal readonly List<(float Distance, float4 Placement, float4 Colour, float4 Spot, int Portal)> visibleLights = [];
    internal static readonly string[] lightNames = Enumerable.Range(0, RenderPipelineAsset.LightLimit * 3).Select(i => $"uLights[{i}]").ToArray();
    internal const int MaxPortalLights = 8;
    internal static readonly string[] portalLightNames = Enumerable.Range(0, MaxPortalLights * 3).Select(i => $"uPortalLights[{i}]").ToArray();
    // Each portal light's lit-side plane, opening centre and half width, and width axis and half height.
    internal readonly List<(float4 Plane, float4 Opening, float4 Across)> portalOpenings = [];
    internal readonly List<(float4 Placement, float4 Colour, float4 Spot, int Portal)> uploadedLights = [];
    /// <summary>
    /// Light bleeding through portals: each plain light near an open rift's pair, on the side that rift shows, is copied
    /// through the portal to behind the rift, so it shines out of the opening onto the rift's own side, as the view
    /// through it suggests. Dimmed while the rift opens or closes.
    /// </summary>
    internal void AddPortalLights(SceneRuntimeState state, float3 eye)
    {
        portalOpenings.Clear();
        var plain = visibleLights.Count;
        foreach (var rift in state.Portals)
        {
            if (rift.Mirror || rift.Pair is not { } pair || rift.Amount <= 0 || !state.Visible(rift.Id) || !state.Visible(pair.Id))
                continue;
            if (!float4x4.Invert(rift.ToPair, out float4x4 fromPair))
                continue;
            // The opening's rectangle on this rift: its surfaces' local bounds, or the rift's unit square.
            var low = rift.OpeningLocalMin ?? new float2(-.5f, -.5f);
            var high = rift.OpeningLocalMax ?? new float2(.5f, .5f);
            var centre = float3.Transform(new float3((low.X + high.X) * .5f, (low.Y + high.Y) * .5f, 0), rift.World);
            var right = float3.TransformNormal(float3.UnitX, rift.World);
            var up = float3.TransformNormal(float3.UnitY, rift.World);
            var halfWidth = (high.X - low.X) * .5f * right.Length();
            var halfHeight = (high.Y - low.Y) * .5f * up.Length();
            if (halfWidth <= 0 || halfHeight <= 0)
                continue;
            // The pair's opening is the same size as this one's, seen through the portal.
            var reach = MathF.Sqrt(halfWidth * halfWidth + halfHeight * halfHeight);
            for (var i = 0; i < plain; i++)
            {
                var (_, placement, colour, spot, _) = visibleLights[i];
                var position = placement.XYZ;
                var range = placement.W;
                // Only lights whose range reaches the pair's opening, on a side the rift shows.
                var height = float3.Dot(position - pair.Position, pair.Forward);
                if (MathF.Abs(height) >= range || float3.Distance(position, pair.Position) >= range + reach)
                    continue;
                if (height < 0 && !rift.TwoSided)
                    continue;
                var copy = float3.Transform(position, fromPair);
                // The lit side faces away from where the copy lands (behind the rift).
                var behind = float3.Dot(copy - rift.Position, rift.Forward);
                if (MathF.Abs(behind) < 1e-4f)
                    continue;
                var normal = (rift.Forward * -MathF.Sign(behind));
                var shine = float3.TransformNormal(spot.XYZ, fromPair);
                shine = shine.LengthSquared() > 1e-10f ? float3.Normalize(shine) : spot.XYZ;
                portalOpenings.Add((new float4(normal, -float3.Dot(normal, (rift.Position))),
                    new float4((centre), halfWidth), new float4((float3.Normalize(right)), halfHeight)));
                visibleLights.Add((float3.Distance(copy, eye) - range, new(copy, range), new(colour.XYZ * rift.Amount, colour.W),
                    new(shine, spot.W), portalOpenings.Count - 1));
            }
        }
    }
    internal GlVertexArray hudVao;
    internal GlBuffer hudBuffer;
    internal RuntimePreviewVisual[] runtimePreviewVisuals = [];
    internal RuntimePreviewWeapon? runtimePreviewWeapon;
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
        GlProgram nextWorld = default, nextHud = default, nextHurt = default, nextLevelBoundary = default;
        try
        {
            nextWorld = Compile("world", ShadingModelIncludes());
            nextHud = Compile("hud");
            nextHurt = Compile("hurt");
            nextLevelBoundary = Compile("level-boundary");
            if (worldProgram.Id != 0)
                worldProgram.Dispose();
            if (hudProgram.Id != 0)
                hudProgram.Dispose();
            if (hurtProgram.Id != 0)
                hurtProgram.Dispose();
            if (levelBoundaryProgram.Id != 0)
                levelBoundaryProgram.Dispose();
            worldProgram = nextWorld;
            hudProgram = nextHud;
            hurtProgram = nextHurt;
            levelBoundaryProgram = nextLevelBoundary;
            uniformLocations.Clear();
            levelBoundaryUniforms.Clear();
            ClearWorldUniforms();
            if (skyProgram.Id != 0)
            {
                skyProgram.Dispose();
                skyProgram = default;
            }
            if (postProgram.Id != 0)
                postProgram.Dispose();
            postProgram = default;
            postUniforms.Clear();
            DisposeOutlineProgram();
            postHistoryValid = false;
            ShadersReloaded();
            ShaderStatus = "Shaders compiled successfully.";
            return true;
        }
        catch (Exception e)
        {
            if (nextWorld.Id != 0)
                nextWorld.Dispose();
            if (nextHud.Id != 0)
                nextHud.Dispose();
            if (nextHurt.Id != 0)
                nextHurt.Dispose();
            if (nextLevelBoundary.Id != 0)
                nextLevelBoundary.Dispose();
            ShaderStatus = e.Message;
            return false;
        }
    }
    // The grid is ~36k pre-transformed vertices: rebuild and upload them only when the view changes, not every frame.
    internal GlVertexArray sceneGridVao;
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
            sceneGridBuffer = GenBuffer().Bind(GlBindTarget.ArrayBuffer);
            VertexAttribute(new(0, 4, (GlEnum)GL_FLOAT, GlScaling.Float, 32, 0));
            VertexAttribute(new(1, 3, (GlEnum)GL_FLOAT, GlScaling.Float, 32, 16));
            VertexAttribute(new(2, 1, (GlEnum)GL_FLOAT, GlScaling.Float, 32, 28));
            EnableVertexAttribArray(0);
            EnableVertexAttribArray(1);
            EnableVertexAttribArray(2);
        }
        else
            sceneGridVao.Bind();
        sceneGridBuffer.Bind(GlBindTarget.ArrayBuffer);
        BufferData<HudVertex>(GlBindTarget.ArrayBuffer, CollectionsMarshal.AsSpan(vertices), GlBufferUsage.DynamicDraw);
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
            ? preparedModel : GameModel.Load(gameAssets!, id);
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
    internal static bool PoseEyeball(GameModel model, float3 direction, float yaw, string eyeAimBonePath)
    {
        float4x4 aim = float4x4.CreateWorld(float3.Zero, direction, Math.Abs(direction.Y) > .999f ? float3.UnitZ : float3.UnitY);
        floatQuat rotation = floatQuat.CreateFromRotationMatrix(aim * float4x4.CreateRotationY(yaw));
        var pitch = Math.Clamp(MathF.Atan2(direction.Y, MathF.Sqrt(direction.X * direction.X + direction.Z * direction.Z)), -MathF.PI / 6, MathF.PI / 6);
        var wingRotation = floatQuat.CreateFromAxisAngle(float3.UnitX, pitch);
        var wings = eyeWingPaths.GetOrAdd(eyeAimBonePath, static path => (path + "/L.Wing", path + "/R.Wing"));
        return model.SetNativeNodeRotationByPath(eyeAimBonePath, rotation, affectChildren: false)
            && model.SetNativeNodeRotationByPath(wings.Left, wingRotation)
            && model.SetNativeNodeRotationByPath(wings.Right, wingRotation);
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
            if (material.Transparent && !material.ChainsawTeeth)
            {
                Enable(GlCapability.Blend);
                BlendFunc(GL_SRC_ALPHA, material.Additive ? GL_ONE : GL_ONE_MINUS_SRC_ALPHA);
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
                            skinningKernel!.Dispatch(skinPart, skinBuffers, part.Mesh);
                        outlineSkin = skinPart;
                        outlineSkinBuffers = skinBuffers;
                    }
                }
                else if (updatePose)
                    part.Mesh.UpdatePose(source.Vertices);
            }
            BindTexture(GL_TEXTURE_2D, texture);
            drawMesh.Draw();
            // Pixel outlines (enemies, pickups, the weapon and hands): the hull right after the part, in this part's pose.
            if (OutliningParts)
                DrawOutlineHull(drawMesh, material, outlineSkin, outlineSkinBuffers,
                    rigidPart ? visual.Rigid!.RestVertices[i] : source.Vertices, ownNormals: !ReferenceEquals(drawMesh, part.Mesh));
            if (material.Transparent)
            {
                DepthMask(true);
                Disable(GlCapability.Blend);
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
    internal void DrawSourceEffect(string prefab, float3 position, float3 forward, float time, float3? tint = null)
    {
        var visual = SourceModel(prefab);
        var animated = visual.Model.Clips.Count > 0;
        // Rigid projectiles share their uploaded mesh; only their world matrix changes.
        if (animated)
            visual.Model.Sample(visual.Model.FindClip("idle"), time);
        float4x4.Invert(visual.Model.RootTransform, out float4x4 inverse);
        float3 up = Math.Abs(forward.Y) > .99f ? float3.UnitX : float3.UnitY;
        Matrix("uModel", inverse * float4x4.CreateScale(visual.Model.RootScale) * float4x4.CreateWorld(position, forward, up));
        float3 color = tint ?? float3.One;
        WorldUniform(Uniform("uTint"), new float3(color.X, color.Y, color.Z));
        DrawSourceVisual(visual, materialOverride: null, updatePose: animated);
    }
    internal GameMaterial? skyMaterial;
    internal GlProgram skyProgram;
    internal SkyUniformLocations skyUniforms;
    internal GlVertexArray skyVao;
    internal uint skyPanorama;
    /// <summary>Skip portal views whose openings drew no pixels in the previous camera pass.</summary>
    public bool PortalOcclusionCulling { get; set; } = true;
    internal GlQuery BeginPortalQuery(PortalRift rift)
    {
        if (portalQueries == null || !PortalOcclusionCulling)
            return default;
        if (!freePortalQueries.TryPop(out var query))
        {
            Span<GlQuery> created = stackalloc GlQuery[1];
            GenQueries(created);
            query = created[0];
        }
        if (!portalQueries.Issued.TryGetValue(rift.Id, out var list))
            portalQueries.Issued[rift.Id] = list = [];
        list.Add(query);
        portalQueries.Pending = true;
        BeginQuery((GlEnum)AnySamplesPassed, query);
        return query;
    }
    internal static void EndPortalQuery(GlQuery query)
    {
        if (query.Id != 0)
            EndQuery((GlEnum)AnySamplesPassed);
    }
    internal readonly record struct RuntimePreviewVisual(
        bool IsEnemy, bool Active, string? PrefabId, float3 Position, float3 Direction, float Yaw, string? RotationText,
        float3 Scale, float3 CenterOffset, string? Animation, float AnimationTime, float Age, float3 Color, bool HitFlash, bool IsBoss, bool Dead,
        string? EyeAimBonePath, float3 AimDirection);
    internal readonly record struct RuntimePreviewWeapon(string PrefabId, float4x4 Transform, string? Animation, float AnimationTime);
    internal readonly record struct SkyUniformLocations(
        int InverseViewProjection, int RoofSky, int HasSky, int RoofColor, int RoofBackground,
        int RoofSettings, int RoofEye, int RoofOpacity, int Atlas, int Panorama,
        int UsePanorama, int Rotation, int Tint, int FogSky, int WeatherShade, int WeatherFlash);
    internal readonly Dictionary<string, int> levelBoundaryUniforms = new(StringComparer.Ordinal);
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
    internal IReadOnlyDictionary<string, string>? ShadingModelIncludes() => compiledShadingModel.Length == 0
        ? null : new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["shading-model.glsl"] = compiledShadingModel };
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
    internal GlBuffer sceneGridBuffer;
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
    internal static readonly System.Collections.Concurrent.ConcurrentDictionary<string, (string Left, string Right)> eyeWingPaths = new(StringComparer.Ordinal);
    internal const uint AnySamplesPassed = 0x8C2F, QueryResult = 0x8866, QueryResultAvailable = 0x8867;
    internal readonly Stack<GlQuery> freePortalQueries = new();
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
        drawCalls = 0;
        PoseUploads = 0;
        UniformUploads = 0;
        ParticleInstanceDrawCalls = 0;
        ParticleInstanceCount = 0;
        ClearWorldUniforms();
    }
    internal void DrawLoadingFrame(int2 size)
    {
        BindFramebuffer(GL_FRAMEBUFFER, default);
        Viewport(0, 0, size.X, size.Y);
        Disable(GlCapability.ScissorTest);
        Disable(GlCapability.Blend);
        Disable(GlCapability.CullFace);
        Enable(GlCapability.DepthTest);
        ClearColor(new float4(0.035f, 0.045f, 0.065f, 1));
        Clear(GlClearBit.Color | GlClearBit.Depth);
    }
    public int Quality { get; set; } = 2;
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
            DeleteTextures([new GlTexture(overrideTexture)]);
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
        BindFramebuffer(GL_READ_FRAMEBUFFER, default);
        fixed (byte* p = pixels)
            ReadPixels(0, 0, size.X, size.Y, GL_RGBA, GL_UNSIGNED_BYTE, p);
        BindFramebuffer(GL_FRAMEBUFFER, default);
        return pixels;
    }
    public unsafe void VerifyFrame(int2 size)
    {
        var pixels = new byte[size.X * size.Y * 4];
        fixed (byte* p = pixels)
            ReadPixels(0, 0, size.X, size.Y, GL_RGBA, GL_UNSIGNED_BYTE, p);
        var error = GetError();
        if ((uint)error != GL_NO_ERROR)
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
        runtimePreviewVisuals = [];
        runtimePreviewWeapon = null;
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
        if (scene?.Lightmaps is { } atlas)
            lightmapTexture = Upload(new(atlas.Width, atlas.Height, atlas.Pixels), mipmaps: false);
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
            DeleteTextures([new GlTexture(lightmapTexture)]);
            lightmapTexture = 0;
        }
        foreach (var texture in textures.Values)
            DeleteTextures([new GlTexture(texture)]);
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
            BindTexture(GL_TEXTURE_2D, fakeShadowTexture);
            TexParameterFloat(GL_TEXTURE_2D, GL_TEXTURE_MIN_FILTER, (int)GL_LINEAR);
            TexParameterFloat(GL_TEXTURE_2D, GL_TEXTURE_MAG_FILTER, (int)GL_LINEAR);
            TexParameterFloat(GL_TEXTURE_2D, GL_TEXTURE_WRAP_S, (int)GL_CLAMP_TO_EDGE);
            TexParameterFloat(GL_TEXTURE_2D, GL_TEXTURE_WRAP_T, (int)GL_CLAMP_TO_EDGE);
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
                DeleteTextures([new GlTexture(fakeShadowTexture)]);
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
            DeleteTextures([new GlTexture(fakeShadowTexture)]);
        fakeShadowTexture = 0;
    }
    internal void ClearSourceVisuals()
    {
        ClearGameVisuals();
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
                DeleteTextures([new GlTexture(texture)]);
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
