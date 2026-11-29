using BrutalForge.Runtime.Documents;
using BrutalForge.Runtime.Events;

namespace BrutalForge.Runtime.Scenes;

/// <summary>Reads Inspector-authored JSON collections from a component field or property.</summary>
/// <remarks>Full reference: <seealso href="file:///C:/Users/Theo/RiderProjects/HelloBrutal/.build/ScriptReference/BrutalForge.Runtime.Scenes.ComponentValue.html">Open in Script Reference</seealso>.</remarks>
public static class ComponentValue
{
    public static T Read<T>(AssetNode field, Func<string, Type, object?>? resolve = null)
    {
        if (field.Name is not ("field" or "property"))
            throw new InvalidDataException("Expected a component field or property.");
        var kind = (string?)field.Property("kind") ?? (string?)field.Property("type");
        var json = field.Value.Length == 0 ? kind == "list" ? "[]" : kind == "dictionary" ? "{}" : field.Value : field.Value;
        return (T)EventStructPayload.CreateValueResolved(typeof(T), json, resolve ?? ((id, type) => throw new InvalidDataException($"Reference '{id}' requires a resolver for {type.Name}.")))!;
    }
}
