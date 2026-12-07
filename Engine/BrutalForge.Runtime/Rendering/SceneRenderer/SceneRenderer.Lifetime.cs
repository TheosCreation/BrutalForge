using System.Runtime.InteropServices;
using Brutal.GlfwApi;
using Brutal.Numerics;
using BrutalForge.Graphics;
using BrutalForge.Runtime.Assets;
using BrutalForge.Runtime.Documents;
using BrutalForge.Runtime.Physics;
using BrutalForge.Runtime.Scenes;
using static BrutalForge.Graphics.Gpu;
namespace BrutalForge.Runtime.Rendering;

public sealed partial class SceneRenderer : IDisposable
{
    private readonly SceneRenderFeature[] features;
    /// <summary>The bundled game's asset folder, whose catalog draws prefabs when a scene has none.</summary>
    public static Func<string> BundledAssetRoot { get; set; } = () => "";

    /// <summary>Poses rigid animated models on the GPU side of the pose cache.</summary>
    internal bool RigidAnimation = true;
    internal int SkinningDispatches => skinningKernel?.Dispatches ?? 0;
    internal int PreparedVisualCount => sourceVisuals.Count;

    /// <summary>The renderer's feature of a type.</summary>
    internal T Feature<T>() where T : SceneRenderFeature => features.OfType<T>().First();

    /// <summary>Creates the renderer for the current GL context, with the game's features in the order they draw.</summary>
    public unsafe SceneRenderer(IEnumerable<Func<SceneRenderer, SceneRenderFeature>> features)
    {
        if (Gpu.Backend == GraphicsBackend.OpenGl && !GlesCompatibility.Load())
            throw new InvalidOperationException("Failed to load OpenGL.");
        if (!ReloadShaders())
            throw new InvalidOperationException(ShaderStatus);
        hudVao = GenVertexArray().Bind();
        hudBuffer = GenBuffer().Bind(BufferTarget.Vertex);
        VertexAttribute(new(0, 4, PixelType.Float, AttributeScaling.Float, 32, 0));
        VertexAttribute(new(1, 3, PixelType.Float, AttributeScaling.Float, 32, 16));
        VertexAttribute(new(2, 1, PixelType.Float, AttributeScaling.Float, 32, 28));
        EnableVertexAttribArray(0);
        EnableVertexAttribArray(1);
        EnableVertexAttribArray(2);
        cube = new(this, PrimitiveMeshes.Cube(), "builtin/checker");
        checker = Upload(TextureImage.Checker());
        var bundledPath = BundledAssetRoot();
        bundledGameAssets = File.Exists(Path.Combine(bundledPath, "assets.json")) ? new GameAssetCatalog(bundledPath) : null;
        gameAssets = bundledGameAssets;
        this.features = [.. features.Select(create => create(this))];
    }

    public void Dispose()
    {
        particleSort.Dispose();
        sceneViewTarget.Dispose();
        gameViewTarget.Dispose();
        qualityTarget.Dispose();
        worldPostTarget.Dispose();
        foreach (var target in bloomTargets)
            target.Dispose();
        if (bloomProgram.Id != 0)
            bloomProgram.Dispose();
        DisposeShadows();
        DisposeReflections();
        CancelAmbientOcclusionBake();
        gBuffer.Dispose();
        postProgram.Dispose();
        if (depthCopyProgram.Id != 0)
            depthCopyProgram.Dispose();
        if (postVao.Id != 0)
            DeleteVertexArrays([postVao]);
        DisposeSourceEnvironment();
        skinningKernel?.Dispose();
        ClearPreviewSkins();
        ClearSourceVisuals();
        foreach (var mesh in mapMeshes)
            mesh.Dispose();
        DisposeShadowCasterBatches();
        DisposeBillboardLodCells();
        DisposeGpuDriven();
        DisposeLightClusters();
        cube.Dispose();
        ClearFakeShadow();
        ClearMaterialTextures();
        DeleteTextures([new GpuTexture(checker)]);
        if (overrideTexture != 0)
            DeleteTextures([new GpuTexture(overrideTexture)]);
        DeleteBuffers([hudBuffer]);
        DeleteVertexArrays([hudVao]);
        if (sceneGridVao.Id != 0)
        {
            DeleteBuffers([sceneGridBuffer]);
            DeleteVertexArrays([sceneGridVao]);
        }
        DisposeFaceGrid();
        DisposeWorldVariants();
        hudProgram.Dispose();
        foreach (var feature in features)
            feature.Dispose();
    }
}
