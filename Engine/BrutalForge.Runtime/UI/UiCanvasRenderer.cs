using System;
using System.Collections.Generic;
using System.Linq;

namespace BrutalForge.Runtime.UI;

public static class UiCanvasRenderer
{
    private static readonly List<CanvasEntry> entries = [];

    private readonly struct CanvasEntry
    {
        public readonly Canvas Canvas;
        public readonly Action Draw;
        public readonly int Order;

        public CanvasEntry(Canvas canvas, Action draw, int order)
        {
            Canvas = canvas;
            Draw = draw;
            Order = order;
        }
    }

    public static void Register(Canvas canvas, Action draw, int order = 0)
    {
        if (canvas == null || draw == null)
            return;
        Unregister(canvas);
        entries.Add(new CanvasEntry(canvas, draw, order));
        entries.Sort((a, b) => a.Order.CompareTo(b.Order));
    }

    public static void Unregister(Canvas canvas)
    {
        if (canvas == null)
            return;
        for (int i = entries.Count - 1; i >= 0; i--)
        {
            if (ReferenceEquals(entries[i].Canvas, canvas))
                entries.RemoveAt(i);
        }
    }

    internal static IEnumerable<Canvas> Canvases => entries.Select(entry => entry.Canvas);

    public static void DrawAll()
    {
        for (int i = 0; i < entries.Count; i++)
        {
            var entry = entries[i];
            if (entry.Canvas == null)
            {
                entries.RemoveAt(i);
                continue;
            }
            try
            {
                entry.Draw();
            }
            catch (Exception)
            {
            }
        }
        // Every UI host calls this once per frame, after the frame's UI: touch platforms show their on-screen keyboard
        // while a text field has focus.
        BrutalForge.Runtime.Platform.SoftKeyboard.Update(Brutal.ImGuiApi.ImGui.GetIO().WantTextInput);
    }
}
