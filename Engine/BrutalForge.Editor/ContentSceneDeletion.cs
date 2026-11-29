using BrutalForge.Runtime.Documents;

namespace BrutalForge.Editor;

public sealed partial class EditorApp
{
    private AssetDocumentUpdate? PrepareSceneDeletion(Func<string, bool> selected)
    {
        var removed = project.Scenes.Where(scene => selected(Path.GetFullPath(scene.Path))
            || selected(Path.GetFullPath(project.EditorDocumentPath(scene.Path)))).ToArray();
        if (removed.Length == 0) return null;
        if (!project.Scenes.Except(removed).Any(scene => scene.Enabled))
            throw new InvalidOperationException("Keep at least one enabled startup scene in the project.");
        var original = File.ReadAllBytes(project.FilePath);
        var root = AssetDocument.Read(project.FilePath);
        var ids = removed.Select(scene => scene.Id).ToHashSet(StringComparer.Ordinal);
        foreach (var row in root.Child("scenes")!.Children("scene").Where(row => ids.Contains((string?)row.Property("id") ?? "")).ToArray())
            row.Remove();
        foreach (var row in root.Child("editor")?.Children("scene").ToArray() ?? [])
            if (new[] { "source", "document" }.Any(key => row.Property(key) is { } value && selected(Path.GetFullPath(project.Resolve(value.Value)))))
                row.Remove();
        return new(project.FilePath, original, root);
    }
}
