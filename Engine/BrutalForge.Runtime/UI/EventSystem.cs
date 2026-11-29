using BrutalForge.Runtime.Documents;
using BrutalForge.Runtime.Scenes;

namespace BrutalForge.Runtime.UI;

/// <summary>Defines the initial selectable for scene UI.</summary>
public sealed class EventSystem : ComponentDocument
{
    [JsonSerialization(Name = "m_FirstSelected", Reference = true)]
    public AssetNode? FirstSelected = null;
}

/// <summary>Overrides initial selection when this page becomes visible.</summary>
public sealed class PageSelection : UiComponent
{
    [JsonSerialization(Reference = true)]
    public AssetNode? FirstSelected = null;
}
