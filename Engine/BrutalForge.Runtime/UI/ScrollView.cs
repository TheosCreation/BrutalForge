using BrutalForge.Runtime.Scenes;

namespace BrutalForge.Runtime.UI;

/// <summary>A clipped vertical viewport with authored or automatically calculated content height.</summary>
/// <remarks>Full reference: <seealso href="file:///C:/Users/Theo/RiderProjects/HelloBrutal/.build/ScriptReference/BrutalForge.Runtime.UI.ScrollView.html">Open in Script Reference</seealso>.</remarks>
public sealed class ScrollView : UiComponent
{
    /// <summary>A height expression expanded by the UI model, or <c>auto</c> to measure the children.</summary>
    [JsonSerialization]
    public string ContentHeight = "1080";
    [JsonSerialization]
    public float WheelSpeed = 100;
}
