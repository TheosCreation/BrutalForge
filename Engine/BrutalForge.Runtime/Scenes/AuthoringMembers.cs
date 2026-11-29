namespace BrutalForge.Runtime.Scenes;

/// <summary>Provides source-generated schemas for scene and asset authoring settings.</summary>
public static class AuthoringMembers
{
    /// <summary>Members authored by a type, ordered and resolved at compile time.</summary>
    public static ComponentMemberSchema[] Schema(Type type)
        => GeneratedComponentSchemas.TryGet(type, out var members) ? members
            : throw new InvalidDataException($"Type {type.FullName} has no generated authoring schema.");

    /// <summary>The authored storage name of a generated member.</summary>
    public static string Name(ComponentMemberSchema member) => member.Name;

    /// <summary>The C# type of a generated member.</summary>
    public static Type MemberType(ComponentMemberSchema member) => member.Type;
}
