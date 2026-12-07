using System.Runtime.InteropServices;
using Brutal.Numerics;
using BrutalForge.Graphics;
using static BrutalForge.Graphics.Gpu;
namespace BrutalForge.Runtime.Rendering;

public sealed partial class SceneRenderer
{
    internal bool InstanceProjectiles { get; set; } = true;
    internal readonly List<ParticleDrawInstance> projectileInstances = [];

    internal void DrawProjectiles<T>(List<T> projectiles, float alpha) where T : class, IProjectileVisual
    {
        Visual? pending = null;
        var pendingPart = -1;
        foreach (var hostile in projectiles)
        {
            if (hostile.VisualAge < 0)
                continue;
            var visual = SourceModel(hostile.PrefabId);
            // A single contributing immutable part preserves primitive and transparent blending order.
            // Animated and multipart effects retain their existing sampling and draw order.
            var partIndex = -1;
            var eligible = InstanceProjectiles && TryProjectilePart(visual, out partIndex);
            if (!eligible || !ReferenceEquals(pending, visual) || pendingPart != partIndex)
            {
                Flush();
                pending = null;
            }
            if (!eligible)
            {
                DrawSourceEffect(hostile.PrefabId, float3.Lerp(hostile.Previous, hostile.Position, alpha), hostile.Direction, hostile.VisualAge);
                continue;
            }
            if (partIndex < 0)
                continue;
            pending = visual;
            pendingPart = partIndex;
            float4x4.Invert(visual.Model.RootTransform, out var inverse);
            var forward = hostile.Direction;
            var up = Math.Abs(forward.Y) > .99f ? float3.UnitX : float3.UnitY;
            var pose = inverse * float4x4.CreateScale(visual.Model.RootScale)
                * float4x4.CreateWorld(float3.Lerp(hostile.Previous, hostile.Position, alpha), forward, up);
            projectileInstances.Add(new(pose, float4.One, float4.Zero));
        }
        Flush();

        void Flush()
        {
            if (pending == null || projectileInstances.Count == 0)
                return;
            var source = pending.Model.Parts[pendingPart];
            var material = source.Settings;
            var texture = pending.Parts[pendingPart].Texture;
            if (pending.ProjectileInstancePart != pendingPart)
            {
                pending.ProjectileInstances?.Dispose();
                pending.ProjectileInstances = null;
                pending.ProjectileInstancePart = pendingPart;
            }
            pending.ProjectileInstances ??= new(source.Vertices, indexedGeometry: true);
            ApplyGameMaterial(material);
            if (material.Transparent)
            {
                Enable(Capability.Blend);
                BlendFunc(BlendFactor.SrcAlpha, material.Additive ? BlendFactor.One : BlendFactor.OneMinusSrcAlpha);
                DepthMask(false);
            }
            WorldUniform(Uniform("uBakedLighting"), 0);
            WorldUniform(Uniform("uAlphaCutoff"), material.AlphaCutoff);
            WorldUniform(Uniform("uHasTexture"), SampleTextures && texture != 0 ? 1 : 0);
            WorldUniform(Uniform("uTint"), float3.One);
            BindTexture(TextureTarget.Texture2D, texture);
            FrontFace(source.Clockwise ^ projectileInstances[0].Pose.GetDeterminant() < 0 ? FrontFaceMode.Clockwise : FrontFaceMode.CounterClockwise);
            WorldUniform(Uniform("uRigidInstances"), 1);
            pending.ProjectileInstances.Draw(CollectionsMarshal.AsSpan(projectileInstances));
            drawCalls++;
            WorldUniform(Uniform("uRigidInstances"), 0);
            if (material.Transparent)
            {
                DepthMask(true);
                Disable(Capability.Blend);
            }
            projectileInstances.Clear();
        }
    }

    internal static bool TryProjectilePart(Visual visual, out int index)
    {
        index = -1;
        if (visual.Model.Clips.Count != 0)
            return false;
        for (var i = 0; i < visual.Parts.Length; i++)
        {
            var part = visual.Model.Parts[i];
            if (!part.Visible || part.Vertices.Length == 0)
                continue;
            var material = part.Settings;
            if (material.ObjectCubemap || material.Shader is not ("Native/Lit" or "Native/Unlit" or "Native/Retro" or "Native/Particles/Additive"))
                return false;
            var alpha = visual.Model.SpriteAlpha(i);
            // These surfaces multiply output alpha by material/sprite alpha. Transparent draws use
            // source-alpha blending with depth writes disabled, so zero alpha cannot affect the image.
            if (material.Transparent && (material.Color.W == 0 || alpha == 0))
                continue;
            if (index >= 0 || alpha != 1 || visual.TexturePaths[i] != part.Texture)
                return false;
            index = i;
        }
        return true;
    }
}
