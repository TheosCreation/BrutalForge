using System.Buffers;
using System.Collections.Concurrent;
using System.Reflection;
using System.Runtime.CompilerServices;
using Microsoft.Extensions.DependencyInjection;

namespace BrutalForge.Runtime.DependencyInjection;

[AttributeUsage(AttributeTargets.Field | AttributeTargets.Property | AttributeTargets.Method, Inherited = false)]
/// <summary>Inject Attribute.</summary>
/// <remarks>Full reference: <seealso href="https://deviousdevs.co.nz/brutalforge/reference/BrutalForge.Runtime.DependencyInjection.InjectAttribute.html">Open in Script Reference</seealso>.</remarks>
public sealed class InjectAttribute : Attribute
{
    public string? Key
    {
        get;
    }
    public InjectAttribute()
    {
    }
    public InjectAttribute(string key) => Key = key;
}

/// <summary>I Injection Aware.</summary>
/// <remarks>Full reference: <seealso href="https://deviousdevs.co.nz/brutalforge/reference/BrutalForge.Runtime.DependencyInjection.IInjectionAware.html">Open in Script Reference</seealso>.</remarks>
public interface IInjectionAware
{
    void OnInjected();
}

internal static class MemberInjection
{
    private static readonly ConcurrentDictionary<Type, MemberInjectionPlan[]> plans = new();
    internal static bool HasMembers(Type type)
        => GeneratedMemberInjectionPlans.HasPlan(type) || GetFallbackPlan(type).Length != 0;

    internal static void Apply(object instance, IServiceProvider services, ReadOnlySpan<object> overrides = default, object[]? originalOverrides = null)
    {
        GeneratedMemberInjectionPlans.ApplyBaseSpan(instance.GetType(), instance, services, overrides, originalOverrides);
        if (instance is IInjectionAware aware)
            aware.OnInjected();
    }
    private static MemberInjectionPlan[] Build(Type type)
    {
        var result = new List<MemberInjectionPlan>();
        var hierarchy = new Stack<Type>();
        for (var current = type; current != null; current = current.BaseType)
            hierarchy.Push(current);
        foreach (var current in hierarchy)
        foreach (var member in current.GetMembers(BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly).OrderBy(m => m.MetadataToken))
        {
            if (member.GetCustomAttribute<InjectAttribute>() is not { } attribute)
                continue;
            var key = attribute.Key;
            switch (member)
            {
                case FieldInfo field when !field.IsStatic && !field.IsInitOnly:
                    result.Add((instance, services, overrides) => field.SetValue(instance,
                        GeneratedMemberInjectionPlans.ResolveSpan(field.FieldType, services, overrides, key)));
                    break;
                case PropertyInfo property when property.SetMethod is { IsStatic: false } && property.GetIndexParameters().Length == 0:
                    result.Add(BuildCall(property.SetMethod, key));
                    break;
                case MethodInfo method when !method.IsStatic && !method.IsGenericMethod && method.ReturnType == typeof(void) && !method.GetParameters().Any(p => p.ParameterType.IsByRef):
                    result.Add(BuildCall(method, key));
                    break;
                default:
                    throw new InvalidOperationException("Unsupported [Inject] member: " + current.FullName + "." + member.Name);
            }
        }
        return result.ToArray();
    }
    [InlineArray(4)]
    private struct InlineArguments
    {
        private object? first;
    }

    private static MemberInjectionPlan BuildCall(MethodInfo method, string? key)
    {
        var parameters = Array.ConvertAll(method.GetParameters(), static p => p.ParameterType);
        var invoker = MethodInvoker.Create(method);
        return (instance, services, overrides) =>
        {
            InlineArguments inline = default;
            var rented = parameters.Length > 4 ? ArrayPool<object?>.Shared.Rent(parameters.Length) : null;
            Span<object?> arguments = rented is null ? inline : rented;
            arguments = arguments[..parameters.Length];
            try
            {
                for (var i = 0; i < arguments.Length; i++)
                    arguments[i] = GeneratedMemberInjectionPlans.ResolveSpan(parameters[i], services, overrides, key);
                try { invoker.Invoke(instance, arguments); }
                catch (Exception error) { throw new TargetInvocationException(error); }
            }
            finally
            {
                if (rented is not null)
                {
                    arguments.Clear();
                    ArrayPool<object?>.Shared.Return(rented);
                }
            }
        };
    }

    internal static void ApplyBase(Type type, object instance, IServiceProvider services, ReadOnlySpan<object> overrides)
    {
        foreach (var apply in GetFallbackPlan(type))
            apply(instance, services, overrides);
    }

    private static MemberInjectionPlan[] GetFallbackPlan(Type type) => plans.GetOrAdd(type, static t => Build(t));
}

/// <summary>Applies generated member injection using borrowed overrides.</summary>
public delegate void MemberInjectionPlan(object instance, IServiceProvider services, ReadOnlySpan<object> overrides);

public static class GeneratedMemberInjectionPlans
{
    private readonly record struct Plan(MemberInjectionPlan? Apply, Action<object, IServiceProvider, object[]>? LegacyApply);
    private static readonly ConcurrentDictionary<Type, Plan> plans = new();

    public static void Register(Type type, Action<object, IServiceProvider, object[]> apply)
    {
        AddPlan(type, new(null, apply));
    }

    /// <summary>Registers a generated plan that reads overrides without copying them.</summary>
    public static void RegisterSpan(Type type, MemberInjectionPlan apply)
        => AddPlan(type, new(apply, null));

    private static void AddPlan(Type type, Plan plan)
    {
        if (!plans.TryAdd(type, plan))
            throw new InvalidOperationException($"A generated injection plan was registered more than once for {type.FullName}.");
    }

    public static bool HasPlan(Type type) => plans.ContainsKey(type);
    public static void ApplyBase(Type type, object instance, IServiceProvider services, object[] overrides)
        => ApplyBaseSpan(type, instance, services, overrides, overrides);

    /// <summary>Applies a base type's injection plan with borrowed overrides.</summary>
    public static void ApplyBaseSpan(Type type, object instance, IServiceProvider services, ReadOnlySpan<object> overrides)
        => ApplyBaseSpan(type, instance, services, overrides, null);

    internal static void ApplyBaseSpan(Type type, object instance, IServiceProvider services, ReadOnlySpan<object> overrides, object[]? originalOverrides)
    {
        if (!plans.TryGetValue(type, out var plan))
            MemberInjection.ApplyBase(type, instance, services, overrides);
        else if (plan.Apply is { } apply)
            apply(instance, services, overrides);
        else
            plan.LegacyApply!(instance, services, originalOverrides ?? overrides.ToArray());
    }

    public static object Resolve(Type dependency, IServiceProvider services, object[] overrides, string? key)
        => ResolveSpan(dependency, services, overrides, key);

    /// <summary>Resolves the first exact-type override or the registered service.</summary>
    public static object ResolveSpan(Type dependency, IServiceProvider services, ReadOnlySpan<object> overrides, string? key)
    {
        foreach (var value in overrides)
            if (value is not null && value.GetType() == dependency)
                return value;
        return key is null ? services.GetRequiredService(dependency) : services.GetRequiredKeyedService(dependency, key);
    }
}
