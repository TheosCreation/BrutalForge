using BrutalForge.Runtime.Scenes;

namespace TemplatePlugin;

/// <summary>
/// Example component. Public fields with initializers are saved with the scene and
/// appear in the inspector with these defaults.
/// </summary>
public sealed class PluginClassComponent : ComponentDocument
{
    public const string TypeId = "TemplatePlugin.Component";

    /// <summary>An example editable setting.</summary>
    [JsonSerialization(Name = "strength")]
    public float Strength = 1;
}