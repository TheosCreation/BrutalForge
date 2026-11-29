using Brutal.Numerics;
using BrutalForge.Runtime.Documents;
using Brutal.ImGuiApi;
using BrutalForge.Runtime.Scenes;

namespace BrutalForge.Editor;

public sealed partial class EditorApp
{
    private readonly SceneObjectIndex documentObjects = new(), runtimeObjects = new();
    /// <summary>Lookups over the edited scene, kept current as it changes.</summary>
    private SceneObjectIndex DocumentObjects
    {
        get
        {
            documentObjects.Track(document.Scene.Root);
            return documentObjects;
        }
    }
    private void DrawSceneIcons(float2 origin, float2 size)
    {
        hoveredSceneIcon = null;
        if (!showSceneIcons || size.X < 1 || size.Y < 1)
            return;
        var scene = play?.Inspection?.Hierarchy ?? document.Scene.Root;
        var index = ReferenceEquals(scene, document.Scene.Root) ? DocumentObjects : runtimeObjects;
        index.Track(scene);
        var selectedIds = new HashSet<string>(StringComparer.Ordinal);
        IEnumerable<string> selection = play == null ? selected == null ? [] : hierarchySelection.Append(selected) : runtimeSelected == null ? [] : [runtimeSelected];
        foreach (var selectedId in selection)
            if (index.Find(selectedId) is { Name: "entity" } selectedNode)
                foreach (var descendant in selectedNode.DescendantsAndSelf("entity"))
                    if (descendant.Property("id") is { } id)
                        selectedIds.Add(id.Value);
        var draw = ImGui.GetWindowDrawList();
        var mouse = ImGui.GetIO().MousePos;
        float4x4 view = float4x4.CreateLookAt(camera.Eye, camera.Eye + camera.Forward, camera.Up);
        float4x4 projection = camera.Projection(size.X / size.Y);
        projection.M33 = 2 * projection.M33 - projection.M34;
        projection.M43 = 2 * projection.M43 - projection.M44;
        float4x4 vp = view * projection;
        bool Project(float3 point, out float2 screen)
        {
            float4 clip = float4.Transform(new float4(point, 1), vp);
            if (clip.W <= .04f || clip.Z < -clip.W || clip.Z > clip.W)
            {
                screen = default;
                return false;
            }
            screen = origin + new float2((clip.X / clip.W + 1) * size.X * .5f, (1 - clip.Y / clip.W) * size.Y * .5f);
            return screen.X >= origin.X - 40 && screen.X <= origin.X + size.X + 40 && screen.Y >= origin.Y - 40 && screen.Y <= origin.Y + size.Y + 40;
        }
        void WorldLine(float3 a, float3 b, ImColor8 color, float thickness = 1)
        {
            if (Project(a, out var p) && Project(b, out var q))
                draw.AddLine(p, q, color, thickness);
        }
        void WorldCircle(float3 center, float3 axisA, float3 axisB, float radius, ImColor8 color)
        {
            const int segments = 32;
            float3 previous = center + axisA * radius;
            for (var i = 1; i <= segments; i++)
            {
                var angle = i * MathF.Tau / segments;
                var next = center + (axisA * MathF.Cos(angle) + axisB * MathF.Sin(angle)) * radius;
                WorldLine(previous, next, color);
                previous = next;
            }
        }
        var closest = float.MaxValue;
        foreach (var icon in index.Icons)
        {
            var node = icon.Entity;
            var (light, source, listener, sceneCamera) = (icon.Light, icon.AudioSource, icon.AudioListener, icon.Camera);
            var particle = play == null ? icon.Particles : null;
            if (light == null && source == null && listener == null && sceneCamera == null && particle == null)
                continue;
            float4x4 matrix = SceneDocument.World(node);
            var imported = (document.Scene.Root.Name == "level" || document.Scene.Root.Name == "prefab" && node.Child("transform")?.Property("world") != null) && (bool?)node.Child("transform")?.Property("native") != true && !((string?)node.Property("id") ?? "").StartsWith("runtime-", StringComparison.Ordinal);
            if (imported)
                matrix = float4x4.CreateScale(1, 1, -1) * matrix * float4x4.CreateScale(1, 1, -1);
            float3 center = matrix.Translation;
            if (!Project(center, out var p))
                continue;
            var id = (string?)node.Property("id");
            if (id == null)
                continue;
            var chosen = selectedIds.Contains(id);
            float3 forward = float3.TransformNormal(-float3.UnitZ, matrix);
            if (forward.LengthSquared() < .0001f)
                forward = -float3.UnitZ;
            else
                forward = float3.Normalize(forward);
            float3 right = float3.Cross(forward, float3.UnitY);
            if (right.LengthSquared() < .0001f)
                right = float3.UnitX;
            else
                right = float3.Normalize(right);
            float3 up = float3.Normalize(float3.Cross(right, forward));
            if (light != null)
            {
                var kind = LightKindOf(light);
                var color = new ImColor8(255, 221, 99);
                draw.AddCircleFilled(p, 5, color);
                draw.AddCircle(p, 8, color);
                for (var i = 0; i < 8; i++)
                {
                    var angle = i * MathF.Tau / 8;
                    var direction = new float2(MathF.Cos(angle), MathF.Sin(angle));
                    draw.AddLine(p + direction * 10, p + direction * 15, color, 1.5f);
                }
                if (kind == LightKind.Directional)
                {
                    WorldLine(center, center + forward * 1.5f, color, 2);
                    WorldLine(center + forward * 1.5f, center + forward * 1.15f + right * .2f, color);
                    WorldLine(center + forward * 1.5f, center + forward * 1.15f - right * .2f, color);
                }
                if (chosen && kind != LightKind.Directional)
                {
                    var range = Math.Clamp(Number(light, 10, "m_Range", "range"), .1f, 1000);
                    var tint = new ImColor8(255, 221, 99, 110);
                    if (kind == LightKind.Spot)
                    {
                        var angle = Math.Clamp(Number(light, 30, "m_SpotAngle", "spotAngle"), 1, 179) * MathF.PI / 360;
                        var radius = MathF.Tan(angle) * range;
                        var end = center + forward * range;
                        WorldCircle(end, right, up, radius, tint);
                        foreach (float3 a in new[] { right, -right, up, -up })
                            WorldLine(center, end + a * radius, tint);
                    }
                    else
                    {
                        WorldCircle(center, right, up, range, tint);
                        WorldCircle(center, right, forward, range, tint);
                        WorldCircle(center, up, forward, range, tint);
                    }
                }
            }
            if (sceneCamera != null)
            {
                var color = new ImColor8(125, 210, 255);
                draw.AddRect(p - new float2(8, 6), p + new float2(4, 6), color, 2);
                draw.AddLine(p + new float2(4, -4), p + new float2(11, -8), color, 1.5f);
                draw.AddLine(p + new float2(4, 4), p + new float2(11, 8), color, 1.5f);
                draw.AddLine(p + new float2(11, -8), p + new float2(11, 8), color, 1.5f);
                if (chosen)
                {
                    var fov = Math.Clamp(Number(sceneCamera, 70, "m_FieldOfView", "fov"), 1, 179) * MathF.PI / 360;
                    var distance = 2f;
                    var half = MathF.Tan(fov * .5f) * distance;
                    var corners = new[] { center + forward * distance + right * half + up * half, center + forward * distance - right * half + up * half, center + forward * distance - right * half - up * half, center + forward * distance + right * half - up * half };
                    for (var i = 0; i < 4; i++)
                    {
                        WorldLine(center, corners[i], new ImColor8(125, 210, 255, 150));
                        WorldLine(corners[i], corners[(i + 1) % 4], new ImColor8(125, 210, 255, 150));
                    }
                }
            }
            if (source != null || listener != null)
            {
                var color = listener != null ? new ImColor8(120, 255, 190) : new ImColor8(189, 155, 255);
                draw.AddRectFilled(p - new float2(9, 3), p - new float2(4, -3), color);
                draw.AddLine(p - new float2(4, -4), p + new float2(2, -8), color, 2);
                draw.AddLine(p - new float2(4, 4), p + new float2(2, 8), color, 2);
                draw.AddLine(p + new float2(2, -8), p + new float2(2, 8), color, 2);
                for (var i = 0; i < 2; i++)
                {
                    var x = 7 + i * 4;
                    draw.AddLine(p + new float2(x, -6 - i * 2), p + new float2(x + 2, 0), color);
                    draw.AddLine(p + new float2(x + 2, 0), p + new float2(x, 6 + i * 2), color);
                }
                if (source != null && chosen)
                {
                    var range = Math.Clamp(Number(source, 30, "MaxDistance"), .1f, 1000);
                    var tint = new ImColor8(189, 155, 255, 110);
                    WorldCircle(center, right, up, range, tint);
                    WorldCircle(center, right, forward, range, tint);
                    WorldCircle(center, up, forward, range, tint);
                }
            }
            if (particle != null)
            {
                var playing = particlePreviewPlaying && particlePreviewId == id;
                var color = playing ? new ImColor8(92, 235, 151) : new ImColor8(255, 166, 86);
                var badge = p + new float2(24, -24);
                draw.AddCircleFilled(badge, 10, new ImColor8(36, 39, 47, 220));
                draw.AddCircle(badge, 10, color, 0, 1.8f);
                draw.AddTriangleFilled(badge + new float2(-3, -5), badge + new float2(5, 0), badge + new float2(-3, 5), color);
            }
            var hitDistance = ((particle != null ? p + new float2(24, -24) : p) - mouse).LengthSquared();
            if (hitDistance < 196 && hitDistance < closest && ImGui.IsWindowHovered())
            {
                closest = hitDistance;
                hoveredSceneIcon = id;
                if (particle != null)
                {
                    ImGui.SetTooltip(particlePreviewPlaying && particlePreviewId == id ? "Stop particle preview"u8 : "Play particle preview"u8);
                    if (ImGui.IsMouseClicked(ImGuiMouseButton.Left))
                        ToggleParticlePreview(id);
                }
            }
        }
    }

    private static string? Field(AssetNode component, params string[] names) => component.Children("field").Concat(component.Children("property"))
        .FirstOrDefault(e => names.Contains((string?)e.Property("name")))?.Value;
    // m_Type is stored as a legacy name ("Directional"), a JSON number ("1") or a JSON string ("\"Directional\"").
    private static LightKind LightKindOf(AssetNode light)
    {
        var text = Field(light, "m_Type", "type")?.Trim().Trim('"');
        return Enum.TryParse<LightKind>(text, true, out var kind) && Enum.IsDefined(kind) ? kind : LightKind.Point;
    }
    private static float Number(AssetNode component, float fallback, params string[] names) =>
        float.TryParse(Field(component, names), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var value) && float.IsFinite(value) ? value : fallback;
}
