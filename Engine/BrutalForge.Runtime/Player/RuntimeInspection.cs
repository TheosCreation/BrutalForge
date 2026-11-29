using System.Runtime.CompilerServices;
using Brutal.Numerics;
using BrutalForge.Runtime.Documents;
using BrutalForge.Runtime.Scenes;

namespace BrutalForge.Runtime.Player;

/// <summary>
/// What the editor's Hierarchy and Inspector show while the game runs, and how their edits reach it. Register one in the
/// player's services; the engine publishes it every frame the editor is attached.
/// </summary>
public interface IRuntimeInspector
{
    /// <summary>The running scene, with <paramref name="selected"/> expanded for the Inspector.</summary>
    SceneInspectionSnapshot Capture(string? selected);
    /// <summary>Applies an Inspector edit to the running game.</summary>
    void Apply(SceneValueEdit edit);
}

/// <summary>Publishes the game's <see cref="IRuntimeInspector"/> to an attached editor and applies its edits.</summary>
public sealed class PlayerInspectionService(PlayerHost host, IRuntimeInspector? inspector = null) : IPlayerFrameEndService
{
    public void EndFrame(PlayerFrame frame)
    {
        if (inspector == null)
            return;
        host.Connection.ApplyInspectionEdits(inspector.Apply);
        host.Connection.PublishInspection(inspector.Capture);
    }
}

/// <summary>
/// Building blocks for runtime objects in an inspection snapshot (enemies, projectiles, menus): stable runtime IDs and
/// display names per object, typed fields and entity nodes in the shape the editor reads.
/// </summary>
public static class RuntimeInspectionNodes
{
    private sealed class RuntimeId
    {
        public readonly string Value = "runtime-" + Guid.NewGuid().ToString("N");
        public string? Name;
    }
    private static readonly ConditionalWeakTable<object, RuntimeId> ids = new();

    /// <summary>The object's runtime ID, the same for as long as the object lives.</summary>
    public static string Id(object value) => ids.GetOrCreateValue(value).Value;
    /// <summary>The name the editor gave the object, if it renamed it.</summary>
    public static string? NameOf(object value) => ids.GetOrCreateValue(value).Name;
    public static void Rename(object value, string name) => ids.GetOrCreateValue(value).Name = name;

    public static AssetNode Field(string name, object? value) => new("property", new AssetProperty("name", name),
        new AssetProperty("kind", value switch { bool => "Boolean", int => "Integer", float or double => "Float", float2 => "float2", float3 => "float3", _ => "String" }),
        value is Enum e ? new AssetProperty("options", string.Join('|', Enum.GetNames(e.GetType()))) : null,
        value is float3 v ? SceneDocument.Text(v) : value is float2 pair ? FormattableString.Invariant($"{pair.X:R} {pair.Y:R}")
        : Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture) ?? "");

    public static AssetNode ReadOnlyField(string name, object? value)
    {
        var field = Field(name, value);
        field.SetProperty("readOnly", true);
        return field;
    }

    public static string MatrixText(float4x4 matrix) => FormattableString.Invariant(
        $"{matrix.M11:R} {matrix.M12:R} {matrix.M13:R} {matrix.M14:R} {matrix.M21:R} {matrix.M22:R} {matrix.M23:R} {matrix.M24:R} {matrix.M31:R} {matrix.M32:R} {matrix.M33:R} {matrix.M34:R} {matrix.M41:R} {matrix.M42:R} {matrix.M43:R} {matrix.M44:R}");

    /// <summary>An active entity node for a runtime object at a position, with its components.</summary>
    public static AssetNode Entity(object value, string name, float3 position, params AssetNode[] components) => new("entity",
        new AssetProperty("id", Id(value)), new AssetProperty("name", NameOf(value) ?? name), new AssetProperty("active", true),
        new AssetNode("transform", new AssetProperty("position", SceneDocument.Text(position))), components);
}
