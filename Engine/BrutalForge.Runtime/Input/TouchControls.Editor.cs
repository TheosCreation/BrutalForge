using System.Text.Json;
using Brutal.ImGuiApi;
using Brutal.Numerics;
using BrutalForge.Runtime.Logging;
using BrutalForge.Runtime.Text;

namespace BrutalForge.Runtime.Input;

/// <summary>
/// The touch layout editor: the player drags the on-screen buttons where their thumbs fall and resizes them (pinch with a
/// second finger, or the − and + buttons), then taps Done. Games open it from their options with <see cref="BeginEditing"/>
/// and keep the result with <see cref="UseCustomLayout"/>.
/// </summary>
public sealed partial class TouchControls
{
    private const float MinimumRadius = .03f, MaximumRadius = .16f, ResizeStep = 1.12f;
    private static IReadOnlyList<TouchButton>? defaultLayout;
    private static string? customLayoutPath;
    private readonly Dictionary<int, float2> editorFingers = [];
    private int selected = -1, dragFinger = -1, pinchFinger = -1;
    private float2 dragGrab;
    private float pinchDistance, pinchRadius;
    private bool rawTouches;

    private enum EditorTool { Smaller, Bigger, Reset, Done }
    private static readonly string[] EditorToolLabels = ["-", "+", "RESET", "DONE"];

    /// <summary>The layout editor is open: it draws over everything and takes every touch until the player taps Done.</summary>
    public static bool Editing
    {
        get; private set;
    }

    /// <summary>Raised when the player closes the editor (Done); the layout is already saved.</summary>
    public static event Action? EditingFinished;

    /// <summary>Opens the layout editor (see <see cref="Editing"/>).</summary>
    public static void BeginEditing()
    {
        if (Supported)
            Editing = true;
    }

    /// <summary>
    /// Keeps the player's own button positions and sizes in <paramref name="path"/> (JSON), over the current
    /// <see cref="Layout"/>, which stays the default that Reset returns to. Call after setting <see cref="Layout"/>.
    /// </summary>
    public static void UseCustomLayout(string path)
    {
        defaultLayout = Layout;
        customLayoutPath = path;
        if (!File.Exists(path))
            return;
        try
        {
            var saved = JsonSerializer.Deserialize<Dictionary<string, float[]>>(File.ReadAllText(path)) ?? [];
            Layout = Layout.Select(button => saved.TryGetValue(button.Label, out var place) && place is [var x, var y, var radius]
                && float.IsFinite(x) && float.IsFinite(y) && float.IsFinite(radius)
                    ? button with { Offset = new(Math.Clamp(x, -4, 0), Math.Clamp(y, -1, 0)), Radius = Math.Clamp(radius, MinimumRadius, MaximumRadius) }
                    : button).ToArray();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            DebugConsole.Runtime.Warning($"Touch layout: {error.Message}");
        }
    }

    private static void SaveCustomLayout()
    {
        if (customLayoutPath == null)
            return;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(customLayoutPath)!);
            var places = Layout.ToDictionary(button => button.Label, button => new[] { button.Offset.X, button.Offset.Y, button.Radius });
            File.WriteAllText(customLayoutPath, JsonSerializer.Serialize(places));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            DebugConsole.Runtime.Warning($"Touch layout: {error.Message}");
        }
    }

    private void UpdateEditor(int count)
    {
        for (var i = 0; i < count; i++)
        {
            var touch = touches[i];
            var position = new float2(touch.X, touch.Y);
            if (touch.Phase is 0 or 5)
                EditorDown(touch.Id, position);
            if (touch.Phase is >= 3)
            {
                editorFingers.Remove(touch.Id);
                if (touch.Id == dragFinger)
                    dragFinger = pinchFinger = -1;
                else if (touch.Id == pinchFinger)
                    pinchFinger = -1;
                continue;
            }
            editorFingers[touch.Id] = position;
        }
        if (selected < 0 || selected >= Layout.Count || !editorFingers.TryGetValue(dragFinger, out var grab))
            return;
        var button = Layout[selected];
        var radius = button.Radius;
        if (editorFingers.TryGetValue(pinchFinger, out var pinch) && pinchDistance > 0)
            radius = Math.Clamp(pinchRadius * float2.Distance(grab, pinch) / pinchDistance, MinimumRadius, MaximumRadius);
        Place(selected, grab + dragGrab, radius);
    }

    private void EditorDown(int id, float2 position)
    {
        if (ToolAt(position) is { } tool)
        {
            UseTool(tool);
            return;
        }
        if (dragFinger >= 0 && editorFingers.TryGetValue(dragFinger, out var grab))
        {
            // A second finger while one holds a button resizes it: pinch apart for bigger, together for smaller.
            pinchFinger = id;
            pinchDistance = Math.Max(1, float2.Distance(grab, position));
            pinchRadius = Layout[selected].Radius;
            editorFingers[id] = position;
            return;
        }
        for (var i = Layout.Count - 1; i >= 0; i--)
            if (Shown(Layout[i]) && float2.Distance(position, Centre(Layout[i])) <= Math.Max(Layout[i].Radius * screen.Y, 24))
            {
                selected = i;
                dragFinger = id;
                dragGrab = Centre(Layout[i]) - position;
                editorFingers[id] = position;
                return;
            }
    }

    private void UseTool(EditorTool tool)
    {
        switch (tool)
        {
            case EditorTool.Smaller or EditorTool.Bigger when selected >= 0 && selected < Layout.Count:
                var button = Layout[selected];
                var scale = tool == EditorTool.Bigger ? ResizeStep : 1 / ResizeStep;
                Place(selected, Centre(button), Math.Clamp(button.Radius * scale, MinimumRadius, MaximumRadius));
                break;
            case EditorTool.Reset:
                if (defaultLayout != null)
                    Layout = defaultLayout;
                selected = -1;
                break;
            case EditorTool.Done:
                SaveCustomLayout();
                Editing = false;
                selected = dragFinger = pinchFinger = -1;
                editorFingers.Clear();
                EditingFinished?.Invoke();
                break;
        }
    }

    /// <summary>Moves button <paramref name="index"/> so its centre is at <paramref name="centre"/> (pixels), kept on screen.</summary>
    private void Place(int index, float2 centre, float radius)
    {
        var unit = Math.Max(1, screen.Y);
        var r = radius * unit;
        centre = new(Math.Clamp(centre.X, r, Math.Max(r, screen.X - r)), Math.Clamp(centre.Y, r, Math.Max(r, screen.Y - r)));
        var buttons = Layout.ToArray();
        buttons[index] = buttons[index] with { Offset = (centre - screen) / unit, Radius = radius };
        Layout = buttons;
    }

    private (float2 Min, float2 Max) ToolRect(int tool)
    {
        var unit = screen.Y;
        var size = new float2(tool < 2 ? .12f : .2f, .1f) * unit;
        var gap = .03f * unit;
        var total = (.12f + .12f + .2f + .2f) * unit + gap * 3;
        var x = (screen.X - total) * .5f;
        for (var i = 0; i < tool; i++)
            x += (i < 2 ? .12f : .2f) * unit + gap;
        var min = new float2(x, .04f * unit);
        return (min, min + size);
    }

    private EditorTool? ToolAt(float2 position)
    {
        for (var i = 0; i < EditorToolLabels.Length; i++)
        {
            var (min, max) = ToolRect(i);
            if (position.X >= min.X && position.X <= max.X && position.Y >= min.Y && position.Y <= max.Y)
                return (EditorTool)i;
        }
        return null;
    }

    private void DrawEditor()
    {
        var draw = ImGui.GetForegroundDrawList(null);
        var unit = screen.Y;
        draw.AddRectFilled(float2.Zero, screen, new ImColor8(0, 0, 0, 170));
        var hint = new float2(screen.X * .14f, screen.Y * .72f);
        draw.AddCircle(hint, StickRadius * unit, new ImColor8(255, 255, 255, 70), 48, 2);
        Label(draw, hint, "MOVE", new ImColor8(255, 255, 255, 110));
        for (var i = 0; i < Layout.Count; i++)
        {
            var button = Layout[i];
            if (!Shown(button))
                continue;
            var centre = Centre(button);
            var radius = button.Radius * unit;
            var chosen = i == selected;
            draw.AddCircleFilled(centre, radius, chosen ? new ImColor8(255, 200, 40, 90) : new ImColor8(255, 255, 255, 40), 40);
            draw.AddCircle(centre, radius, chosen ? new ImColor8(255, 200, 40, 255) : new ImColor8(255, 255, 255, 180), 40, chosen ? 4 : 3);
            Label(draw, centre, button.Label, new ImColor8(255, 255, 255, 240));
        }
        for (var i = 0; i < EditorToolLabels.Length; i++)
        {
            var (min, max) = ToolRect(i);
            var enabled = i >= 2 || selected >= 0;
            draw.AddRectFilled(min, max, new ImColor8(30, 30, 30, 230), 10);
            draw.AddRect(min, max, new ImColor8(255, 255, 255, enabled ? (byte)200 : (byte)70), 10);
            Label(draw, (min + max) * .5f, EditorToolLabels[i], new ImColor8(255, 255, 255, enabled ? (byte)240 : (byte)90));
        }
        var (_, toolsMax) = ToolRect(EditorToolLabels.Length - 1);
        Label(draw, new(screen.X * .5f, toolsMax.Y + .06f * unit),
            selected >= 0 ? "Drag to move. Pinch with a second finger, or use - and +, to resize." : "Touch a button to move or resize it.",
            new ImColor8(255, 255, 255, 220));
    }

    private static void Label(ImDrawListPtr draw, float2 centre, string text, ImColor8 color)
    {
        var label = U8.Get(text);
        var size = ImGui.CalcTextSize(label);
        draw.AddText(centre - size * .5f, color, label);
    }
}
