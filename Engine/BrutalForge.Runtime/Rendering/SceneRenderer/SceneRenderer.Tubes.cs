using Brutal.Numerics;
using BrutalForge.Graphics;
using BrutalForge.Runtime.Assets;
using BrutalForge.Runtime.Rendering;
using static BrutalForge.Graphics.Gpu;
namespace BrutalForge.Runtime.Rendering;

public sealed partial class SceneRenderer
{
    internal sealed record TubeMesh(GpuMesh Mesh, SceneVertex[] Vertices);
    internal readonly Dictionary<int, TubeMesh> tubeMeshes = [];
    internal void DrawTube(TubeVisual tube)
    {
        const int sides = 6;
        var count = (tube.Points.Length - 1) * sides * 6;
        if (count <= 0 || gameAssets == null || !gameAssets.Assets.ContainsKey(tube.Material))
            return;
        if (!tubeMeshes.TryGetValue(count, out var mesh))
        {
            var vertices = new SceneVertex[count];
            mesh = new(new(this, vertices, "runtime-tendril", false), vertices);
            tubeMeshes.Add(count, mesh);
        }
        var index = 0;
        for (var segment = 0; segment < tube.Points.Length - 1; segment++)
        {
            float3 from = tube.Points[segment];
            float3 to = tube.Points[segment + 1];
            float3 delta = to - from;
            float3 tangent = delta.LengthSquared() < .000001f ? float3.UnitY : float3.Normalize(delta);
            float3 side = float3.Normalize(float3.Cross(tangent, Math.Abs(tangent.Y) > .95f ? float3.UnitX : float3.UnitY));
            float3 up = float3.Cross(tangent, side);
            var t0 = segment / (float)(tube.Points.Length - 1);
            var t1 = (segment + 1) / (float)(tube.Points.Length - 1);
            var r0 = (tube.StartWidth + (tube.EndWidth - tube.StartWidth) * t0) * .5f;
            var r1 = (tube.StartWidth + (tube.EndWidth - tube.StartWidth) * t1) * .5f;
            for (var ring = 0; ring < sides; ring++)
            {
                var a = ring * MathF.Tau / sides;
                var b = (ring + 1) * MathF.Tau / sides;
                var n0 = side * MathF.Cos(a) + up * MathF.Sin(a);
                var n1 = side * MathF.Cos(b) + up * MathF.Sin(b);
                var v0 = new SceneVertex(from + n0 * r0, n0, new(t0, ring / (float)sides), float3.One);
                var v1 = new SceneVertex(to + n0 * r1, n0, new(t1, ring / (float)sides), float3.One);
                var v2 = new SceneVertex(to + n1 * r1, n1, new(t1, (ring + 1) / (float)sides), float3.One);
                var v3 = new SceneVertex(from + n1 * r0, n1, new(t0, (ring + 1) / (float)sides), float3.One);
                mesh.Vertices[index++] = v0;
                mesh.Vertices[index++] = v1;
                mesh.Vertices[index++] = v2;
                mesh.Vertices[index++] = v0;
                mesh.Vertices[index++] = v2;
                mesh.Vertices[index++] = v3;
            }
        }
        mesh.Mesh.UpdatePose(mesh.Vertices);
        void DrawMaterial(string id)
        {
            if (!gameAssets.Assets.ContainsKey(id))
                return;
            var material = RuntimeMaterial(id);
            var texture = MaterialTexture(material);
            Matrix("uModel", float4x4.Identity);
            ApplyGameMaterial(material);
            WorldUniform(Uniform("uBakedLighting"), 0);
            WorldUniform(Uniform("uTint"), new float3(1));
            WorldUniform(Uniform("uHasTexture"), SampleTextures && texture != 0 ? 1 : 0);
            BindTexture(TextureTarget.Texture2D, texture);
            mesh.Mesh.Draw();
        }
        DrawMaterial(tube.Material);
        foreach (var material in tube.AdditionalMaterials)
            DrawMaterial(material);
    }
    internal void ClearTubes()
    {
        foreach (var mesh in tubeMeshes.Values)
            mesh.Mesh.Dispose();
        tubeMeshes.Clear();
    }
}
