using System.Text.Json.Nodes;
using Brutal.ImGuiApi;
using Brutal.Numerics;
using BrutalForge.Runtime.Documents;
using BrutalForge.Runtime.Scenes;
using BrutalForge.Runtime.Text;

namespace BrutalForge.Editor;

internal readonly record struct InteractableTargetValues(float3 Center, float3 Size);

internal static class InteractableTargetGizmos
{
    internal static bool Supported(AssetNode component) => TargetField(component) != null;

    internal static InteractableTargetValues Read(AssetNode component)
    {
        var root = Parse(component);
        return new(ReadVector(root, "Center", float3.Zero),
            float3.Max(float3.Abs(ReadVector(root, "Size", new(.7f))), new float3(.001f)));
    }

    internal static (float3 Min, float3 Max) Bounds(InteractableTargetValues values)
    {
        var half = values.Size * .5f;
        return (values.Center - half, values.Center + half);
    }

    internal static InteractableTargetValues Resize(InteractableTargetValues values, float4x4 delta)
    {
        var resized = ColliderGizmos.Resize("BoxCollider", new(values.Center, values.Size, 0, 0, 1), delta);
        return new(resized.Center, resized.Size);
    }

    internal static void Write(AssetNode component, InteractableTargetValues values)
    {
        var field = TargetField(component) ?? throw new InvalidDataException("Interactable target field is missing.");
        var root = Parse(component);
        Set(root, "Center", Vector(values.Center));
        Set(root, "Size", Vector(float3.Max(float3.Abs(values.Size), new float3(.001f))));
        field.Value = root.ToJsonString();
    }

    private static AssetNode? TargetField(AssetNode component) => component.Children().FirstOrDefault(field =>
        (string?)field.Property("name") == "Target"
        && ((string?)field.Property("memberType"))?.EndsWith(".InteractableTarget", StringComparison.Ordinal) == true);

    private static JsonObject Parse(AssetNode component)
    {
        var field = TargetField(component);
        try { return JsonNode.Parse(field?.Value ?? "") as JsonObject ?? new JsonObject(); }
        catch (System.Text.Json.JsonException) { return new JsonObject(); }
    }

    private static float3 ReadVector(JsonObject root, string name, float3 fallback)
    {
        if (Find(root, name) is not JsonObject vector)
            return fallback;
        return new(ReadNumber(vector, "X", fallback.X), ReadNumber(vector, "Y", fallback.Y), ReadNumber(vector, "Z", fallback.Z));
    }

    private static float ReadNumber(JsonObject root, string name, float fallback)
    {
        try { return Find(root, name)?.GetValue<float>() ?? fallback; }
        catch (InvalidOperationException) { return fallback; }
    }

    private static JsonNode? Find(JsonObject root, string name) => root.FirstOrDefault(pair =>
        pair.Key.Equals(name, StringComparison.OrdinalIgnoreCase)).Value;

    private static void Set(JsonObject root, string name, JsonNode value)
    {
        var key = root.Select(pair => pair.Key).FirstOrDefault(key => key.Equals(name, StringComparison.OrdinalIgnoreCase)) ?? name;
        root[key] = value;
    }

    private static JsonObject Vector(float3 value) => new() { ["X"] = value.X, ["Y"] = value.Y, ["Z"] = value.Z };
}

public sealed partial class EditorApp
{
    private string? interactableGizmoOwnerId;
    private int interactableGizmoIndex = -1;
    private bool interactableGizmoDragging;
    private InteractableTargetValues? interactableGizmoStart;

    private void InteractableTargetInspector(AssetNode component)
    {
        var owner = component.Ancestors("entity").First();
        if (ImGui.Button("Edit Target Box (T)"u8))
        {
            interactableGizmoOwnerId = (string?)owner.Property("id");
            interactableGizmoIndex = owner.Children("component").Where(InteractableTargetGizmos.Supported)
                .TakeWhile(candidate => !ReferenceEquals(candidate, component)).Count();
            interactableGizmoStart = null;
            colliderGizmoOwnerId = probeGizmoOwnerId = null;
            sceneTools.ForEach(tool => tool.Reset());
            transformTool = 1024;
        }
        ImGui.TextWrapped("Drag a box face to resize the interaction target. Opposite face stays fixed. Snap follows the scene grid; Shift bypasses snap."u8);
    }

    private AssetNode? ActiveInteractableTarget(AssetNode owner)
    {
        var targets = owner.Children("component").Where(InteractableTargetGizmos.Supported).ToArray();
        var component = interactableGizmoOwnerId == (string?)owner.Property("id")
            ? targets.ElementAtOrDefault(interactableGizmoIndex)
            : targets.FirstOrDefault(candidate => (bool?)candidate.Property("enabled") != false);
        return component != null && (bool?)component.Property("enabled") != false ? component : null;
    }

    private bool DrawInteractableTargetGizmo(AssetNode owner, float4x4 reflect, float4x4 view, float4x4 projection, float2 origin, float2 size)
    {
        var component = ActiveInteractableTarget(owner);
        if (component == null || play != null || transformTool != 1024)
            return false;
        if (!interactableGizmoDragging && !SceneGizmo.bf_gizmo_using())
            interactableGizmoStart = InteractableTargetGizmos.Read(component);
        var current = interactableGizmoStart ?? InteractableTargetGizmos.Read(component);
        var bounds = InteractableTargetGizmos.Bounds(current);
        var world = reflect * SceneDocument.World(owner) * reflect;
        var model = world;
        var scale = new float3(new float3(world.M11, world.M12, world.M13).Length(),
            new float3(world.M21, world.M22, world.M23).Length(), new float3(world.M31, world.M32, world.M33).Length());
        var snap = new float3(moveSnapStep / Math.Max(.0001f, scale.X), moveSnapStep / Math.Max(.0001f, scale.Y),
            moveSnapStep / Math.Max(.0001f, scale.Z));
        var changed = SceneGizmo.DrawBounds(origin, size, view, projection, ref model, bounds.Min, bounds.Max,
            SceneTransformTools.SnapEnabled(moveSnap, ImGui.GetIO().KeyShift), snap, ColliderGizmos.Rgb(255, 205, 50));
        if (SceneGizmo.bf_gizmo_using())
            interactableGizmoDragging = true;
        if (changed && float4x4.Invert(world, out var inverse))
            Change(() => InteractableTargetGizmos.Write(component, InteractableTargetGizmos.Resize(current, model * inverse)), true);
        if (interactableGizmoDragging && !SceneGizmo.bf_gizmo_using())
        {
            interactableGizmoDragging = false;
            interactableGizmoStart = null;
            document.EndGesture();
        }
        return true;
    }

    private void DrawInteractableTargetOutline(AssetNode owner, float4x4 reflect, float4x4 view, float4x4 projection, float2 origin, float2 size)
    {
        if (play != null || ActiveInteractableTarget(owner) is not { } component)
            return;
        var bounds = InteractableTargetGizmos.Bounds(InteractableTargetGizmos.Read(component));
        var matrix = reflect * SceneDocument.World(owner) * reflect * view * projection;
        var draw = ImGui.GetWindowDrawList();
        var color = new ImColor8(255, 205, 50);
        draw.PushClipRect(origin, origin + size, true);
        for (var i = 0; i < 8; i++)
        for (var axis = 0; axis < 3; axis++)
        {
            if ((i & (1 << axis)) != 0)
                continue;
            if (Project(i, out var a) && Project(i | (1 << axis), out var b))
                draw.AddLine(a, b, color, 1.5f);
        }
        draw.PopClipRect();

        bool Project(int index, out float2 screen)
        {
            var point = new float3((index & 1) == 0 ? bounds.Min.X : bounds.Max.X,
                (index & 2) == 0 ? bounds.Min.Y : bounds.Max.Y, (index & 4) == 0 ? bounds.Min.Z : bounds.Max.Z);
            var clip = float4.Transform(new float4(point, 1), matrix);
            screen = origin + new float2((clip.X / clip.W + 1) * size.X * .5f, (1 - clip.Y / clip.W) * size.Y * .5f);
            return clip.W > .04f && clip.Z >= -clip.W && clip.Z <= clip.W;
        }
    }
}
