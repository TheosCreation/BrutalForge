using System.Globalization;
using System.Text;
using BrutalForge.Runtime;
using BrutalForge.Runtime.Documents;


namespace BrutalForge.Runtime.Player;

/// <summary>Scene Value Edit.</summary>
/// <remarks>Full reference: <seealso href="file:///C:/Users/Theo/RiderProjects/HelloBrutal/.build/ScriptReference/BrutalForge.Runtime.Player.SceneValueEdit.html">Open in Script Reference</seealso>.</remarks>
public sealed record SceneValueEdit(string ObjectId, string Path, string Value)
{
    public string Encode() => Convert.ToBase64String(Encoding.UTF8.GetBytes(new AssetNode("edit", new AssetProperty("object", ObjectId), new AssetProperty("path", Path), Value).ToJson()));
    public static SceneValueEdit Decode(string encoded)
    {
        var xml = AssetNode.Parse(Encoding.UTF8.GetString(Convert.FromBase64String(encoded)));
        return new((string)xml.Property("object")!, (string)xml.Property("path")!, xml.Value);
    }
    public static string PathTo(AssetValue value)
    {
        var attribute = value as AssetProperty;
        var element = attribute?.Parent ?? (AssetNode)value;
        var parts = new List<string>();
        while (element?.Parent != null && element.Name != "entity" && element.Name != "rect")
        {
            parts.Add(element.Name + "[" + (element.SiblingsBefore(element.Name).Count() + 1) + "]");
            element = element.Parent;
        }
        parts.Reverse();
        var path = string.Join('/', parts);
        return attribute == null ? path : (path.Length > 0 ? path + "/" : "") + "@" + attribute.Name;
    }
    public AssetValue Resolve(AssetNode node)
    {
        var slash = Path.LastIndexOf('/');
        var tail = Path[(slash + 1)..];
        var elementPath = tail.StartsWith('@') ? (slash < 0 ? "" : Path[..slash]) : Path;
        AssetNode? element = node;
        foreach (var segment in elementPath.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            var bracket = segment.LastIndexOf('[');
            if (bracket <= 0 || !segment.EndsWith(']') || !int.TryParse(segment.AsSpan(bracket + 1, segment.Length - bracket - 2), out var index) || index < 1)
                throw new InvalidOperationException("Invalid inspected record path.");
            element = element?.Children(segment[..bracket]).ElementAtOrDefault(index - 1);
        }
        if (element == null)
            throw new InvalidOperationException("The inspected field no longer exists.");
        return tail.StartsWith('@') ? element.Property(tail[1..]) ?? throw new InvalidOperationException("The inspected attribute no longer exists.") : element;
    }
    public void Set(AssetNode node)
    {
        var target = Resolve(node);
        var element = target is AssetProperty attribute ? attribute.Parent! : (AssetNode)target;
        if ((bool?)element.Property("readOnly") == true || target is AssetProperty { Name: "id" or "activeInHierarchy" })
            throw new InvalidOperationException("This value is derived or identifies the object and cannot be assigned.");
        var kind = ((string?)element.Property("kind") ?? (string?)element.Property("type") ?? "").ToLowerInvariant();
        var dimensions = NativeNumericsSerialization.VectorDimension(kind);
        var integerDimensions = NativeNumericsSerialization.IntegerVectorDimension(kind);
        var old = target is AssetProperty a ? a.Value : element.Value;
        if (kind is "boolean" or "bool" || bool.TryParse(old, out _))
            _ = bool.Parse(Value);
        else if (kind is "integer" or "int")
            _ = int.Parse(Value, CultureInfo.InvariantCulture);
        else if (kind is "float" or "double")
            ValidateNumbers(Value, 1);
        else if (integerDimensions > 0)
            ValidateIntegers(Value, integerDimensions);
        else if (dimensions > 0)
            ValidateNumbers(Value, dimensions);
        else if (kind == "color")
            ValidateNumbers(Value, 4);
        else if (target is AssetProperty vector && element.Name == "transform" && vector.Name is "position" or "scale" or "rotation")
            ValidateNumbers(Value, vector.Name == "rotation" ? 4 : 3);
        if (target is AssetProperty attr)
            attr.Value = Value;
        else
            element.Value = Value;
        if ((string?)element.Property("name") == "m_Enabled" && element.Parent?.Name == "component")
            element.Parent.SetProperty("enabled", bool.Parse(Value));
        if (target is AssetProperty { Name: "enabled" } && element.Name == "component")
        {
            var enabled = element.Children().FirstOrDefault(f => (string?)f.Property("name") == "m_Enabled");
            if (enabled != null)
                enabled.Value = Value;
        }
    }
    private static void ValidateNumbers(string value, int count)
    {
        var numbers = value.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (numbers.Length != count || numbers.Any(n => !float.TryParse(n, CultureInfo.InvariantCulture, out var f) || !float.IsFinite(f)))
            throw new FormatException($"Expected {count} finite number(s).");
    }
    private static void ValidateIntegers(string value, int count)
    {
        var numbers = value.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (numbers.Length != count || numbers.Any(n => !int.TryParse(n, NumberStyles.Integer, CultureInfo.InvariantCulture, out _)))
            throw new FormatException($"Expected {count} integer coordinate(s).");
    }
    public void Apply(AssetNode scene)
    {
        var node = scene.Descendants().FirstOrDefault(e => (e.Name == "entity" || e.Name == "rect") && (string?)e.Property("id") == ObjectId) ?? throw new InvalidOperationException("This object is no longer in the running scene.");
        Set(node);
    }
}
