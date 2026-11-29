using BrutalForge.Runtime.Scenes;

namespace BrutalForge.Runtime.UI;

/// <summary>Connects this UI entity's visibility and enabled state to boolean model values.</summary>
/// <remarks>Full reference: <seealso href="file:///C:/Users/Theo/RiderProjects/HelloBrutal/.build/ScriptReference/BrutalForge.Runtime.UI.Binding.html">Open in Script Reference</seealso>.</remarks>
public sealed class Binding : UiComponent
{
    [JsonSerialization]
    public string Visible = "";
    [JsonSerialization]
    public string Enabled = "";
}
