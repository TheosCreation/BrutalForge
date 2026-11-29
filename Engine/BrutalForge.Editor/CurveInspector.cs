using System.Globalization;
using Brutal.ImGuiApi;
using Brutal.Numerics;
using BrutalForge.Runtime.Curves;
using BrutalForge.Runtime.Documents;
using BrutalForge.Runtime.Text;

namespace BrutalForge.Editor;

public sealed partial class EditorApp
{
    private static readonly CurvePreset[] CurvePresets = Enum.GetValues<CurvePreset>();
    private static readonly string[] CurvePresetNames = Enum.GetNames<CurvePreset>();
    private string? curveDragKey;
    private int curveDragIndex = -1;

    private void CurveEditor(AssetNode curve, string key, string name)
    {
        FieldLabel(name, curve);
        var preset = ReadCurvePreset(curve);
        if (CurvePresetCombo(key, ref preset))
            Change(() => WriteCurvePreset(curve, preset));
        DrawCurveGraph(key, preset, curve);
    }

    private bool CurvePresetCombo(string key, ref CurvePreset preset)
    {
        var index = Array.IndexOf(CurvePresets, preset);
        var changed = false;
        if (ImGui.BeginCombo(U8.Get("##curve-preset-" + key), U8.Get(CurvePresetNames[index < 0 ? 0 : index])))
        {
            for (var i = 0; i < CurvePresets.Length; i++)
            {
                if (ImGui.Selectable(U8.Get(CurvePresetNames[i]), preset == CurvePresets[i]))
                {
                    preset = CurvePresets[i];
                    changed = true;
                }
                if (preset == CurvePresets[i])
                    ImGui.SetItemDefaultFocus();
            }
            ImGui.EndCombo();
        }
        return changed;
    }

    private void DrawCurveGraph(string key, CurvePreset preset, AssetNode curve)
    {
        var keys = ReadCurveKeys(curve);
        var sampler = new Curve { Preset = preset, Keys = keys };
        var width = Math.Max(80, ImGui.GetContentRegionAvail().X);
        var height = 150f;
        ImGui.InvisibleButton(U8.Get("##curve-graph-" + key), new float2(width, height));
        var origin = ImGui.GetItemRectMin();
        var draw = ImGui.GetWindowDrawList();
        float2 Point(float t, float value) => new(origin.X + t * width, origin.Y + (1 - value) * height);
        float2 FromMouse(float2 p) => new(Math.Clamp((p.X - origin.X) / width, 0, 1), Math.Clamp(1 - (p.Y - origin.Y) / height, 0, 1));

        draw.AddRectFilled(origin, origin + new float2(width, height), new ImColor8(24, 27, 33), 4);
        var grid = new ImColor8(46, 51, 60);
        for (var i = 1; i < 4; i++)
        {
            draw.AddLine(new(origin.X + width * i / 4f, origin.Y), new(origin.X + width * i / 4f, origin.Y + height), grid);
            draw.AddLine(new(origin.X, origin.Y + height * i / 4f), new(origin.X + width, origin.Y + height * i / 4f), grid);
        }

        var curveColor = new ImColor8(96, 205, 132);
        var previous = Point(0, sampler.Evaluate(0));
        for (var i = 1; i <= 64; i++)
        {
            var t = i / 64f;
            var current = Point(t, sampler.Evaluate(t));
            draw.AddLine(previous, current, curveColor, 2);
            previous = current;
        }

        if (preset == CurvePreset.Custom)
        {
            for (var i = 0; i < keys.Length; i++)
            {
                var p = Point(keys[i].Time, keys[i].Value);
                var active = curveDragKey == key && curveDragIndex == i;
                draw.AddCircleFilled(p, active ? 5 : 4, active ? new ImColor8(255, 200, 90) : new ImColor8(232, 232, 232));
            }
            HandleCurveKeys(key, keys, curve, Point, FromMouse);
        }
    }

    private void HandleCurveKeys(string key, CurveKey[] keys, AssetNode curve, Func<float, float, float2> point, Func<float2, float2> fromMouse)
    {
        var io = ImGui.GetIO();
        var mouse = io.MousePos;
        var hovered = ImGui.IsItemHovered();
        var hit = -1;
        for (var i = 0; i < keys.Length; i++)
        if (float2.DistanceSquared(point(keys[i].Time, keys[i].Value), mouse) <= 64)
        {
            hit = i;
            break;
        }

        if (hovered && ImGui.IsMouseClicked(ImGuiMouseButton.Left))
        {
            if (hit >= 0)
            {
                curveDragKey = key;
                curveDragIndex = hit;
            }
            else
            {
                var p = fromMouse(mouse);
                var updated = InsertKey(keys, p.X, p.Y);
                Change(() => WriteCurveKeys(curve, updated));
            }
        }

        if (curveDragKey == key && curveDragIndex >= 0 && ImGui.IsMouseDown(ImGuiMouseButton.Left))
        {
            var p = fromMouse(mouse);
            var moved = (CurveKey[])keys.Clone();
            moved[curveDragIndex] = new(Math.Clamp(p.X, 0, 1), Math.Clamp(p.Y, 0, 1));
            Change(() => WriteCurveKeys(curve, moved));
        }
        else if (curveDragKey == key && !ImGui.IsMouseDown(ImGuiMouseButton.Left))
        {
            curveDragKey = null;
            curveDragIndex = -1;
        }

        if (hovered && hit >= 0 && ImGui.IsMouseClicked(ImGuiMouseButton.Right))
            Change(() => WriteCurveKeys(curve, keys.Where((_, i) => i != hit).ToArray()));
    }

    private static CurvePreset ReadCurvePreset(AssetNode curve) =>
        curve.Children().FirstOrDefault(n => (string?)n.Property("name") == "preset") is { } preset
            && Enum.TryParse<CurvePreset>(preset.Value, true, out var value) ? value : CurvePreset.Linear;

    private static void WriteCurvePreset(AssetNode curve, CurvePreset preset)
    {
        var node = curve.Children().FirstOrDefault(n => (string?)n.Property("name") == "preset");
        if (node == null)
        {
            node = new AssetNode("property", new AssetProperty("name", "preset"), new AssetProperty("type", "enum"));
            curve.Add(node);
        }
        node.Value = preset.ToString();
    }

    private static CurveKey[] ReadCurveKeys(AssetNode curve)
    {
        var keys = curve.Children().FirstOrDefault(n => (string?)n.Property("name") == "keys");
        if (keys == null)
            return [new(0f, 1f), new(1f, 0f)];
        return keys.Children()
            .Select(item => new CurveKey(KeyPart(item, "time", 0f), KeyPart(item, "value", 1f)))
            .OrderBy(k => k.Time)
            .ToArray();
    }

    private static void WriteCurveKeys(AssetNode curve, CurveKey[] keys)
    {
        var node = curve.Children().FirstOrDefault(n => (string?)n.Property("name") == "keys");
        if (node == null)
        {
            node = new AssetNode("property", new AssetProperty("name", "keys"), new AssetProperty("type", "array"));
            curve.Add(node);
        }
        node.ClearChildren();
        foreach (var key in keys.OrderBy(k => k.Time))
        {
            var item = new AssetNode("item", new AssetProperty("type", "object"));
            item.Add(new AssetNode("property", new AssetProperty("name", "time"), new AssetProperty("type", "float"),
                key.Time.ToString("R", CultureInfo.InvariantCulture)));
            item.Add(new AssetNode("property", new AssetProperty("name", "value"), new AssetProperty("type", "float"),
                key.Value.ToString("R", CultureInfo.InvariantCulture)));
            node.Add(item);
        }
    }

    private static CurveKey[] InsertKey(CurveKey[] keys, float time, float value)
    {
        var result = new CurveKey[keys.Length + 1];
        Array.Copy(keys, result, keys.Length);
        result[keys.Length] = new(Math.Clamp(time, 0, 1), Math.Clamp(value, 0, 1));
        return result;
    }

    private static float KeyPart(AssetNode item, string name, float fallback) =>
        item.Children().FirstOrDefault(n => (string?)n.Property("name") == name) is { } node
            && float.TryParse(node.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) ? value : fallback;
}
