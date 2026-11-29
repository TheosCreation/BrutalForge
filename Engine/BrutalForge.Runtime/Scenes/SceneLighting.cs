using BrutalForge.Runtime.Documents;

namespace BrutalForge.Runtime.Scenes;

/// <summary>Scene-wide lighting settings. The first enabled instance on an active entity supplies the ambient color.</summary>
public sealed class SceneLighting : ComponentDocument
{
    [JsonSerialization(Name = "ambientColor")]
    public Color AmbientColor = new(.08f, .08f, .08f);

    public static AssetNode? Find(AssetNode root) => root.DescendantsAndSelf("entity")
        .Where(entity => entity.AncestorsAndSelf("entity").All(parent => (bool?)parent.Property("active") != false
            && (bool?)parent.Property("activeInHierarchy") != false))
        .SelectMany(entity => entity.Children("component"))
        .FirstOrDefault(component => (string?)component.Property("type") == "Engine.SceneLighting"
            && (bool?)component.Property("enabled") != false);

    /// <summary>The component's lighting values, without the asset catalog (unresolvable references are left empty).</summary>
    public static SceneLighting ReadSettings(AssetNode component) =>
        (SceneLighting)Load(typeof(SceneLighting), component, allowMissingAssetReferences: true);

    /// <summary>Resolves authored settings, older environment data, or the shared default when neither is present.</summary>
    public static Color ReadAmbient(AssetNode root)
    {
        if (Find(root) is { } component) return ReadSettings(component).AmbientColor;
        if (root.Child("environment")?.Property("ambient") is { } legacy) return Color.Parse(legacy.Value);
        return new SceneLighting().AmbientColor;
    }
}
