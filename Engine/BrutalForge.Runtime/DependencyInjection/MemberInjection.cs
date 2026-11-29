using System.Collections.Concurrent;
using System.Reflection;
using Microsoft.Extensions.DependencyInjection;

namespace BrutalForge.Runtime.DependencyInjection;

[AttributeUsage(AttributeTargets.Field | AttributeTargets.Property | AttributeTargets.Method, Inherited = false)]
/// <summary>Inject Attribute.</summary>
/// <remarks>Full reference: <seealso href="file:///C:/Users/Theo/RiderProjects/HelloBrutal/.build/ScriptReference/BrutalForge.Runtime.DependencyInjection.InjectAttribute.html">Open in Script Reference</seealso>.</remarks>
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
/// <remarks>Full reference: <seealso href="file:///C:/Users/Theo/RiderProjects/HelloBrutal/.build/ScriptReference/BrutalForge.Runtime.DependencyInjection.IInjectionAware.html">Open in Script Reference</seealso>.</remarks>
public interface IInjectionAware
{
    void OnInjected();
}

internal static class MemberInjection
{
    private static readonly ConcurrentDictionary<Type, Action<object, IServiceProvider, object[]>[]> plans = new();
    internal static void Apply(object instance, IServiceProvider services, object[]? overrides = null)
    {
        var values = overrides ?? [];
        if (GeneratedMemberInjectionPlans.TryGet(instance.GetType(), out var generated))
            generated(instance, services, values);
        else
        foreach (var apply in plans.GetOrAdd(instance.GetType(), Build))
            apply(instance, services, values);
        if (instance is IInjectionAware aware)
            aware.OnInjected();
    }
    private static Action<object, IServiceProvider, object[]>[] Build(Type type)
    {
        var result = new List<Action<object, IServiceProvider, object[]>>();
        var hierarchy = new Stack<Type>();
        for (var current = type; current != null; current = current.BaseType)
            hierarchy.Push(current);
        foreach (var current in hierarchy)
        foreach (var member in current.GetMembers(BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly).OrderBy(m => m.MetadataToken))
        {
            if (member.GetCustomAttribute<InjectAttribute>() is not { } attribute)
                continue;
            object Resolve(IServiceProvider services, Type dependency, object[] overrides)
                => overrides.FirstOrDefault(value => value.GetType() == dependency)
                    ?? (attribute.Key == null ? services.GetRequiredService(dependency) : services.GetRequiredKeyedService(dependency, attribute.Key));
            switch (member)
            {
                case FieldInfo field when !field.IsStatic && !field.IsInitOnly:
                    result.Add((instance, services, overrides) => field.SetValue(instance, Resolve(services, field.FieldType, overrides)));
                    break;
                case PropertyInfo property when property.SetMethod is { IsStatic: false } && property.GetIndexParameters().Length == 0:
                    result.Add((instance, services, overrides) => property.SetValue(instance, Resolve(services, property.PropertyType, overrides)));
                    break;
                case MethodInfo method when !method.IsStatic && !method.IsGenericMethod && method.ReturnType == typeof(void) && !method.GetParameters().Any(p => p.ParameterType.IsByRef):
                    result.Add((instance, services, overrides) => method.Invoke(instance, method.GetParameters().Select(p => Resolve(services, p.ParameterType, overrides)).ToArray()));
                    break;
                default:
                    throw new InvalidOperationException("Unsupported [Inject] member: " + current.FullName + "." + member.Name);
            }
        }
        return result.ToArray();
    }
    internal static void ApplyBase(Type type, object instance, IServiceProvider services, object[] overrides)
    {
        foreach (var apply in plans.GetOrAdd(type, Build)) apply(instance, services, overrides);
    }
}

public static class GeneratedMemberInjectionPlans
{
    private static readonly ConcurrentDictionary<Type, Action<object, IServiceProvider, object[]>> plans = new();

    public static void Register(Type type, Action<object, IServiceProvider, object[]> apply)
    {
        if (!plans.TryAdd(type, apply))
            throw new InvalidOperationException($"A generated injection plan was registered more than once for {type.FullName}.");
    }

    internal static bool TryGet(Type type, out Action<object, IServiceProvider, object[]> apply)
        => plans.TryGetValue(type, out apply!);
    public static bool HasPlan(Type type) => plans.ContainsKey(type);
    public static void ApplyBase(Type type, object instance, IServiceProvider services, object[] overrides)
    {
        if (plans.TryGetValue(type, out var apply))
            apply(instance, services, overrides);
        else
            MemberInjection.ApplyBase(type, instance, services, overrides);
    }

    public static object Resolve(Type dependency, IServiceProvider services, object[] overrides, string? key)
    {
        foreach (var value in overrides)
            if (value is not null && value.GetType() == dependency)
                return value;
        return key is null ? services.GetRequiredService(dependency) : services.GetRequiredKeyedService(dependency, key);
    }
}
