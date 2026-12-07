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
using BrutalForge.Runtime.Rendering;
using BrutalForge.Graphics;
using static BrutalForge.Graphics.Gpu;
namespace BrutalForge.Runtime.Rendering;

public sealed partial class SceneRenderer
{
    internal sealed record RigidPartBatch(ParticleInstanceBuffer Buffer, int LastPart, int[] MatrixLocations);

    internal bool TryDrawRigidPartBatch(Visual visual, int first, float4x4 world, out int last)
    {
        last = first;
        var source = visual.Model.Parts[first];
        var pose = visual.Rigid!;
        // Keep transparent ordering, local-space effects, material overrides and reflected winding in individual draws.
        if (!pose.IsRigid(first) || source.Settings.Transparent || source.Settings.ObjectCubemap
            || MaterialShaderNames.Find(source.Settings.Shader)?.RigidPartBatching != true)
            return false;
        if (!visual.RigidPartBatches.TryGetValue(first, out var batch))
        {
            for (var i = first + 1; i < visual.Parts.Length && i < first + 32; i++)
            {
                var part = visual.Model.Parts[i];
                if (!pose.IsRigid(i) || part.Settings != source.Settings || part.Texture != source.Texture || part.Clockwise != source.Clockwise)
                    break;
                last = i;
            }
            if (last == first)
                return false;
            var vertices = new List<SceneVertex>();
            var indices = new List<float>();
            var locations = new int[last - first + 1];
            for (var i = first; i <= last; i++)
            {
                vertices.AddRange(pose.RestVertices[i]);
                foreach (var _ in pose.RestVertices[i])
                    indices.Add(i - first);
                locations[i - first] = Uniform($"uRigidPartMatrices[{i - first}]");
            }
            batch = new(new(vertices.ToArray(), indices.ToArray()), last, locations);
            visual.RigidPartBatches[first] = batch;
        }
        last = batch.LastPart;
        // Animation and live edits can change compatibility. Fall back before issuing any part of this group.
        for (var i = first; i <= last; i++)
        {
            var part = visual.Model.Parts[i];
            if (part.Clockwise != source.Clockwise || part.Settings != source.Settings || part.Texture != source.Texture
                || visual.TexturePaths[i] != part.Texture || visual.Model.SpriteAlpha(i) != 1)
            {
                last = first;
                return false;
            }
        }
        for (var i = first; i <= last; i++)
            WorldUniform(batch.MatrixLocations[i - first],
            visual.Model.Parts[i].Visible ? pose.Transform(i) * world : default(float4x4));
        ApplyGameMaterial(source.Settings);
        var texture = visual.Parts[first].Texture;
        WorldUniform(Uniform("uBakedLighting"), 0);
        WorldUniform(Uniform("uAlphaCutoff"), source.Settings.AlphaCutoff);
        WorldUniform(Uniform("uHasTexture"), SampleTextures && texture != 0 ? 1 : 0);
        BindTexture(TextureTarget.Texture2D, texture);
        FrontFace(source.Clockwise ^ world.GetDeterminant() < 0 ? FrontFaceMode.Clockwise : FrontFaceMode.CounterClockwise);
        WorldUniform(Uniform("uRigidPartBatch"), 1);
        batch.Buffer.DrawRigidParts();
        drawCalls++;
        WorldUniform(Uniform("uRigidPartBatch"), 0);
        return true;
    }
}
