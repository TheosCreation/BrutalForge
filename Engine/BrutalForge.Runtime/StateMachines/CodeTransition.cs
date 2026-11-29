using System.Collections.Concurrent;
using System.Globalization;
using System.Linq.Expressions;
using System.Reflection;
using System.Text.Json.Serialization;

namespace BrutalForge.Runtime.StateMachines;

/// <summary>Code Transition Kind.</summary>
/// <remarks>Full reference: <seealso href="file:///C:/Users/Theo/RiderProjects/HelloBrutal/.build/ScriptReference/BrutalForge.Runtime.StateMachines.CodeTransitionKind.html">Open in Script Reference</seealso>.</remarks>
public enum CodeTransitionKind
{
    Automatic, WeightedChoice
}
/// <summary>Code Condition Source.</summary>
/// <remarks>Full reference: <seealso href="file:///C:/Users/Theo/RiderProjects/HelloBrutal/.build/ScriptReference/BrutalForge.Runtime.StateMachines.CodeConditionSource.html">Open in Script Reference</seealso>.</remarks>
public enum CodeConditionSource
{
    State, Context, Constant
}
/// <summary>Code Comparison.</summary>
/// <remarks>Full reference: <seealso href="file:///C:/Users/Theo/RiderProjects/HelloBrutal/.build/ScriptReference/BrutalForge.Runtime.StateMachines.CodeComparison.html">Open in Script Reference</seealso>.</remarks>
public enum CodeComparison
{
    Equal, NotEqual, Less, LessOrEqual, Greater, GreaterOrEqual
}

/// <summary>One editable connection between two code-state instances.</summary>
/// <remarks>Full reference: <seealso href="file:///C:/Users/Theo/RiderProjects/HelloBrutal/.build/ScriptReference/BrutalForge.Runtime.StateMachines.CodeTransition.html">Open in Script Reference</seealso>.</remarks>
public sealed class CodeTransition
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string From { get; set; } = "";
    public string To { get; set; } = "";
    public CodeTransitionKind Kind
    {
        get; set;
    }
    public float Cooldown
    {
        get; set;
    }
    public bool RequireSight
    {
        get; set;
    }
    public float Weight { get; set; } = 1;
    public CodeStateCondition[] Conditions { get; set; } = [];
    [JsonIgnore] public string Description => Conditions.Length == 0 ? "Always" : string.Join(" AND ", Conditions.Select(c => c.Description));
}

/// <summary>Compares a numeric or boolean observation exposed by a state or its context.</summary>
/// <remarks>Full reference: <seealso href="file:///C:/Users/Theo/RiderProjects/HelloBrutal/.build/ScriptReference/BrutalForge.Runtime.StateMachines.CodeStateCondition.html">Open in Script Reference</seealso>.</remarks>
public sealed class CodeStateCondition
{
    private static readonly ConcurrentDictionary<(Type Type, string Name), Func<object, double>> getters = new();
    public CodeConditionSource Source
    {
        get; set;
    }
    public string Member { get; set; } = "";
    public double Constant
    {
        get; set;
    }
    public CodeComparison Comparison
    {
        get; set;
    }
    public double Value { get; set; } = 1;
    [JsonIgnore]
    public string Description => (Source == CodeConditionSource.Constant ? Constant.ToString(CultureInfo.InvariantCulture) : Source + "." + Member)
        + " " + (Comparison switch
        {
            CodeComparison.Equal => "==",
            CodeComparison.NotEqual => "!=",
            CodeComparison.Less => "<",
            CodeComparison.LessOrEqual => "<=",
            CodeComparison.Greater => ">",
            CodeComparison.GreaterOrEqual => ">=",
            _ => "?"
        })
        + " " + Value.ToString(CultureInfo.InvariantCulture);

    public static bool IsConditionType(Type type) => type == typeof(bool) || type == typeof(byte) || type == typeof(short) || type == typeof(int)
        || type == typeof(long) || type == typeof(float) || type == typeof(double) || type == typeof(decimal);
    public static PropertyInfo[] Members(Type type) => type.GetProperties(BindingFlags.Instance | BindingFlags.Public)
        .Where(p => p.GetIndexParameters().Length == 0 && p.GetMethod?.IsPublic == true && IsConditionType(p.PropertyType)).OrderBy(p => p.Name, StringComparer.Ordinal).ToArray();
    public void Validate(Type stateType, Type contextType)
    {
        if (!Enum.IsDefined(Source) || !Enum.IsDefined(Comparison) || !double.IsFinite(Constant) || !double.IsFinite(Value))
            throw new InvalidDataException("Condition has an invalid source, comparison or value.");
        if (Source != CodeConditionSource.Constant)
            _ = Getter(Source == CodeConditionSource.State ? stateType : contextType, Member);
    }
    private static Func<object, double> Getter(Type type, string name) => getters.GetOrAdd((type, name), key =>
    {
        var property = Members(key.Type).FirstOrDefault(p => p.Name == key.Name)
            ?? throw new InvalidDataException($"{key.Type.Name} has no numeric or boolean condition property '{key.Name}'.");
        var value = Expression.Parameter(typeof(object), "value");
        var read = Expression.Property(Expression.Convert(value, key.Type), property);
        Expression number = property.PropertyType == typeof(bool)
            ? Expression.Condition(read, Expression.Constant(1d), Expression.Constant(0d))
            : Expression.Convert(read, typeof(double));
        return Expression.Lambda<Func<object, double>>(number, value).Compile();
    });
    /// <summary>Reads the value this condition compares, for evaluation and diagnostics.</summary>
    public double Observe(object state, object context) => Source == CodeConditionSource.Constant ? Constant : Source == CodeConditionSource.State
        ? Getter(state.GetType(), Member)(state) : Getter(context.GetType(), Member)(context);
    public bool Evaluate(object state, object context)
    {
        var actual = Observe(state, context);
        if (!double.IsFinite(actual))
            return false;
        return Comparison switch
        {
            CodeComparison.Equal => actual == Value,
            CodeComparison.NotEqual => actual != Value,
            CodeComparison.Less => actual < Value,
            CodeComparison.LessOrEqual => actual <= Value,
            CodeComparison.Greater => actual > Value,
            CodeComparison.GreaterOrEqual => actual >= Value,
            _ => throw new InvalidDataException("Unsupported comparison.")
        };
    }
}
