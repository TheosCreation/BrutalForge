using Brutal.GlfwApi;
using Brutal.ImGuiApi;
using Brutal.Numerics;
using BrutalForge.Runtime.Text;
using BrutalForge.Runtime.Documents;

namespace BrutalForge.Editor;

public sealed partial class EditorApp
{
    private readonly ImInputString inputActionsControlSearch = new(256);
    private int inputActionsSelectedMap = -1, inputActionsCaptureIndex = -1, inputActionsCaptureMap = -1;
    private string? inputActionsSelectedAction, inputActionsCaptureAction;
    private string inputActionsDeviceFilter = "All";
    private bool inputActionsCaptureNeedsRelease;
    private bool inputActionsWindowOpen;
    private readonly Dictionary<string, ImInputString> inputActionPropertyBuffers = new();

    private void DrawInputActionProperties(AssetNode xml, int mapIndex, string action)
    {
        var index = InputActionsBindingModel.Actions(xml, mapIndex).ToList().IndexOf(action);
        if (index < 0)
        {
            return;
        }
        var prefix = $"m_ActionMaps.Array.data[{mapIndex}].m_Actions.Array.data[{index}].";
        foreach (var (suffix, label) in new[] { ("m_Type", "Action Type (0 Value, 1 Button, 2 Pass Through)"),
            ("m_ExpectedControlType", "Control Type"), ("m_Interactions", "Interactions"), ("m_Processors", "Processors"),
            ("m_DisplayName", "Display Name"), ("m_PartNames", "Part Names (; between, e.g. Forward;Left;Back;Right)") })
        {
            // Display Name and Part Names are optional menu labels (key rebinding screens); the field is added on first edit.
            var field = xml.Children("field").FirstOrDefault(item => (string?)item.Property("name") == prefix + suffix);
            if (field == null && suffix is not ("m_DisplayName" or "m_PartNames"))
            {
                continue;
            }
            var key = contentDocument!.Path + prefix + suffix;
            if (suffix == "m_Type")
            {
                var names = new[] { "Value", "Button", "Pass Through" };
                var selected = int.TryParse(field.Value, out var type) ? Math.Clamp(type, 0, 2) : 0;
                if (ImGui.BeginCombo("Action Type"u8, U8.Get(names[selected])))
                {
                    for (var option = 0; option < names.Length; option++)
                    {
                        if (ImGui.Selectable(U8.Get(names[option]), option == selected))
                        {
                            var value = option.ToString(System.Globalization.CultureInfo.InvariantCulture);
                            contentDocument.Change(() => field.Value = value, false);
                        }
                    }
                    ImGui.EndCombo();
                }
                continue;
            }
            if (!inputActionPropertyBuffers.TryGetValue(key, out var buffer))
            {
                buffer = new ImInputString(1024);
                buffer.SetValue((field?.Value ?? "").AsSpan());
                inputActionPropertyBuffers.Add(key, buffer);
            }
            if (ImGui.InputText(U8.Get(label), buffer))
            {
                var value = buffer.ToString();
                if (field == null)
                {
                    var name = prefix + suffix;
                    contentDocument.Change(() => xml.Add(new AssetNode("field", new AssetProperty("name", name), new AssetProperty("kind", "String"), value)), false);
                }
                else if (suffix != "m_Type" || value is "0" or "1" or "2")
                {
                    var target = field;
                    contentDocument.Change(() => target.Value = value, false);
                }
            }
        }
        ImGui.Separator();
    }

    private void DrawInputActionsWindow()
    {
        if (!inputActionsWindowOpen || contentDocument == null || !InputActionsBindingModel.IsAsset(contentDocument.Root))
        {
            return;
        }
        ImGui.SetNextWindowSize(new float2(1100, 650), ImGuiCond.FirstUseEver);
        if (ImGui.Begin("Input Actions"u8, ref inputActionsWindowOpen))
        {
            if (ImGui.Button("Save Asset"u8))
            {
                Try(FlushContentAsset);
            }
            ImGui.Separator();
            if (ImGui.BeginTable("InputActionsColumns"u8, 3, ImGuiTableFlags.Resizable | ImGuiTableFlags.BordersInnerV))
            {
                ImGui.TableNextRow();
                ImGui.TableNextColumn();
                ImGui.PushID("action-maps"u8);
                ImGui.Text("Action Maps"u8);
                var maps = InputActionsBindingModel.Maps(contentDocument.Root);
                foreach (var map in maps)
                {
                    if (ImGui.Selectable(U8.Get(map.Name), inputActionsSelectedMap == map.Index))
                    {
                        inputActionsSelectedMap = map.Index;
                        inputActionsSelectedAction = null;
                        CancelInputActionsCapture();
                    }
                }
                ImGui.PopID();
                ImGui.TableNextColumn();
                ImGui.PushID("actions"u8);
                ImGui.Text("Actions"u8);
                if (maps.Count > 0)
                {
                    inputActionsSelectedMap = Math.Clamp(inputActionsSelectedMap, 0, maps.Count - 1);
                    foreach (var action in InputActionsBindingModel.Actions(contentDocument.Root, inputActionsSelectedMap))
                    {
                        if (ImGui.Selectable(U8.Get(action), inputActionsSelectedAction == action))
                        {
                            inputActionsSelectedAction = action;
                            CancelInputActionsCapture();
                        }
                    }
                }
                ImGui.PopID();
                ImGui.TableNextColumn();
                ImGui.PushID("binding-properties"u8);
                ImGui.Text("Bindings and Properties"u8);
                InputActionsAssetEditor();
                ImGui.PopID();
                ImGui.EndTable();
            }
        }
        ImGui.End();
    }

    private void InputActionsAssetEditor()
    {
        var xml = contentDocument!.Root;
        if (!InputActionsBindingModel.IsAsset(xml))
            return;
        var maps = InputActionsBindingModel.Maps(xml);
        if (maps.Count == 0)
        {
            ImGui.TextDisabled(U8.Get(L("This Input Actions asset has no action maps.")));
            return;
        }

        UpdateInputActionsCapture(xml);
        if (inputActionsSelectedMap < 0 || inputActionsSelectedMap >= maps.Count)
            inputActionsSelectedMap = 0;
        var map = maps[inputActionsSelectedMap];
        if (ImGui.BeginCombo(U8.Get(L("Action Map")), U8.Get(map.Name)))
        {
            foreach (var candidate in maps)
                if (ImGui.Selectable(U8.Get(candidate.Name + "##map-" + candidate.Index), candidate.Index == inputActionsSelectedMap))
                {
                    inputActionsSelectedMap = candidate.Index;
                    map = candidate;
                    inputActionsSelectedAction = null;
                    CancelInputActionsCapture();
                }
            ImGui.EndCombo();
        }

        var actions = InputActionsBindingModel.Actions(xml, map.Index);
        if (actions.Count == 0)
        {
            ImGui.TextDisabled(U8.Get(L("This action map has no actions.")));
            return;
        }
        if (inputActionsSelectedAction == null || !actions.Contains(inputActionsSelectedAction, StringComparer.Ordinal))
            inputActionsSelectedAction = actions[0];
        if (ImGui.BeginCombo(U8.Get(L("Action")), U8.Get(inputActionsSelectedAction)))
        {
            foreach (var action in actions)
                if (ImGui.Selectable(U8.Get(action), action == inputActionsSelectedAction))
                {
                    inputActionsSelectedAction = action;
                    CancelInputActionsCapture();
                }
            ImGui.EndCombo();
        }

        ImGui.SetNextItemWidth(150);
        DrawInputActionProperties(xml, map.Index, inputActionsSelectedAction!);
        if (ImGui.BeginCombo(U8.Get(L("Device Filter") + "##input-device-filter"), U8.Get(L(inputActionsDeviceFilter))))
        {
            foreach (var filter in new[] { "All", "Keyboard", "Mouse", "Gamepad" })
                if (ImGui.Selectable(U8.Get(L(filter)), filter == inputActionsDeviceFilter))
                    inputActionsDeviceFilter = filter;
            ImGui.EndCombo();
        }
        ImGui.SameLine();
        if (ImGui.Button(U8.Get(L("Add Binding"))))
        {
            var groups = inputActionsDeviceFilter == "Gamepad" ? ";Gamepad" : ";Keyboard&Mouse";
            contentDocument.Change(() => InputActionsBindingModel.AddBinding(xml, map.Index, inputActionsSelectedAction!, groups), ImGui.GetIO().MouseDown[0]);
        }
        ImGui.TextDisabled(U8.Get(L("Select a control or choose Read, release the UI click, then press an input.")));
        if (inputActionsCaptureIndex >= 0)
            ImGui.TextColored(new float4(.95f, .75f, .2f, 1), U8.Get(L("Listening for input...")));

        var bindings = InputActionsBindingModel.Bindings(xml, map.Index, inputActionsSelectedAction!);
        if (bindings.Count == 0)
            ImGui.TextDisabled(U8.Get(L("No bindings. Add one to begin.")));
        foreach (var binding in bindings)
        {
            ImGui.PushID($"{map.Index}/{inputActionsSelectedAction}/{binding.Index}");
            if (binding.IsCompositePart)
                ImGui.Indent();
            var rowName = binding.IsComposite
                ? L("Composite") + ": " + (binding.Name.Length == 0 ? L("Binding") : binding.Name)
                : binding.IsCompositePart
                    ? (binding.Name.Length == 0 ? L("Composite part") : binding.Name)
                    : (binding.Name.Length == 0 ? L("Binding") + " " + (binding.Index + 1) : binding.Name);
            ImGui.TextDisabled(U8.Get(rowName));
            if (!binding.IsComposite)
            {
                ImGui.SameLine();
                DrawInputActionsControlPicker(xml, map.Index, binding);
                ImGui.SameLine();
                var listening = inputActionsCaptureMap == map.Index && inputActionsCaptureIndex == binding.Index
                    && inputActionsCaptureAction == inputActionsSelectedAction;
                if (ImGui.SmallButton(U8.Get(L(listening ? "Cancel" : "Read"))))
                {
                    if (listening)
                        CancelInputActionsCapture();
                    else
                        StartInputActionsCapture(map.Index, inputActionsSelectedAction!, binding.Index);
                }
            }
            ImGui.SameLine();
            if (ImGui.SmallButton(U8.Get(L("Remove"))))
            {
                CancelInputActionsCapture();
                contentDocument.Change(() => InputActionsBindingModel.RemoveBinding(xml, map.Index, binding.Index), ImGui.GetIO().MouseDown[0]);
                if (binding.IsCompositePart)
                    ImGui.Unindent();
                ImGui.PopID();
                break;
            }
            if (binding.IsCompositePart)
                ImGui.Unindent();
            ImGui.PopID();
        }
    }

    private void DrawInputActionsControlPicker(AssetNode xml, int mapIndex, InputActionBindingInfo binding)
    {
        var preview = InputActionsBindingModel.Controls.FirstOrDefault(control => control.Path == binding.Path);
        var label = binding.Path.Length == 0 ? L("Unbound") : preview.Path == null ? binding.Path : InputActionsControlLabel(preview);
        ImGui.SetNextItemWidth(Math.Max(110, ImGui.GetContentRegionAvail().X - 105));
        if (!ImGui.BeginCombo("##input-control"u8, U8.Get(label)))
            return;
        ImGui.SetNextItemWidth(-1);
        ImGui.InputTextWithHint("##input-control-search"u8, U8.Get(L("Search controls...")), inputActionsControlSearch);
        var filter = inputActionsControlSearch.ToString();
        if (ImGui.Selectable(U8.Get(L("Unbound")), binding.Path.Length == 0))
        {
            WriteInputActionsBindingPath(xml, mapIndex, binding.Index, "", ";Keyboard&Mouse");
            inputActionsControlSearch.SetValue(ReadOnlySpan<char>.Empty);
            ImGui.CloseCurrentPopup();
        }
        foreach (var control in InputActionsBindingModel.Controls)
        {
            if (inputActionsDeviceFilter != "All" && control.Device != inputActionsDeviceFilter)
                continue;
            var controlLabel = InputActionsControlLabel(control);
            if (filter.Length > 0 && !controlLabel.Contains(filter, StringComparison.OrdinalIgnoreCase)
                && !control.Label.Contains(filter, StringComparison.OrdinalIgnoreCase)
                && !control.Path.Contains(filter, StringComparison.OrdinalIgnoreCase))
                continue;
            if (ImGui.Selectable(U8.Get(controlLabel + "##" + control.Path), control.Path == binding.Path))
            {
                WriteInputActionsBindingPath(xml, mapIndex, binding.Index, control.Path, control.Groups);
                inputActionsControlSearch.SetValue(ReadOnlySpan<char>.Empty);
                ImGui.CloseCurrentPopup();
            }
        }
        ImGui.EndCombo();
    }

    private string InputActionsControlLabel(InputControlOption control)
    {
        var separator = control.Label.IndexOf(" / ", StringComparison.Ordinal);
        return separator < 0 ? L(control.Label) : L(control.Device) + control.Label[separator..];
    }

    private void WriteInputActionsBindingPath(AssetNode xml, int mapIndex, int bindingIndex, string path, string groups)
    {
        contentDocument!.Change(() => InputActionsBindingModel.SetPath(xml, mapIndex, bindingIndex, path, groups), ImGui.GetIO().MouseDown[0]);
    }

    private void StartInputActionsCapture(int mapIndex, string action, int bindingIndex)
    {
        inputActionsCaptureMap = mapIndex;
        inputActionsCaptureAction = action;
        inputActionsCaptureIndex = bindingIndex;
        inputActionsCaptureNeedsRelease = true;
    }

    private void CancelInputActionsCapture()
    {
        inputActionsCaptureIndex = -1;
        inputActionsCaptureMap = -1;
        inputActionsCaptureAction = null;
        inputActionsCaptureNeedsRelease = false;
    }

    private void UpdateInputActionsCapture(AssetNode xml)
    {
        if (inputActionsCaptureIndex < 0 || window.GetAttribute(GlfwWindowAttribute.Focused) == 0)
            return;
        var control = SampleInputActionsControl();
        if (inputActionsCaptureNeedsRelease)
        {
            if (control == null)
                inputActionsCaptureNeedsRelease = false;
            return;
        }
        if (control is not { } captured)
            return;
        if (!InputActionsBindingModel.Bindings(xml, inputActionsCaptureMap, inputActionsCaptureAction!).Any(binding => binding.Index == inputActionsCaptureIndex))
        {
            CancelInputActionsCapture();
            return;
        }
        WriteInputActionsBindingPath(xml, inputActionsCaptureMap, inputActionsCaptureIndex, captured.Path, captured.Groups);
        CancelInputActionsCapture();
    }

    private unsafe InputControlOption? SampleInputActionsControl()
    {
        foreach (var key in Enum.GetValues<GlfwKey>().Distinct())
            if ((int)key is >= 32 and <= 348 && window.GetKey(key) != GlfwKeyAction.Release && InputActionsBindingModel.KeyboardPath(key) is { } keyPath
                && FindInputActionsControl("<Keyboard>/" + keyPath) is { } keyboard)
                return keyboard;
        string[] mousePaths = ["<Mouse>/leftButton", "<Mouse>/rightButton", "<Mouse>/middleButton", "<Mouse>/forwardButton", "<Mouse>/backButton", "<Mouse>/button6", "<Mouse>/button7", "<Mouse>/button8"];
        for (var i = 0; i < mousePaths.Length; i++)
            if (window.GetMouseButton((GlfwMouseButton)i) == GlfwButtonAction.Press && FindInputActionsControl(mousePaths[i]) is { } mouse)
                return mouse;
        for (var device = 0; device <= 15; device++)
        {
            if (!Glfw.JoystickIsGamepad(device) || !Glfw.GetGamepadState(device, out var state))
                continue;
            string?[] buttonPaths = [
                "<Gamepad>/buttonSouth","<Gamepad>/buttonEast","<Gamepad>/buttonWest","<Gamepad>/buttonNorth",
                "<Gamepad>/leftShoulder","<Gamepad>/rightShoulder","<Gamepad>/select","<Gamepad>/start",null,
                "<Gamepad>/leftStickPress","<Gamepad>/rightStickPress","<Gamepad>/dpad/up","<Gamepad>/dpad/right",
                "<Gamepad>/dpad/down","<Gamepad>/dpad/left"
            ];
            for (var button = 0; button < buttonPaths.Length; button++)
                if (state.Buttons[button] != 0 && buttonPaths[button] is { } buttonPath && FindInputActionsControl(buttonPath) is { } gamepadButton)
                    return gamepadButton;
            if (state.Axes[4] > .65f && FindInputActionsControl("<Gamepad>/leftTrigger") is { } leftTrigger)
                return leftTrigger;
            if (state.Axes[5] > .65f && FindInputActionsControl("<Gamepad>/rightTrigger") is { } rightTrigger)
                return rightTrigger;
            if (MathF.Abs(state.Axes[0]) > .7f || MathF.Abs(state.Axes[1]) > .7f)
                if (FindInputActionsControl("<Gamepad>/leftStick") is { } leftStick)
                    return leftStick;
            if (MathF.Abs(state.Axes[2]) > .7f || MathF.Abs(state.Axes[3]) > .7f)
                if (FindInputActionsControl("<Gamepad>/rightStick") is { } rightStick)
                    return rightStick;
        }
        var wheel = ImGui.GetIO().MouseWheel;
        if (wheel > .1f)
            return FindInputActionsControl("<Mouse>/scroll/up");
        if (wheel < -.1f)
            return FindInputActionsControl("<Mouse>/scroll/down");
        return null;
    }

    private static InputControlOption? FindInputActionsControl(string path)
    {
        foreach (var control in InputActionsBindingModel.Controls)
            if (control.Path == path)
                return control;
        return null;
    }
}
