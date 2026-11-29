using BrutalForge.Runtime.Assets;

namespace BrutalForge.Editor;

internal static class MaterialShaderCatalog
{
    internal sealed record Choice(string Name, string Origin);
    internal static Choice[] Build(IEnumerable<(string Name, string Type, string Path)> assets, string projectRoot, string engineRoot)
    {
        // Imported shader declarations are not executable native shaders.
        return MaterialShaderNames.Supported.OrderBy(name => name, StringComparer.OrdinalIgnoreCase)
            .Select(name => new Choice(name, "Native renderer")).ToArray();
    }
}
