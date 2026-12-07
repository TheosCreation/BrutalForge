using Brutal.Numerics;
using BrutalForge.Graphics;
using BrutalForge.Runtime.Assets;
using BrutalForge.Runtime.Rendering;
using static BrutalForge.Graphics.Gpu;
namespace BrutalForge.Runtime.Rendering;

public sealed partial class SceneRenderer
{
    /// <summary>One camera-facing quad per ribbon material, rewritten for each ribbon drawn with it.</summary>
    internal sealed record RibbonMesh(GpuMesh Mesh, GameMaterial Material, uint Texture, SceneVertex[] Vertices);
    internal readonly Dictionary<string, RibbonMesh> ribbonMeshes = [];

    internal void DrawRibbon(RibbonVisual ribbon, float3 eye)
    {
        if (gameAssets == null || ribbon.Width <= 0)
            return;
        var materialId = ribbon.Material;
        if (!gameAssets.Assets.ContainsKey(materialId))
            return;
        if (!ribbonMeshes.TryGetValue(materialId, out var visual))
        {
            var material = RuntimeMaterial(materialId);
            var texture = material.Diffuse is { } path ? Upload(TextureImage.Decode(File.ReadAllBytes(gameAssets.ResolveExisting(path)))) : 0;
            var vertices = new SceneVertex[6];
            visual = new(new(this, vertices, "runtime-ribbon", false), material, texture, vertices);
            ribbonMeshes[materialId] = visual;
        }
        float3 from = ribbon.From;
        float3 to = ribbon.To;
        float3 delta = to - from;
        var length = delta.Length();
        if (length < .001f)
            return;
        var width = ribbon.Width;
        float3 direction = delta / length;
        float3 side = float3.Cross(direction, eye - (from + to) * .5f);
        if (side.LengthSquared() < 1e-8f)
            side = float3.Cross(direction, Math.Abs(direction.Y) > .99f ? float3.UnitX : float3.UnitY);
        side = float3.Normalize(side) * width * .5f;
        var repeat = ribbon.Repeat ? length / width : 1;
        float3 normal = float3.Normalize(float3.Cross(side, direction));
        var verticesOut = visual.Vertices;
        verticesOut[0] = new(from - side, normal, new(0, 0), float3.One);
        verticesOut[1] = new(to - side, normal, new(repeat, 0), float3.One);
        verticesOut[2] = new(to + side, normal, new(repeat, 1), float3.One);
        verticesOut[3] = verticesOut[0];
        verticesOut[4] = verticesOut[2];
        verticesOut[5] = new(from + side, normal, new(0, 1), float3.One);
        Matrix("uModel", float4x4.Identity);
        ApplyGameMaterial(visual.Material, visual.Material.Color * ribbon.Tint);
        Disable(Capability.CullFace);
        WorldUniform(Uniform("uBakedLighting"), 0);
        WorldUniform(Uniform("uAlphaCutoff"), visual.Material.AlphaCutoff);
        WorldUniform(Uniform("uHasTexture"), SampleTextures && visual.Texture != 0 ? 1 : 0);
        WorldUniform(Uniform("uTint"), new float3(1));
        Enable(Capability.Blend);
        BlendFunc(BlendFactor.SrcAlpha, BlendFactor.OneMinusSrcAlpha);
        DepthMask(false);
        visual.Mesh.UpdatePose(verticesOut);
        BindTexture(TextureTarget.Texture2D, visual.Texture);
        visual.Mesh.Draw();
        DepthMask(true);
        Disable(Capability.Blend);
    }

}
