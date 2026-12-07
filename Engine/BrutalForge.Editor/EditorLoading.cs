using Brutal.GlfwApi;
using Brutal.ImGuiApi;
using Brutal.Numerics;
using BrutalForge.Runtime.Player;
using BrutalForge.Runtime.Rendering;
using BrutalForge.Runtime.Text;
using static BrutalForge.Graphics.Gpu;
using BrutalForge.Graphics;
namespace BrutalForge.Editor;

public sealed partial class EditorApp
{
    private bool captureEditorLoading;
    private bool draggingEditorLoading;
    private float2 editorLoadingDragOffset;
    // Shares the editor window and GL/UI contexts: loading never starts a game.
    private bool DrawEditorLoading(UiContext ui, SplashRenderer logo, float progress, string stage)
    {
        Glfw.PollEvents();
        if (window.ShouldClose)
            return false;
        ui.Begin();
        var size = window.FramebufferSize;
        Viewport(0, 0, size.X, size.Y);
        ClearColor(new float4(.035f, .05f, .07f, 1));
        Clear(BrutalForge.Graphics.ClearMask.Color);
        var viewport = ImGui.GetMainViewport();
        var origin = viewport.Pos;
        var extent = viewport.Size;
        ImGui.SetNextWindowPos(origin);
        ImGui.SetNextWindowSize(extent);
        ImGui.Begin("BrutalForge Loading"u8, ImGuiWindowFlags.NoDecoration | ImGuiWindowFlags.NoMove | ImGuiWindowFlags.NoSavedSettings | ImGuiWindowFlags.NoDocking | ImGuiWindowFlags.NoBackground);
        var draw = ImGui.GetWindowDrawList();
        draw.AddRectFilled(origin, origin + extent, new ImColor8(12, 19, 27));
        // A geometric forge motif stays crisp at any display scale.
        var horizon = origin + new float2(extent.X * .65f, 55);
        for (var i = -10; i <= 15; i++)
            draw.AddLine(horizon, origin + new float2(i * 75, extent.Y * .7f), new ImColor8(26, 52, 65), 1);
        for (var y = 80f; y < extent.Y * .66f; y += 24)
            draw.AddLine(origin + new float2(0, y), origin + new float2(extent.X, y), new ImColor8(24, 43, 55), 1);
        draw.AddRectFilled(origin + new float2(36, 43), origin + new float2(42, 160), new ImColor8(246, 198, 58));
        draw.AddText(ImGui.GetFont(), 52, origin + new float2(34, 190), new ImColor8(240, 244, 248), "BrutalForge"u8);
        draw.AddText(origin + new float2(38, 256), new ImColor8(145, 164, 179), "Editor"u8);
        draw.AddText(origin + new float2(38, 301), new ImColor8(225, 231, 237), U8.Get(project.Name)[..^1]);
        draw.AddText(origin + new float2(38, 329), new ImColor8(153, 174, 189), U8.Get(stage)[..^1]);
        logo.Draw(new("BRUTAL", "Branding/BRUTAL/LOGO_BRUTAL_WHT.png", new(12 / 255f, 19 / 255f, 27 / 255f), 0, true), origin + new float2(extent.X - 192, extent.Y - 88), new float2(170, 60));
        var bar = origin + new float2(0, extent.Y - 5);
        draw.AddRectFilled(bar, origin + extent, new ImColor8(34, 46, 56));
        if (progress < 0)
        {
            var segment = Math.Clamp(extent.X * .2f, 80, 240);
            var x = (float)(ImGui.GetTime() * 220 % (extent.X + segment)) - segment;
            var left = Math.Clamp(x, 0, extent.X);
            var right = Math.Clamp(x + segment, 0, extent.X);
            if (right > left)
                draw.AddRectFilled(bar + new float2(left, 0), bar + new float2(right, 5), new ImColor8(246, 198, 58));
        }
        else
            draw.AddRectFilled(bar, bar + new float2(extent.X * Math.Clamp(progress, 0, 1), 5), new ImColor8(246, 198, 58));
        ImGui.SetCursorScreenPos(origin + new float2(extent.X - 37, 12));
        if (ImGui.InvisibleButton("##close-loading"u8, new float2(25, 25)))
            window.ShouldClose = true;
        var closeHovered = ImGui.IsItemHovered();
        var closeActive = ImGui.IsItemActive();
        var closePosition = origin + new float2(extent.X - 37, 12);
        if (closeHovered || closeActive)
            draw.AddRectFilled(closePosition, closePosition + new float2(25, 25), new ImColor8(185, 55, 55), 3);
        var closeColor = new ImColor8(240, 244, 248);
        draw.AddLine(closePosition + new float2(8, 8), closePosition + new float2(17, 17), closeColor, 2);
        draw.AddLine(closePosition + new float2(17, 8), closePosition + new float2(8, 17), closeColor, 2);

        var mouse = ImGui.GetMousePos();
        if (ImGui.IsMouseClicked(ImGuiMouseButton.Left) && ImGui.IsWindowHovered() && !closeHovered && !closeActive)
        {
            draggingEditorLoading = true;
            editorLoadingDragOffset = mouse - new float2(window.Position.X, window.Position.Y);
        }
        if (!ImGui.IsMouseDown(ImGuiMouseButton.Left) || window.GetAttribute(GlfwWindowAttribute.Focused) == 0)
            draggingEditorLoading = false;
        if (draggingEditorLoading)
        {
            // Use screen coordinates so moving the window does not feed back into the drag delta.
            var position = mouse - editorLoadingDragOffset;
            window.Position = new int2((int)MathF.Round(position.X), (int)MathF.Round(position.Y));
        }
        ImGui.End();
        ui.Render();
        if (captureEditorLoading && progress >= .7f && progress < 1)
        {
            Capture(size);
            File.Copy(editorCapturePath, Path.Combine(Path.GetTempPath(), prefabMode ? $"BrutalForge-loading-{Environment.ProcessId}.ppm" : "BrutalForge-loading.ppm"), true);
        }
        window.SwapBuffers();
        return !window.ShouldClose;
    }
    private void CenterEditorWindow(int2 requestedSize)
    {
        var loading = requestedSize.X == 620;
        static int2 PrefabSize(int2 available) => new(Math.Min(available.X, Math.Max(720, available.X / 2)), Math.Min(available.Y, Math.Max(480, available.Y / 2)));
        if (initialWindowPosition is { } position && initialWindowSize is { } parentSize)
        {
            var size = loading ? new int2(Math.Min(requestedSize.X, parentSize.X), Math.Min(requestedSize.Y, parentSize.Y)) : prefabMode ? PrefabSize(parentSize) : parentSize;
            window.Size = size;
            window.Position = position + (parentSize - size) / 2;
            return;
        }
        var monitor = Glfw.PrimaryMonitor;
        if (!monitor.Equals(GlfwMonitor.Null))
        {
            monitor.GetMonitorWorkArea(out var monitorPosition, out var area);
            var desired = prefabMode && !loading ? PrefabSize(requestedSize) : requestedSize;
            var size = new int2(Math.Min(desired.X, area.X), Math.Min(desired.Y, Math.Max(200, area.Y - 40)));
            window.Size = size;
            window.Position = monitorPosition + (area - size) / 2;
        }
        else
            window.Size = prefabMode && !loading ? PrefabSize(requestedSize) : requestedSize;
    }
}
