using Brutal.Numerics;
using BrutalForge.Graphics;
using BrutalForge.Runtime.Assets;
using BrutalForge.Runtime.Rendering;
using static BrutalForge.Graphics.Gpu;
namespace BrutalForge.Runtime.Rendering;

public sealed partial class SceneRenderer
{
    internal sealed record ParticleVisual(uint Texture, uint TrailTexture, uint Gradient, GpuMesh Quad);
    internal sealed record ParticleTrailVisual(GpuMesh Mesh, SceneVertex[] Vertices);
    internal readonly Dictionary<string, ParticleVisual> particleVisuals = [];
    internal readonly Dictionary<int, ParticleTrailVisual> particleTrailVisuals = [];
    internal readonly ParticleSortBuffer particleSort = new();
    internal void DrawAuthoredParticles(ParticlePlayback playback, IReadOnlyList<AuthoredParticle>? particles = null)
    {
        if (BatchParticles)
        {
            DrawAuthoredParticleBatches(playback, particles);
            return;
        }
        ReleaseAuthoredCompute();
        WorldUniform(Uniform("uParticleMode"), 0);
        WorldUniform(Uniform("uParticlePairedTextures"), 0);
        var assets = gameAssets ?? particlePreviewAssets;
        if (assets == null)
            return;
        foreach (var sorted in particleSort.Sort(particles ?? playback.Particles, static p => p.Position, particleEye, particleForward))
        {
            var p = (particles ?? playback.Particles)[ParticleSortBuffer.ParticleIndex(sorted)];
            DrawTransparentMeshesBefore(Math.Max(0, float3.Dot(p.Position - particleEye, particleForward)));
            var d = p.Definition;
            if (!particleVisuals.TryGetValue(d.Id, out var visual))
            {
                uint Texture(GameMaterial m) => m.Diffuse == null ? 0 : Upload(TextureImage.Decode(File.ReadAllBytes(assets.Resolve(m.Diffuse))));
                SceneVertex V(float x, float y, float u, float v) => new(new(x, y, 0), float3.UnitZ, new(u, v), float3.One);
                var gradient = d.Data.Element.Children("field").FirstOrDefault(f => (string?)f.Property("name") == "TrailModule.colorOverTrail.maxGradient");
                var grad = Upload(new TextureImage(256, 1, GradientPixels(d.Data.Integer("TrailModule.colorOverTrail.minMaxState") is 0 or 2 ? null : gradient)));
                BindTexture(TextureTarget.Texture2D, grad);
                TexParameter(TextureTarget.Texture2D, TextureParameter.WrapS, TextureWrap.ClampToEdge);
                visual = new(Texture(d.Material), Texture(d.TrailMaterial), grad, new(this, [V(-.5f, -.5f, 0, 1), V(.5f, -.5f, 1, 1), V(.5f, .5f, 1, 0), V(-.5f, -.5f, 0, 1), V(.5f, .5f, 1, 0), V(-.5f, .5f, 0, 0)], "unity-particle"));
                particleVisuals[d.Id] = visual;
            }
            void Material(GameMaterial material, uint texture, float4 color)
            {
                ApplyGameMaterial(material);
                Disable(Capability.CullFace);
                Enable(Capability.Blend);
                DepthMask(false);
                BlendFunc(BlendFactor.SrcAlpha, material.Additive || material.Shader.Contains("Additive", StringComparison.OrdinalIgnoreCase) ? BlendFactor.One : BlendFactor.OneMinusSrcAlpha);
                WorldUniform(Uniform("uUnlit"), 1);
                WorldUniform(Uniform("uHasTexture"), texture != 0 ? 1 : 0);
                WorldUniform(Uniform("uBakedLighting"), 0);
                WorldUniform(Uniform("uAlphaCutoff"), -1f);
                WorldUniform(Uniform("uTint"), new float3(1));
                float4 c = color * material.Color;
                WorldUniform(Uniform("uMaterialColor"), new float4(c.X, c.Y, c.Z, c.W));
                ActiveTexture(0);
                BindTexture(TextureTarget.Texture2D, texture);
            }
            if (p.Color.W > 0 && p.Size > 0)
            {
                Material(d.Material, visual.Texture, p.Color);
                var facing = p.SurfaceNormal ?? particleForward;
                Matrix("uModel", float4x4.CreateScale(p.Size) * float4x4.CreateRotationZ(p.Rotation) * float4x4.CreateWorld(p.Position, facing, Math.Abs(facing.Y) > .999f ? float3.UnitZ : float3.UnitY));
                visual.Quad.Draw();
            }
            if (d.Trails && p.Trail.Count > 1)
            {
                var color = d.Color("TrailModule.colorOverLifetime", p.Age / p.Lifetime, p.Seed);
                if (d.Data.Boolean("TrailModule.inheritParticleColor", true))
                    color *= p.Color;
                if (d.Data.Integer("TrailModule.colorOverTrail.minMaxState") is 0 or 2)
                    color *= d.Color("TrailModule.colorOverTrail", 0, p.Seed);
                Material(d.TrailMaterial, visual.TrailTexture, color);
                var trail = p.Trail;
                var segments = Math.Min(47, trail.Count - 1);
                // Share geometry buffers by active segment count. Sorting and material binding stay
                // per particle, while short trails avoid uploading the old 47-segment padding.
                if (!particleTrailVisuals.TryGetValue(segments, out var trailVisual))
                {
                    var points = new SceneVertex[segments * 6];
                    particleTrailVisuals[segments] = trailVisual = new(new(this, points, "unity-particle-trail", false), points);
                }
                var vertices = trailVisual.Vertices;
                var size = d.Data.Boolean("TrailModule.sizeAffectsWidth", true) ? p.Size : 1;
                for (var i = 0; i < segments; i++)
                {
                    var a = trail[i].Position;
                    var b = trail[i + 1].Position;
                    var t0 = (float)i / (trail.Count - 1);
                    var t1 = (float)(i + 1) / (trail.Count - 1);
                    float3 side = float3.Cross(b - a, particleEye - (a + b) * .5f);
                    if (side.LengthSquared() > .0000001f)
                        side = float3.Normalize(side);
                    else
                        side = float3.UnitX;
                    var s0 = side * size * d.Curve("TrailModule.widthOverTrail", 1 - t0, p.Seed) * .5f;
                    var s1 = side * size * d.Curve("TrailModule.widthOverTrail", 1 - t1, p.Seed) * .5f;
                    SceneVertex V(float3 at, float u, float v) => new(at, float3.UnitY, new(u, v), float3.One);
                    var o = i * 6;
                    vertices[o] = V(a - s0, t0, 0);
                    vertices[o + 1] = V(b - s1, t1, 0);
                    vertices[o + 2] = V(b + s1, t1, 1);
                    vertices[o + 3] = vertices[o];
                    vertices[o + 4] = vertices[o + 2];
                    vertices[o + 5] = V(a + s0, t0, 1);
                }
                Matrix("uModel", float4x4.Identity);
                WorldUniform(Uniform("uTrail"), 1);
                WorldUniform(Uniform("uTrailGradient"), 4);
                ActiveTexture(4);
                BindTexture(TextureTarget.Texture2D, visual.Gradient);
                ActiveTexture(0);
                trailVisual.Mesh.UpdatePose(vertices);
                trailVisual.Mesh.Draw();
                WorldUniform(Uniform("uTrail"), 0);
            }
        }
        DepthMask(true);
        Disable(Capability.Blend);
    }
}
