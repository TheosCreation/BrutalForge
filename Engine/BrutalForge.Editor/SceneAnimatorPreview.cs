using Brutal.ImGuiApi;
using BrutalForge.Runtime.Animation;
using BrutalForge.Runtime.Assets;
using BrutalForge.Runtime.Documents;
using BrutalForge.Runtime.Scenes;

namespace BrutalForge.Editor;

/// <summary>
/// The scene view's Animate toggle for 3D scenes: every active Animator plays its controller from the default state
/// (for example a weapon's idle), through the same posed-hierarchy preview the Animation and Animator windows use.
/// With the toggle off the scene shows its saved rest pose, which stays editable. An Animator with an enabled
/// <see cref="AnimationPose"/> is always held at that pose's frame instead, toggle or not, so still shots show it.
/// </summary>
public sealed partial class EditorApp
{
    private sealed record SceneAnimatorEntry(string Controller, AnimatorPlayback Playback, string? PoseState, float PoseTime);
    private readonly Dictionary<string, SceneAnimatorEntry> sceneAnimators = [];
    private double sceneAnimatorLastTick;
    private GameAssetCatalog? sceneAnimatorCatalog;
    private string? scenePoseSignature;

    private bool SceneAnimatorsActive => play == null && sceneAnimators.Count > 0;

    /// <summary>True when only held poses are shown: the posed scene changes only when the scene or a pose does.</summary>
    private bool SceneAnimatorsStill => sceneAnimators.Values.All(entry => entry.PoseState != null);

    /// <summary>Finds the scene's Animators and advances their playback; call once per scene view frame.</summary>
    private void UpdateSceneAnimators()
    {
        if (play != null)
        {
            sceneAnimators.Clear();
            sceneAnimatorLastTick = 0;
            return;
        }
        var now = ImGui.GetTime();
        var dt = sceneAnimatorLastTick == 0 || !animateUiPreview ? 0 : (float)Math.Clamp(now - sceneAnimatorLastTick, 0, .1);
        sceneAnimatorLastTick = animateUiPreview ? now : 0;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var entity in document.Scene.Entities)
        {
            var pose = entity.Children("component").FirstOrDefault(c => (string?)c.Property("type") == "Engine.AnimationPose" && (bool?)c.Property("enabled") != false);
            if (!animateUiPreview && pose == null || entity.AncestorsAndSelf("entity").Any(e => (bool?)e.Property("active") == false))
                continue;
            var animator = entity.Children("component").FirstOrDefault(c => (string?)c.Property("type") == "Engine.Animator"
                && (bool?)c.Property("enabled") != false && c.Children().All(f => (string?)f.Property("name") != "m_Enabled" || f.Value != "false"));
            var controller = (string?)animator?.Children().FirstOrDefault(f => (string?)f.Property("name") == "m_Controller")?.Property("ref");
            if (animator == null || string.IsNullOrEmpty(controller) || entity.Property("id") is not { } id)
                continue;
            AnimationPose? held = null;
            if (pose != null)
                try
                {
                    held = ComponentDocument.Load<AnimationPose>(pose);
                }
                catch (Exception error) when (error is InvalidDataException or FormatException)
                {
                }
            sceneAnimatorCatalog ??= GameAssetCatalog.ForProject(project);
            if (!sceneAnimators.TryGetValue(id.Value, out var entry) || entry.Controller != controller)
            {
                try
                {
                    entry = new(controller, new AnimatorPlayback(AnimatorController.Load(sceneAnimatorCatalog, controller)), null, 0);
                }
                catch (Exception error) when (error is InvalidDataException or KeyNotFoundException or FileNotFoundException)
                {
                    // A missing or broken controller leaves that object in its rest pose.
                    continue;
                }
            }
            if (held != null)
            {
                // An unknown state name falls back to the default state rather than dropping the pose.
                var state = entry.Playback.Controller.States.ContainsKey(held.State) ? held.State : entry.Playback.Controller.DefaultState;
                entry = entry with { PoseState = state, PoseTime = float.IsFinite(held.Time) ? Math.Max(0, held.Time) : 0 };
            }
            else
            {
                entry = entry with { PoseState = null };
                entry.Playback.Advance(dt);
            }
            sceneAnimators[id.Value] = entry;
            seen.Add(id.Value);
        }
        foreach (var stale in sceneAnimators.Keys.Where(key => !seen.Contains(key)).ToArray())
            sceneAnimators.Remove(stale);
    }

    /// <summary>Poses every animated object of <paramref name="hierarchy"/> (a copy of the scene) at its current playback time or held frame.</summary>
    private void ApplySceneAnimators(AssetNode hierarchy)
    {
        foreach (var entity in hierarchy.Descendants("entity"))
        {
            if (entity.Property("id") is not { } id || !sceneAnimators.TryGetValue(id.Value, out var entry))
                continue;
            if (entry.PoseState is { } state)
                AnimationPreviewData.Sample(entry.Playback.Controller.States[state].Clip, entity, entry.PoseTime);
            else
                AnimationPreviewData.ApplyController(entry.Playback, entity);
        }
    }

    /// <summary>
    /// Whether the posed scene must be rebuilt this frame: always while something plays, otherwise only after the scene, a
    /// held pose or the viewport changed.
    /// </summary>
    private bool SceneAnimatorsChanged()
    {
        if (!SceneAnimatorsStill)
        {
            scenePoseSignature = null;
            return true;
        }
        var signature = $"{document.Revision}|{viewport?.GetHashCode()}|" + string.Join(';', sceneAnimators.OrderBy(p => p.Key, StringComparer.Ordinal)
            .Select(p => $"{p.Key}={p.Value.Controller}:{p.Value.PoseState}:{p.Value.PoseTime:R}"));
        if (signature == scenePoseSignature)
            return false;
        scenePoseSignature = signature;
        return true;
    }
}
