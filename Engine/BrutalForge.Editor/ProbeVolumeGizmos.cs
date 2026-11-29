using Brutal.ImGuiApi;
using Brutal.Numerics;
using BrutalForge.Runtime.Audio;
using BrutalForge.Runtime.Documents;
using BrutalForge.Runtime.Scenes;

namespace BrutalForge.Editor;

internal static class ProbeVolumeGizmos
{
    internal static bool Supported(AssetNode component) => (string?)component.Property("type") == "Engine.AcousticProbeVolume";

    internal static float3 Read(AssetNode component) => float3.Max(ComponentDocument.Load<AcousticProbeVolume>(component).Size, new(.001f));

    internal static (float3 Min, float3 Max) Bounds(float3 size)
    {
        float3 half = size * .5f;
        return (-half, half);
    }

    internal static float4x4 World(AssetNode owner, float4x4 reflection) => reflection * SceneDocument.World(owner) * reflection;

    internal static float3 Resize(float3 size, float4x4 delta)
    {
        float3 scale = new(
            float3.TransformNormal(float3.UnitX, delta).Length(),
            float3.TransformNormal(float3.UnitY, delta).Length(),
            float3.TransformNormal(float3.UnitZ, delta).Length());
        // The volume is centered on the entity with no authored offset, so a one-sided
        // drag grows both faces and keeps the box centered under the cursor.
        var factor = float3.Max(scale * 2f - float3.One, new(.0001f));
        return float3.Max(size * factor, new(.001f));
    }

    internal static void Write(AssetNode component, float3 size)
    {
        var volume = ComponentDocument.Load<AcousticProbeVolume>(component);
        volume.Size = float3.Max(size, new(.001f));
        volume.SyncToDocument(component);
    }
}

public sealed partial class EditorApp
{
    private string? probeGizmoOwnerId;
    private int probeGizmoIndex = -1;
    private bool probeGizmoDragging;
    private float3? probeGizmoStart;

    private void ActivateProbeGizmo(AssetNode component)
    {
        var owner = component.AncestorsAndSelf("entity").FirstOrDefault();
        if (owner?.Property("id") is not { } id)
            return;
        navigationGizmoOwnerId = null;
        probeGizmoOwnerId = id.Value;
        probeGizmoIndex = owner.Children("component").Where(ProbeVolumeGizmos.Supported).TakeWhile(candidate => !ReferenceEquals(candidate, component)).Count();
        probeGizmoStart = null;
        transformTool = 1024;
    }

    private void ProbeVolumeInspector(AssetNode component)
    {
        var owner = component.AncestorsAndSelf("entity").FirstOrDefault();
        var active = ActiveProbeGizmo(owner) == component;
        if (ImGui.Button(active ? "Editing Volume"u8 : "Edit Volume"u8))
            ActivateProbeGizmo(component);
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Show probe volume size handles in the Scene view. Uses the Rect tool (T). Hold Shift for fine control."u8);
    }

    private AssetNode? ActiveProbeGizmo(AssetNode? owner)
    {
        if (owner == null || probeGizmoOwnerId != (string?)owner.Property("id") || probeGizmoIndex < 0)
            return null;
        return owner.Children("component").Where(ProbeVolumeGizmos.Supported).ElementAtOrDefault(probeGizmoIndex);
    }

    private void DrawProbeDebug(AssetNode owner, float4x4 reflect, float4x4 view, float4x4 projection, float2 origin, float2 size)
    {
        if (!AcousticScene.Enabled(owner)) return;
        var draw = ImGui.GetWindowDrawList();
        var matrix = view * projection;
        draw.PushClipRect(origin, origin + size, true);
        foreach (var component in owner.Children("component").Where(c => ProbeVolumeGizmos.Supported(c) && (bool?)c.Property("enabled") != false))
        {
            float3[] probes;
            try
            {
                probes = AcousticScene.ProbePositions(ComponentDocument.Load<AcousticProbeVolume>(component), ProbeVolumeGizmos.World(owner, reflect));
            }
            catch (InvalidDataException) { continue; }
            foreach (var point in probes)
            {
                var clip = float4.Transform(new float4(point, 1), matrix);
                if (clip.W <= .04f || clip.Z < -clip.W || clip.Z > clip.W) continue;
                var screen = origin + new float2((clip.X / clip.W + 1) * size.X * .5f, (1 - clip.Y / clip.W) * size.Y * .5f);
                draw.AddCircleFilled(screen, 3, new ImColor8(90, 220, 255));
                draw.AddCircle(screen, 4, new ImColor8(0, 0, 0, 210));
            }
        }
        draw.PopClipRect();
    }

    private bool DrawProbeGizmo(AssetNode owner, float4x4 reflect, float4x4 view, float4x4 projection, float2 origin, float2 size)
    {
        var component = ActiveProbeGizmo(owner);
        if (component == null || play != null || transformTool != 1024)
            return false;
        if (!probeGizmoDragging && !SceneGizmo.bf_gizmo_using())
            probeGizmoStart = ProbeVolumeGizmos.Read(component);
        var current = probeGizmoStart ?? ProbeVolumeGizmos.Read(component);
        var bounds = ProbeVolumeGizmos.Bounds(current);
        var original = ProbeVolumeGizmos.World(owner, reflect);
        var model = original;
        var localScale = new float3(
            new float3(original.M11, original.M12, original.M13).Length(),
            new float3(original.M21, original.M22, original.M23).Length(),
            new float3(original.M31, original.M32, original.M33).Length());
        var snap = new float3(moveSnapStep / Math.Max(.0001f, localScale.X), moveSnapStep / Math.Max(.0001f, localScale.Y), moveSnapStep / Math.Max(.0001f, localScale.Z));
        var changed = SceneGizmo.DrawBounds(origin, size, view, projection, ref model, bounds.Min, bounds.Max, SceneTransformTools.SnapEnabled(moveSnap, ImGui.GetIO().KeyShift), snap, ColliderGizmos.ProbeVolumeWhite);
        if (SceneGizmo.bf_gizmo_using())
            probeGizmoDragging = true;
        if (changed && float4x4.Invert(original, out var inverse))
        {
            var resized = ProbeVolumeGizmos.Resize(current, model * inverse);
            Change(() => ProbeVolumeGizmos.Write(component, resized), true);
            RefreshViewport();
        }
        if (probeGizmoDragging && !SceneGizmo.bf_gizmo_using())
        {
            probeGizmoDragging = false;
            probeGizmoStart = null;
            document.EndGesture();
        }
        return true;
    }
}
