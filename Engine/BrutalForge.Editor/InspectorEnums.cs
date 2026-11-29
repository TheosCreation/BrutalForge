using System.Globalization;
using BrutalForge.Runtime.Documents;
using Brutal.ImGuiApi;
using BrutalForge.Runtime.Text;

namespace BrutalForge.Editor;

internal static class InspectorEnums
{
    internal readonly record struct Choice(string Label, string Value);
    private static readonly Choice[] TransitionChoices = [new("None", "0"), new("Color Tint", "1"), new("Sprite Swap", "2"), new("Animation", "3")];
    private static readonly Choice[] NavigationChoices = [new("None", "0"), new("Horizontal", "1"), new("Vertical", "2"), new("Automatic", "3"), new("Explicit", "4")];
    private static readonly Choice[] ScrollbarVisibilityChoices = [new("Permanent", "0"), new("Auto Hide", "1"), new("Auto Hide And Expand Viewport", "2")];
    private static readonly Dictionary<(string Type, string Name), Choice[]> KnownChoices = new()
    {
        [("Engine.InputSystem.UI.InputSystemUIInputModule", "m_PointerBehavior")] = [new("Single Mouse Or Pen But Multi Touch And Track", "0"), new("Single Unified Pointer", "1"), new("All Pointers As Is", "2")],
        [("Engine.InputSystem.UI.InputSystemUIInputModule", "m_CursorLockBehavior")] = [new("Outside Screen", "0"), new("Screen Center", "1")],
        [("Engine.UI.Button", "m_Transition")] = TransitionChoices,
        [("Engine.UI.Toggle", "m_Transition")] = TransitionChoices,
        [("Engine.UI.Slider", "m_Transition")] = TransitionChoices,
        [("Engine.UI.Button", "m_Navigation.m_Mode")] = NavigationChoices,
        [("Engine.UI.Toggle", "m_Navigation.m_Mode")] = NavigationChoices,
        [("Engine.UI.Slider", "m_Navigation.m_Mode")] = NavigationChoices,
        [("Engine.UI.Image", "m_Type")] = [new("Simple", "0"), new("Sliced", "1"), new("Tiled", "2"), new("Filled", "3")],
        [("Engine.UI.Image", "m_FillMethod")] = [new("Horizontal", "0"), new("Vertical", "1"), new("Radial 90", "2"), new("Radial 180", "3"), new("Radial 360", "4")],
        [("Engine.UI.ScrollRect", "m_MovementType")] = [new("Unrestricted", "0"), new("Elastic", "1"), new("Clamped", "2")],
        [("Engine.UI.ScrollRect", "m_HorizontalScrollbarVisibility")] = ScrollbarVisibilityChoices,
        [("Engine.UI.ScrollRect", "m_VerticalScrollbarVisibility")] = ScrollbarVisibilityChoices,
        [("Engine.UI.Slider", "m_Direction")] = [new("Left To Right", "0"), new("Right To Left", "1"), new("Bottom To Top", "2"), new("Top To Bottom", "3")],
        [("Engine.MeshRenderer", "m_CastShadows")] = [new("Off", "0"), new("On", "1"), new("Two Sided", "2"), new("Shadows Only", "3")],
        [("Engine.MeshRenderer", "m_MotionVectors")] = [new("Camera", "0"), new("Object", "1"), new("Force No Motion", "2")],
        [("Engine.Rigidbody", "m_Interpolate")] = [new("None", "0"), new("Interpolate", "1"), new("Extrapolate", "2")],
        [("Engine.Rigidbody", "m_CollisionDetection")] = [new("Discrete", "0"), new("Continuous", "1"), new("Continuous Dynamic", "2"), new("Continuous Speculative", "3")],
        [("Engine.AudioSource", "rolloffMode")] = [new("Logarithmic", "0"), new("Linear", "1"), new("Custom", "2")]
    };

    internal static Choice[] Choices(AssetNode field)
    {
        if ((string?)field.Ancestors("component").FirstOrDefault()?.Property("type") == "Engine.Renderer")
        {
            var rendererField = (string?)field.Property("name");
            if (rendererField == "m_CastShadows")
                return [new("Off", "0"), new("On", "1"), new("Two Sided", "2"), new("Shadows Only", "3")];
            if (rendererField == "m_Parameters.textureMode")
                return [new("Stretch", "0"), new("Tile", "1"), new("Distribute Per Segment", "2"), new("Repeat Per Segment", "3")];
            if (rendererField == "m_RenderMode")
                return [new("Billboard", "0"), new("Stretched Billboard", "1"), new("Horizontal Billboard", "2"), new("Vertical Billboard", "3"), new("Mesh", "4"), new("None", "5")];
        }
        // Material face culling, as the renderer reads it: 0 draws both sides, 1 hides front faces, 2 hides back faces.
        if (field.Name == "property" && field.Parent?.Name == "material" && (string?)field.Property("name") is "_Cull" or "_CullMode")
            return [new("None (Double Sided)", "0"), new("Front Face Culling", "1"), new("Back Face Culling", "2")];
        if (field.Property("enumNames") is { } names && field.Property("enumValues") is { } values)
        {
            var labels = ((string?)field.Property("enumLabels") ?? names.Value).Split('|');
            var stored = values.Value.Split('|');
            if (labels.Length == stored.Length && stored.All(v => v.Length > 0))
                return labels.Zip(stored, (label, value) => new Choice(EditorApp.FieldName(label), value)).ToArray();
        }
        if (field.Property("options") is { } options)
            return options.Value.Split('|', StringSplitOptions.RemoveEmptyEntries).Select(value => new Choice(EditorApp.FieldName(value), value)).ToArray();
        var type = (string?)field.Ancestors("component").FirstOrDefault()?.Property("type");
        var name = (string?)field.Property("name");
        if (type is not null && name is not null && KnownChoices.TryGetValue((type, name), out var knownChoices))
            return knownChoices;
        // Existing native UI assets store alignment as a string; retain that representation.
        if (type is "Engine.UI.Text" or "Engine.UI.Button" && name == "alignment")
            return [new("Left", "left"), new("Center", "center"), new("Right", "right")];
        if (type is "Engine.UI.HorizontalLayoutGroup" or "Engine.UI.VerticalLayoutGroup" or "Engine.UI.GridLayoutGroup" && name == "m_ChildAlignment")
            return new[] { "Upper Left", "Upper Center", "Upper Right", "Middle Left", "Middle Center", "Middle Right", "Lower Left", "Lower Center", "Lower Right" }.Select((label, index) => new Choice(label, index.ToString(CultureInfo.InvariantCulture))).ToArray();
        return [];
    }
    internal static bool IsEnum(AssetNode field) => ((string?)field.Property("kind") ?? (string?)field.Property("type"))?.Equals("enum", StringComparison.OrdinalIgnoreCase) == true || Choices(field).Length > 0;
}

public sealed partial class EditorApp
{
    private static bool DrawEnumCombo(AssetNode field, string value, out string result)
    {
        var choices = InspectorEnums.Choices(field);
        var selected = Array.FindIndex(choices, choice => choice.Value == value);
        var changed = false;
        var chosen = value;
        if (ImGui.BeginCombo("##enum-value"u8, U8.Get(selected >= 0 ? choices[selected].Label : "Unknown (" + value + ")")))
        {
            if (selected < 0)
            {
                ImGui.BeginDisabled();
                ImGui.Selectable(U8.Get("Current: " + value), true);
                ImGui.EndDisabled();
            }
            foreach (var choice in choices)
            {
                ImGui.PushID(U8.Get(choice.Value));
                if (ImGui.Selectable(U8.Get(choice.Label), value == choice.Value))
                {
                    chosen = choice.Value;
                    changed = chosen != value;
                }
                if (value == choice.Value)
                    ImGui.SetItemDefaultFocus();
                ImGui.PopID();
            }
            if (choices.Length == 0)
                ImGui.TextDisabled("No enum choices declared for this field."u8);
            ImGui.EndCombo();
        }
        result = chosen;
        return changed;
    }
    private bool EnumField(AssetNode field, string label, AssetNode? clipboardField = null, Action? edited = null)
    {
        if (!InspectorEnums.IsEnum(field))
            return false;
        FieldLabel(label, clipboardField, edited);
        if (DrawEnumCombo(field, field.Value, out var value))
            Change(() => { field.Value = value; edited?.Invoke(); });
        return true;
    }
}
