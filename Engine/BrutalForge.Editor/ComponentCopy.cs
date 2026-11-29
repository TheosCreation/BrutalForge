using System.Text.Json;
using BrutalForge.Runtime.Documents;

namespace BrutalForge.Editor;

// A detached snapshot survives edits, undo and copying between editor processes.
internal sealed record ComponentCopy(string Type, AssetNode Data, string? OwnerId)
{
    private static bool Ownership(AssetNode field) => ((string?)field.Property("name")) is "m_GameObject" or "m_CorrespondingSourceObject" or "m_PrefabInstance" or "m_PrefabAsset" or "m_Script" or "m_EditorClassIdentifier" or "m_ObjectHideFlags" or "m_EditorHideFlags";
    private static bool Identity(AssetProperty attribute) => attribute.Name is "id" or "type" or "prefabSource" or "native";
    internal string Encode() => new AssetNode("brutalforge-component", new AssetProperty("version", 1), new AssetProperty("type", Type), new AssetProperty("owner", OwnerId ?? ""), new AssetNode(Data)).ToJson();
    internal static ComponentCopy? Parse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text) || text.Length > 8 * 1024 * 1024 || !text.TrimStart().StartsWith("{", StringComparison.Ordinal))
            return null;
        try
        {
            var envelope = AssetNode.Parse(text);
            var data = envelope.Children().SingleOrDefault();
            var type = (string?)envelope.Property("type");
            if (envelope.Name != "brutalforge-component" || (int?)envelope.Property("version") != 1 || string.IsNullOrWhiteSpace(type) || data == null)
                return null;
            if (data.Name == "component" ? (string?)data.Property("type") != type : data.Name == "transform" ? type != "Engine.Transform" : data.Name == "rect-transform" ? type != "Engine.RectTransform" : data.Name != "collider" || type != "Collider/" + (string?)data.Property("type"))
                return null;
            if (type == "Engine.Transform" && data.Name != "transform" || type == "Engine.RectTransform" && data.Name != "rect-transform")
                return null;
            return new(type, new AssetNode(data), (string?)envelope.Property("owner"));
        }
        catch (Exception error) when (error is InvalidDataException or JsonException or InvalidOperationException or FormatException or OverflowException) { return null; }
    }
    internal bool Matches(string type) => Type.Equals(type, StringComparison.Ordinal);
    internal AssetNode Prepare(string targetOwner, AssetNode? target = null)
    {
        if (target != null && target.Name != Data.Name)
            throw new InvalidOperationException("The component storage types do not match.");
        if (target != null && (Data.Name == "component" || Data.Name == "collider") && (string?)target.Property("type") != (string?)Data.Property("type"))
            throw new InvalidOperationException("The component types do not match.");
        var result = new AssetNode(Data);
        var ids = new Dictionary<string, string>(StringComparer.Ordinal);
        if (!string.IsNullOrEmpty(OwnerId))
            ids[OwnerId] = targetOwner;
        var rootId = (string?)Data.Property("id");
        var targetId = (string?)target?.Property("id");
        if (rootId != null || Data.Name == "component")
        {
            targetId ??= Guid.NewGuid().ToString("N");
            if (rootId != null)
                ids[rootId] = targetId;
            result.SetProperty("id", targetId);
        }
        foreach (var id in result.Descendants().Properties("id"))
        {
            var old = id.Value;
            if (!ids.TryGetValue(old, out var replacement))
                ids[old] = replacement = Guid.NewGuid().ToString("N");
            id.Value = replacement;
        }
        foreach (var element in result.DescendantsAndSelf())
        {
            foreach (var attribute in element.Properties().Where(a => a.Name != "id"))
            if (ids.TryGetValue(attribute.Value, out var replacement))
                attribute.Value = replacement;
            if (!element.HasChildren && ids.TryGetValue(element.Value, out var value))
                element.Value = value;
        }
        // Serialized engine/prefab ownership belongs to the destination, never the copied object.
        result.Children().Where(Ownership).Remove();
        if (target != null)
        {
            result.AddFirst(target.Children().Where(Ownership).Select(e => new AssetNode(e)));
            result.Properties().Where(Identity).Remove();
            result.Add(target.Properties().Where(Identity).Select(a => new AssetProperty(a)));
            if (targetId != null && result.Property("id") == null)
                result.SetProperty("id", targetId);
        }
        else
            result.Property("prefabSource")?.Remove();
        // World matrices are derived from the destination's local transform and parent.
        if (target?.Property("world") == null)
            result.Property("world")?.Remove();
        else
            result.SetProperty("world", (string)target.Property("world")!);
        return result;
    }
}
