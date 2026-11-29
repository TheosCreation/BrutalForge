using Brutal.Numerics;
using System.Runtime.InteropServices;
using System.Runtime.CompilerServices;
using Brutal.OpenGlApi;
using BrutalForge.Runtime.Rendering;
using BrutalForge.Runtime.Text;
using static Brutal.OpenGlApi.OpenGl;

namespace BrutalForge.Runtime.Rendering;

public sealed partial class SceneRenderer
{
    internal void DrawVoidConsumption(float3 eye, float time)
    {
        float amount = 0;
        foreach (var boundary in sceneVisualFrame.Boundaries)
        {
            if (boundary.Style != LevelBoundaryStyle.DarkVoid || boundary.VoidEngulfDistance <= 0)
                continue;
            // Reach full darkness just above recovery height, before the player's
            // feet cross it. Looking away from the abyss cannot escape immersion.
            float fullBlackDistance = MathF.Min(2.5f, boundary.VoidEngulfDistance * 0.15f);
            float proximity = 1 - Math.Clamp((eye.Y - boundary.Height - fullBlackDistance)
                / (boundary.VoidEngulfDistance - fullBlackDistance), 0, 1);
            amount = Math.Max(amount, proximity * proximity * (3 - 2 * proximity));
        }
        if (amount > 0 && levelBoundaryMesh != null)
        {
            levelBoundaryProgram.Use();
            levelBoundaryProgram.Uniform(LevelBoundaryUniform("uConsumptionPass"), 1);
            levelBoundaryProgram.Uniform(LevelBoundaryUniform("uConsumption"), amount);
            levelBoundaryProgram.Uniform(LevelBoundaryUniform("uConsumptionTime"), time);
            Disable(GlCapability.DepthTest);
            Disable(GlCapability.CullFace);
            Enable(GlCapability.Blend);
            BlendFunc(GL_SRC_ALPHA, GL_ONE_MINUS_SRC_ALPHA);
            DepthMask(false);
            levelBoundaryMesh.Draw();
            DepthMask(true);
            Disable(GlCapability.Blend);
            Enable(GlCapability.DepthTest);
            levelBoundaryProgram.Uniform(LevelBoundaryUniform("uConsumptionPass"), 0);
            worldProgram.Use();
        }

        amount = Math.Clamp(sceneVisualFrame.VoidConsumption, 0, 1);
        if (amount <= 0)
            return;
        hud.Clear();
        hud.Add(new(new(-1, -1, 0, 1), float3.Zero, amount));
        hud.Add(new(new(1, -1, 0, 1), float3.Zero, amount));
        hud.Add(new(new(1, 1, 0, 1), float3.Zero, amount));
        hud.Add(new(new(-1, -1, 0, 1), float3.Zero, amount));
        hud.Add(new(new(1, 1, 0, 1), float3.Zero, amount));
        hud.Add(new(new(-1, 1, 0, 1), float3.Zero, amount));
        Disable(GlCapability.CullFace);
        Disable(GlCapability.DepthTest);
        Enable(GlCapability.Blend);
        BlendFunc(GL_SRC_ALPHA, GL_ONE_MINUS_SRC_ALPHA);
        DepthMask(false);
        hudProgram.Use();
        hudVao.Bind();
        hudBuffer.Bind(GlBindTarget.ArrayBuffer);
        BufferData<HudVertex>(GlBindTarget.ArrayBuffer, CollectionsMarshal.AsSpan(hud), GlBufferUsage.StreamDraw);
        DrawArrays(GlTopology.Triangles, hud.Count);
        DepthMask(true);
        Disable(GlCapability.Blend);
        Enable(GlCapability.DepthTest);
    }
}
