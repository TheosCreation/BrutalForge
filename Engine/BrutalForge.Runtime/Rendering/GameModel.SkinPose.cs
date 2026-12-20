using System.Runtime.InteropServices;
using Brutal.Numerics;

namespace BrutalForge.Runtime.Rendering;

public sealed partial class GameModel
{
    [StructLayout(LayoutKind.Sequential)]
    internal readonly record struct SkinVertex(float4 Position, float4 Normal, float4 UVLight, float4 Color, float4 Bones, float4 Weights);
    [StructLayout(LayoutKind.Sequential)]
    internal readonly record struct SkinMatrix(float4x4 Position, float4x4 Normal);
    internal sealed class SkinPart(SkinVertex[] vertices, SkinMatrix[] matrices)
    {
        internal readonly SkinVertex[] Vertices = vertices;
        internal readonly SkinMatrix[] Matrices = matrices;
        internal readonly float3 Min = vertices.Aggregate(new float3(float.PositiveInfinity), (min, vertex) => float3.Min(min, new(vertex.Position.X, vertex.Position.Y, vertex.Position.Z)));
        internal readonly float3 Max = vertices.Aggregate(new float3(float.NegativeInfinity), (max, vertex) => float3.Max(max, new(vertex.Position.X, vertex.Position.Y, vertex.Position.Z)));
        internal bool InView(ViewFrustum frustum, float4x4 world)
        {
            var min = new float3(float.PositiveInfinity);
            var max = new float3(float.NegativeInfinity);
            foreach (var matrix in Matrices)
            for (var corner = 0; corner < 8; corner++)
            {
                var point = float3.Transform(new((corner & 1) == 0 ? Min.X : Max.X, (corner & 2) == 0 ? Min.Y : Max.Y, (corner & 4) == 0 ? Min.Z : Max.Z), matrix.Position);
                min = float3.Min(min, point);
                max = float3.Max(max, point);
            }
            return frustum.Intersects(min - new float3(.05f), max + new float3(.05f), world);
        }
    }
    internal SkinPose? CreateSkinPose()
        => bindings.Any(binding => binding.Bones.Length > 0) ? new(this) : null;

    internal sealed class SkinPose
    {
        private readonly GameModel model;
        private readonly bool[] skipped;
        internal readonly SkinPart?[] Parts;
        internal SkinPose(GameModel model)
        {
            this.model = model;
            Parts = new SkinPart?[model.Parts.Length];
            skipped = new bool[Parts.Length];
            foreach (var binding in model.bindings)
            {
                if (binding.Bones.Length == 0)
                    continue;
                var indices = binding.Mesh.Parts[binding.Submesh];
                var vertices = new SkinVertex[indices.Length];
                for (var i = 0; i < indices.Length; i++)
                {
                    var index = indices[i];
                    var vertex = binding.Mesh.Vertices[index];
                    var bones = new float4(binding.Bones.Length);
                    var weights = float4.Zero;
                    float total = 0;
                    if (index < binding.Mesh.Weights.Length)
                    {
                        var influences = binding.Mesh.Weights[index];
                        for (var influence = 0; influence < Math.Min(4, influences.Length); influence++)
                        {
                            var (bone, weight) = influences[influence];
                            if (weight <= 0 || bone < 0 || bone >= binding.Bones.Length)
                                continue;
                            bones[influence] = bone;
                            weights[influence] = weight;
                            total += weight;
                        }
                    }
                    if (total <= 0)
                    {
                        bones = new(binding.Bones.Length);
                        weights = new(1, 0, 0, 0);
                    }
                    else
                        weights /= total;
                    vertices[i] = new(new(vertex.Position * binding.SpriteScale, total > 0 ? 1 : 0), new(vertex.Normal, 0),
                        new(vertex.UV.X, 1 - vertex.UV.Y, vertex.LightUV.X, vertex.LightUV.Y), new(vertex.Color, 1 - vertex.Transparency), bones, weights);
                }
                Parts[binding.Part] = new(vertices, new SkinMatrix[binding.Bones.Length + 1]);
            }
        }
        internal void Sample(string? clip, float time, RigidPose? rigid)
        {
            for (var i = 0; i < skipped.Length; i++)
                skipped[i] = Parts[i] != null || rigid?.IsRigid(i) == true;
            model.SampleInternal(clip, time, null, skipped);
            rigid?.UpdateTransforms();
            UpdatePalettes();
        }
        internal void SampleController(BrutalForge.Runtime.Animation.AnimatorPlayback playback)
        {
            for (var i = 0; i < skipped.Length; i++)
                skipped[i] = Parts[i] != null;
            model.SampleControllerInternal(playback, true, skipped);
            UpdatePalettes();
        }
        private void UpdatePalettes()
        {
            var native = float4x4.CreateScale(1, 1, -1) * model.nativeRotation;
            foreach (var binding in model.bindings)
            {
                if (Parts[binding.Part] is not { } part)
                    continue;
                var mesh = binding.Mesh;
                var root = model.globals[binding.Node];
                var mirror = model.unitySkin && model.nodes[binding.Node].Rest.Scale is { X: < 0, Y: < 0, Z: < 0 };
                var mirrorMatrix = mirror ? float4x4.CreateScale(-1) * float4x4.CreateTranslation(root.Translation * 2) : float4x4.Identity;
                for (var bone = 0; bone < part.Matrices.Length; bone++)
                {
                    var matrix = bone < binding.Bones.Length && bone < mesh.BindPoses.Length && binding.Bones[bone] >= 0
                        ? mesh.BindPoses[bone] * model.globals[binding.Bones[bone]] : root;
                    var position = matrix * (bone < binding.Bones.Length ? mirrorMatrix : float4x4.Identity) * native;
                    var normal = float4x4.Invert(matrix, out var inverse) ? float4x4.Transpose(inverse) : float4x4.Identity;
                    normal *= (bone < binding.Bones.Length && mirror ? float4x4.CreateScale(-1) : float4x4.Identity) * native;
                    part.Matrices[bone] = new(position, normal);
                }
                model.Parts[binding.Part].Clockwise = (root.GetDeterminant() > 0) ^ mirror;
            }
        }
    }
}
