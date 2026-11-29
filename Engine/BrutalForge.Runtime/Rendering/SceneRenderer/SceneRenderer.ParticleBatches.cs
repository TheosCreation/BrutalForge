using Brutal.Numerics;
using Brutal.OpenGlApi;
using BrutalForge.Runtime.Assets;
using BrutalForge.Runtime.Rendering;
using static Brutal.OpenGlApi.OpenGl;

namespace BrutalForge.Runtime.Rendering;

public sealed partial class SceneRenderer
{
    internal readonly Dictionary<AuthoredParticleDefinition, bool> pairedParticleMaterials = [];
    internal ParticleVisual ParticleVisualFor(AuthoredParticleDefinition d, GameAssetCatalog assets)
    {
        if (particleVisuals.TryGetValue(d.Id, out var visual))
            return visual;
        uint Texture(GameMaterial m) => m.Diffuse == null ? 0 : Upload(TextureImage.Decode(File.ReadAllBytes(assets.Resolve(m.Diffuse))));
        SceneVertex V(float x, float y, float u, float v) => new(new(x, y, 0), float3.UnitZ, new(u, v), float3.One);
        var gradient = d.Data.Element.Children("field").FirstOrDefault(f => (string?)f.Property("name") == "TrailModule.colorOverTrail.maxGradient");
        var grad = Upload(new TextureImage(256, 1, GradientPixels(d.Data.Integer("TrailModule.colorOverTrail.minMaxState") is 0 or 2 ? null : gradient)));
        BindTexture(GL_TEXTURE_2D, grad);
        TexParameterFloat(GL_TEXTURE_2D, GL_TEXTURE_WRAP_S, (int)GL_CLAMP_TO_EDGE);
        visual = new(Texture(d.Material), Texture(d.TrailMaterial), grad, new(this, [V(-.5f, -.5f, 0, 1), V(.5f, -.5f, 1, 1), V(.5f, .5f, 1, 0), V(-.5f, -.5f, 0, 1), V(.5f, .5f, 1, 0), V(-.5f, .5f, 0, 0)], "unity-particle"));
        particleVisuals[d.Id] = visual;
        return visual;
    }
    internal bool CanPairParticleMaterials(AuthoredParticleDefinition d)
    {
        if (pairedParticleMaterials.TryGetValue(d, out var cached))
            return cached;
        static bool Ordinary(GameMaterial m) => !m.ObjectCubemap && !m.Shader.Contains("Parallax", StringComparison.Ordinal)
            && !m.Shader.EndsWith("SH_RiftEdge", StringComparison.Ordinal) && !m.Shader.Contains("Static", StringComparison.Ordinal)
            && !m.Shader.Contains("Forgotten", StringComparison.Ordinal) && m.Emission == float3.Zero && m.EmissionMap == null;
        static GameMaterial Shared(GameMaterial m) => m with
        {
            Shader = "",
            Color = float4.One,
            Diffuse = null,
            TextureST = new(1, 1, 0, 0)
        };
        return pairedParticleMaterials[d] = Ordinary(d.Material) && Ordinary(d.TrailMaterial) && Shared(d.Material) == Shared(d.TrailMaterial);
    }
    internal void ParticleMaterial(GameMaterial material, uint texture, float4 color)
    {
        ApplyGameMaterial(material);
        Disable(GlCapability.CullFace);
        Enable(GlCapability.Blend);
        DepthMask(false);
        BlendFunc(GL_SRC_ALPHA, material.Additive || material.Shader.Contains("Additive", StringComparison.OrdinalIgnoreCase) ? GL_ONE : GL_ONE_MINUS_SRC_ALPHA);
        WorldUniform(Uniform("uUnlit"), 1);
        WorldUniform(Uniform("uHasTexture"), texture != 0 ? 1 : 0);
        WorldUniform(Uniform("uBakedLighting"), 0);
        WorldUniform(Uniform("uAlphaCutoff"), -1f);
        WorldUniform(Uniform("uTint"), new float3(1));
        WorldUniform(Uniform("uMaterialColor"), new float4(color.X, color.Y, color.Z, color.W));
        ActiveTexture(GL_TEXTURE0);
        BindTexture(GL_TEXTURE_2D, texture);
    }
    internal void DrawAuthoredParticleBatches(ParticlePlayback playback, IReadOnlyList<AuthoredParticle>? particles = null)
    {
        var assets = gameAssets ?? particlePreviewAssets;
        if (assets == null)
            return;
        if (!interleaveTransparentMeshes)
            PrepareAuthoredCompute(playback);
        AuthoredParticleDefinition? active = null;
        var activeTrail = false;
        var activePaired = false;
        void Flush()
        {
            if (active == null || particleInstances.Count == 0)
                return;
            var visual = ParticleVisualFor(active, assets);
            var material = activeTrail && !activePaired ? active.TrailMaterial : active.Material;
            ParticleMaterial(material, activeTrail && !activePaired ? visual.TrailTexture : visual.Texture, activePaired ? float4.One : material.Color);
            WorldUniform(Uniform("uParticleMode"), 1);
            WorldUniform(Uniform("uParticlePairedTextures"), activePaired ? 1 : 0);
            if (activePaired)
            {
                WorldUniform(Uniform("uParticleTrailAlbedo"), 6);
                WorldUniform(Uniform("uParticleTrailHasTexture"), visual.TrailTexture != 0 ? 1 : 0);
                float4 st = active.TrailMaterial.TextureST;
                WorldUniform(Uniform("uParticleTrailTextureST"), new float4(st.X, st.Y, st.Z, st.W));
                ActiveTexture(GL_TEXTURE6);
                BindTexture(GL_TEXTURE_2D, visual.TrailTexture);
                ActiveTexture(GL_TEXTURE0);
            }
            if (activePaired || activeTrail)
            {
                WorldUniform(Uniform("uTrail"), activePaired ? 0 : 1);
                WorldUniform(Uniform("uTrailGradient"), 4);
                ActiveTexture(GL_TEXTURE4);
                BindTexture(GL_TEXTURE_2D, visual.Gradient);
                ActiveTexture(GL_TEXTURE0);
            }
            DrawParticleInstances(QuadParticleInstances());
        }
        void Append(AuthoredParticleDefinition d, bool trail, ParticleDrawInstance instance)
        {
            var paired = CanPairParticleMaterials(d);
            if (active != d || activePaired != paired || !paired && activeTrail != trail || particleInstances.Count >= 4096)
            {
                Flush();
                active = d;
                activePaired = paired;
                activeTrail = trail;
            }
            if (paired)
                instance = instance with
                {
                    Color = instance.Color * (trail ? d.TrailMaterial.Color : d.Material.Color)
                };
            particleInstances.Add(instance);
        }
        try
        {
            foreach (var sorted in particleSort.Sort(particles ?? playback.Particles, static p => p.Position, particleEye, particleForward))
            {
                var p = (particles ?? playback.Particles)[ParticleSortBuffer.ParticleIndex(sorted)];
                var distance = Math.Max(0, float3.Dot(p.Position - particleEye, particleForward));
                if (HasTransparentMeshBefore(distance))
                {
                    Flush();
                    active = null;
                    DrawTransparentMeshesBefore(distance);
                }
                if (AuthoredComputeOwns(p))
                    continue;
                var d = p.Definition;
                var color = p.Color;
                var size = p.Size;
                if (color.W > 0 && size > 0)
                {
                    var facing = p.SurfaceNormal ?? particleForward;
                    var pose = float4x4.CreateScale(size) * float4x4.CreateRotationZ(p.Rotation) * float4x4.CreateWorld(p.Position, facing, Math.Abs(facing.Y) > .999f ? float3.UnitZ : float3.UnitY);
                    Append(d, false, new(pose, color, float4.Zero));
                }
                if (!d.Trails || p.Trail.Count < 2)
                    continue;
                var trailColor = d.Color("TrailModule.colorOverLifetime", p.Age / p.Lifetime, p.Seed);
                if (d.Data.Boolean("TrailModule.inheritParticleColor", true))
                    trailColor *= color;
                if (d.Data.Integer("TrailModule.colorOverTrail.minMaxState") is 0 or 2)
                    trailColor *= d.Color("TrailModule.colorOverTrail", 0, p.Seed);
                var width = d.Data.Boolean("TrailModule.sizeAffectsWidth", true) ? size : 1;
                for (var i = 0; i < Math.Min(47, p.Trail.Count - 1); i++)
                {
                    var a = p.Trail[i].Position;
                    var b = p.Trail[i + 1].Position;
                    var t0 = (float)i / (p.Trail.Count - 1);
                    var t1 = (float)(i + 1) / (p.Trail.Count - 1);
                    float3 side = float3.Cross(b - a, particleEye - (a + b) * .5f);
                    side = side.LengthSquared() > .0000001f ? float3.Normalize(side) : float3.UnitX;
                    var s0 = side * width * d.Curve("TrailModule.widthOverTrail", 1 - t0, p.Seed) * .5f;
                    var s1 = side * width * d.Curve("TrailModule.widthOverTrail", 1 - t1, p.Seed) * .5f;
                    var a0 = a - s0;
                    var b0 = b - s1;
                    var b1 = b + s1;
                    var a1 = a + s0;
                    float4x4 corners = new float4x4(a0.X, a0.Y, a0.Z, t0, b0.X, b0.Y, b0.Z, t1, b1.X, b1.Y, b1.Z, t1, a1.X, a1.Y, a1.Z, t0);
                    Append(d, true, new(corners, trailColor, new(1, 1, 0, 0)));
                }
            }
            Flush();
            DrawAuthoredCompute();
        }
        finally
        {
            particleInstances.Clear();
            WorldUniform(Uniform("uParticleMode"), 0);
            WorldUniform(Uniform("uParticlePairedTextures"), 0);
            WorldUniform(Uniform("uTrail"), 0);
            DepthMask(true);
            Disable(GlCapability.Blend);
        }
    }
}
