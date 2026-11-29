using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using BrutalForge.Runtime.Documents;
using Brutal.GlfwApi;

namespace BrutalForge.Editor;

internal readonly record struct InputActionMapInfo(int Index, string Name, string Id);
internal readonly record struct InputActionBindingInfo(int Index, string Name, string Id, string Path, string Interactions, string Processors, string Groups, string Action, int Flags)
{
    public bool IsComposite => (Flags & 4) != 0;
    public bool IsCompositePart => (Flags & 8) != 0;
}
internal readonly record struct InputControlOption(string Device, string Label, string Path, string Groups);

internal static class InputActionsBindingModel
{
    public const string AssetType = "Engine.InputSystem.InputActionAsset";
    private const string MapPrefix = "m_ActionMaps.Array.data[";
    private static readonly InputControlOption[] controls = BuildControls();
    public static IReadOnlyList<InputControlOption> Controls => controls;

    public static bool IsAsset(AssetNode xml) => (string?)xml.Property("type") == AssetType;

    public static IReadOnlyList<InputActionMapInfo> Maps(AssetNode xml)
    {
        var count = ArraySize(xml, "m_ActionMaps.Array.size");
        var maps = new InputActionMapInfo[count];
        for (var i = 0; i < count; i++)
            maps[i] = new(i, Value(xml, $"{MapPrefix}{i}].m_Name"), Value(xml, $"{MapPrefix}{i}].m_Id"));
        return maps;
    }

    public static IReadOnlyList<string> Actions(AssetNode xml, int mapIndex)
    {
        var prefix = $"{MapPrefix}{mapIndex}].m_Actions";
        var count = ArraySize(xml, prefix + ".Array.size");
        var actions = new string[count];
        for (var i = 0; i < count; i++)
            actions[i] = Value(xml, $"{prefix}.Array.data[{i}].m_Name");
        return actions;
    }

    public static IReadOnlyList<InputActionBindingInfo> Bindings(AssetNode xml, int mapIndex, string action)
    {
        var prefix = MapNamePrefix(mapIndex) + ".m_Bindings";
        var count = ArraySize(xml, prefix + ".Array.size");
        var result = new List<InputActionBindingInfo>();
        for (var i = 0; i < count; i++)
        {
            var item = $"{prefix}.Array.data[{i}]";
            if (Value(xml, item + ".m_Action") != action)
                continue;
            var flags = int.Parse(Value(xml, item + ".m_Flags"), CultureInfo.InvariantCulture);
            result.Add(ReadBinding(xml, item, i, action, flags));
        }
        return result;
    }

    public static void SetPath(AssetNode xml, int mapIndex, int bindingIndex, string path, string groups)
    {
        var item = $"{MapNamePrefix(mapIndex)}.m_Bindings.Array.data[{bindingIndex}]";
        Field(xml, item + ".m_Path").Value = path;
        Field(xml, item + ".m_Groups").Value = groups;
    }

    public static string SynchronizeJson(AssetNode xml, string sourceJson)
    {
        if (JsonNode.Parse(sourceJson) is not JsonObject root || root["maps"] is not JsonArray jsonMaps)
            throw new InvalidDataException("The Input Actions source JSON does not contain a maps array.");
        var maps = Maps(xml);
        if (jsonMaps.Count != maps.Count)
            throw new InvalidDataException("The Input Actions source and imported asset have different map counts.");
        foreach (var map in maps)
        {
            var jsonMap = jsonMaps.OfType<JsonObject>().SingleOrDefault(candidate => JsonString(candidate["id"]) == map.Id);
            if (jsonMap == null || JsonString(jsonMap["name"]) != map.Name || jsonMap["bindings"] is not JsonArray currentBindings)
                throw new InvalidDataException("The Input Actions source does not match map '" + map.Name + "'.");
            var sourceBindings = new Dictionary<string, JsonObject>(StringComparer.Ordinal);
            if (jsonMap["actions"] is JsonArray jsonActions)
            {
                var actions = Actions(xml, map.Index);
                for (var actionIndex = 0; actionIndex < actions.Count; actionIndex++)
                {
                    var prefix = $"{MapPrefix}{map.Index}].m_Actions.Array.data[{actionIndex}].";
                    var id = Value(xml, prefix + "m_Id");
                    var jsonAction = jsonActions.OfType<JsonObject>().Single(item => JsonString(item["id"]) == id);
                    jsonAction["type"] = Value(xml, prefix + "m_Type") switch { "1" => "Button", "2" => "PassThrough", _ => "Value" };
                    jsonAction["expectedControlType"] = Value(xml, prefix + "m_ExpectedControlType");
                    jsonAction["interactions"] = Value(xml, prefix + "m_Interactions");
                    jsonAction["processors"] = Value(xml, prefix + "m_Processors");
                }
            }
            foreach (var item in currentBindings)
            {
                if (item is not JsonObject binding || JsonString(binding["id"]) is not { } id || !sourceBindings.TryAdd(id, binding))
                    throw new InvalidDataException("The Input Actions source contains an invalid or duplicate binding ID.");
            }
            var updatedBindings = new JsonArray();
            foreach (var binding in BindingsInMap(xml, map.Index))
            {
                var jsonBinding = sourceBindings.TryGetValue(binding.Id, out var original)
                    ? (JsonObject)original.DeepClone()
                    : new JsonObject();
                jsonBinding["name"] = binding.Name;
                jsonBinding["id"] = binding.Id;
                jsonBinding["path"] = binding.Path;
                jsonBinding["interactions"] = binding.Interactions;
                jsonBinding["processors"] = binding.Processors;
                jsonBinding["groups"] = binding.Groups;
                jsonBinding["action"] = binding.Action;
                jsonBinding["isComposite"] = binding.IsComposite;
                jsonBinding["isPartOfComposite"] = binding.IsCompositePart;
                updatedBindings.Add(jsonBinding);
            }
            jsonMap["bindings"] = updatedBindings;
        }
        return root.ToJsonString(new JsonSerializerOptions { WriteIndented = true }) + Environment.NewLine;
    }

    public static int AddBinding(AssetNode xml, int mapIndex, string action, string groups)
    {
        if (!Actions(xml, mapIndex).Contains(action, StringComparer.Ordinal))
            throw new InvalidDataException("The selected action no longer exists in this input map.");
        var baseName = MapNamePrefix(mapIndex) + ".m_Bindings";
        var count = ArraySize(xml, baseName + ".Array.size");
        var size = Field(xml, baseName + ".Array.size");
        var prefix = $"{baseName}.Array.data[{count}]";
        xml.Add(
            new AssetNode("field", new AssetProperty("name", prefix + ".m_Name"), new AssetProperty("kind", "String")),
            new AssetNode("field", new AssetProperty("name", prefix + ".m_Id"), new AssetProperty("kind", "String"), Guid.NewGuid().ToString()),
            new AssetNode("field", new AssetProperty("name", prefix + ".m_Path"), new AssetProperty("kind", "String")),
            new AssetNode("field", new AssetProperty("name", prefix + ".m_Interactions"), new AssetProperty("kind", "String")),
            new AssetNode("field", new AssetProperty("name", prefix + ".m_Processors"), new AssetProperty("kind", "String")),
            new AssetNode("field", new AssetProperty("name", prefix + ".m_Groups"), new AssetProperty("kind", "String"), groups),
            new AssetNode("field", new AssetProperty("name", prefix + ".m_Action"), new AssetProperty("kind", "String"), action),
            new AssetNode("field", new AssetProperty("name", prefix + ".m_Flags"), new AssetProperty("kind", "Enum"), "0"));
        size.Value = (count + 1).ToString(CultureInfo.InvariantCulture);
        return count;
    }

    public static void RemoveBinding(AssetNode xml, int mapIndex, int bindingIndex)
    {
        var baseName = MapNamePrefix(mapIndex) + ".m_Bindings";
        var count = ArraySize(xml, baseName + ".Array.size");
        var bindings = BindingsInMap(xml, mapIndex);
        if (!bindings.Any(binding => binding.Index == bindingIndex))
            throw new InvalidDataException("The selected input binding no longer exists.");
        var target = bindings.First(binding => binding.Index == bindingIndex);
        var removed = new HashSet<int> { bindingIndex };
        if (target.IsComposite)
            foreach (var part in bindings.Where(binding => binding.Index > bindingIndex))
            {
                if (!part.IsCompositePart)
                    break;
                removed.Add(part.Index);
            }

        var sizeField = Field(xml, baseName + ".Array.size");
        var prefix = baseName + ".Array.data[";
        foreach (var field in xml.Children("field").ToArray())
        {
            var name = (string?)field.Property("name");
            if (name == null || !name.StartsWith(prefix, StringComparison.Ordinal))
                continue;
            var end = name.IndexOf(']', prefix.Length);
            if (end < 0 || !int.TryParse(name.AsSpan(prefix.Length, end - prefix.Length), NumberStyles.None, CultureInfo.InvariantCulture, out var oldIndex))
                throw new InvalidDataException("Invalid input binding field index: " + name);
            if (removed.Contains(oldIndex))
                field.Remove();
            else if (oldIndex > bindingIndex)
            {
                var removedBefore = removed.Count(index => index < oldIndex);
                field.SetProperty("name", name[..prefix.Length] + (oldIndex - removedBefore).ToString(CultureInfo.InvariantCulture) + name[end..]);
            }
        }
        sizeField.Value = (count - removed.Count).ToString(CultureInfo.InvariantCulture);
    }

    private static IReadOnlyList<InputActionBindingInfo> BindingsInMap(AssetNode xml, int mapIndex)
    {
        var prefix = MapNamePrefix(mapIndex) + ".m_Bindings";
        var count = ArraySize(xml, prefix + ".Array.size");
        var result = new List<InputActionBindingInfo>(count);
        for (var i = 0; i < count; i++)
        {
            var item = $"{prefix}.Array.data[{i}]";
            var action = Value(xml, item + ".m_Action");
            var flags = int.Parse(Value(xml, item + ".m_Flags"), CultureInfo.InvariantCulture);
            result.Add(ReadBinding(xml, item, i, action, flags));
        }
        return result;
    }

    private static InputActionBindingInfo ReadBinding(AssetNode xml, string item, int index, string action, int flags) =>
        new(index, Value(xml, item + ".m_Name"), Value(xml, item + ".m_Id"), Value(xml, item + ".m_Path"),
            Value(xml, item + ".m_Interactions"), Value(xml, item + ".m_Processors"), Value(xml, item + ".m_Groups"), action, flags);

    private static int ArraySize(AssetNode xml, string name)
    {
        if (!int.TryParse(Value(xml, name), NumberStyles.None, CultureInfo.InvariantCulture, out var count) || count is < 0 or > 10000)
            throw new InvalidDataException("Invalid input action array size: " + name);
        return count;
    }

    private static string Value(AssetNode xml, string name) => Field(xml, name).Value;
    private static string? JsonString(JsonNode? value) => value is JsonValue jsonValue && jsonValue.TryGetValue<string>(out var text) ? text : null;
    private static AssetNode Field(AssetNode xml, string name) => xml.Children("field").FirstOrDefault(field => (string?)field.Property("name") == name)
        ?? throw new InvalidDataException("Missing input action field: " + name);
    private static string MapNamePrefix(int mapIndex) => $"{MapPrefix}{mapIndex}]";

    private static InputControlOption[] BuildControls()
    {
        var result = new List<InputControlOption>();
        foreach (var key in Enum.GetValues<GlfwKey>().Distinct())
        {
            var path = KeyboardPath(key);
            if (path != null)
                result.Add(new("Keyboard", "Keyboard / " + Readable(path), "<Keyboard>/" + path, ";Keyboard&Mouse"));
        }
        result.AddRange([
            new("Mouse","Mouse / Left Button","<Mouse>/leftButton",";Keyboard&Mouse"),
            new("Mouse","Mouse / Right Button","<Mouse>/rightButton",";Keyboard&Mouse"),
            new("Mouse","Mouse / Middle Button","<Mouse>/middleButton",";Keyboard&Mouse"),
            new("Mouse","Mouse / Forward Button","<Mouse>/forwardButton",";Keyboard&Mouse"),
            new("Mouse","Mouse / Back Button","<Mouse>/backButton",";Keyboard&Mouse"),
            new("Mouse","Mouse / Button 6","<Mouse>/button6",";Keyboard&Mouse"),
            new("Mouse","Mouse / Button 7","<Mouse>/button7",";Keyboard&Mouse"),
            new("Mouse","Mouse / Button 8","<Mouse>/button8",";Keyboard&Mouse"),
            new("Mouse","Mouse / Scroll Up","<Mouse>/scroll/up",";Keyboard&Mouse"),
            new("Mouse","Mouse / Scroll Down","<Mouse>/scroll/down",";Keyboard&Mouse"),
            new("Mouse","Mouse / Scroll Left","<Mouse>/scroll/left",";Keyboard&Mouse"),
            new("Mouse","Mouse / Scroll Right","<Mouse>/scroll/right",";Keyboard&Mouse"),
            new("Mouse","Mouse / Position","<Mouse>/position",";Keyboard&Mouse"),
            new("Mouse","Mouse / Delta","<Mouse>/delta",";Keyboard&Mouse")
        ]);
        result.AddRange([
            new("Gamepad","Gamepad / South Button (A / Cross)","<Gamepad>/buttonSouth",";Gamepad"),
            new("Gamepad","Gamepad / East Button (B / Circle)","<Gamepad>/buttonEast",";Gamepad"),
            new("Gamepad","Gamepad / West Button (X / Square)","<Gamepad>/buttonWest",";Gamepad"),
            new("Gamepad","Gamepad / North Button (Y / Triangle)","<Gamepad>/buttonNorth",";Gamepad"),
            new("Gamepad","Gamepad / Start","<Gamepad>/start",";Gamepad"),
            new("Gamepad","Gamepad / Select","<Gamepad>/select",";Gamepad"),
            new("Gamepad","Gamepad / Left Shoulder","<Gamepad>/leftShoulder",";Gamepad"),
            new("Gamepad","Gamepad / Right Shoulder","<Gamepad>/rightShoulder",";Gamepad"),
            new("Gamepad","Gamepad / Left Stick Press","<Gamepad>/leftStickPress",";Gamepad"),
            new("Gamepad","Gamepad / Right Stick Press","<Gamepad>/rightStickPress",";Gamepad"),
            new("Gamepad","Gamepad / D-pad Up","<Gamepad>/dpad/up",";Gamepad"),
            new("Gamepad","Gamepad / D-pad Right","<Gamepad>/dpad/right",";Gamepad"),
            new("Gamepad","Gamepad / D-pad Down","<Gamepad>/dpad/down",";Gamepad"),
            new("Gamepad","Gamepad / D-pad Left","<Gamepad>/dpad/left",";Gamepad"),
            new("Gamepad","Gamepad / Left Trigger","<Gamepad>/leftTrigger",";Gamepad"),
            new("Gamepad","Gamepad / Right Trigger","<Gamepad>/rightTrigger",";Gamepad"),
            new("Gamepad","Gamepad / Left Stick","<Gamepad>/leftStick",";Gamepad"),
            new("Gamepad","Gamepad / Right Stick","<Gamepad>/rightStick",";Gamepad"),
            new("Gamepad","Gamepad / Left Stick Up","<Gamepad>/leftStick/up",";Gamepad"),
            new("Gamepad","Gamepad / Left Stick Down","<Gamepad>/leftStick/down",";Gamepad"),
            new("Gamepad","Gamepad / Left Stick Left","<Gamepad>/leftStick/left",";Gamepad"),
            new("Gamepad","Gamepad / Left Stick Right","<Gamepad>/leftStick/right",";Gamepad"),
            new("Gamepad","Gamepad / Right Stick Up","<Gamepad>/rightStick/up",";Gamepad"),
            new("Gamepad","Gamepad / Right Stick Down","<Gamepad>/rightStick/down",";Gamepad"),
            new("Gamepad","Gamepad / Right Stick Left","<Gamepad>/rightStick/left",";Gamepad"),
            new("Gamepad","Gamepad / Right Stick Right","<Gamepad>/rightStick/right",";Gamepad")
        ]);
        return result.OrderBy(control => control.Device, StringComparer.Ordinal).ThenBy(control => control.Label, StringComparer.OrdinalIgnoreCase).ToArray();
    }

    internal static string? KeyboardPath(GlfwKey key)
    {
        var name = key.ToString();
        if (key is GlfwKey.Unknown or GlfwKey.World1 or GlfwKey.World2)
            return null;
        if (key == GlfwKey.Menu)
            return "contextMenu";
        if (name.StartsWith("Number", StringComparison.Ordinal))
            return "digit" + name["Number".Length..];
        if (name.StartsWith("Kp", StringComparison.Ordinal))
        {
            var suffix = name["Kp".Length..];
            return suffix switch
            {
                "Decimal" => "numpadPeriod",
                "Divide" => "numpadDivide",
                "Multiply" => "numpadMultiply",
                "Subtract" => "numpadMinus",
                "Add" => "numpadPlus",
                "Equal" => "numpadEquals",
                _ => "numpad" + char.ToLowerInvariant(suffix[0]) + suffix[1..]
            };
        }
        return key switch
        {
            GlfwKey.Apostrophe => "quote",
            GlfwKey.Equal => "equals",
            GlfwKey.GraveAccent => "backquote",
            GlfwKey.LeftControl => "leftCtrl",
            GlfwKey.RightControl => "rightCtrl",
            GlfwKey.LeftAlt => "leftAlt",
            GlfwKey.RightAlt => "rightAlt",
            GlfwKey.LeftSuper => "leftMeta",
            GlfwKey.RightSuper => "rightMeta",
            _ => char.ToLowerInvariant(name[0]) + name[1..]
        };
    }

    private static string Readable(string path)
    {
        var token = path.Split('/').Last();
        if (token.Length == 1)
            return token.ToUpperInvariant();
        if (token.StartsWith("digit", StringComparison.Ordinal))
            return token["digit".Length..];
        return System.Text.RegularExpressions.Regex.Replace(token, @"([a-z])([A-Z])", "$1 $2");
    }
}
