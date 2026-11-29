using System.Globalization;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json.Serialization;
using BrutalForge.Runtime.Documents;
using BrutalForge.Runtime.Scenes;

namespace BrutalForge.Editor;

/// <summary>Evaluates <see cref="ShowIfAttribute"/> conditions against a component's authored field values.</summary>
internal static class InspectorShowIf
{
    private sealed record Condition(string[] ControllerNames, Type ControllerType, object[] Values);
    // Weak keys let collectible game assemblies unload when the editor reloads scripts.
    private static readonly ConditionalWeakTable<Type, Dictionary<string, Condition[]>> conditions = new();

    /// <summary>Whether the authored field named <paramref name="field"/> should be drawn.</summary>
    public static bool Visible(AssetNode component, string? componentType, string field)
    {
        var type = BuiltinComponents.Resolve(componentType)?.Class
            ?? (componentType == null ? null : EditorComponents.ResolveBehaviourType(componentType) ?? ProjectComponents.ResolveComponentType(componentType));
        if (type == null || !conditions.GetValue(type, Build).TryGetValue(field, out var rules))
            return true;
        foreach (var rule in rules)
        {
            var controller = component.Children().FirstOrDefault(n => rule.ControllerNames.Contains((string?)n.Property("name")));
            if (controller != null && !Matches(controller.Value, rule.ControllerType, rule.Values))
                return false;
        }
        return true;
    }

    private static Dictionary<string, Condition[]> Build(Type type)
    {
        const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
        var result = new Dictionary<string, Condition[]>(StringComparer.Ordinal);
        foreach (var member in type.GetMembers(flags).Where(m => m is FieldInfo or PropertyInfo))
        {
            var attributes = member.GetCustomAttributes<ShowIfAttribute>(true).ToArray();
            if (attributes.Length == 0)
                continue;
            var rules = attributes.Select(attribute =>
            {
                var controller = type.GetMember(attribute.Member, flags).FirstOrDefault(m => m is FieldInfo or PropertyInfo)
                    ?? throw new InvalidOperationException($"[ShowIf] on {type.Name}.{member.Name} names missing member '{attribute.Member}'.");
                var controllerType = controller is FieldInfo field ? field.FieldType : ((PropertyInfo)controller).PropertyType;
                return new Condition(Names(controller), controllerType, attribute.Values);
            }).ToArray();
            foreach (var name in Names(member))
                result[name] = rules;
        }
        return result;
    }

    // Document names a member may be stored under: explicit serialized name, then C# name variants.
    private static string[] Names(MemberInfo member)
    {
        var names = new List<string>(3);
        if (member.GetCustomAttribute<JsonSerializationAttribute>()?.Name is { Length: > 0 } serialized)
            names.Add(serialized);
        if (member.GetCustomAttribute<JsonPropertyNameAttribute>()?.Name is { Length: > 0 } property)
            names.Add(property);
        names.Add(member.Name);
        names.Add(char.ToLowerInvariant(member.Name[0]) + member.Name[1..]);
        return names.Distinct().ToArray();
    }

    // Field values are legacy text ("Directional"), JSON scalars ("1") or JSON strings ("\"Directional\"").
    private static bool Matches(string raw, Type type, object[] values)
    {
        var text = raw.Trim();
        if (text.Length >= 2 && text[0] == '"' && text[^1] == '"')
            text = text[1..^1];
        type = Nullable.GetUnderlyingType(type) ?? type;
        object? current = null;
        if (type.IsEnum)
            current = Enum.TryParse(type, text, true, out var parsed) ? parsed : null;
        else if (type == typeof(bool))
            current = bool.TryParse(text, out var flag) ? flag : null;
        else
            try { current = Convert.ChangeType(text, type, CultureInfo.InvariantCulture); }
            catch (Exception error) when (error is FormatException or InvalidCastException or OverflowException) { }
        if (current == null)
            return true; // Unreadable controller value: keep the field visible rather than hide it.
        if (values.Length == 0)
            return current is true;
        return values.Any(value => Equals(current, type.IsEnum && value != null && value.GetType() != type
            ? Enum.ToObject(type, value) : value));
    }
}
