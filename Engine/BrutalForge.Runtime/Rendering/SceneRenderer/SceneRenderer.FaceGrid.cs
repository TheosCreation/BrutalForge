using System.Runtime.InteropServices;
using Brutal.Numerics;
using Brutal.OpenGlApi;
using BrutalForge.Runtime.Scenes;
using BrutalForge.Runtime.Text;
using static Brutal.OpenGlApi.OpenGl;

namespace BrutalForge.Runtime.Rendering;

/// <summary>
/// The editor's grid on brush faces (<see cref="MapSurface.Brush"/>), drawn over editor scene views like TrenchBroom's
/// 3D grid: <c>editor-face-grid.glsl</c> lines up with the world grid on the plane across each face's main axis.
/// </summary>
public sealed partial class SceneRenderer
{
    /// <summary>World units between face grid lines in editor scene views (the snap step); 0 hides the grid.</summary>
    public float FaceGridSize { get; set; }
    /// <summary>Major face grid lines fall every this many world units, or on every line when the grid is coarser.</summary>
    public const float FaceGridMajorSpacing = 2;
    /// <summary>Face grid opacity, like TrenchBroom's grid alpha preference (0-1, default 0.5 as there).</summary>
    public float FaceGridOpacity { get; set; } = .5f;
    internal readonly RenderTarget faceGridScene = new();

    [StructLayout(LayoutKind.Sequential)]
    internal readonly record struct FaceGridVertex(float3 Position, float3 Normal);
    internal GlProgram faceGridProgram;
    internal bool faceGridProgramFailed;
    internal GlVertexArray faceGridVao;
    internal GlBuffer faceGridBuffer;
    internal int faceGridVertexCount;
    internal bool faceGridDirty = true;
    internal SceneGeometry? faceGridMap;
    internal readonly List<FaceGridVertex> faceGridVertices = [];
    internal readonly Dictionary<string, int> faceGridUniforms = new(StringComparer.Ordinal);

    /// <summary>The map's surfaces changed in place (editor edits): caches built from their triangles are rebuilt.</summary>
    internal void InvalidateEditorGeometry()
    {
        selectionEdges.Clear();
        faceGridDirty = true;
    }

    /// <summary>
    /// Draws the face grid over the brush faces of the view just rendered into <paramref name="target"/>: depth tested against
    /// it, never written. A blurred copy of the view picks each line's colour from the surface around it.
    /// </summary>
    internal void DrawFaceGrid(RenderCamera camera, float4x4 projection, RenderTarget target, int2 size)
    {
        var spacing = FaceGridSize;
        if (!float.IsFinite(spacing) || spacing <= 0 || selectionMap == null || !EnsureFaceGridProgram())
            return;
        if (faceGridDirty || !ReferenceEquals(faceGridMap, selectionMap))
            BuildFaceGrid(selectionMap);
        if (faceGridVertexCount == 0)
            return;
        float4x4 viewProjection = float4x4.CreateLookAt(camera.Eye, camera.Eye + camera.Forward, camera.Up) * projection;
        faceGridScene.Resize(size.X, size.Y);
        BindFramebuffer(GL_READ_FRAMEBUFFER, target.Framebuffer);
        BindFramebuffer(GL_DRAW_FRAMEBUFFER, faceGridScene.Framebuffer);
        BlitFramebuffer(0, 0, size.X, size.Y, 0, 0, size.X, size.Y, GL_COLOR_BUFFER_BIT, GL_NEAREST);
        BindFramebuffer(GL_FRAMEBUFFER, target.Framebuffer);
        Viewport(0, 0, size.X, size.Y);
        ActiveTexture(GL_TEXTURE0);
        BindTexture(GL_TEXTURE_2D, faceGridScene.Texture.Id);
        // The shader reads a coarse mip level: the view blurred, so each line's colour follows the surface, not its texels.
        GenerateMipmap(GL_TEXTURE_2D);
        TexParameterFloat(GL_TEXTURE_2D, GL_TEXTURE_MIN_FILTER, (int)GL_LINEAR_MIPMAP_LINEAR);
        faceGridProgram.Use();
        faceGridProgram.Uniform(FaceGridUniform("uScene"), 0);
        faceGridProgram.Uniform(FaceGridUniform("uViewSize"), new float2(size.X, size.Y));
        faceGridProgram.Uniform(FaceGridUniform("uViewProjection"), viewProjection);
        faceGridProgram.Uniform(FaceGridUniform("uGridSize"), spacing);
        faceGridProgram.Uniform(FaceGridUniform("uMajorSize"), Math.Max(FaceGridMajorSpacing, spacing));
        faceGridProgram.Uniform(FaceGridUniform("uEye"), camera.Eye);
        faceGridProgram.Uniform(FaceGridUniform("uOpacity"), Math.Clamp(FaceGridOpacity, 0, 1));
        Enable(GlCapability.DepthTest);
        DepthFunc(GlFunc.LessEqual);
        DepthMask(false);
        Disable(GlCapability.CullFace);
        Enable(GlCapability.Blend);
        BlendFunc(GL_SRC_ALPHA, GL_ONE_MINUS_SRC_ALPHA);
        // Pull the grid onto the face it lies on: it is the same geometry, so it must win the depth test against it.
        Enable(GlCapability.PolygonOffsetFill);
        PolygonOffset(-1, -2);
        faceGridVao.Bind();
        DrawArrays(GlTopology.Triangles, faceGridVertexCount);
        PolygonOffset(0, 0);
        Disable(GlCapability.PolygonOffsetFill);
        Disable(GlCapability.Blend);
        DepthMask(true);
        DepthFunc(GlFunc.Less);
        hudVao.Bind();
        hudBuffer.Bind(GlBindTarget.ArrayBuffer);
        worldProgram.Use();
    }

    private void BuildFaceGrid(SceneGeometry map)
    {
        faceGridMap = map;
        faceGridDirty = false;
        faceGridVertices.Clear();
        foreach (var surface in map.AllSurfaces)
        {
            if (!surface.Brush)
                continue;
            var vertices = surface.Vertices;
            var indices = surface.Indices;
            for (var i = 0; i + 2 < indices.Length; i += 3)
            {
                var a = vertices[indices[i]].Position;
                var b = vertices[indices[i + 1]].Position;
                var c = vertices[indices[i + 2]].Position;
                float3 normal = float3.Cross(b - a, c - a);
                if (normal.LengthSquared() < 1e-12f)
                    continue;
                normal = float3.Normalize(normal);
                faceGridVertices.Add(new(a, normal));
                faceGridVertices.Add(new(b, normal));
                faceGridVertices.Add(new(c, normal));
            }
        }
        faceGridVertexCount = faceGridVertices.Count;
        if (faceGridVao.Id == 0)
        {
            faceGridVao = GenVertexArray().Bind();
            faceGridBuffer = GenBuffer().Bind(GlBindTarget.ArrayBuffer);
            VertexAttribute(new(0, 3, (GlEnum)GL_FLOAT, GlScaling.Float, 24, 0));
            VertexAttribute(new(1, 3, (GlEnum)GL_FLOAT, GlScaling.Float, 24, 12));
            EnableVertexAttribArray(0);
            EnableVertexAttribArray(1);
        }
        else
            faceGridVao.Bind();
        faceGridBuffer.Bind(GlBindTarget.ArrayBuffer);
        BufferData<FaceGridVertex>(GlBindTarget.ArrayBuffer, CollectionsMarshal.AsSpan(faceGridVertices), GlBufferUsage.StaticDraw);
        hudVao.Bind();
        hudBuffer.Bind(GlBindTarget.ArrayBuffer);
    }

    private bool EnsureFaceGridProgram()
    {
        if (faceGridProgram.Id != 0)
            return true;
        if (faceGridProgramFailed)
            return false;
        try
        {
            var source = Path.Combine(EnginePaths.Shaders, "editor-face-grid.glsl");
            using var vertex = CreateShader(GlShaderType.Vertex);
            vertex.SetSource(ShaderSourceLoader.ReadFile(source, ShaderStage.Vertex)).Compile();
            using var fragment = CreateShader(GlShaderType.Fragment);
            fragment.SetSource(ShaderSourceLoader.ReadFile(source, ShaderStage.Fragment)).Compile();
            var program = CreateProgram();
            try
            {
                faceGridProgram = program.Attach(vertex).Attach(fragment).Link();
            }
            catch { program.Dispose(); throw; }
            faceGridUniforms.Clear();
            return true;
        }
        catch (Exception error)
        {
            // A broken editor overlay must never stop the scene view from drawing.
            faceGridProgramFailed = true;
            Logging.DebugConsole.Renderer.Warning($"Editor face grid shader failed: {error.Message}");
            return false;
        }
    }

    private int FaceGridUniform(string name)
    {
        if (!faceGridUniforms.TryGetValue(name, out var location))
            faceGridUniforms[name] = location = faceGridProgram.GetUniformLocation(U8.Get(name, stackalloc byte[256]));
        return location;
    }

    private void DisposeFaceGrid()
    {
        if (faceGridVao.Id != 0)
        {
            DeleteBuffers([faceGridBuffer]);
            DeleteVertexArrays([faceGridVao]);
            faceGridVao = default;
        }
        if (faceGridProgram.Id != 0)
            faceGridProgram.Dispose();
        faceGridProgram = default;
        faceGridScene.Dispose();
    }
}
