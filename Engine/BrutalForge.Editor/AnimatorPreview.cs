using BrutalForge.Runtime.Documents;
using Brutal.ImGuiApi;
using Brutal.Numerics;
using BrutalForge.Runtime.Animation;
using BrutalForge.Runtime.Assets;
using BrutalForge.Runtime.Text;

namespace BrutalForge.Editor;

public sealed partial class EditorApp
{
    private AnimatorPlayback? animatorPreviewPlayback;
    private string? animatorPreviewTarget, animationFollowedSelection, controllerFollowedSelection;
    private bool animatorPreviewPlaying, animationFollowSelection = true, controllerFollowSelection = true;
    private double animatorPreviewLastTick;
    private float animatorPreviewSpeed = 1;

    private static string EntityController(AssetNode entity)
        => entity.Children("component").Where(c => (string?)c.Property("type") == "Engine.Animator")
            .Select(c => AnimatorControllerData.Reference(c, "m_Controller")).FirstOrDefault(r => r.Length > 0) ?? "";

    private AssetNode? SelectedAnimationRoot()
    {
        var entity = Selected?.Name == "entity" ? Selected : Selected?.Ancestors("entity").FirstOrDefault();
        return entity?.AncestorsAndSelf("entity").FirstOrDefault(e => EntityController(e).Length > 0) ?? entity;
    }

    private string[] SelectedAnimationClips()
    {
        var root = SelectedAnimationRoot();
        var reference = root == null ? "" : EntityController(root);
        return reference.Length == 0 ? [] : AnimatorControllerData.Clips(reference, ResolveControllerReference);
    }

    private void BindSelectedAnimation()
    {
        var root = SelectedAnimationRoot();
        if (root == null)
            return;
        var clips = SelectedAnimationClips().Select(FindContentReference).Where(c => c != null).ToArray();
        var clip = clips.FirstOrDefault(c => string.Equals(ContentFullPath(c!), animationEditorPath, StringComparison.OrdinalIgnoreCase)) ?? clips.FirstOrDefault();
        if (clip != null && !string.Equals(animationEditorPath, ContentFullPath(clip), StringComparison.OrdinalIgnoreCase))
            OpenAnimationEditor(ContentFullPath(clip));
        animationTarget = (string?)root.Property("id");
    }

    private void BindSelectedAnimator()
    {
        var root = SelectedAnimationRoot();
        if (root == null)
            return;
        var reference = EntityController(root);
        if (FindContentReference(reference) is { } asset && !string.Equals(controllerEditorPath, ContentFullPath(asset), StringComparison.OrdinalIgnoreCase))
            OpenControllerEditor(ContentFullPath(asset));
        StopAnimatorPreview();
        animatorPreviewTarget = (string?)root.Property("id");
    }

    private void FollowAnimationSelection()
    {
        if (!contentIndexReady || play != null)
            return;
        var id = (string?)SelectedAnimationRoot()?.Property("id");
        if (animationEditorOpen && animationFollowSelection && animationFollowedSelection != id)
        {
            animationFollowedSelection = id;
            Try(BindSelectedAnimation);
        }
        if (controllerEditorOpen && controllerFollowSelection && controllerFollowedSelection != id)
        {
            controllerFollowedSelection = id;
            Try(BindSelectedAnimator);
        }
    }

    private void StopAnimatorPreview()
    {
        animatorPreviewPlayback = null;
        animatorPreviewPlaying = false;
        animatorPreviewLastTick = 0;
    }

    private void StartAnimatorPreview()
    {
        if (play != null)
            throw new InvalidOperationException("Stop game playback before starting an editor preview.");
        if (controllerEditorPath == null || controllerEditorXml == null)
            return;
        var asset = contentEntries.FirstOrDefault(e => string.Equals(ContentFullPath(e), controllerEditorPath, StringComparison.OrdinalIgnoreCase));
        if (asset?.Id == null)
            throw new InvalidDataException("Register this controller in the asset catalog before previewing it.");
        var catalog = GameAssetCatalog.ForProject(project);
        AssetNode Read(string id)
        {
            var path = catalog.PathFor(id);
            if (string.Equals(path, controllerEditorPath, StringComparison.OrdinalIgnoreCase))
                return controllerEditorXml;
            if (string.Equals(path, animationEditorPath, StringComparison.OrdinalIgnoreCase) && animationEditorXml != null)
                return animationEditorXml;
            return ControllerDocument(id)?.Root ?? GameAssetCatalog.ReadDocument(path);
        }
        var playback = new AnimatorPlayback(AnimatorController.Load(catalog, asset.Id, Read));
        animatorPreviewTarget ??= (string?)SelectedAnimationRoot()?.Property("id");
        if (!document.Scene.Entities.Any(e => (string?)e.Property("id") == animatorPreviewTarget))
            throw new InvalidOperationException("Select a scene or prefab object, then choose Use Selected Object.");
        animatorPreviewPlayback = playback;
        animatorPreviewPlaying = true;
        animatorPreviewLastTick = ImGui.GetTime();
        animationPreview = animationPlaying = animationRecording = false;
    }

    private void DrawAnimatorPreview()
    {
        ImGui.SeparatorText("Scene / Prefab Preview"u8);
        var target = document.Scene.Entities.FirstOrDefault(e => (string?)e.Property("id") == animatorPreviewTarget);
        ImGui.TextDisabled(U8.Get("Target: " + ((string?)target?.Property("name") ?? "Select an object in the Hierarchy")));
        ImGui.SameLine();
        ImGui.BeginDisabled(SelectedAnimationRoot() == null || play != null);
        if (ImGui.SmallButton("Use Selected Object"u8))
            Try(BindSelectedAnimator);
        ImGui.EndDisabled();
        ImGui.SameLine();
        ImGui.Checkbox("Follow Selection##animator"u8, ref controllerFollowSelection);
        ImGui.BeginDisabled(play != null);
        if (ImGui.Button(animatorPreviewPlayback == null ? "Preview Controller"u8 : "Restart Preview"u8))
            Try(StartAnimatorPreview);
        ImGui.SameLine();
        ImGui.BeginDisabled(animatorPreviewPlayback == null);
        if (ImGui.Button(animatorPreviewPlaying ? "Pause##animator"u8 : "Resume##animator"u8))
            animatorPreviewPlaying = !animatorPreviewPlaying;
        ImGui.SameLine();
        if (ImGui.Button("Step##animator"u8))
        {
            animatorPreviewPlaying = false;
            animatorPreviewPlayback?.Advance(1 / 60f);
        }
        ImGui.SameLine();
        if (ImGui.Button("Stop##animator"u8))
            StopAnimatorPreview();
        ImGui.EndDisabled();
        ImGui.EndDisabled();
        ImGui.SameLine();
        ImGui.SetNextItemWidth(80);
        ImGui.DragFloat("Speed##animator"u8, ref animatorPreviewSpeed, .1f, .1f, 4, "%.1fx"u8, ImGuiSliderFlags.AlwaysClamp);
        if (animatorPreviewPlayback is not { } playback)
            return;
        if (play != null || animationPreview || target == null)
        {
            StopAnimatorPreview();
            return;
        }
        ImGui.Text(U8.Get($"Active: {playback.State.Name}   {playback.Time:0.000}s"));
        if (playback.PreviousStateId is { } previous)
            ImGui.Text(U8.Get($"{playback.Controller.States[previous].Name} -> {playback.State.Name}   Blend {playback.Blend:P0}"));
        if (ImGui.BeginCombo("Test State"u8, U8.Get(playback.State.Name)))
        {
            foreach (var state in playback.Controller.States.Values)
            if (ImGui.Selectable(U8.Get(state.Name + "##" + state.Id), playback.StateId == state.Id))
                playback.Play(state.Id);
            ImGui.EndCombo();
        }
        if (ImGui.Button("Edit Active Clip"u8))
        {
            var clip = FindContentReference(playback.Controller.ClipReferences.GetValueOrDefault(playback.State.OriginalClip, playback.State.OriginalClip));
            if (clip != null)
            {
                StopAnimatorPreview();
                Try(() => OpenAnimationEditor(ContentFullPath(clip)));
                animationTarget = animatorPreviewTarget;
            }
        }
        ImGui.TextDisabled("Preview values are temporary. Restart Preview applies graph edits. Preview samples transforms without executing gameplay events."u8);
        foreach (var parameter in playback.Controller.Defaults.Keys)
        {
            ImGui.PushID(U8.Get("preview/" + parameter));
            if (playback.Controller.Triggers.Contains(parameter))
            {
                if (ImGui.Button(U8.Get("Fire " + parameter)))
                    playback.SetTrigger(parameter);
                if (playback.IsTriggerSet(parameter))
                {
                    ImGui.SameLine();
                    ImGui.TextDisabled("Pending"u8);
                    ImGui.SameLine();
                    if (ImGui.SmallButton("Reset"u8))
                        playback.ResetTrigger(parameter);
                }
            }
            else
            {
                var value = playback.GetFloat(parameter);
                ImGui.SetNextItemWidth(140);
                var type = playback.Controller.ParameterTypes.GetValueOrDefault(parameter, 1);
                if (type == 4)
                {
                    var flag = value != 0;
                    if (ImGui.Checkbox(U8.Get(parameter), ref flag))
                        playback.SetBool(parameter, flag);
                }
                else if (type == 3)
                {
                    var integer = (int)value;
                    if (ImGui.InputInt(U8.Get(parameter), ref integer))
                        playback.SetFloat(parameter, integer);
                }
                else if (ImGui.DragFloat(U8.Get(parameter), ref value, .05f))
                    playback.SetFloat(parameter, value);
            }
            ImGui.PopID();
        }
        DrawPreviewStateGraph(playback);
    }

    private void UpdateAnimatorPreview()
    {
        var now = ImGui.GetTime();
        var dt = animatorPreviewLastTick == 0 ? 0 : (float)Math.Clamp(now - animatorPreviewLastTick, 0, .1);
        animatorPreviewLastTick = now;
        if (!controllerEditorOpen || play != null || animationPreview || !document.Scene.Entities.Any(e => (string?)e.Property("id") == animatorPreviewTarget))
        {
            StopAnimatorPreview();
            return;
        }
        if (animatorPreviewPlaying)
            animatorPreviewPlayback?.Advance(dt * animatorPreviewSpeed);
    }

    private void DrawPreviewStateGraph(AnimatorPlayback playback)
    {
        if (!ImGui.BeginChild("Live animator graph"u8, new float2(0, 190), ImGuiChildFlags.Borders))
        {
            ImGui.EndChild();
            return;
        }
        var states = playback.Controller.States.Values.ToArray();
        var origin = ImGui.GetCursorScreenPos();
        var draw = ImGui.GetWindowDrawList();
        var width = Math.Max(150, (ImGui.GetContentRegionAvail().X - 20) / 3);
        var size = new float2(width - 30, 48);
        float2 Position(int i) => origin + new float2(i % 3 * width, i / 3 * 80);
        for (var i = 0; i < states.Length; i++)
        foreach (var transition in states[i].Transitions)
        {
            var j = Array.FindIndex(states, s => s.Id == transition.Destination);
            if (j < 0 || i == j)
                continue;
            var from = Position(i) + size * .5f;
            var to = Position(j) + size * .5f;
            var delta = to - from;
            var length = MathF.Sqrt(delta.X * delta.X + delta.Y * delta.Y);
            var direction = delta / Math.Max(1, length);
            var edge = Math.Min(size.X * .5f / Math.Max(.0001f, Math.Abs(direction.X)), size.Y * .5f / Math.Max(.0001f, Math.Abs(direction.Y)));
            from += direction * edge;
            to -= direction * edge;
            var active = playback.PreviousStateId == states[i].Id && playback.StateId == states[j].Id;
            var color = active ? new ImColor8(80, 230, 140) : new ImColor8(130, 145, 165);
            draw.AddLine(from, to, color, active ? 3 : 1);
            var tip = to - direction * 2;
            var side = new float2(-direction.Y, direction.X) * 4;
            draw.AddTriangleFilled(tip, tip - direction * 10 + side, tip - direction * 10 - side, color);
        }
        for (var i = 0; i < states.Length; i++)
        {
            var state = states[i];
            var p = Position(i);
            var active = state.Id == playback.StateId;
            var entry = state.Id == playback.Controller.DefaultState;
            draw.AddRectFilled(p, p + size, active ? new ImColor8(35, 130, 78) : entry ? new ImColor8(135, 94, 30) : new ImColor8(54, 60, 72), 5);
            draw.PushClipRect(p, p + size, true);
            draw.AddText(p + new float2(8, 8), new ImColor8(245, 245, 245), U8.Get((entry ? "[Entry] " : "") + state.Name)[..^1]);
            draw.PopClipRect();
            if (active)
            {
                var duration = Math.Max(.001f, state.Clip?.Duration ?? 1);
                var progress = state.Clip?.Loop == true ? playback.Time % duration / duration : Math.Clamp(playback.Time / duration, 0, 1);
                draw.AddRectFilled(p + new float2(0, 42), p + new float2(size.X * progress, 48), new ImColor8(90, 240, 150));
            }
            ImGui.SetCursorScreenPos(p);
            if (ImGui.InvisibleButton(U8.Get("preview-state/" + state.Id), size))
            {
                playback.Play(state.Id);
                controllerGraphSelection = state.Id;
            }
        }
        ImGui.SetCursorScreenPos(origin + new float2(0, Math.Max(1, (states.Length + 2) / 3) * 80));
        ImGui.Dummy(new float2(1));
        ImGui.EndChild();
    }
}
