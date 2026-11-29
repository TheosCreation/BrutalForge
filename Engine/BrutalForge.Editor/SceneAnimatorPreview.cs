using Brutal.ImGuiApi;
using BrutalForge.Runtime.Animation;
using BrutalForge.Runtime.Assets;
using BrutalForge.Runtime.Documents;

namespace BrutalForge.Editor;

/// <summary>
/// The scene view's Animate toggle for 3D scenes: every active Animator plays its controller from the default state
/// (for example a weapon's idle), through the same posed-hierarchy preview the Animation and Animator windows use.
/// With the toggle off the scene shows its saved rest pose, which stays editable.
/// </summary>
public sealed partial class EditorApp
{
    private readonly Dictionary<string, (string Controller, AnimatorPlayback Playback)> sceneAnimators = [];
    private double sceneAnimatorLastTick;
    private GameAssetCatalog? sceneAnimatorCatalog;

    private bool SceneAnimatorsActive => animateUiPreview && play == null && sceneAnimators.Count > 0;

    /// <summary>Finds the scene's Animators and advances their playback; call once per scene view frame.</summary>
    private void UpdateSceneAnimators()
    {
        if (!animateUiPreview || play != null)
        {
            sceneAnimators.Clear();
            sceneAnimatorLastTick = 0;
            return;
        }
        var now = ImGui.GetTime();
        var dt = sceneAnimatorLastTick == 0 ? 0 : (float)Math.Clamp(now - sceneAnimatorLastTick, 0, .1);
        sceneAnimatorLastTick = now;
        sceneAnimatorCatalog ??= GameAssetCatalog.ForProject(project);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var entity in document.Scene.Entities)
        {
            if (entity.AncestorsAndSelf("entity").Any(e => (bool?)e.Property("active") == false))
                continue;
            var animator = entity.Children("component").FirstOrDefault(c => (string?)c.Property("type") == "Engine.Animator"
                && (bool?)c.Property("enabled") != false && c.Children().All(f => (string?)f.Property("name") != "m_Enabled" || f.Value != "false"));
            var controller = (string?)animator?.Children().FirstOrDefault(f => (string?)f.Property("name") == "m_Controller")?.Property("ref");
            if (animator == null || string.IsNullOrEmpty(controller) || entity.Property("id") is not { } id)
                continue;
            seen.Add(id.Value);
            if (!sceneAnimators.TryGetValue(id.Value, out var entry) || entry.Controller != controller)
            {
                try
                {
                    sceneAnimators[id.Value] = entry = (controller, new AnimatorPlayback(AnimatorController.Load(sceneAnimatorCatalog, controller)));
                }
                catch (Exception error) when (error is InvalidDataException or KeyNotFoundException or FileNotFoundException)
                {
                    // A missing or broken controller leaves that object in its rest pose.
                    continue;
                }
            }
            entry.Playback.Advance(dt);
        }
        foreach (var stale in sceneAnimators.Keys.Where(key => !seen.Contains(key)).ToArray())
            sceneAnimators.Remove(stale);
    }

    /// <summary>Poses every animated object of <paramref name="hierarchy"/> (a copy of the scene) at its current playback time.</summary>
    private void ApplySceneAnimators(AssetNode hierarchy)
    {
        foreach (var entity in hierarchy.Descendants("entity"))
            if (entity.Property("id") is { } id && sceneAnimators.TryGetValue(id.Value, out var entry))
                AnimationPreviewData.ApplyController(entry.Playback, entity);
    }
}
