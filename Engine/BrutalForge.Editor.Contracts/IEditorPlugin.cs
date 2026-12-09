using BrutalForge.Runtime.Assets;
using BrutalForge.Runtime.Documents;
using BrutalForge.Runtime.Scenes;

namespace BrutalForge.Editor.Contracts;

/// <summary>
/// An editor-side plugin entry point. Unlike <c>IEnginePlugin</c>, which the player
/// loads for runtime backends, the editor instantiates every enabled plugin whose
/// assembly exposes an <see cref="IEditorPlugin"/> and calls
/// <see cref="Initialize"/> once. The plugin registers menu items and mutates the
/// scene through the supplied <see cref="EditorPluginContext"/>.
/// </summary>
public interface IEditorPlugin
{
    string Name { get; }
    void Initialize(EditorPluginContext context);
}

/// <summary>
/// Editor capabilities handed to a plugin. <see cref="Scene"/> and
/// <see cref="Selection"/> come from the open document; <see cref="Change"/> wraps
/// a mutation in the editor's undo gesture; <see cref="RegisterMenu"/> adds an item
/// to the editor's Create Object menu.
/// </summary>
public sealed class EditorPluginContext
{
    /// <summary>Root of the active game, for project-specific plugin settings.</summary>
    public string ProjectRoot { get; init; } = "";
    /// <summary>Queues a plugin output line for the editor Console. Safe from background tasks.</summary>
    public Action<string>? WriteConsole { get; init; }
    /// <summary>Opens a native file picker with the given current path, title and file extensions. Cancel returns null.</summary>
    public Func<string, string, IReadOnlyCollection<string>, string?>? PickFile { get; init; }
    /// <summary>Adds an item to Build Player. Disabled entries remain visible.</summary>
    public Action<string, Action, bool>? RegisterBuildMenu { get; init; }
    /// <summary>Registers an editor-frame callback, for plugin windows.</summary>
    public Action<Action>? RegisterWindow { get; init; }
    /// <summary>Adds a project settings section with shared dirty tracking, save and revert.</summary>
    public Action<EditorPlayerSettingsSection>? RegisterPlayerSettings { get; init; }
    /// <summary>Builds Windows, then awaits the publisher only after a successful build.</summary>
    public Action<Func<string, CancellationToken, Task<string>>>? BuildWindowsAndPublish { get; init; }
    /// <summary>Builds each requested runtime before publishing; maps runtime IDs to their fresh output directories.</summary>
    public Action<string[], Func<IReadOnlyDictionary<string, string>, CancellationToken, Task<string>>>? BuildAndPublish { get; init; }
    /// <summary>Adds a store to the Build Player window, which can build and upload to several stores at once.</summary>
    public Action<EditorPublishDestination>? RegisterPublishDestination { get; init; }

    /// <summary>Adds Play modes and launch arguments (see <see cref="IPlayLaunchExtension"/>). Null in embedded editors.</summary>
    public Action<IPlayLaunchExtension>? RegisterPlayLaunch { get; init; }

    public Action<Func<EditorSceneToolContext,IEditorSceneTool>>? RegisterSceneTool { get; init; }
    public required Func<SceneDocument> Scene { get; init; }
    public required Func<AssetNode?> Selection { get; init; }
    public required Action<Action> Change { get; init; }
    public required Action<string, Action> RegisterMenu { get; init; }
    public required Action<AssetNode?> Select { get; init; }
    /// <summary>Writes a mesh asset to the project and returns its catalog id.</summary>
    public required Func<GameMesh, string, string> RegisterMeshAsset { get; init; }
}

/// <summary>A plugin-owned section embedded in Player Settings.</summary>
public sealed record EditorPlayerSettingsSection(Func<bool> Draw, Action Save, Action Reload);
