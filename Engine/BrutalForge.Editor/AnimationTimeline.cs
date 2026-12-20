using System.Globalization;
using BrutalForge.Runtime.Documents;
using Brutal.ImGuiApi;
using Brutal.Numerics;
using BrutalForge.Runtime.Text;

namespace BrutalForge.Editor;

public sealed partial class EditorApp
{
    private bool animationPlaying, animationRecording, animationPreview, animationSnap = true, animationCurvesView;
    private float animationZoom = 1, animationPan, animationSpeed = 1, animationDragOffset;
    private string? animationTarget;
    private AssetNode? animationSelectedKey, animationSelectedTrack;
    private readonly Stack<AssetNode> animationUndo = [], animationRedo = [];
    private readonly HashSet<string> animationCollapsedTracks = [];
    private bool animationDraggingKey, animationKeyDragChanged, animationPanning, animationTimelineFocused;
    private double animationLastTick;
    private readonly ImInputString animationPropertyPath = new(256);

    private void AnimationCheckpoint()
    {
        if (animationEditorXml == null)
            return;
        animationUndo.Push(new(animationEditorXml));
        animationRedo.Clear();
        animationEditorDirty = true;
    }
    private void AnimationUndo(bool redo)
    {
        var source = redo ? animationRedo : animationUndo;
        var target = redo ? animationUndo : animationRedo;
        if (animationEditorXml == null || !source.TryPop(out var xml))
            return;
        target.Push(new(animationEditorXml));
        animationEditorXml = xml;
        animationSelectedKey = animationSelectedTrack = null;
        animationEditorDirty = true;
    }
    private void ResetAnimationTimeline()
    {
        animationPlaying = animationRecording = animationPreview = animationDraggingKey = animationPanning = false;
        animationSelectedKey = animationSelectedTrack = null;
        animationUndo.Clear();
        animationRedo.Clear();
        animationZoom = 1;
        animationPan = 0;
        animationLastTick = 0;
        animationCollapsedTracks.Clear();
        if (animationFollowSelection || animationTarget == null)
            animationTarget = (string?)SelectedAnimationRoot()?.Property("id");
    }
    private float AnimationTime(float time, AssetNode clip) => AnimationTimelineData.Snap(time, ReadFloat(clip, "fps", 60), ReadFloat(clip, "duration", 1), animationSnap);
    private void AnimationSeek(float time, AssetNode clip)
    {
        animationPlayhead = AnimationTime(time, clip);
        animationPreview = true;
        animationPlaying = false;
    }

    private void DrawAnimationTimelineEditor(AssetNode xml, string path)
    {
        if (animationPreview)
            StopAnimatorPreview();
        var duration = Math.Max(.001f, ReadFloat(xml, "duration", 1));
        var fps = Math.Max(1, ReadFloat(xml, "fps", 60));
        UpdateAnimationPlayback();
        if (ImGui.Button(animationPreview ? "Preview On"u8 : "Preview"u8))
        {
            animationPreview = !animationPreview;
            if (!animationPreview)
                animationPlaying = animationRecording = false;
        }
        ImGui.SameLine();
        ImGui.PushStyleColor(ImGuiCol.Button, animationRecording ? new float4(.7f, .12f, .16f, 1) : new float4(.28f, .1f, .12f, 1));
        if (ImGui.Button(animationRecording ? "Recording"u8 : "Record"u8))
        {
            animationRecording = !animationRecording;
            animationPlaying = false;
            animationPreview = true;
            if (animationTarget == null)
                animationTarget = Selected?.Name == "entity" ? (string?)Selected.Property("id") : null;
        }
        ImGui.PopStyleColor();
        ImGui.SameLine();
        if (ImGui.Button("|<"u8))
            AnimationSeek(0, xml);
        ImGui.SameLine();
        if (ImGui.Button("<"u8))
            AnimationSeek(animationPlayhead - 1 / fps, xml);
        ImGui.SameLine();
        if (ImGui.Button("Play"u8))
        {
            animationPlayhead = 0;
            animationPlaying = true;
            animationRecording = false;
            animationPreview = true;
        }
        ImGui.SameLine();
        if (ImGui.Button("Pause"u8))
            animationPlaying = false;
        ImGui.SameLine();
        if (ImGui.Button(">"u8))
            AnimationSeek(animationPlayhead + 1 / fps, xml);
        ImGui.SameLine();
        if (ImGui.Button(">|"u8))
            AnimationSeek(duration, xml);
        ImGui.SameLine();
        ImGui.SetNextItemWidth(65);
        var frame = (int)MathF.Round(animationPlayhead * fps);
        if (ImGui.InputInt("##animation-frame"u8, ref frame, 0))
            AnimationSeek(frame / fps, xml);
        var playheadText = new Brutal.Strings.ValueStringBuilder<byte>(stackalloc byte[64]);
        playheadText.Append($"{animationPlayhead:0.000}s");
        ImGui.SameLine();
        ImGui.TextDisabled(playheadText.WrittenSpan);
        ImGui.SameLine();
        ImGui.SetNextItemWidth(64);
        ImGui.DragFloat("Speed##animation-speed"u8, ref animationSpeed, .1f, .1f, 4, "%.1fx"u8, ImGuiSliderFlags.AlwaysClamp);

        var target = document.Scene.Entities.FirstOrDefault(e => (string?)e.Property("id") == animationTarget);
        ImGui.TextDisabled(U8.Get("Target: " + ((string?)target?.Property("name") ?? "Select an object in the Hierarchy")));
        ImGui.SameLine();
        ImGui.BeginDisabled(Selected?.Name != "entity");
        if (ImGui.SmallButton("Use Selected"u8))
            Try(BindSelectedAnimation);
        ImGui.EndDisabled();
        ImGui.SameLine();
        ImGui.Checkbox("Follow Selection##animation"u8, ref animationFollowSelection);
        if (animationRecording)
            ImGui.TextColored(new float4(1, .4f, .4f, 1), "Edit Position, Rotation or Scale in the Inspector to record keys."u8);

        ImGui.SetNextItemWidth(65);
        var sampleRate = (int)fps;
        if (ImGui.InputInt("Samples"u8, ref sampleRate, 0))
        {
            AnimationCheckpoint();
            xml.SetProperty("fps", Math.Clamp(sampleRate, 1, 240));
        }
        ImGui.SameLine();
        var loop = (bool?)xml.Property("loop") ?? false;
        if (ImGui.Checkbox("Loop"u8, ref loop))
        {
            AnimationCheckpoint();
            xml.SetProperty("loop", loop);
        }
        ImGui.SameLine();
        ImGui.Checkbox("Snap"u8, ref animationSnap);
        ImGui.SameLine();
        ImGui.SetNextItemWidth(85);
        if (ImGui.DragFloat("Length"u8, ref duration, 1 / fps, 1 / fps, 600, "%.3fs"u8, ImGuiSliderFlags.AlwaysClamp))
        {
            AnimationCheckpoint();
            xml.SetProperty("duration", AnimationTimelineData.Text(duration));
            animationPlayhead = Math.Min(animationPlayhead, duration);
        }
        ImGui.SameLine();
        ImGui.SetNextItemWidth(80);
        ImGui.SliderFloat("Zoom"u8, ref animationZoom, 1, 20, "%.1fx"u8);

        if (ImGui.Button(animationCurvesView ? "Dopesheet"u8 : "[ Dopesheet ]"u8))
            animationCurvesView = false;
        ImGui.SameLine();
        if (ImGui.Button(animationCurvesView ? "[ Curves ]"u8 : "Curves"u8))
            animationCurvesView = true;
        ImGui.SameLine();
        if (ImGui.Button("Add Property"u8))
            ImGui.OpenPopup("Animation Property"u8);
        ImGui.SameLine();
        ImGui.BeginDisabled(animationSelectedTrack == null);
        if (ImGui.Button("+ Key"u8) && animationSelectedTrack is { } track)
            AddTimelineKey(track, animationPlayhead, xml);
        ImGui.EndDisabled();
        ImGui.SameLine();
        ImGui.BeginDisabled(animationSelectedKey == null);
        if (ImGui.Button("Delete Key"u8))
            DeleteTimelineKey();
        ImGui.EndDisabled();
        DrawAnimationPropertyPopup(xml);
        var available = ImGui.GetContentRegionAvail();
        var height = Math.Max(140, available.Y - 145);
        DrawAnimationDopesheet(xml, duration, fps, height);
        if (animationZoom > 1)
        {
            ImGui.SetNextItemWidth(-1);
            ImGui.SliderFloat("##animation-pan"u8, ref animationPan, 0, Math.Max(0, duration - duration / animationZoom), "Start %.3fs"u8);
        }
        DrawAnimationKeyInspector(xml, duration, fps);
        ImGui.Separator();
        if (ImGui.Button(animationEditorDirty ? "Save *"u8 : "Save"u8))
            Try(SaveAnimationEditor);
        ImGui.SameLine();
        if (ImGui.Button("Revert"u8))
            Try(() => RevertAnimationEditor(path));
        ImGui.SameLine();
        ImGui.BeginDisabled(animationUndo.Count == 0);
        if (ImGui.Button("Undo"u8))
            AnimationUndo(false);
        ImGui.EndDisabled();
        ImGui.SameLine();
        ImGui.BeginDisabled(animationRedo.Count == 0);
        if (ImGui.Button("Redo"u8))
            AnimationUndo(true);
        ImGui.EndDisabled();
        animationTimelineFocused = ImGui.IsWindowFocused(ImGuiFocusedFlags.RootAndChildWindows);
        if (animationTimelineFocused && !ImGui.GetIO().WantTextInput)
        {
            if (ImGui.IsKeyPressed(ImGuiKey.Space, false))
            {
                animationPlaying = !animationPlaying;
                animationRecording = false;
                animationPreview = true;
            }
            if (ImGui.IsKeyPressed(ImGuiKey.Delete, false))
                DeleteTimelineKey();
        }
        if (ImGui.CollapsingHeader("Animation Events"u8))
        {
            var before = new AssetNode(xml);
            DrawAnimationEvents(xml, duration);
            if (!AssetNode.DeepEquals(before, xml))
            {
                animationUndo.Push(before);
                animationRedo.Clear();
            }
        }
    }
    private void DeleteTimelineKey()
    {
        if (animationSelectedKey?.Parent == null)
            return;
        AnimationCheckpoint();
        animationSelectedKey.Remove();
        animationSelectedKey = null;
    }
    private void UpdateAnimationPlayback()
    {
        var now = ImGui.GetTime();
        var dt = animationLastTick == 0 ? 0 : (float)Math.Clamp(now - animationLastTick, 0, .1);
        animationLastTick = now;
        if (!animationEditorOpen || play != null)
        {
            animationPlaying = animationRecording = animationPreview = false;
            return;
        }
        if (!animationPlaying || animationEditorXml is not { } xml)
            return;
        var duration = Math.Max(.001f, ReadFloat(xml, "duration", 1));
        animationPlayhead += dt * animationSpeed;
        if (animationPlayhead > duration)
        {
            if ((bool?)xml.Property("loop") == true)
                animationPlayhead %= duration;
            else
            {
                animationPlayhead = duration;
                animationPlaying = false;
            }
        }
    }
    private void AddTimelineKey(AssetNode track, float time, AssetNode clip)
    {
        AnimationCheckpoint();
        time = AnimationTime(time, clip);
        if (track.Name == "curve")
            animationSelectedKey = AnimationTimelineData.SetKey(track, time, AnimationTimelineData.Sample(track, time), ReadFloat(clip, "fps", 60), ReadFloat(clip, "duration", 1), animationSnap);
        else
        {
            var previous = track.Children("key").LastOrDefault(k => ReadFloat(k, "time", 0) <= time) ?? track.Children("key").FirstOrDefault();
            var key = track.Children("key").FirstOrDefault(k => Math.Abs(ReadFloat(k, "time", 0) - time) < .00001f);
            if (key == null)
            {
                key = new AssetNode("key", new AssetProperty("time", AnimationTimelineData.Text(time)), new AssetProperty("ref", (string?)previous?.Property("ref") ?? ""));
                track.Add(key);
            }
            animationSelectedKey = key;
            AnimationTimelineData.Sort(track);
        }
        animationSelectedTrack = track;
    }
    private void DrawAnimationPropertyPopup(AssetNode clip)
    {
        if (!ImGui.BeginPopup("Animation Property"u8))
            return;
        ImGui.Text("Transform property"u8);
        ImGui.InputText("Child path"u8, animationPropertyPath);
        foreach (var (attribute, property, fallback) in AnimationTimelineData.Transforms)
        {
            if (ImGui.MenuItem(U8.Get(char.ToUpperInvariant(attribute[0]) + attribute[1..])))
            {
                AnimationCheckpoint();
                var path = animationPropertyPath.ToString();
                var root = document.Scene.Entities.FirstOrDefault(e => (string?)e.Property("id") == animationTarget);
                var entity = root == null ? null : AnimationTimelineData.Resolve(root, path);
                var values = ((string?)entity?.Child("transform")?.Property(attribute) ?? fallback).Split(' ').Select(s => float.Parse(s, CultureInfo.InvariantCulture)).ToArray();
                for (var i = 0; i < values.Length; i++)
                {
                    var name = property + "." + "xyzw"[i];
                    var track = clip.Children("curve").FirstOrDefault(c => (string?)c.Property("path") == path && (string?)c.Property("property") == name);
                    if (track == null)
                    {
                        track = new AssetNode("curve", new AssetProperty("path", path), new AssetProperty("type", "Engine.Transform"), new AssetProperty("property", name));
                        clip.Add(track);
                    }
                    animationSelectedTrack = track;
                    animationSelectedKey = AnimationTimelineData.SetKey(track, animationPlayhead, values[i], ReadFloat(clip, "fps", 60), ReadFloat(clip, "duration", 1));
                }
            }
        }
        ImGui.EndPopup();
    }
    private void DrawAnimationDopesheet(AssetNode clip, float duration, float fps, float height)
    {
        const float rowHeight = 23;
        var width = Math.Max(150, ImGui.GetContentRegionAvail().X);
        var labels = Math.Clamp(width * .3f, 100, 290);
        var timelineWidth = Math.Max(30, width - labels - 18);
        var span = duration / animationZoom;
        animationPan = Math.Clamp(animationPan, 0, Math.Max(0, duration - span));
        var origin = ImGui.GetCursorScreenPos();
        var draw = ImGui.GetWindowDrawList();
        var background = new ImColor8(38, 41, 47);
        var line = new ImColor8(65, 70, 79);
        var text = new ImColor8(195, 201, 212);
        var accent = new ImColor8(92, 183, 245);
        var recording = new ImColor8(244, 89, 96);
        float X(float time) => origin.X + labels + (time - animationPan) / span * timelineWidth;
        float Time(float x) => AnimationTime(animationPan + (x - origin.X - labels) / timelineWidth * span, clip);
        draw.AddRectFilled(origin, origin + new float2(width, 30), background);
        draw.AddText(origin + new float2(8, 8), text, "Properties"u8);
        draw.PushClipRect(origin + new float2(labels, 0), origin + new float2(width, 30), true);
        var step = Math.Max(1, (int)MathF.Ceiling(span * fps / Math.Max(1, timelineWidth / 65)));
        var frameText = new Brutal.Strings.ValueStringBuilder<byte>(stackalloc byte[64]);
        for (var frame = (int)MathF.Ceiling(animationPan * fps / step) * step; frame <= MathF.Ceiling((animationPan + span) * fps); frame += step)
        {
            var x = X(frame / fps);
            draw.AddLine(new(x, origin.Y + 21), new(x, origin.Y + 30), line);
            frameText.Clear();
            frameText.Append($"{frame / (int)fps}:{frame % (int)fps:00}");
            draw.AddText(new(x + 3, origin.Y + 3), text, frameText.WrittenSpan);
        }
        var head = X(animationPlayhead);
        draw.AddTriangleFilled(new(head - 5, origin.Y + 18), new(head + 5, origin.Y + 18), new(head, origin.Y + 29), animationRecording ? recording : accent);
        draw.PopClipRect();
        ImGui.InvisibleButton("animation ruler"u8, new float2(width, 30));
        var rulerHovered = ImGui.IsItemHovered();
        if (ImGui.IsItemActive() && ImGui.GetIO().MouseDown[0] && ImGui.GetIO().MousePos.X >= origin.X + labels)
            AnimationSeek(Time(ImGui.GetIO().MousePos.X), clip);
        var tracks = clip.Children().Where(c => c.Name == "curve" || c.Name == "objectCurve").ToArray();
        var rows = new List<(string Label, string Group, AssetNode? Track, AssetNode[] Tracks)>();
        foreach (var group in tracks.GroupBy(t => ((string?)t.Property("path") ?? "") + "|" + ((string?)t.Property("property") ?? "").Split('.').First()))
        {
            var members = group.ToArray();
            var path = (string?)members[0].Property("path") ?? "";
            var property = ((string?)members[0].Property("property") ?? "").Split('.').First();
            var label = property switch
            {
                "m_LocalPosition" => "Position",
                "m_LocalRotation" => "Rotation",
                "m_LocalScale" => "Scale",
                _ => property
            };
            rows.Add(((animationCollapsedTracks.Contains(group.Key) ? "> " : "v ") + (path.Length == 0 ? "<root>" : path) + " : " + label, group.Key, null, members));
            if (!animationCollapsedTracks.Contains(group.Key))
            foreach (var member in members)
                rows.Add((((string?)member.Property("property") ?? ""), group.Key, member, [member]));
        }
        ImGui.BeginChild("Animation tracks"u8, new float2(0, height));
        var start = ImGui.GetCursorScreenPos();
        var contentHeight = Math.Max(height, (rows.Count + 1) * rowHeight);
        ImGui.InvisibleButton("animation tracks canvas"u8, new float2(width - 16, contentHeight));
        var hovered = ImGui.IsItemHovered();
        var mouse = ImGui.GetIO().MousePos;
        var row = (int)MathF.Floor((mouse.Y - start.Y) / rowHeight) - 1;
        var clicked = hovered && ImGui.IsMouseClicked(ImGuiMouseButton.Left);
        draw = ImGui.GetWindowDrawList();
        draw.AddRectFilled(start, start + new float2(width, contentHeight), new ImColor8(31, 34, 40));
        draw.PushClipRect(start + new float2(labels, 0), start + new float2(width - 18, contentHeight), true);
        for (var frame = (int)MathF.Ceiling(animationPan * fps / step) * step; frame <= MathF.Ceiling((animationPan + span) * fps); frame += step)
            draw.AddLine(new(X(frame / fps), start.Y), new(X(frame / fps), start.Y + contentHeight), new ImColor8(48, 53, 61));
        draw.PopClipRect();
        draw.AddText(start + new float2(8, 5), text, "All Keys"u8);
        AssetNode? hit = null;
        AssetNode? hitTrack = null;
        for (var i = 0; i < rows.Count; i++)
        {
            var entry = rows[i];
            var track = entry.Track;
            var top = start.Y + (i + 1) * rowHeight;
            if (top + rowHeight < ImGui.GetWindowPos().Y || top > ImGui.GetWindowPos().Y + height + 40)
                continue;
            if (track != null && track == animationSelectedTrack)
                draw.AddRectFilled(new(start.X, top), new(start.X + width, top + rowHeight), new ImColor8(45, 69, 92));
            else if (track == null)
                draw.AddRectFilled(new(start.X, top), new(start.X + width, top + rowHeight), new ImColor8(42, 46, 53));
            draw.AddLine(new(start.X, top + rowHeight), new(start.X + width, top + rowHeight), line);
            draw.PushClipRect(new(start.X, top), new(start.X + labels - 6, top + rowHeight), true);
            draw.AddText(new(start.X + (track == null ? 8 : 26), top + 4), text, U8.Get(entry.Label)[..^1]);
            draw.PopClipRect();
            draw.PushClipRect(new(start.X + labels, top), new(start.X + width - 18, top + rowHeight), true);
            if (animationCurvesView && track?.Name == "curve")
            {
                var values = track.Children("key").Select(k => ReadFloat(k, "value", 0)).ToArray();
                var min = values.DefaultIfEmpty(0).Min();
                var max = values.DefaultIfEmpty(1).Max();
                var range = Math.Max(.001f, max - min);
                var sampled = AnimationTimelineData.Curve(track);
                var last = new float2(X(animationPan), top + rowHeight - 3 - (sampled.Sample(animationPan) - min) / range * (rowHeight - 6));
                for (var sample = 1; sample <= 100; sample++)
                {
                    var time = animationPan + span * sample / 100;
                    var p = new float2(X(time), top + rowHeight - 3 - (sampled.Sample(time) - min) / range * (rowHeight - 6));
                    draw.AddLine(last, p, accent, 1.5f);
                    last = p;
                }
            }
            foreach (var key in entry.Tracks.SelectMany(t => t.Children("key")))
            {
                var x = X(ReadFloat(key, "time", 0));
                if (x < start.X + labels - 6 || x > start.X + width)
                    continue;
                var center = new float2(x, top + rowHeight * .5f);
                var color = key == animationSelectedKey ? new ImColor8(255, 214, 106) : accent;
                draw.AddQuadFilled(center + new float2(0, -4), center + new float2(4, 0), center + new float2(0, 4), center + new float2(-4, 0), color);
                if (hovered && row == i && Math.Abs(mouse.X - x) < 7)
                {
                    hit = key;
                    hitTrack = key.Parent;
                }
                // Summary diamonds share the same time axis.
            }
            draw.PopClipRect();
        }
        draw.PushClipRect(new(start.X + labels, start.Y), new(start.X + width - 18, start.Y + contentHeight), true);
        foreach (var time in tracks.SelectMany(t => t.Children("key")).Select(k => ReadFloat(k, "time", 0)).Distinct())
        {
            var p = new float2(X(time), start.Y + rowHeight * .5f);
            draw.AddQuadFilled(p + new float2(0, -4), p + new float2(4, 0), p + new float2(0, 4), p + new float2(-4, 0), text);
        }
        draw.AddLine(new(head, start.Y), new(head, start.Y + contentHeight), animationRecording ? recording : accent, 1.5f);
        draw.PopClipRect();
        draw.AddLine(new(start.X + labels, start.Y), new(start.X + labels, start.Y + contentHeight), line);
        if (clicked)
        {
            if (hit != null)
            {
                animationSelectedKey = hit;
                animationSelectedTrack = hitTrack;
                animationDragOffset = ReadFloat(hit, "time", 0) - Time(mouse.X);
                animationDraggingKey = true;
                animationKeyDragChanged = false;
                animationPlayhead = ReadFloat(hit, "time", 0);
                animationPreview = true;
                animationPlaying = false;
            }
            else if (row >= 0 && row < rows.Count)
            {
                var entry = rows[row];
                animationSelectedTrack = entry.Track ?? entry.Tracks[0];
                animationSelectedKey = null;
                if (mouse.X < start.X + labels && entry.Track == null)
                {
                    if (!animationCollapsedTracks.Add(entry.Group))
                        animationCollapsedTracks.Remove(entry.Group);
                }
                if (mouse.X >= start.X + labels)
                {
                    AnimationSeek(Time(mouse.X), clip);
                    if (ImGui.IsMouseDoubleClicked(ImGuiMouseButton.Left) && entry.Track != null)
                        AddTimelineKey(entry.Track, animationPlayhead, clip);
                }
            }
            else if (mouse.X >= start.X + labels)
                AnimationSeek(Time(mouse.X), clip);
        }
        if (animationDraggingKey && animationSelectedKey?.Parent != null && ImGui.GetIO().MouseDown[0])
        {
            var time = AnimationTime(Time(mouse.X) + animationDragOffset, clip);
            if (Math.Abs(time - ReadFloat(animationSelectedKey, "time", 0)) > .000001f)
            {
                if (!animationKeyDragChanged)
                {
                    AnimationCheckpoint();
                    animationKeyDragChanged = true;
                }
                AnimationTimelineData.MoveKey(animationSelectedKey, time, fps, duration, animationSnap);
                animationPlayhead = ReadFloat(animationSelectedKey, "time", 0);
                animationEditorDirty = true;
            }
        }
        if (!ImGui.GetIO().MouseDown[0])
            animationDraggingKey = false;
        var io = ImGui.GetIO();
        var overTimeAxis = mouse.X >= origin.X + labels && mouse.X <= origin.X + width;
        if ((rulerHovered || hovered) && overTimeAxis && io.MouseWheel != 0 && (io.KeyCtrl || rulerHovered))
        {
            var fraction = (mouse.X - origin.X - labels) / timelineWidth;
            var timeAtMouse = animationPan + fraction * span;
            animationZoom = Math.Clamp(animationZoom * MathF.Pow(1.2f, io.MouseWheel), 1, 20);
            var zoomedSpan = duration / animationZoom;
            animationPan = Math.Clamp(timeAtMouse - fraction * zoomedSpan, 0, Math.Max(0, duration - zoomedSpan));
            io.MouseWheel = 0;
        }
        var panHovered = rulerHovered || hovered;
        if (!io.MouseDown[1])
            animationPanning = false;
        else if (!animationPanning && panHovered && ImGui.IsMouseClicked(ImGuiMouseButton.Right))
            animationPanning = true;
        if (animationPanning && io.MouseDown[1])
        {
            animationPan = Math.Clamp(animationPan - io.MouseDelta.X / timelineWidth * span, 0, Math.Max(0, duration - span));
            if (hovered)
                ImGui.SetScrollY(Math.Max(0, ImGui.GetScrollY() - io.MouseDelta.Y));
        }
        ImGui.EndChild();
    }
    private void DrawAnimationKeyInspector(AssetNode clip, float duration, float fps)
    {
        if (animationSelectedKey is not { Parent: not null } key)
        {
            ImGui.TextDisabled("Select a diamond to edit it. Drag to move; double-click a track to add a key."u8);
            return;
        }
        var time = ReadFloat(key, "time", 0);
        ImGui.SetNextItemWidth(110);
        if (ImGui.DragFloat("Time"u8, ref time, 1 / fps, 0, duration, "%.3fs"u8, ImGuiSliderFlags.AlwaysClamp))
        {
            AnimationCheckpoint();
            AnimationTimelineData.MoveKey(key, time, fps, duration, animationSnap);
            animationPlayhead = ReadFloat(key, "time", 0);
        }
        ImGui.SameLine();
        if (key.Parent?.Name == "curve")
        {
            var value = ReadFloat(key, "value", 0);
            ImGui.SetNextItemWidth(110);
            if (ImGui.DragFloat("Value"u8, ref value, .01f))
            {
                AnimationCheckpoint();
                if (animationRecording && animationSelectedTrack is { } track)
                    animationSelectedKey = AnimationTimelineData.SetKey(track, animationPlayhead, value, fps, duration);
                else
                    key.SetProperty("value", AnimationTimelineData.Text(value));
                animationPreview = true;
            }
            var incoming = ReadFloat(key, "in", 0);
            var outgoing = ReadFloat(key, "out", 0);
            ImGui.SetNextItemWidth(85);
            if (ImGui.DragFloat("In tangent"u8, ref incoming, .05f))
            {
                AnimationCheckpoint();
                key.SetProperty("in", AnimationTimelineData.Text(incoming));
            }
            ImGui.SameLine();
            ImGui.SetNextItemWidth(85);
            if (ImGui.DragFloat("Out tangent"u8, ref outgoing, .05f))
            {
                AnimationCheckpoint();
                key.SetProperty("out", AnimationTimelineData.Text(outgoing));
            }
        }
        else
        {
            var reference = (string?)key.Property("ref") ?? "";
            var assetType = AnimationObjectReferenceType(key);
            if (assetType != null)
            {
                var referenceField = new AssetNode("field", new AssetProperty("name", "reference"), new AssetProperty("kind", "ObjectReference"),
                    new AssetProperty("assetType", assetType), new AssetProperty("ref", reference));
                FieldLabel(FieldName(assetType.Split('.').Last()), referenceField, paste: copy =>
                {
                    AnimationCheckpoint();
                    key.SetProperty("ref", copy.Data.Property("ref")?.Value ?? "");
                    animationEditorDirty = true;
                });
                ReferenceControl(reference, value => { AnimationCheckpoint(); key.SetProperty("ref", value); animationEditorDirty = true; }, assetType);
            }
            else
            {
                var buffer = EditorBuffer("animation-key-reference", reference.AsSpan());
                ImGui.SetNextItemWidth(250);
                if (ImGui.InputText("Object reference"u8, buffer))
                {
                    AnimationCheckpoint();
                    key.SetProperty("ref", buffer.ToString());
                }
            }
        }
    }
    private static string? AnimationObjectReferenceType(AssetNode key)
    {
        var property = (string?)key.Ancestors("objectCurve").FirstOrDefault()?.Property("property");
        return property switch
        {
            "m_Sprite" or "sprite" => "Engine.Sprite",
            _ when property?.StartsWith("m_Materials.Array.data[", StringComparison.Ordinal) == true => "Engine.Material",
            _ => null
        };
    }
    private void ApplyAnimationTimelinePreview()
    {
        var sceneAnimatorsOnly = play == null && !(animationEditorOpen && animationPreview && animationEditorXml != null && animationTarget != null)
            && !(controllerEditorOpen && animatorPreviewPlayback != null && animatorPreviewTarget != null) && SceneAnimatorsActive;
        if (!sceneAnimatorsOnly)
            scenePoseSignature = null;
        // Held poses alone are rebuilt only when something changed; copying a large level every frame is not free.
        else if (!SceneAnimatorsChanged())
            return;
        var hierarchy = BuildAnimationPreviewHierarchy();
        if (hierarchy != null)
            viewport?.UpdateRuntimeScene(hierarchy);
        else
            viewport?.ClearRuntimeScene();
    }
    private AssetNode? BuildAnimationPreviewHierarchy()
    {
        if (play != null)
            return null;
        var clipPreview = animationEditorOpen && animationPreview && animationEditorXml != null && animationTarget != null;
        var controllerPreview = controllerEditorOpen && animatorPreviewPlayback != null && animatorPreviewTarget != null;
        if (!clipPreview && !controllerPreview)
        {
            // The scene view's Animate toggle plays every Animator.
            if (!SceneAnimatorsActive)
                return null;
            var animated = new AssetNode(document.Scene.Root);
            ApplySceneAnimators(animated);
            return animated;
        }
        var hierarchy = new AssetNode(document.Scene.Root);
        var target = clipPreview ? animationTarget : animatorPreviewTarget;
        var root = hierarchy.Descendants("entity").FirstOrDefault(e => (string?)e.Property("id") == target);
        if (root == null)
            return null;
        if (clipPreview)
            AnimationTimelineData.ApplyTransforms(animationEditorXml!, root, animationPlayhead);
        else
            AnimationPreviewData.ApplyController(animatorPreviewPlayback!, root);
        return hierarchy;
    }
    private AssetNode AnimationInspectorTransform(AssetNode transform)
    {
        if (play != null)
            return transform;
        var clipPreview = animationEditorOpen && animationPreview && animationEditorXml != null;
        var controllerPreview = controllerEditorOpen && animatorPreviewPlayback != null;
        if (!clipPreview && !controllerPreview)
            return transform;
        var id = clipPreview ? animationTarget : animatorPreviewTarget;
        var root = document.Scene.Entities.FirstOrDefault(e => (string?)e.Property("id") == id);
        if (root == null || transform.Parent is not { } entity || !entity.AncestorsAndSelf().Contains(root))
            return transform;
        var sampled = new AssetNode(root);
        if (clipPreview)
            AnimationTimelineData.ApplyTransforms(animationEditorXml!, sampled, animationPlayhead);
        else
            AnimationPreviewData.ApplyController(animatorPreviewPlayback!, sampled);
        return sampled.DescendantsAndSelf("entity").FirstOrDefault(e => (string?)e.Property("id") == (string?)entity.Property("id"))?.Child("transform") ?? transform;
    }
    private void CaptureAnimationRecording(AssetNode before)
    {
        if (!animationEditorOpen || !animationRecording || animationEditorXml == null || animationTarget == null || play != null)
            return;
        var original = before.Descendants("entity").FirstOrDefault(e => (string?)e.Property("id") == animationTarget);
        var current = document.Scene.Entities.FirstOrDefault(e => (string?)e.Property("id") == animationTarget);
        if (original == null || current == null)
            return;
        var oldClip = new AssetNode(animationEditorXml);
        if (AnimationTimelineData.RecordTransforms(animationEditorXml, original, current, animationPlayhead) == 0)
            return;
        animationUndo.Push(oldClip);
        animationRedo.Clear();
        animationEditorDirty = true;
        animationPreview = true;
        foreach (var node in current.DescendantsAndSelf("entity"))
        {
            var id = (string?)node.Property("id");
            var prior = original.DescendantsAndSelf("entity").FirstOrDefault(e => (string?)e.Property("id") == id);
            if (prior?.Child("transform") is { } source && node.Child("transform") is { } target)
                target.ReplaceProperties(source.Properties());
        }
        Rebuild(current);
    }
}
