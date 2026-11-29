using Brutal.Numerics;
using BrutalForge.Runtime.Assets;

namespace BrutalForge.Runtime.Rendering;

/// <summary>Game Model.</summary>
/// <remarks>Full reference: <seealso href="file:///C:/Users/Theo/RiderProjects/HelloBrutal/.build/ScriptReference/BrutalForge.Runtime.Rendering.GameModel.html">Open in Script Reference</seealso>.</remarks>
public sealed partial class GameModel
{
    // Rigid animation changes node matrices, so its vertices can stay on the GPU.
    // Skinned meshes and sprite swaps retain the existing vertex sampling path.
    public RigidPose? CreateRigidPose()
    {
        var rigidParts = new bool[Parts.Length];
        Array.Fill(rigidParts, true);
        foreach (var part in spriteDefaults.Keys)
            rigidParts[part] = false;
        foreach (var binding in bindings)
        if (binding.Bones.Length > 0)
            rigidParts[binding.Part] = false;
        if (!rigidParts.Contains(true))
            return null;
        var inverse = new float4x4[Parts.Length];
        foreach (var binding in bindings)
            if (rigidParts[binding.Part] && !float4x4.Invert(globals[binding.Node] * float4x4.CreateScale(1, 1, -1) * nativeRotation, out inverse[binding.Part]))
                return null;
        return new(this, inverse, rigidParts);
    }

    /// <summary>Rigid Pose.</summary>
    /// <remarks>Full reference: <seealso href="file:///C:/Users/Theo/RiderProjects/HelloBrutal/.build/ScriptReference/BrutalForge.Runtime.Rendering.RigidPose.html">Open in Script Reference</seealso>.</remarks>
    public sealed class RigidPose
    {
        private readonly GameModel model;
        private readonly float4x4[] inverse, transforms;
        private readonly bool[] rigidParts;
        private readonly int[] instanceGroups;
        private readonly float3[] boundsMin, boundsMax;
        public SceneVertex[][] RestVertices
        {
            get;
        }
        internal RigidPose(GameModel model, float4x4[] inverse, bool[] rigidParts)
        {
            this.model = model;
            this.inverse = inverse;
            this.rigidParts = rigidParts;
            transforms = new float4x4[inverse.Length];
            RestVertices = model.Parts.Select(part => part.Vertices.ToArray()).ToArray();
            boundsMin = new float3[RestVertices.Length];
            boundsMax = new float3[RestVertices.Length];
            for (var i = 0; i < RestVertices.Length; i++)
            {
                boundsMin[i] = new(float.PositiveInfinity);
                boundsMax[i] = new(float.NegativeInfinity);
                foreach (var vertex in RestVertices[i])
                {
                    boundsMin[i] = float3.Min(boundsMin[i], vertex.Position);
                    boundsMax[i] = float3.Max(boundsMax[i], vertex.Position);
                }
            }
            instanceGroups = new int[rigidParts.Length];
            Array.Fill(instanceGroups, -1);
            var nextGroup = 0;
            for (var i = 0; i < model.bindings.Length; i++)
            {
                var binding = model.bindings[i];
                if (!rigidParts[binding.Part])
                    continue;
                for (var previous = 0; previous < i; previous++)
                {
                    var candidate = model.bindings[previous];
                    if (!rigidParts[candidate.Part] || !ReferenceEquals(binding.Mesh, candidate.Mesh) || binding.Submesh != candidate.Submesh
                        || binding.SpriteScale != candidate.SpriteScale)
                        continue;
                    var part = model.Parts[binding.Part];
                    var other = model.Parts[candidate.Part];
                    if (part.Material != other.Material || part.Texture != other.Texture)
                        continue;
                    var group = instanceGroups[candidate.Part];
                    if (group < 0)
                        instanceGroups[candidate.Part] = group = nextGroup++;
                    instanceGroups[binding.Part] = group;
                    break;
                }
            }
        }
        public bool IsRigid(int part) => rigidParts[part];
        internal bool InView(int part, ViewFrustum frustum, float4x4 world)
            => frustum.Intersects(boundsMin[part] - new float3(.05f), boundsMax[part] + new float3(.05f), transforms[part] * world);
        public int InstanceGroup(int part) => instanceGroups[part];
        public float4x4 InstanceTransform(int geometryPart, int part)
        {
            foreach (var binding in model.bindings)
            if (binding.Part == part)
                return inverse[geometryPart] * model.globals[binding.Node] * float4x4.CreateScale(1, 1, -1) * model.nativeRotation;
            throw new ArgumentOutOfRangeException(nameof(part));
        }
        public float4x4 Transform(int part) => transforms[part];
        public void Sample(string? clip, float time)
        {
            model.SampleHybrid(clip, time, rigidParts);
            UpdateTransforms();
        }
        internal void UpdateTransforms()
        {
            foreach (var binding in model.bindings)
            {
                if (!rigidParts[binding.Part])
                    continue;
                var part = model.Parts[binding.Part];
                part.Visible = part.RendererEnabled = model.animatedRenderers.Contains(binding.Node) ? model.enabledRenderers[binding.Node] : binding.Enabled;
                for (var ancestor = binding.Node; ancestor >= 0; ancestor = model.nodes[ancestor].Parent)
                    part.Visible &= model.activeNodes[ancestor];
                if (model.rendererOverrides.TryGetValue(model.nodes[binding.Node].Id, out var visible))
                    part.Visible &= visible;
                part.Clockwise = model.globals[binding.Node].GetDeterminant() > 0;
                transforms[binding.Part] = inverse[binding.Part] * model.globals[binding.Node] * float4x4.CreateScale(1, 1, -1) * model.nativeRotation;
            }
        }
    }
}
