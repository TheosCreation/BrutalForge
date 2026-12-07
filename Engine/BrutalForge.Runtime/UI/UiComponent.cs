using BrutalForge.Runtime.Scenes;

namespace BrutalForge.Runtime.UI;

/// <summary>Serializable UI settings. C# fields hold current values; Document flushes them for scene or prefab saving.</summary>
public abstract class UiComponent : ComponentDocument
{
    public virtual void Draw(UiDrawContext context)
    {
    }

    /// <summary>What <see cref="Accessibility.Narrator"/> reads for this control when it is selected, such as "On" for a toggle; null reads only its label.</summary>
    public virtual string? Narration(UiDrawContext context) => null;
}
