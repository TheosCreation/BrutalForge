using BrutalForge.Runtime.Documents;
using BrutalForge.Runtime.Assets;

namespace BrutalForge.Runtime.StateMachines;

/// <summary>A shared controller definition; reading it creates fresh state instances for each actor.</summary>
/// <remarks>Full reference: <seealso href="file:///C:/Users/Theo/RiderProjects/HelloBrutal/.build/ScriptReference/BrutalForge.Runtime.StateMachines.CodeStateControllerAsset.html">Open in Script Reference</seealso>.</remarks>
public static class CodeStateControllerAsset
{
    public const string AssetType = "Engine.StateController";
    public const string RootName = "state-controller";
    public static AssetNode Create(string id, string name, ICodeStateController controller) => new(RootName,
        new AssetProperty("id", id), new AssetProperty("version", 1), new AssetProperty("type", AssetType),
        new AssetProperty("implementation", controller.GetType().Name), new AssetProperty("name", name), CodeStateAuthoring.Write(controller));
    public static bool IsAsset(AssetNode xml) => xml.Name == RootName && (string?)xml.Property("type") == AssetType;
    public static void Apply(ICodeStateController controller, GameAssetCatalog assets, string reference)
    {
        if (!assets.Assets.TryGetValue(reference, out var asset) || asset.Type != AssetType)
            throw new InvalidDataException("Missing or invalid state controller asset: " + reference);
        var xml = GameAssetCatalog.ReadDocument(assets.PathFor(reference));
        if (!IsAsset(xml) || (int?)xml.Property("version") != 1 || (string?)xml.Property("implementation") != controller.GetType().Name || xml.Child("code-states") == null)
            throw new InvalidDataException("Invalid controller definition for " + controller.GetType().Name + ": " + asset.Name);
        CodeStateAuthoring.ApplyResolved(controller, ExpandStateReferences(xml, assets), assets.ResolveAsset);
    }

    /// <summary>Resolves reusable code-state definitions without modifying the controller source document.</summary>
    public static AssetNode ExpandStateReferences(AssetNode document, GameAssetCatalog assets)
    {
        if (document.Child("code-states")?.Children("state").Any(state => state.Property("ref") != null) != true)
        {
            return document;
        }
        var result = new AssetNode(document);
        foreach (var state in result.Child("code-states")?.Children("state").ToArray() ?? [])
        {
            if (state.Property("ref") is not { Value.Length: > 0 } reference)
            {
                continue;
            }
            if (!assets.Assets.TryGetValue(reference.Value, out var asset) || asset.Type != "Engine.CodeState")
            {
                throw new InvalidDataException("Missing code state asset: " + reference.Value);
            }
            var source = GameAssetCatalog.ReadDocument(assets.PathFor(reference.Value));
            var definition = source.Child("state") ?? throw new InvalidDataException("Code state has no definition: " + reference.Value);
            var copy = new AssetNode(definition);
            copy.SetProperty("id", (string?)state.Property("id") ?? (string?)definition.Property("id") ?? "");
            state.ReplaceWith(copy);
        }
        return result;
    }
}
