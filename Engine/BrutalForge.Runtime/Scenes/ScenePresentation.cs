using Brutal.Numerics;
using BrutalForge.Runtime.Text;
using BrutalForge.Runtime.Documents;
using Brutal.ImGuiApi;
using BrutalForge.Runtime.UI;
using System.Globalization;

namespace BrutalForge.Runtime.Scenes;

// Shared scene presentation: the player and editor display the same scene data.
/// <summary>Scene Presentation.</summary>
/// <remarks>Full reference: <seealso href="https://deviousdevs.co.nz/brutalforge/docs/api/BrutalForge.Runtime.Scenes.ScenePresentation.html">Open in Script Reference</seealso>.</remarks>
public static class ScenePresentation
{
    public static void Draw(SceneDocument scene, float2 origin, float2 size, float3 eye, float3 forward,
        float fieldOfView, bool showGrid = false, float nearPlane = .05f, float farPlane = 1000f)
        => Draw(scene, origin, size, eye, forward, fieldOfView, showGrid, true, nearPlane: nearPlane, farPlane: farPlane);

    public static void Draw(SceneDocument scene, float2 origin, float2 size, float3 eye, float3 forward,
        float fieldOfView, bool showGrid, bool expandCanvasToScreen, float3? up = null, float orthographicHeight = 0, BrutalForge.Runtime.Assets.PrimitiveMaterialLibrary? materials = null, float nearPlane = .05f, float farPlane = 1000f,
        BrutalForge.Runtime.Rendering.SceneViewMode viewMode = BrutalForge.Runtime.Rendering.SceneViewMode.Lit, Camera? camera = null)
    {
        var draw = ImGui.GetWindowDrawList();
        draw.AddRectFilled(origin, origin + size, new ImColor8(24, 28, 37));
        float4x4 view = float4x4.CreateLookAt(eye, eye + forward, up ?? float3.UnitY);
        (nearPlane, farPlane) = Camera.ClipPlanes(nearPlane, farPlane);
        float4x4 projection = orthographicHeight > 0 ? float4x4.CreateOrthographic(orthographicHeight * size.X / Math.Max(1,size.Y), orthographicHeight, nearPlane, farPlane) : float4x4.CreatePerspectiveFieldOfView(Math.Clamp(float.IsFinite(fieldOfView) ? fieldOfView : 70, 1, 179) * MathF.PI / 180, Math.Max(.1f, size.X / Math.Max(1, size.Y)), nearPlane, farPlane);
        projection.M33 = 2 * projection.M33 - projection.M34;
        projection.M43 = 2 * projection.M43 - projection.M44;
        float4x4 vp = view * projection;
        bool Project(float3 p, out float2 screen)
        {
            float4 v = float4.Transform(new float4(p, 1), vp);
            screen = default;
            if (v.W <= 0 || v.Z < -v.W || v.Z > v.W)
                return false;
            screen = origin + new float2((v.X / v.W * .5f + .5f) * size.X, (.5f - v.Y / v.W * .5f) * size.Y);
            return true;
        }
        void Line(float3 a, float3 b, ImColor8 color)
        {
            if (Project(a, out var x) && Project(b, out var y))
                draw.AddLine(x, y, color);
        }
        void GridLine(float3 a, float3 b, byte red, byte green, byte blue, byte baseAlpha)
        {
            var distance = float3.Distance((a + b) * .5f, eye);
            var t = Math.Clamp((distance - 30) / 110, 0, 1);
            var opacity = .6f * (1 - t * t * (3 - 2 * t));
            var alpha = (byte)(baseAlpha * opacity);
            if (alpha > 0)
                Line(a, b, new ImColor8(red, green, blue, alpha));
        }
        if (showGrid)
        {
            var centerX = MathF.Floor(eye.X / 10) * 10;
            var centerZ = MathF.Floor(eye.Z / 10) * 10;
            for (var i = -150; i <= 150; i++)
            {
                var x = centerX + i;
                var z = centerZ + i;
                var (red, green, blue, alpha) = i == 0 ? ((byte)115, (byte)125, (byte)140, (byte)180) : i % 10 == 0 ? ((byte)95, (byte)105, (byte)120, (byte)120) : ((byte)75, (byte)85, (byte)100, (byte)65);
                for (var start = -150; start < 150; start += 20)
                {
                    var end = Math.Min(start + 20, 150);
                    GridLine(new(x, .01f, centerZ + start), new(x, .01f, centerZ + end), red, green, blue, alpha);
                    GridLine(new(centerX + start, .01f, z), new(centerX + end, .01f, z), red, green, blue, alpha);
                }
            }
        }
        // Camera.NearBlur: a near depth of field (perspective only).
        var nearBlur = camera is { NearBlur: > 0 } && orthographicHeight <= 0 ? (camera.NearBlur, camera.NearBlurRadius, nearPlane, farPlane) : default;
        PrimitiveScenePresentation.Draw(scene, origin, size, eye, vp, materials, viewMode, nearBlur);
        var canvasSettings = CanvasSettings.From(scene.Root);
        if (!expandCanvasToScreen)
            canvasSettings = canvasSettings with
            {
                ExpandToScreen = false
            };
        float2 logicalSize = canvasSettings.LogicalSize(new float2(size.X, size.Y));
        var layout = UiLayoutSystem.Calculate(scene.Root, logicalSize);
        var factor = Math.Min(size.X / canvasSettings.ReferenceResolution.X, size.Y / canvasSettings.ReferenceResolution.Y);
        var canvas = origin + (canvasSettings.ExpandToScreen ? new float2(0) : (size - new float2(canvasSettings.ReferenceResolution.X, canvasSettings.ReferenceResolution.Y) * factor) * .5f);
        foreach (var component in scene.Root.Descendants("component").Where(c => (string?)c.Property("type") == "Engine.UI.Text" && (bool?)c.Property("enabled") != false && c.Ancestors("entity").All(e => (bool?)e.Property("active") != false)))
        {
            if (SceneObjects.CanvasFor(component.Parent!) == null || SceneObjects.RectData(component.Parent!) == null)
                continue;
            var text = component.Children("property").FirstOrDefault(p => (string?)p.Property("name") is "text" or "content")?.Value ?? "Text";
            var rect = layout.TryGetValue(component.Parent!, out var resolved) ? resolved : SceneObjects.ResolveRect(component.Parent!);
            var top = canvas + new float2(rect.Min.X, logicalSize.Y - rect.Max.Y) * factor;
            var bottom = canvas + new float2(rect.Max.X, logicalSize.Y - rect.Min.Y) * factor;
            var fontText = component.Children("property").FirstOrDefault(p => (string?)p.Property("name") == "fontSize")?.Value;
            var font = float.TryParse(fontText, CultureInfo.InvariantCulture, out var n) ? n : 48;
            var autoSize = bool.TryParse(component.Children("property").FirstOrDefault(p => (string?)p.Property("name") == "autoSize")?.Value, out var enabled) && enabled;
            var maxText = component.Children("property").FirstOrDefault(p => (string?)p.Property("name") == "maxSize")?.Value;
            var minText = component.Children("property").FirstOrDefault(p => (string?)p.Property("name") == "minSize")?.Value;
            var maxSize = float.TryParse(maxText, CultureInfo.InvariantCulture, out var maxParsed) && float.IsFinite(maxParsed) ? Math.Max(0, maxParsed) : Math.Max(0, font);
            var minSize = float.TryParse(minText, CultureInfo.InvariantCulture, out var minParsed) && float.IsFinite(minParsed) ? Math.Max(0, minParsed) : 1;
            var colorText = component.Children("property").FirstOrDefault(p => (string?)p.Property("name") == "color")?.Value;
            var colorValues = colorText?.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            var color = new ImColor8(235, 240, 255);
            if (colorValues?.Length == 4 && colorValues.All(v => float.TryParse(v, CultureInfo.InvariantCulture, out _)))
            {
                var rgba = colorValues.Select(v => (byte)(Math.Clamp(float.Parse(v, CultureInfo.InvariantCulture), 0, 1) * 255)).ToArray();
                color = new ImColor8(rgba[0], rgba[1], rgba[2], rgba[3]);
            }
            var fontPixels = Math.Max(8, font * factor);
            if (autoSize)
            {
                var maxPixels = maxSize * factor;
                ImGui.PushFont(ImGui.GetFont(), Math.Max(1, maxPixels));
                var measured = ImGui.CalcTextSize(U8.Get(text));
                ImGui.PopFont();
                var fit = Math.Min((bottom.X - top.X) / Math.Max(1, measured.X), (bottom.Y - top.Y) / Math.Max(1, measured.Y));
                var fitted = Math.Clamp(maxSize * Math.Min(1, fit), Math.Min(minSize, maxSize), Math.Max(minSize, maxSize));
                fontPixels = fitted * factor;
            }
            draw.AddText(ImGui.GetFont(), fontPixels, top, color, U8.Get(text)[..^1]);
        }
    }
}
