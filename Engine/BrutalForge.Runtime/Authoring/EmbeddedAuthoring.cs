using Brutal.GlfwApi;
using Brutal.Numerics;
using BrutalForge.Runtime.Scenes;

namespace BrutalForge.Runtime.Authoring;

/// <param name="Sandbox">
/// A throwaway edit of a level played straight away: no saving, no prefab editing, and Play is the only way out.
/// </param>
/// <param name="Panels">Windows the game adds to the editor, each opened from its own menu bar item.</param>
public sealed record AuthoringRequest(string Folder, string ScenePath, string ContentRoot, string GameAssetRoot, bool Sandbox = false,
    IReadOnlyList<AuthoringPanel>? Panels = null);
/// <summary>A window a game adds to its embedded editor (for example a level's publishing details).</summary>
/// <param name="Label">The menu bar item that opens the window, and the window's title.</param>
/// <param name="Draw">Draws the window's contents with ImGui each frame while it is open.</param>
public sealed record AuthoringPanel(string Label, Action Draw);
public enum AuthoringAction { None, Play, Close, CancelClose }
public interface IEmbeddedAuthoring : IDisposable
{
    SceneDocument Document { get; }
    bool Dirty { get; }
    bool CapturesPointer { get; }
    string? PlayPath { get; }
    /// <summary>The scene camera's position and view direction; setting it moves the camera (applied on the next draw).</summary>
    (float3 Eye, float3 Forward) Camera { get; set; }
    AuthoringAction Draw(GlfwWindow window, float deltaTime);
    void RequestClose();
    void Save();
}
/// <summary>The player launcher opts into creator tools; the runtime has no editor dependency.</summary>
public static class EmbeddedAuthoring
{
    public static Func<AuthoringRequest, IEmbeddedAuthoring>? Open { get; set; }
    public static Func<string?>? PickImage { get; set; }
}
