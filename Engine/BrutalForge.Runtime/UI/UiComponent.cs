using BrutalForge.Runtime.Scenes;

namespace BrutalForge.Runtime.UI;

/// <summary>Serializable UI settings. C# fields hold current values; Document flushes them for scene or prefab saving.</summary>
public abstract class UiComponent : ComponentDocument
{
    public virtual void Draw(UiDrawContext context)
    {
    }
}
