using System.Reflection;
using BrutalForge.Runtime.Documents;
using BrutalForge.Runtime.Events;

namespace BrutalForge.Runtime.UI;

/// <summary>A two-way connection to an exactly typed public property. IDs are stored in documents and selected from the editor catalog.</summary>
public sealed record ValueBinding(string Target, string Property)
{
    public bool IsConfigured => Target.Length > 0 || Property.Length > 0;
    public static ValueBinding Read(AssetNode component)
    {
        string Read(string name) => component.Children("property").FirstOrDefault(p => (string?)p.Property("name") == name) is { } p ? (string?)p.Property("ref") ?? p.Value : "";
        return new(Read("valueTarget"), Read("valueProperty"));
    }
    public static bool Supports(PropertyInfo property, Type type) => property.PropertyType == type && property.GetIndexParameters().Length == 0
        && property.GetMethod is { IsPublic: true, IsStatic: false } && property.SetMethod is { IsPublic: true, IsStatic: false };
    private (object Target, PropertyInfo Property) Resolve<T>(EventDispatcher events)
    {
        var target = events.ResolveReference(Target, typeof(object))!;
        var property = target.GetType().GetProperty(Property, BindingFlags.Public | BindingFlags.Instance);
        if (property == null || !Supports(property, typeof(T)))
            throw new InvalidDataException($"Value target '{Target}/{Property}' must be a public readable/writable {typeof(T).Name} property.");
        return (target, property);
    }
    public T Get<T>(EventDispatcher events, string source, T fallback)
    {
        if (!IsConfigured)
            return fallback;
        try
        {
            var binding = Resolve<T>(events);
            return (T)binding.Property.GetValue(binding.Target)!;
        }
        catch (Exception e) { events.Report(source, e.InnerException?.Message ?? e.Message); return fallback; }
    }
    public bool Set<T>(EventDispatcher events, string source, T value)
    {
        try
        {
            var binding = Resolve<T>(events);
            binding.Property.SetValue(binding.Target, value);
            return true;
        }
        catch (Exception e) { events.Report(source, e.InnerException?.Message ?? e.Message); return false; }
    }
    public string[]? Options(EventDispatcher events, string source)
    {
        if (!IsConfigured)
            return null;
        try
        {
            var target = events.ResolveReference(Target, typeof(object))!;
            var property = target.GetType().GetProperty(Property + "Options", BindingFlags.Public | BindingFlags.Instance);
            return property?.PropertyType == typeof(string[]) && property.GetMethod is { IsPublic: true, IsStatic: false } && property.GetIndexParameters().Length == 0
                ? (string[]?)property.GetValue(target) : null;
        }
        catch (Exception e) { events.Report(source, e.InnerException?.Message ?? e.Message); return null; }
    }
}
