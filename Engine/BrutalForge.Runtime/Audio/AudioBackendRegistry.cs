namespace BrutalForge.Runtime.Audio;

/// <summary>Audio Backend Registry.</summary>
/// <remarks>Full reference: <seealso href="file:///C:/Users/Theo/RiderProjects/HelloBrutal/.build/ScriptReference/BrutalForge.Runtime.Audio.AudioBackendRegistry.html">Open in Script Reference</seealso>.</remarks>
public static class AudioBackendRegistry
{
    private static readonly Dictionary<string, IAudioBackendFactory> factories = new(StringComparer.OrdinalIgnoreCase) { ["openal"] = new OpenAlBackendFactory() };
    public static IReadOnlyList<IAudioBackendFactory> All
    {
        get
        {
            lock (factories)
                return factories.Values.OrderBy(factory => factory.Id == "openal" ? 0 : 1).ThenBy(factory => factory.Name, StringComparer.Ordinal).ToArray();
        }
    }
    public static void Register(IAudioBackendFactory factory)
    {
        ArgumentNullException.ThrowIfNull(factory);
        lock (factories)
        {
            if (factories.ContainsKey(factory.Id))
                throw new InvalidOperationException("Audio backend already registered: " + factory.Id);
            factories.Add(factory.Id, factory);
        }
    }
}
