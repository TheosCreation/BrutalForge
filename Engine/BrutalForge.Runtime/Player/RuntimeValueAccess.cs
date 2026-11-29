using System.Globalization;
using Brutal.Numerics;
using System.Reflection;

namespace BrutalForge.Runtime.Player;

/// <summary>Runtime Value Access.</summary>
/// <remarks>Full reference: <seealso href="file:///C:/Users/Theo/RiderProjects/HelloBrutal/.build/ScriptReference/BrutalForge.Runtime.Player.RuntimeValueAccess.html">Open in Script Reference</seealso>.</remarks>
public static class RuntimeValueAccess
{
    public static object ConvertValue(string value, Type type)
    {
        if (type == typeof(float3))
            return Scenes.SceneDocument.Vector(value);
        if (type == typeof(float2))
        {
            var parts = value.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length != 2)
                throw new FormatException("Expected two numbers.");
            float2 vector = new float2(float.Parse(parts[0], CultureInfo.InvariantCulture), float.Parse(parts[1], CultureInfo.InvariantCulture));
            if (!float.IsFinite(vector.LengthSquared()))
                throw new FormatException("Numbers must be finite.");
            return vector;
        }
        if (type.IsEnum)
            return Enum.Parse(type, value, true);
        var converted = Convert.ChangeType(value, type, CultureInfo.InvariantCulture)!;
        if (converted is float f && !float.IsFinite(f) || converted is double d && !double.IsFinite(d))
            throw new FormatException("Numbers must be finite.");
        return converted;
    }
    public static void Set(object target, string name, string value)
    {
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public;
        if (target.GetType().GetProperty(name, flags) is { } property && property.GetSetMethod(true) != null)
        {
            property.SetValue(target, ConvertValue(value, property.PropertyType));
            return;
        }
        if (target.GetType().GetField(name, flags) is { IsInitOnly: false } field)
        {
            field.SetValue(target, ConvertValue(value, field.FieldType));
            return;
        }
        throw new InvalidOperationException(name + " is computed and cannot be assigned.");
    }
}
