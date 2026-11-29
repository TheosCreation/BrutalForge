using Brutal.Numerics;
using BrutalForge.Runtime.Assets;
using BrutalForge.Runtime.Scenes;
using Microsoft.Extensions.DependencyInjection;

namespace BrutalForge.Runtime.Audio;

/// <summary>Connects authored AudioSource data to the scene audio queue and its activation lifecycle.</summary>
internal sealed class AudioSourcePlayback(SceneBehaviourContext context) : ISceneBehaviour
{
    private readonly string loopKey = "audio-source-" + Guid.NewGuid().ToString("N");
    private AudioSource? settings;
    private AudioEvents? events;
    private CancellationTokenSource? lifetime;

    public void Start()
    {
        // Existing sources stay opt-in, including imported sources with unresolved clip references.
        var field = context.Component.Children().FirstOrDefault(n => (string?)n.Property("name") == "playOnStart");
        if (!bool.TryParse(field?.Value, out var play) || !play)
            return;
        events = context.Services.Services.GetService<AudioEvents>();
        if (events == null)
            return;
        settings = ComponentDocument.Load<AudioSource>(context.Component, context.Services.Services.GetService<GameAssetCatalog>());
        if (settings.Clip == null)
            return;
        if (settings.Loop)
            UpdateLoop();
        else
        {
            lifetime = new();
            events.Emit(new AudioEvent(null, Position, settings.Volume)
            {
                AssetPath = settings.Clip.Path, MaxDistance = settings.MaxDistance,
                Pitch = settings.Pitch, Falloff = settings.Falloff, Lifetime = lifetime.Token
            });
        }
    }
    private float3? Position => settings?.Is3D == true ? SceneDocument.World(context.Entity).Translation : null;
    public void Update(float deltaTime)
    {
        if (settings?.Loop == true && settings.Clip != null)
            UpdateLoop();
    }
    private void UpdateLoop()
    {
        if (Position is { } position)
            events!.SetPositionalLoop(loopKey, settings!.Clip!.Path, position, settings.Volume, settings.Pitch, settings.MaxDistance, settings.Falloff);
        else
            events!.SetLoop(loopKey, settings!.Clip!.Path, settings.Volume, settings.Pitch);
    }
    public void Stop()
    {
        events?.SetLoop(loopKey, null, 0);
        lifetime?.Cancel();
        lifetime?.Dispose();
        lifetime = null;
        settings = null;
        events = null;
    }
}
