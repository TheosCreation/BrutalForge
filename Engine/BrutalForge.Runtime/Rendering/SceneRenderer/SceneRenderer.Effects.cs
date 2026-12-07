using Brutal.Numerics;
using System.Runtime.InteropServices;
using BrutalForge.Runtime.Documents;
using BrutalForge.Graphics;
using BrutalForge.Runtime.Assets;
using BrutalForge.Runtime.Rendering;
using static BrutalForge.Graphics.Gpu;
namespace BrutalForge.Runtime.Rendering;

public sealed partial class SceneRenderer
{
    internal readonly Dictionary<string, TrailVisual> bulletTrails = [];
    internal readonly SceneVertex[] trailVertices = new SceneVertex[24 * 6];
    internal sealed record TrailVisual(GpuMesh Mesh, GameMaterial Material, uint Texture, uint Gradient, float Time, float Width);
    internal void DrawBulletTrail(IBulletVisual bullet, float3 eye)
    {
        if (gameAssets == null || bullet.Age < bullet.Delay)
            return;
        var visual = TrailFor(bullet.PrefabId);
        if (visual == null)
            return;
        // Only positions recorded while the bullet moved emit trail points. After
        // arrival, the final segment ages out instead of growing at the impact.
        var newest = Math.Min(bullet.Age, bullet.Delay + bullet.TravelTime);
        var oldest = Math.Max(bullet.Delay, bullet.Age - visual.Time);
        if (oldest >= newest)
            return;
        var vertices = trailVertices;
        for (int i = 0; i < 24; i++)
        {
            var t0 = oldest + (newest - oldest) * i / 24;
            var t1 = oldest + (newest - oldest) * (i + 1) / 24;
            float3 a = bullet.At(t0);
            float3 b = bullet.At(t1);
            float3 side = float3.Cross(bullet.Forward, eye - (a + b) * .5f);
            side = side.LengthSquared() > 1e-10f ? float3.Normalize(side) * visual.Width * .5f : float3.UnitX * visual.Width * .5f;
            var o = i * 6;
            vertices[o] = TrailVertex(a - side, bullet.Age, t0, visual.Time, 0);
            vertices[o + 1] = TrailVertex(b - side, bullet.Age, t1, visual.Time, 0);
            vertices[o + 2] = TrailVertex(b + side, bullet.Age, t1, visual.Time, 1);
            vertices[o + 3] = vertices[o];
            vertices[o + 4] = vertices[o + 2];
            vertices[o + 5] = TrailVertex(a + side, bullet.Age, t0, visual.Time, 1);
        }
        visual.Mesh.UpdatePose(vertices);
        Matrix("uModel", float4x4.Identity);
        ApplyGameMaterial(visual.Material);
        Disable(Capability.CullFace);
        Enable(Capability.Blend);
        BlendFunc(BlendFactor.SrcAlpha, BlendFactor.OneMinusSrcAlpha);
        DepthMask(false);
        WorldUniform(Uniform("uTrail"), 1);
        WorldUniform(Uniform("uTrailGradient"), 4);
        WorldUniform(Uniform("uUnlit"), 1);
        WorldUniform(Uniform("uHasTexture"), visual.Texture != 0 ? 1 : 0);
        WorldUniform(Uniform("uAlphaCutoff"), -1f);
        WorldUniform(Uniform("uBakedLighting"), 0);
        WorldUniform(Uniform("uTint"), new float3(1));
        ActiveTexture(4);
        BindTexture(TextureTarget.Texture2D, visual.Gradient);
        ActiveTexture(0);
        BindTexture(TextureTarget.Texture2D, visual.Texture);
        visual.Mesh.Draw();
        WorldUniform(Uniform("uTrail"), 0);
        DepthMask(true);
        Disable(Capability.Blend);
    }
    internal TrailVisual? TrailFor(string prefab)
    {
        if (bulletTrails.TryGetValue(prefab, out var cached))
            return cached;
        var root = GameAssetCatalog.ReadDocument(gameAssets!.PathFor(prefab));
        var component = BrutalForge.Runtime.Scenes.RendererComponent.FindInChildren(root.Child("entity"), BrutalForge.Runtime.Scenes.RendererKind.Trail, true)?.Element;
        if (component == null)
            return null;
        var data = new GameComponentData(component);
        var material = GameMaterial.Load(gameAssets, data.Reference("m_Materials.Array.data[0]"));
        var gradient = component.Children("field").FirstOrDefault(f => (string?)f.Property("name") == "m_Parameters.colorGradient");
        var texture = material.Diffuse == null ? 0u : Upload(TextureImage.Decode(File.ReadAllBytes(gameAssets.ResolveExisting(material.Diffuse))));
        var gradientTexture = Upload(new TextureImage(256, 1, GradientPixels(gradient)));
        BindTexture(TextureTarget.Texture2D, gradientTexture);
        TexParameter(TextureTarget.Texture2D, TextureParameter.WrapS, TextureWrap.ClampToEdge);
        TexParameter(TextureTarget.Texture2D, TextureParameter.WrapT, TextureWrap.ClampToEdge);
        var rootTransform = root.Child("entity")?.Child("transform");
        float3 scale = rootTransform?.Property("scale") is { } scaleValue ? GameAssetCatalog.Vector(scaleValue.Value) : float3.One;
        var width = data.Number("m_Parameters.widthMultiplier", .13f) * Math.Max(Math.Abs(scale.X), Math.Max(Math.Abs(scale.Y), Math.Abs(scale.Z)));
        return bulletTrails[prefab] = new(new GpuMesh(this, new SceneVertex[24 * 6], "source-trail", false), material, texture, gradientTexture, data.Number("m_Time", .5f), width);
    }
    internal void DrawProjectileTrail(string? prefab, List<(float3 Position, float Age)> points, float age, float3 color, float trailWidth, float3 eye)
    {
        if (gameAssets == null || prefab == null || points.Count < 2)
            return;
        var visual = TrailFor(prefab);
        if (visual == null)
            return;
        var oldest = Math.Max(points[0].Age, age - visual.Time);
        var newest = points[^1].Age;
        if (newest - oldest < .0001f)
            return;
        var width = trailWidth > 0 ? trailWidth : visual.Width;
        var vertices = trailVertices;
        for (var i = 0; i < 24; i++)
        {
            var t0 = oldest + (newest - oldest) * i / 24;
            var t1 = oldest + (newest - oldest) * (i + 1) / 24;
            float3 a = ProjectileTrailAt(points, t0);
            float3 b = ProjectileTrailAt(points, t1);
            float3 side = float3.Cross(b - a, eye - (a + b) * .5f);
            side = side.LengthSquared() > 1e-10f ? float3.Normalize(side) * width * .5f : float3.UnitX * width * .5f;
            var offset = i * 6;
            vertices[offset] = TrailVertex(a - side, age, t0, visual.Time, 0);
            vertices[offset + 1] = TrailVertex(b - side, age, t1, visual.Time, 0);
            vertices[offset + 2] = TrailVertex(b + side, age, t1, visual.Time, 1);
            vertices[offset + 3] = vertices[offset];
            vertices[offset + 4] = vertices[offset + 2];
            vertices[offset + 5] = TrailVertex(a + side, age, t0, visual.Time, 1);
        }
        visual.Mesh.UpdatePose(vertices);
        Matrix("uModel", float4x4.Identity);
        ApplyGameMaterial(visual.Material);
        Disable(Capability.CullFace);
        Enable(Capability.Blend);
        BlendFunc(BlendFactor.SrcAlpha, BlendFactor.OneMinusSrcAlpha);
        DepthMask(false);
        WorldUniform(Uniform("uTrail"), 1);
        WorldUniform(Uniform("uTrailGradient"), 4);
        WorldUniform(Uniform("uUnlit"), 1);
        WorldUniform(Uniform("uHasTexture"), visual.Texture != 0 ? 1 : 0);
        WorldUniform(Uniform("uAlphaCutoff"), -1f);
        WorldUniform(Uniform("uBakedLighting"), 0);
        WorldUniform(Uniform("uRandomTrailColor"), 1);
        WorldUniform(Uniform("uTrailColor"), new float3(color.X, color.Y, color.Z));
        WorldUniform(Uniform("uTint"), new float3(1));
        ActiveTexture(4);
        BindTexture(TextureTarget.Texture2D, visual.Gradient);
        ActiveTexture(0);
        BindTexture(TextureTarget.Texture2D, visual.Texture);
        visual.Mesh.Draw();
        WorldUniform(Uniform("uTrail"), 0);
        DepthMask(true);
        Disable(Capability.Blend);
    }
    internal static SceneVertex TrailVertex(float3 position, float age, float time, float duration, float v)
        => new(position, float3.UnitY, new((age - time) / Math.Max(.0001f, duration), v), float3.One);
    internal static float3 ProjectileTrailAt(List<(float3 Position, float Age)> points, float age)
    {
        for (var i = 1; i < points.Count; i++)
        if (points[i].Age >= age)
        {
            var a = points[i - 1];
            var b = points[i];
            return float3.Lerp(a.Position, b.Position, (age - a.Age) / Math.Max(.000001f, b.Age - a.Age));
        }
        return points[^1].Position;
    }
    internal static byte[] GradientPixels(AssetNode? gradient)
    {
        var colors = gradient?.Children("color").Select(e => ((float)e.Property("time")!, GameAssetCatalog.Numbers((string)e.Property("value")!, 4))).OrderBy(e => e.Item1).ToArray() ?? [];
        var alphas = gradient?.Children("alpha").Select(e => ((float)e.Property("time")!, (float)e.Property("value")!)).OrderBy(e => e.Item1).ToArray() ?? [];
        float Sample((float Time, float Value)[] keys, float t, float fallback)
        {
            if (keys.Length == 0)
                return fallback;
            if (t <= keys[0].Time)
                return keys[0].Value;
            for (int i = 1; i < keys.Length; i++)
            if (t <= keys[i].Time)
                return float.Lerp(keys[i - 1].Value, keys[i].Value, (t - keys[i - 1].Time) / Math.Max(.000001f, keys[i].Time - keys[i - 1].Time));
            return keys[^1].Value;
        }
        var pixels = new byte[1024];
        for (int i = 0; i < 256; i++)
        {
            for (int channel = 0; channel < 3; channel++)
                pixels[i * 4 + channel] = (byte)(Math.Clamp(Sample(colors.Select(k => (k.Item1, k.Item2[channel])).ToArray(), i / 255f, 1), 0, 1) * 255);
            pixels[i * 4 + 3] = (byte)(Math.Clamp(Sample(alphas, i / 255f, 1), 0, 1) * 255);
        }
        return pixels;
    }
}
