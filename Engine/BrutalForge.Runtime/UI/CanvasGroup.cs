using BrutalForge.Runtime.Scenes;

namespace BrutalForge.Runtime.UI;

/// <summary>Multiplies the opacity of this UI entity and its descendants.</summary>
/// <remarks>Full reference: <seealso href="file:///C:/Users/Theo/RiderProjects/HelloBrutal/.build/ScriptReference/BrutalForge.Runtime.UI.CanvasGroup.html">Open in Script Reference</seealso>.</remarks>
public sealed class CanvasGroup : UiComponent
{
    [JsonSerialization]
    public float Alpha = 1;
}
