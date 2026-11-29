using System.Text.Json.Serialization;

namespace BrutalForge.Runtime.Assets;

/// <summary>An authored material asset with resolved rendering settings.</summary>
/// <remarks>Full reference: <seealso href="file:///C:/Users/Theo/RiderProjects/HelloBrutal/.build/ScriptReference/BrutalForge.Runtime.Assets.Material.html">Open in Script Reference</seealso>.</remarks>
public sealed class Material : AssetObject
{
    /// <summary>Gets the material settings used by the renderer.</summary>
    [JsonIgnore]
    public GameMaterial Settings
    {
        get;
    }
    internal Documents.AssetNode? SourceDocument
    {
        get; set;
    }
    internal Material(GameMaterial settings) => Settings = settings;
}
