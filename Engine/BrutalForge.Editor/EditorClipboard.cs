using System.Text.Json;
using BrutalForge.Runtime.Documents;

namespace BrutalForge.Editor;

internal sealed record HierarchyClipboard(string SourceDocument, AssetNode[] Roots, AssetNode[] Nodes, string?[] ParentIds)
{
    internal string Encode()
    {
        var envelope = new AssetNode("brutalforge-hierarchy", new AssetProperty("version", 1), new AssetProperty("document", SourceDocument));
        for (var i = 0; i < Roots.Length; i++)
        {
            var root = new AssetNode("root", new AssetNode(Roots[i]));
            if (ParentIds[i] != null)
                root.SetProperty("parent", ParentIds[i]);
            envelope.Add(root);
        }
        foreach (var node in Nodes.Skip(Roots.Length))
            envelope.Add(new AssetNode("flat", new AssetNode(node)));
        return envelope.ToJson();
    }

    internal static HierarchyClipboard? Parse(string? text)
    {
        var envelope = ClipboardJson.Parse(text);
        if (envelope?.Name != "brutalforge-hierarchy" || (int?)envelope.Property("version") != 1
            || (string?)envelope.Property("document") is not { Length: > 0 } sourceDocument)
            return null;
        var roots = new List<AssetNode>();
        var parentIds = new List<string?>();
        var flat = new List<AssetNode>();
        foreach (var item in envelope.Children())
        {
            var nodes = item.Children().ToArray();
            if (nodes.Length != 1)
                return null;
            var node = nodes[0];
            if (item.Name == "root" && (node.Name == "entity" || node.Name == "rect"))
            {
                roots.Add(new AssetNode(node));
                parentIds.Add((string?)item.Property("parent"));
            }
            else if (item.Name == "flat" && node.Name == "rect")
                flat.Add(new AssetNode(node));
            else
                return null;
        }
        if (roots.Count == 0 || roots.Any(root => root.Property("id") == null) || flat.Any(node => node.Property("id") == null))
            return null;
        return new(sourceDocument, roots.ToArray(), roots.Concat(flat).ToArray(), parentIds.ToArray());
    }
}

internal sealed record ContentAssetClipboard(string ProjectRoot, string[] Paths)
{
    internal string Encode() => new AssetNode("brutalforge-assets", new AssetProperty("version", 1), new AssetProperty("root", ProjectRoot),
        Paths.Select(path => new AssetNode("asset", new AssetProperty("path", path)))).ToJson();

    internal static ContentAssetClipboard? Parse(string? text)
    {
        var envelope = ClipboardJson.Parse(text);
        if (envelope?.Name != "brutalforge-assets" || (int?)envelope.Property("version") != 1
            || (string?)envelope.Property("root") is not { Length: > 0 } root)
            return null;
        var paths = new List<string>();
        foreach (var asset in envelope.Children())
        {
            var path = (string?)asset.Property("path");
            if (asset.Name != "asset" || path == null || !SafeRelativePath(path))
                return null;
            paths.Add(path);
        }
        return paths.Count == 0 ? null : new(root, paths.Distinct(StringComparer.OrdinalIgnoreCase).ToArray());
    }

    private static bool SafeRelativePath(string path)
    {
        var normalized = path.Replace('\\', '/');
        return !Path.IsPathRooted(path) && normalized.Split('/').All(part => part.Length > 0 && part is not ("." or ".."));
    }
}

internal static class ClipboardJson
{
    internal const int MaxClipboardCharacters = 8 * 1024 * 1024;
    internal static AssetNode? Parse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text) || text.Length > MaxClipboardCharacters || !text.TrimStart().StartsWith("{", StringComparison.Ordinal))
            return null;
        try
        {
            return AssetNode.Parse(text);
        }
        catch (Exception error) when (error is InvalidDataException or JsonException or InvalidOperationException or FormatException or OverflowException) { return null; }
    }
}
