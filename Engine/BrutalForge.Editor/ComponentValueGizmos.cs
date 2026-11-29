using Brutal.ImGuiApi;
using Brutal.Numerics;
using BrutalForge.Runtime.Documents;
using BrutalForge.Runtime.Rendering;
using BrutalForge.Runtime.Scenes;
using BrutalForge.Runtime.Text;
using BrutalForge.Editor.Contracts;

namespace BrutalForge.Editor;

internal static class ComponentValueGizmos
{
    internal static float PixelsPerWorldUnit(float cameraDepth, float viewportHeight, float verticalFov)
    {
        if (!float.IsFinite(cameraDepth) || cameraDepth <= 0 || !float.IsFinite(viewportHeight) || viewportHeight <= 0
            || !float.IsFinite(verticalFov) || verticalFov <= 0 || verticalFov >= MathF.PI)
            return 0;
        return viewportHeight / (2 * cameraDepth * MathF.Tan(verticalFov * .5f));
    }

    internal static string Key(string type, AssetNode component)
    {
        if (component.Property("id") is { Value.Length: > 0 } id)
            return "id:" + id.Value;
        var owner = component.AncestorsAndSelf().FirstOrDefault(node => node.Name is "entity" or "rect");
        var ownerId = (string?)owner?.Property("id") ?? "root";
        if (component.Name is "transform" or "rect-transform")
            return ownerId + "|" + type;
        var index = owner?.Children("component").TakeWhile(candidate => !ReferenceEquals(candidate, component)).Count(candidate => (string?)candidate.Property("type") == type) ?? 0;
        return ownerId + "|" + type + "|" + index;
    }

    internal static AssetNode? Find(AssetNode owner, string type, string key)
    {
        if (type == "Engine.RectTransform")
            return owner.Child("rect-transform") ?? owner.Children("component").FirstOrDefault(component => (string?)component.Property("type") == type);
        if (type == "Engine.Transform")
            return owner.Child("transform") ?? owner.Children("component").FirstOrDefault(component => (string?)component.Property("type") == type);
        return owner.Children("component").FirstOrDefault(component => Key(type, component) == key);
    }
}

public sealed partial class EditorApp
{
    private double nextComponentValueInspection;
    private int componentValueInspectionIndex;
    private bool componentValueInspectionActive;

    private void DrawComponentValueGizmos(float2 origin, float2 size, ViewCamera viewCamera)
    {
        if (visibleComponentValues.Count == 0 || size.X < 1 || size.Y < 1)
        {
            RestoreRuntimeInspectionTarget();
            return;
        }
        var scene = play?.Inspection?.Hierarchy ?? document.Scene.Root;
        var entries = VisibleComponentEntries(scene).ToArray();
        if (entries.Length == 0)
        {
            RestoreRuntimeInspectionTarget();
            return;
        }
        RefreshRuntimeComponentValues(entries.Select(entry => entry.OwnerId).Distinct(StringComparer.Ordinal).ToArray());
        var draw = ImGui.GetWindowDrawList();
        float4x4 view = float4x4.CreateLookAt(viewCamera.Eye, viewCamera.Eye + viewCamera.Forward, viewCamera.Up);
        float4x4 projection = viewCamera.Projection(size.X / size.Y);
        projection.M33 = 2 * projection.M33 - projection.M34;
        projection.M43 = 2 * projection.M43 - projection.M44;
        var vp = view * projection;
        foreach (var group in entries.GroupBy(entry => entry.OwnerId, StringComparer.Ordinal))
        {
            var first = group.First();
            var owner = first.Owner;
            float3 world = owner.Property("runtimeWorldPosition") is { } runtimePosition
                ? SceneDocument.Vector(runtimePosition.Value) : HierarchyObjectWorld(owner).Translation;
            float4 clip = float4.Transform(new float4(world, 1), vp);
            if (clip.W <= .04f || clip.Z < -clip.W || clip.Z > clip.W)
                continue;
            var anchor = origin + new float2((clip.X / clip.W + 1) * size.X * .5f, (1 - clip.Y / clip.W) * size.Y * .5f);
            if (anchor.X < origin.X || anchor.X > origin.X + size.X || anchor.Y < origin.Y || anchor.Y > origin.Y + size.Y)
                continue;
            var textLineHeight = ImGui.GetTextLineHeight();
            var scale = (viewCamera.Orthographic ? size.Y/viewCamera.OrthographicHeight : ComponentValueGizmos.PixelsPerWorldUnit(clip.W, size.Y, viewCamera.Fov * MathF.PI / 180)) * .2f / textLineHeight;
            if (!float.IsFinite(scale) || scale <= 0)
                continue;
            var lineHeight = textLineHeight * scale;
            var fontSize = ImGui.GetFontSize() * scale;
            var y = anchor.Y - 4 * scale;
            foreach (var entry in group)
            {
                var component = entry.Component;
                if (play?.GetInspectionSelection(entry.OwnerId) is { } liveOwner)
                    component = ComponentValueGizmos.Find(liveOwner, entry.Type, entry.Key) ?? component;
                var lines = ComponentLines(entry.Type, component).ToArray();
                var width = lines.Max(line => ImGui.CalcTextSize(U8.Get(line)).X) * scale;
                var boxSize = new float2(width + 12 * scale, lineHeight * lines.Length + 8 * scale);
                var boxMin = new float2(Math.Clamp(anchor.X + 10 * scale, origin.X, Math.Max(origin.X, origin.X + size.X - boxSize.X)), y);
                var boxMax = boxMin + boxSize;
                draw.AddLine(anchor, boxMin + new float2(0, 8 * scale), new ImColor8(110, 205, 255, 190), 1.5f * scale);
                draw.AddRectFilled(boxMin, boxMax, new ImColor8(16, 19, 24, 220), 4 * scale);
                draw.AddRect(boxMin, boxMax, new ImColor8(110, 205, 255, 210), 4 * scale, ImDrawFlags.None, scale);
                for (var i = 0; i < lines.Length; i++)
                    draw.AddText(ImGui.GetFont(), fontSize, boxMin + new float2(6 * scale, 4 * scale + i * lineHeight), i == 0 ? new ImColor8(130, 215, 255) : new ImColor8(235, 238, 244), U8.Get(lines[i])[..^1]);
                y = boxMax.Y + 4 * scale;
            }
        }
    }

    private IEnumerable<(AssetNode Owner, string OwnerId, string Type, string Key, AssetNode Component)> VisibleComponentEntries(AssetNode scene)
    {
        foreach (var owner in scene.Descendants().Where(node => node.Name is "entity" or "rect"))
        {
            var ownerId = (string?)owner.Property("id");
            if (ownerId == null)
                continue;
            if (owner.Child("rect-transform") is { } rect)
            {
                var key = ComponentValueGizmos.Key("Engine.RectTransform", rect);
                if (visibleComponentValues.Contains(key))
                    yield return (owner, ownerId, "Engine.RectTransform", key, rect);
            }
            else if (owner.Child("transform") is { } transform)
            {
                var key = ComponentValueGizmos.Key("Engine.Transform", transform);
                if (visibleComponentValues.Contains(key))
                    yield return (owner, ownerId, "Engine.Transform", key, transform);
            }
            foreach (var component in owner.Children("component"))
            {
                var type = (string?)component.Property("type") ?? "Component";
                if (type is "Engine.Transform" or "Engine.RectTransform")
                    continue;
                var key = ComponentValueGizmos.Key(type, component);
                if (visibleComponentValues.Contains(key))
                    yield return (owner, ownerId, type, key, component);
            }
        }
    }

    private static IEnumerable<string> ComponentLines(string type, AssetNode component)
    {
        yield return ComponentName(type);
        if (component.Name is "transform" or "rect-transform")
        {
            foreach (var property in component.Properties().Where(property => property.Name is not ("id" or "type" or "world")))
                yield return FieldName(property.Name) + ": " + property.Value;
        }
        foreach (var field in component.Children().Where(child => child.Name is "field" or "property"))
            foreach (var line in FieldLines(field, ""))
                yield return line;
    }

    private static IEnumerable<string> FieldLines(AssetNode field, string prefix)
    {
        var name = (string?)field.Property("name") ?? field.Name;
        if (InternalField(name))
            yield break;
        var label = prefix + FieldName(name);
        if (field.HasChildren)
        {
            foreach (var child in field.Children())
            foreach (var line in FieldLines(child, label + " / "))
                yield return line;
        }
        else
            yield return label + ": " + (field.Property("ref")?.Value ?? field.Value);
    }

    private void RefreshRuntimeComponentValues(string[] ownerIds)
    {
        if (play == null)
            return;
        var targets = runtimeSelected == null ? ownerIds : ownerIds.Append(runtimeSelected).Distinct(StringComparer.Ordinal).ToArray();
        if (targets.Length == 0)
        {
            RestoreRuntimeInspectionTarget();
            return;
        }
        componentValueInspectionActive = true;
        if (ImGui.GetTime() < nextComponentValueInspection)
            return;
        componentValueInspectionIndex %= targets.Length;
        play.InspectObject(targets[componentValueInspectionIndex++]);
        nextComponentValueInspection = ImGui.GetTime() + .2;
    }

    private void RestoreRuntimeInspectionTarget()
    {
        if (!componentValueInspectionActive || play == null)
            return;
        componentValueInspectionActive = false;
        if (runtimeSelected != null)
            play.InspectObject(runtimeSelected);
    }

    private bool TryGetGameGizmoCamera(out ViewCamera gameCamera)
    {
        var hierarchy = play?.Inspection?.Hierarchy;
        if (hierarchy?.Property("runtimeCameraEye") is { } eye && hierarchy.Property("runtimeCameraForward") is { } forward)
        {
            var direction = SceneDocument.Vector(forward.Value);
            if (direction.LengthSquared() > .00001f)
            {
                gameCamera = new(SceneDocument.Vector(eye.Value), float3.Normalize(direction), float3.UnitY, SceneCamera()?.Fov ?? 70);
                return true;
            }
        }
        if (SceneCamera() is { } authored)
        {
            gameCamera = authored;
            return true;
        }
        gameCamera = new(float3.Zero, -float3.UnitZ, float3.UnitY, 70);
        return false;
    }
}
