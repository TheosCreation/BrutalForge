using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Serialization;
using BrutalForge.Runtime.Documents;

namespace BrutalForge.Runtime.StateMachines;

/// <summary>A controller owns ordinary C# state instances. No state asset is required.</summary>
/// <remarks>Full reference: <seealso href="file:///C:/Users/Theo/RiderProjects/HelloBrutal/.build/ScriptReference/BrutalForge.Runtime.StateMachines.ICodeStateController.html">Open in Script Reference</seealso>.</remarks>
public interface ICodeStateController
{
    Type StateBaseType
    {
        get;
    }
    Type ContextType
    {
        get;
    }
    IReadOnlyList<object> AuthoredStates
    {
        get;
    }
    IReadOnlyList<CodeTransition> AuthoredTransitions
    {
        get;
    }
    string ControllerName
    {
        get; set;
    }
    string InitialState
    {
        get; set;
    }
    IReadOnlyList<CodeTransitionInfo> TransitionInfo
    {
        get;
    }
    void SetStates(IReadOnlyList<object> states);
    void SetTransitions(IReadOnlyList<CodeTransition> transitions);
    string[] Validate();
}

/// <summary>Code Transition Info.</summary>
/// <remarks>Full reference: <seealso href="file:///C:/Users/Theo/RiderProjects/HelloBrutal/.build/ScriptReference/BrutalForge.Runtime.StateMachines.CodeTransitionInfo.html">Open in Script Reference</seealso>.</remarks>
public sealed record CodeTransitionInfo(string From, string To, string Trigger, string Condition);

/// <summary>Code State Authoring.</summary>
/// <remarks>Full reference: <seealso href="file:///C:/Users/Theo/RiderProjects/HelloBrutal/.build/ScriptReference/BrutalForge.Runtime.StateMachines.CodeStateAuthoring.html">Open in Script Reference</seealso>.</remarks>
public static class CodeStateAuthoring
{
    private static readonly Dictionary<Type, (int AssemblyCount, Type[] Types)> stateTypes = [];
    private static readonly object typeLock = new();
    private static readonly JsonSerializerOptions options = CreateOptions(null);
    private static readonly ConditionalWeakTable<object, Dictionary<MethodInfo, JsonSerializerOptions>> resolvedOptions = [];
    private static JsonSerializerOptions ResolvedOptions(Func<string, Type, object?> resolve)
    {
        if (resolve.Target == null)
            return CreateOptions(resolve);
        var cache = resolvedOptions.GetValue(resolve.Target, static _ => []);
        lock (cache)
        {
            if (!cache.TryGetValue(resolve.Method, out var result))
                cache.Add(resolve.Method, result = CreateOptions(resolve));
            return result;
        }
    }
    private static JsonSerializerOptions CreateOptions(Func<string, Type, object?>? resolve)
    {
        var result = Assets.AssetReferenceSerialization.Options(resolve);
        result.IgnoreReadOnlyProperties = true;
        return result;
    }

    public static Type[] AvailableStates(Type baseType)
    {
        var assemblies = AppDomain.CurrentDomain.GetAssemblies();
        lock (typeLock)
        {
            if (stateTypes.TryGetValue(baseType, out var cached) && cached.AssemblyCount == assemblies.Length)
                return cached.Types;
            var types = assemblies.Where(a => !a.IsDynamic && !a.IsCollectible).SelectMany(Types)
                .Where(t => t.IsClass && !t.IsAbstract && !t.ContainsGenericParameters && baseType.IsAssignableFrom(t) && t.GetConstructor(Type.EmptyTypes) != null)
                .OrderBy(t => t.FullName, StringComparer.Ordinal).ToArray();
            stateTypes[baseType] = (assemblies.Length, types);
            return types;
        }
    }

    private static IEnumerable<Type> Types(Assembly assembly)
    {
        try
        {
            return assembly.GetTypes();
        }
        catch (ReflectionTypeLoadException error) { return error.Types.OfType<Type>(); }
    }

    public static AssetNode Write(ICodeStateController controller) => new("code-states", new AssetProperty("initial", controller.InitialState), new AssetProperty("name", controller.ControllerName),
        controller.AuthoredStates.Select(state => new AssetNode("state", new AssetProperty("type", state.GetType().FullName!), new AssetProperty("id", state.GetType().GetProperty("Id")?.GetValue(state) ?? state.GetType().Name),
            JsonSerializer.Serialize(state, state.GetType(), options))),
        new AssetNode("transitions", controller.AuthoredTransitions.Select(WriteTransition)));

    public static AssetNode WriteTransition(CodeTransition transition) => new("transition", new AssetProperty("id", transition.Id), JsonSerializer.Serialize(transition, options));
    public static CodeTransition ReadTransition(AssetNode node) => JsonSerializer.Deserialize<CodeTransition>(node.Value, options)
        ?? throw new InvalidDataException("Transition cannot be null.");

    public static void Apply(ICodeStateController controller, AssetNode component)
        => ApplyCore(controller, component, options);
    public static void ApplyResolved(ICodeStateController controller, AssetNode component, Func<string, Type, object?> resolve)
        => ApplyCore(controller, component, ResolvedOptions(resolve));
    private static void ApplyCore(ICodeStateController controller, AssetNode component, JsonSerializerOptions jsonOptions)
    {
        if (component.Child("code-states") is not { } data)
            return;
        var types = AvailableStates(controller.StateBaseType).ToDictionary(t => t.FullName!, StringComparer.Ordinal);
        var states = data.Children("state").Select(node =>
        {
            var name = (string?)node.Property("type") ?? "";
            if (!types.TryGetValue(name, out var type))
                throw new InvalidDataException("Unknown C# state class: " + name);
            return JsonSerializer.Deserialize(node.Value, type, jsonOptions) ?? throw new InvalidDataException("State cannot be null: " + name);
        }).ToArray();
        controller.SetStates(states);
        controller.SetTransitions(data.Child("transitions")?.Children("transition").Select(ReadTransition).ToArray() ?? []);
        controller.ControllerName = (string?)data.Property("name") ?? controller.ControllerName;
        controller.InitialState = (string?)data.Property("initial") ?? controller.InitialState;
    }
}
