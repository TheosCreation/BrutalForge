using System.Diagnostics;
using System.Runtime.CompilerServices;
using Brutal.GlfwApi;
using Brutal.TextureApi;
using BrutalForge.Runtime.Assets;
using BrutalForge.Runtime.Diagnostics;
using BrutalForge.Runtime.Documents;
using BrutalForge.Runtime.Logging;
using BrutalForge.Runtime.Physics;
using BrutalForge.Runtime.Scenes;
using BrutalForge.Runtime.Text;
using System.Runtime.InteropServices;
using Brutal.Numerics;
using static BrutalForge.Graphics.Gpu;
using BrutalForge.Graphics;
namespace BrutalForge.Runtime.Rendering;

public sealed partial class SceneRenderer
{
    internal bool InstanceRigidParts { get; set; } = true;
    internal readonly List<ParticleDrawInstance> rigidInstances = [];

    internal bool TryDrawRigidInstances(Visual visual, int partIndex, float4x4 world)
    {
        var pose = visual.Rigid!;
        var group = pose.InstanceGroup(partIndex);
        var source = visual.Model.Parts[partIndex];
        if (source.Settings.ObjectCubemap || source.Settings.Shader is not ("Native/Lit" or "Native/Unlit" or "Native/Retro"))
            return false;
        // Keep opposite winding and material overrides in their original draws.
        if (visual.DrawnInstanceGroups.Contains(group))
            return true;
        rigidInstances.Clear();
        for (var i = partIndex; i < visual.Parts.Length; i++)
        {
            var part = visual.Model.Parts[i];
            if (pose.InstanceGroup(i) != group || !part.Visible)
                continue;
            if (part.Settings != source.Settings || part.Clockwise != source.Clockwise || visual.Model.SpriteAlpha(i) != 1)
                return false;
            rigidInstances.Add(new(pose.InstanceTransform(partIndex, i) * world, float4.One, float4.Zero));
        }
        if (rigidInstances.Count < 2)
            return false;
        if (!visual.RigidInstances.TryGetValue(partIndex, out var buffer))
            visual.RigidInstances[partIndex] = buffer = new(pose.RestVertices[partIndex]);
        ApplyGameMaterial(source.Settings);
        WorldUniform(Uniform("uBakedLighting"), 0);
        WorldUniform(Uniform("uAlphaCutoff"), source.Settings.AlphaCutoff);
        var texture = visual.Parts[partIndex].Texture;
        WorldUniform(Uniform("uHasTexture"), SampleTextures && texture != 0 ? 1 : 0);
        BindTexture(TextureTarget.Texture2D, texture);
        FrontFace(source.Clockwise ^ world.GetDeterminant() < 0 ? FrontFaceMode.Clockwise : FrontFaceMode.CounterClockwise);
        WorldUniform(Uniform("uRigidInstances"), 1);
        buffer.Draw(CollectionsMarshal.AsSpan(rigidInstances));
        drawCalls++;
        visual.DrawnInstanceGroups.Add(group);
        WorldUniform(Uniform("uRigidInstances"), 0);
        return true;
    }
}
