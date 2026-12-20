using BrutalForge.Runtime.Assets;
using BrutalForge.Runtime.Audio;
using BrutalForge.Runtime.Input;
using BrutalForge.Runtime.Projects;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace BrutalForge.Runtime.Player;

/// <summary>What a player is started with: its project and settings, and whether sound is off.</summary>
public sealed record EngineServiceOptions(GameProject Project, PlayerSettings Settings)
{
    public bool NoAudio
    {
        get; init;
    }
}

/// <summary>
/// The services every player gets from the engine without the game registering them: installed plugins, input bound from
/// the project's Input Actions asset (<see cref="PlayerSettings.InputActions"/>), the audio engine with its
/// <see cref="AudioManager"/> and <see cref="MusicManager"/>, and the project and its settings. A game registers only its
/// own services; anything it registers first (its own <see cref="AudioEvents"/> queue, say) is kept.
/// </summary>
public static class EngineServices
{
    /// <summary>Everything a player session needs: plugins, input and audio.</summary>
    public static IServiceCollection AddEngineServices(this IServiceCollection services, EngineServiceOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        Plugins.PluginRuntime.Load(options.Project.Root);
        services.AddEngineInput(options);
        // Services take the engine through plain constructor injection, which skips [Inject] members: inject here so the
        // game's IAudioCueCatalog loads its cue samples (hurt, hit marker, pickups).
        services.TryAddScoped(sp =>
        {
            var audio = new AudioEngine(options.NoAudio, noSoundOutput: AudioCapture.Enabled, projectBackend: options.Settings.AudioBackendId);
            DependencyInjection.MemberInjection.Apply(audio, sp);
            return audio;
        });
        services.TryAddScoped(_ => Physics.PhysicsBackends.Create2D(options.Settings.PhysicsBackend2DId, Physics.PhysicsSettings.Current.Gravity2D));
        services.TryAddScoped(_ => new AudioEvents());
        services.TryAddScoped<MusicManager>();
        services.TryAddScoped<AudioManager>();
        services.TryAddScoped(sp => sp.GetRequiredService<Physics.SceneSimulation>().Navigation);
        return services;
    }

    /// <summary>The project, its settings and input bound from its Input Actions asset, without plugins or audio (for tools and checks).</summary>
    public static IServiceCollection AddEngineInput(this IServiceCollection services, EngineServiceOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        services.TryAddSingleton(options.Project);
        services.TryAddSingleton(options.Settings);
        services.TryAddScoped(_ => new GamepadInput());
        services.TryAddScoped(_ => new ActiveInputDevice());
        services.TryAddScoped(sp =>
        {
            var input = new InputManager(sp.GetRequiredService<GamepadInput>(), sp.GetRequiredService<ActiveInputDevice>());
            BindProjectInput(input, options.Project, options.Settings, sp.GetService<GameAssetCatalog>());
            return input;
        });
        return services;
    }

    /// <summary>
    /// Binds the project's Input Actions asset into <paramref name="input"/>. Bindings outside
    /// <see cref="PlayerSettings.RebindableInputGroups"/> stay fixed alongside the player's own. Does nothing without an asset.
    /// </summary>
    public static void BindProjectInput(InputManager input, GameProject project, PlayerSettings settings, GameAssetCatalog? catalog = null)
    {
        if (ProjectInputPath(project, settings, catalog) is not { } path)
            return;
        InputActionMap.Load(input, path, new()
        {
            RebindableGroups = settings.RebindableInputGroups.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
        });
    }

    /// <summary>The file of the project's Input Actions asset: a catalog ID, or a path under the asset root. Null when none is set.</summary>
    public static string? ProjectInputPath(GameProject project, PlayerSettings settings, GameAssetCatalog? catalog = null)
    {
        var reference = settings.InputActions;
        if (string.IsNullOrWhiteSpace(reference))
            return null;
        var root = Path.GetFullPath(project.AssetRoot) + Path.DirectorySeparatorChar;
        var file = Path.GetFullPath(Path.Combine(root, reference));
        if (file.StartsWith(root, StringComparison.OrdinalIgnoreCase) && File.Exists(Documents.AssetDocument.ResolvePath(file)))
            return file;
        if (catalog != null)
            return catalog.Assets.TryGetValue(reference, out var asset) ? catalog.Resolve(asset.Path)
                : throw new InvalidDataException($"The project's Input Actions asset '{reference}' is not in the asset catalog.");
        // No catalog yet: look the ID up in the catalog file rather than load the whole catalog for one asset.
        var entry = GameAssetCatalog.ReadDocument(GameAssetCatalog.CatalogFilePath(project.AssetRoot)).Children("asset")
            .FirstOrDefault(node => (string?)node.Property("id") == reference)
            ?? throw new InvalidDataException($"The project's Input Actions asset '{reference}' is not in the asset catalog.");
        return Documents.AssetDocument.ResolvePath(Path.Combine(project.AssetRoot, (string)entry.Property("path")!));
    }
}
