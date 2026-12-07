using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Brutal.GlfwApi;
using BrutalForge.Graphics;
using Brutal.TextureApi;
using BrutalForge.Runtime.Assets;
using BrutalForge.Runtime.Diagnostics;
using BrutalForge.Runtime.Documents;
using BrutalForge.Runtime.Logging;
using BrutalForge.Runtime.Physics;
using BrutalForge.Runtime.Scenes;
using static BrutalForge.Graphics.Gpu;
using BrutalForge.Runtime.Text;
using Brutal.Numerics;
using BrutalForge.Runtime.Rendering;

namespace BrutalForge.Runtime.Rendering;

public sealed partial class SceneRenderer
{
    internal sealed record PreviewSkin(GameModel.SkinPart Data, ComputeSkinning.StorageBuffers Buffers, int[] Surfaces);
    internal readonly Dictionary<GpuMesh, PreviewSkin> previewSkins = [];
    internal bool TryUpdatePreviewSkin(GpuMesh mesh, SceneGeometry scene, MapSurface[] surfaces, SceneVertex[] cpuVertices)
    {
        if (!UseComputeSkinning() || surfaces.Length == 0)
            return false;
        if (!previewSkins.TryGetValue(mesh, out var entry))
        {
            var indices = surfaces.Select(surface => scene.Surfaces.IndexOf(surface)).ToArray();
            if (indices.Any(index => !scene.PreviewSkinParts.ContainsKey(index)))
                return false;
            var input = new GameModel.SkinVertex[cpuVertices.Length];
            var paletteCount = indices.Sum(index => scene.PreviewSkinParts[index].Matrices.Length);
            var vertexOffset = 0;
            var boneOffset = 0;
            foreach (var index in indices)
            {
                var source = scene.PreviewSkinParts[index];
                foreach (var vertex in source.Vertices)
                    input[vertexOffset++] = vertex with
                    {
                        Bones = vertex.Bones + new float4(boneOffset)
                    };
                boneOffset += source.Matrices.Length;
            }
            var data = new GameModel.SkinPart(input, new GameModel.SkinMatrix[paletteCount]);
            mesh.UpdatePose(cpuVertices);
            mesh.DynamicSkin = true;
            previewSkins[mesh] = entry = new(data, new(data), indices);
        }
        var offset = 0;
        foreach (var index in entry.Surfaces)
        {
            var source = scene.PreviewSkinParts[index];
            source.Matrices.CopyTo(entry.Data.Matrices, offset);
            offset += source.Matrices.Length;
        }
        skinningKernel!.Dispatch(entry.Data, entry.Buffers, mesh, worldProgram);
        return true;
    }
    internal void ClearPreviewSkins()
    {
        foreach (var entry in previewSkins.Values)
            entry.Buffers.Dispose();
        previewSkins.Clear();
    }
}
