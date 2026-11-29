using BrutalForge.Runtime.Scenes;

namespace BrutalForge.Runtime.UI;

/// <summary>Instantiates a child UI template for every item in a named model list.</summary>
/// <remarks>Full reference: <seealso href="file:///C:/Users/Theo/RiderProjects/HelloBrutal/.build/ScriptReference/BrutalForge.Runtime.UI.Repeater.html">Open in Script Reference</seealso>.</remarks>
public sealed class Repeater : UiComponent
{
    [JsonSerialization(Type = "list")]
    public string Items = "";
    [JsonSerialization]
    public int Columns = 1;
    [JsonSerialization]
    public float StepX = 200;
    [JsonSerialization]
    public float StepY = 100;
    [JsonSerialization]
    public int PreviewCount = 3;
}
