using System.Globalization;
using System.Text.RegularExpressions;
using BrutalForge.Runtime.Documents;
using Brutal.ImGuiApi;
using Brutal.Numerics;
using Brutal.Strings;
using BrutalForge.Runtime.Projects;
using BrutalForge.Runtime.Text;

namespace BrutalForge.Editor;

public sealed partial class EditorApp
{
    private string? animationEditorPath, controllerEditorPath;
    private AssetNode? animationEditorXml, controllerEditorXml;
    private bool animationEditorOpen, controllerEditorOpen, animationEditorDirty, controllerEditorDirty;
    private bool animationEditorRestoreAttempted, controllerEditorRestoreAttempted;
    private readonly HashSet<string> animationScopeClipIds = new(StringComparer.Ordinal);
    private DateTime animationEditorStamp, controllerEditorStamp;
    private float animationPlayhead;
    private int animationCurveSelection;
    private StateGraphCanvas nativeAnimatorGraph = new();
    private string? nativeAnimatorTransitionSelection, controllerTransitionSelection;
    private readonly Dictionary<string, StateGraphCanvas> controllerGraphCanvases = new(StringComparer.OrdinalIgnoreCase);
    private readonly ImInputString controllerFileName = new(256);
    private readonly Dictionary<string, ImInputString> animationEditorBuffers = [];
    private readonly List<string> animationEventFunctions = [];
    private bool animationEventCatalogDirty = true;

    private static readonly Regex AnimationEventMethod = new(
        @"\[\s*AnimationEvent(?:Attribute)?(?:\s*\(\s*""(?<function>[^""]*)""\s*\))?\s*\]\s*(?:(?:public|private|protected|internal|static|virtual|override|async|sealed|new|extern|unsafe)\s+)*(?:[A-Za-z_][\w.<>,?\[\]:]*\s+)+(?<method>[A-Za-z_]\w*)\s*\((?<arguments>[^)]*)\)",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private void OpenAnimationEditor(string path)
    {
        RequireWritable(path);
        if (animationEditorDirty)
            SaveAnimationEditor();
        FlushContentAsset();
        var fullPath = Path.GetFullPath(path);
        var xml = GameProject.ReadDocument(fullPath);
        if (xml.Name != "animation")
            throw new InvalidDataException("The selected asset is not an animation clip.");
        animationEditorPath = fullPath;
        animationEditorXml = xml;
        animationEditorStamp = File.GetLastWriteTimeUtc(fullPath);
        animationEditorDirty = false;
        animationPlayhead = 0;
        animationEditorOpen = true;
        ResetAnimationTimeline();
        RefreshAnimationEventFunctions();
        animationFollowedSelection = (string?)SelectedAnimationRoot()?.Property("id");
    }

    private void OpenControllerEditor(string path)
    {
        RequireWritable(path);
        if (controllerEditorDirty)
            SaveControllerEditor();
        FlushContentAsset();
        var fullPath = Path.GetFullPath(path);
        var xml = GameProject.ReadDocument(fullPath);
        if (xml.Name != "animationController" && xml.Name != "animationOverrideController" && xml.Name != "data")
            throw new InvalidDataException("The selected asset is not an animation controller.");
        controllerEditorPath = fullPath;
        controllerEditorXml = xml;
        controllerEditorStamp = File.GetLastWriteTimeUtc(fullPath);
        controllerEditorDirty = false;
        controllerEditorOpen = true;
        controllerSubAssets.Clear();
        controllerGraphSelection = null;
        controllerTransitionSelection = null;
        controllerGraphCanvases.Clear();
        nativeAnimatorGraph = new()
        {
            Pan = new(20, 15)
        };
        nativeAnimatorTransitionSelection = null;
        animationEditorBuffers.Clear();
        StopAnimatorPreview();
        controllerFollowedSelection = (string?)SelectedAnimationRoot()?.Property("id");
        if (controllerFollowSelection)
            animatorPreviewTarget = controllerFollowedSelection;
        controllerFileName.SetValue(ReadOnlySpan<char>.Empty);
    }

    private void OpenSelectedAnimation()
    {
        EnsureContentIndex();
        if (!contentIndexReady)
            return;
        if (SelectedAnimationClips().Select(FindContentReference).FirstOrDefault(c => c != null) is { } bound)
        {
            OpenAnimationEditor(ContentFullPath(bound));
            return;
        }
        var selected = FindContentReference(contentSelection ?? "");
        var entry = (selected?.Type == "Engine.AnimationClip" ? selected : null) ?? contentEntries.FirstOrDefault(candidate => candidate.Type == "Engine.AnimationClip")
            ?? throw new FileNotFoundException("No animation clips are available in the Content Browser.");
        OpenAnimationEditor(ContentFullPath(entry));
    }

    private void OpenSelectedController()
    {
        EnsureContentIndex();
        if (!contentIndexReady)
            return;
        if (SelectedAnimationRoot() is { } root && FindContentReference(EntityController(root)) is { } bound)
        {
            OpenControllerEditor(ContentFullPath(bound));
            return;
        }
        var selected = FindContentReference(contentSelection ?? "");
        var entry = (selected != null && AnimatorControllerData.IsAsset(selected.Type, selected.Name) ? selected : null)
            ?? contentEntries.FirstOrDefault(candidate => AnimatorControllerData.IsAsset(candidate.Type, candidate.Name))
            ?? throw new FileNotFoundException("No animation controllers are available in the Content Browser.");
        OpenControllerEditor(ContentFullPath(entry));
    }

    private void SaveAnimationEditor()
    {
        if (animationEditorPath == null || animationEditorXml == null || !animationEditorDirty)
            return;
        FlushContentAsset();
        SaveContentXml(animationEditorPath, animationEditorXml);
        animationEditorStamp = File.GetLastWriteTimeUtc(animationEditorPath);
        animationEditorDirty = false;
        ReloadInspectedContent(animationEditorPath);
        status = "Saved animation clip.";
        AddConsoleMessage(status, ConsoleSeverity.Info);
    }

    private void SaveControllerEditor()
    {
        if (controllerEditorPath == null || controllerEditorXml == null || !controllerEditorDirty)
            return;
        ValidateAnimationController(controllerEditorXml);
        AnimatorControllerData.ValidateOverrides(controllerEditorXml);
        ValidateControllerLinks();
        if (File.GetLastWriteTimeUtc(controllerEditorPath) != controllerEditorStamp)
            throw new IOException("Controller changed in another window. Revert before saving.");
        foreach (var (reference, child) in controllerSubAssets.Where(pair => pair.Value.Dirty))
            if (File.GetLastWriteTimeUtc(child.Path) != controllerSubAssetStamps[reference])
                throw new IOException("Controller subasset changed in another window. Revert before saving.");
        FlushContentAsset();
        foreach (var (reference, child) in controllerSubAssets.Where(pair => pair.Value.Dirty))
        {
            child.Save();
            controllerSubAssetStamps[reference] = File.GetLastWriteTimeUtc(child.Path);
        }
        SaveContentXml(controllerEditorPath, controllerEditorXml);
        controllerEditorStamp = File.GetLastWriteTimeUtc(controllerEditorPath);
        controllerEditorDirty = false;
        ReloadInspectedContent(controllerEditorPath);
        status = "Saved animation controller.";
        AddConsoleMessage(status, ConsoleSeverity.Info);
    }

    private void RevertAnimationEditor(string path)
    {
        FlushContentAsset();
        var xml = GameProject.ReadDocument(path);
        if (xml.Name != "animation")
            throw new InvalidDataException("The selected asset is not an animation clip.");
        animationEditorXml = xml;
        animationEditorStamp = File.GetLastWriteTimeUtc(path);
        animationEditorDirty = false;
        animationPlayhead = 0;
        animationEditorBuffers.Clear();
        ResetAnimationTimeline();
    }

    private void RevertControllerEditor(string path)
    {
        StopAnimatorPreview();
        FlushContentAsset();
        var xml = GameProject.ReadDocument(path);
        if (xml.Name != "animationController" && xml.Name != "animationOverrideController" && xml.Name != "data")
            throw new InvalidDataException("The selected asset is not an animation controller.");
        controllerEditorXml = xml;
        controllerEditorStamp = File.GetLastWriteTimeUtc(path);
        controllerEditorDirty = false;
        controllerSubAssets.Clear();
        controllerGraphSelection = null;
        animationEditorBuffers.Clear();
    }

    private void ReloadInspectedContent(string path)
    {
        if (contentDocument == null || !string.Equals(contentDocument.Path, path, StringComparison.OrdinalIgnoreCase))
            return;
        contentDocument = new(path);
        contentFileStamp = File.GetLastWriteTimeUtc(path);
        buffers.Clear();
    }

    private void RefreshAnimationEventFunctions()
    {
        if (!contentIndexReady)
        {
            animationEventCatalogDirty = true;
            return;
        }
        animationEventFunctions.Clear();
        foreach (var entry in contentEntries.Where(entry => entry.Type == "Engine.AnimationClip"))
        {
            var path = ContentFullPath(entry);
            if (!File.Exists(path))
                continue;
            var xml = GameProject.ReadDocument(path);
            foreach (var animationEvent in xml.Children("event"))
                if (animationEvent.Property("function") is { Value.Length: > 0 } function)
                    animationEventFunctions.Add(function.Value);
        }
        foreach (var path in EnumerateAnimationSourceFiles(project.Root))
        {
            var source = File.ReadAllText(path);
            foreach (Match match in AnimationEventMethod.Matches(source))
            {
                var function = match.Groups["function"].Value;
                if (function.Length == 0)
                    function = match.Groups["method"].Value;
                if (function.Length > 0)
                    animationEventFunctions.Add(function);
            }
        }
        RefreshEventFunctions();
        animationEventFunctions.AddRange(eventFunctionSources.Select(f => f.Id));
        animationEventFunctions.Sort(StringComparer.OrdinalIgnoreCase);
        for (var index = animationEventFunctions.Count - 1; index > 0; index--)
            if (string.Equals(animationEventFunctions[index], animationEventFunctions[index - 1], StringComparison.OrdinalIgnoreCase))
                animationEventFunctions.RemoveAt(index);
        animationEventCatalogDirty = false;
    }

    private static IEnumerable<string> EnumerateAnimationSourceFiles(string root)
    {
        var ignored = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { ".git", ".vs", "Assets", "Engine", "Tools", "bin", "obj", "packages", "Native" };
        var pending = new Stack<string>();
        pending.Push(root);
        while (pending.TryPop(out var directory))
        {
            foreach (var child in Directory.EnumerateDirectories(directory))
                if (!ignored.Contains(Path.GetFileName(child)) && !Path.GetFileName(child).StartsWith('.'))
                    pending.Push(child);
            foreach (var file in Directory.EnumerateFiles(directory, "*.cs"))
                yield return file;
        }
    }

    private void DrawAnimationEditors()
    {
        if (!animationEditorOpen)
            animationEditorRestoreAttempted = false;
        if (!controllerEditorOpen)
            controllerEditorRestoreAttempted = false;
        if (!animationEditorOpen && !controllerEditorOpen)
            return;
        EnsureContentIndex();
        if (animationEditorOpen && !animationEditorRestoreAttempted && animationEditorXml == null && animationEditorPath is { } animationPath)
        {
            animationEditorRestoreAttempted = true;
            Try(() => OpenAnimationEditor(animationPath));
        }
        if (controllerEditorOpen && !controllerEditorRestoreAttempted && controllerEditorXml == null && controllerEditorPath is { } controllerPath)
        {
            controllerEditorRestoreAttempted = true;
            Try(() => OpenControllerEditor(controllerPath));
        }
        if (contentIndexReady && animationEventCatalogDirty)
            Try(RefreshAnimationEventFunctions);
        FollowAnimationSelection();
        if (!controllerEditorOpen || play != null)
            StopAnimatorPreview();
        DrawAnimationEditor();
        DrawControllerEditor();
    }

    private void DrawAnimationEditor()
    {
        if (!animationEditorOpen)
        {
            animationTimelineFocused = false;
            animationPlaying = animationRecording = animationPanning = false;
            return;
        }
        ImGui.SetNextWindowSize(new float2(1050, 620), ImGuiCond.FirstUseEver);
        if (!ImGui.Begin("Animation"u8, ref animationEditorOpen))
        {
            ImGui.End();
            if (!animationEditorOpen && animationEditorDirty)
                Try(SaveAnimationEditor);
            return;
        }
        if (SelectedAnimationRoot() is { } animationRoot)
        {
            animationScopeClipIds.Clear();
            animationScopeClipIds.UnionWith(SelectedAnimationClips());
        }
        var clips = contentEntries.Where(entry => entry.Type == "Engine.AnimationClip"
            && animationScopeClipIds.Contains(entry.Id ?? entry.Path)).ToArray();
        if (clips.Length == 0)
            ImGui.TextDisabled(contentIndexReady ? "No animation clips are assigned to the selected object's Animator."u8 : "Indexing animation assets..."u8);
        else
        {
            if (animationEditorPath == null)
                Try(OpenSelectedAnimation);
            var current = clips.FirstOrDefault(entry => string.Equals(ContentFullPath(entry), animationEditorPath, StringComparison.OrdinalIgnoreCase));
            ImGui.SetNextItemWidth(-1);
            if (ImGui.BeginCombo("##animation-asset"u8, U8.Get(current?.Name ?? "Select animation")))
            {
                foreach (var clip in clips)
                {
                    var selected = ReferenceEquals(current, clip);
                    if (ImGui.Selectable(U8.Get(clip.Name + "##" + clip.Path), selected))
                        Try(() => OpenAnimationEditor(ContentFullPath(clip)));
                }
                ImGui.EndCombo();
            }
            if (animationEditorPath != null && File.Exists(animationEditorPath) && !animationEditorDirty
                && File.GetLastWriteTimeUtc(animationEditorPath) != animationEditorStamp)
                Try(() => OpenAnimationEditor(animationEditorPath));
            if (animationEditorXml is { } xml && animationEditorPath is { } path)
            {
                ImGui.TextDisabled(U8.Get(Path.GetRelativePath(project.AssetRoot, path).Replace('\\', '/')));
                DrawAnimationTimelineEditor(xml, path);
            }
        }
        ImGui.End();
        if (!animationEditorOpen && animationEditorDirty)
            Try(SaveAnimationEditor);
    }

    private void DrawAnimationEvents(AssetNode xml, float duration)
    {
        ImGui.SeparatorText("Animation Events"u8);
        ImGui.TextDisabled("Event assets are shared with UI buttons. Playback dispatches events through EventDispatcher; scrubbing and editor previews do not execute gameplay."u8);
        if (ImGui.Button("Add Event"u8))
        {
            var function = animationEventFunctions.FirstOrDefault() ?? "NewEvent";
            xml.Add(new AssetNode("event", new AssetProperty("time", animationPlayhead.ToString("R", CultureInfo.InvariantCulture)),
                new AssetProperty("function", function), new AssetProperty("float", "0"), new AssetProperty("int", "0"),
                new AssetProperty("string", ""), new AssetProperty("ref", ""), new AssetProperty("mode", "Event"), new AssetProperty("asset", "")));
            animationEditorDirty = true;
        }
        ImGui.SameLine();
        if (ImGui.SmallButton("Refresh event list"u8))
            Try(RefreshAnimationEventFunctions);
        var events = xml.Children("event").OrderBy(e => ReadFloat(e, "time", 0)).ToArray();
        AssetNode? remove = null;
        for (var index = 0; index < events.Length; index++)
        {
            var item = events[index];
            ImGui.PushID(index);
            ImGui.Separator();
            ImGui.Text(U8.Get($"Event {index + 1}"));
            var time = ReadFloat(item, "time", 0);
            FieldLabel("Time");
            if (ImGui.DragFloat("##event-time"u8, ref time, .01f, 0, Math.Max(duration, .01f), flags: ImGuiSliderFlags.AlwaysClamp))
            {
                item.SetProperty("time", time.ToString("R", CultureInfo.InvariantCulture));
                animationEditorDirty = true;
            }
            var mode = (string?)item.Property("mode") ?? "Function";
            FieldLabel("Connection");
            if (ImGui.BeginCombo("##animation-event-mode"u8, U8.Get(mode == "Event" ? "Event Asset" : "Function")))
            {
                foreach (var candidate in new[] { "Event", "Function" })
                if (ImGui.Selectable(U8.Get(candidate), mode == candidate))
                {
                    mode = candidate;
                    item.SetProperty("mode", mode);
                    animationEditorDirty = true;
                }
                ImGui.EndCombo();
            }
            if (mode == "Event")
            {
                FieldLabel("Event Asset");
                EventAssetPicker((string?)item.Property("asset") ?? "", value => { item.SetProperty("asset", value); animationEditorDirty = true; });
            }
            else
            {
                var targetBuffer = EditorBuffer($"event-{index}-target", ((string?)item.Property("target") ?? "").AsSpan());
                FieldLabel("Target (empty = animator)");
                if (ImGui.InputText("##event-target"u8, targetBuffer))
                {
                    item.SetProperty("target", targetBuffer.ToString());
                    animationEditorDirty = true;
                }
                var function = (string?)item.Property("function") ?? "";
                FieldLabel("Function");
                if (ImGui.BeginCombo("##event-function"u8, U8.Get(function.Length == 0 ? "Select or type a function" : function)))
                {
                    foreach (var candidate in animationEventFunctions)
                        if (ImGui.Selectable(U8.Get(candidate), candidate == function))
                        {
                            function = candidate;
                            item.SetProperty("function", candidate);
                            EditorBuffer($"event-{index}-function", candidate.AsSpan()).SetValue(candidate.AsSpan());
                            animationEditorDirty = true;
                        }
                    ImGui.EndCombo();
                }
                var functionBuffer = EditorBuffer($"event-{index}-function", function.AsSpan());
                if (ImGui.InputText("##event-function-name"u8, functionBuffer))
                {
                    item.SetProperty("function", functionBuffer.ToString());
                    animationEditorDirty = true;
                }
            }
            var floatValue = ReadFloat(item, "float", 0);
            FieldLabel("Float");
            if (ImGui.DragFloat("##event-float"u8, ref floatValue, .01f))
            {
                item.SetProperty("float", floatValue.ToString("R", CultureInfo.InvariantCulture));
                animationEditorDirty = true;
            }
            var intValue = (int?)item.Property("int") ?? 0;
            FieldLabel("Integer");
            if (ImGui.InputInt("##event-int"u8, ref intValue))
            {
                item.SetProperty("int", intValue.ToString(CultureInfo.InvariantCulture));
                animationEditorDirty = true;
            }
            var boolValue = (bool?)item.Property("bool") ?? false;
            FieldLabel("Boolean");
            if (ImGui.Checkbox("##event-bool"u8, ref boolValue))
            {
                item.SetProperty("bool", boolValue);
                animationEditorDirty = true;
            }
            var stringBuffer = EditorBuffer($"event-{index}-string", ((string?)item.Property("string") ?? "").AsSpan());
            FieldLabel("String");
            if (ImGui.InputText("##event-string"u8, stringBuffer))
            {
                item.SetProperty("string", stringBuffer.ToString());
                animationEditorDirty = true;
            }
            var referenceBuffer = EditorBuffer($"event-{index}-reference", ((string?)item.Property("ref") ?? "").AsSpan());
            FieldLabel("Object reference");
            if (ImGui.InputText("##event-reference"u8, referenceBuffer))
            {
                item.SetProperty("ref", referenceBuffer.ToString());
                animationEditorDirty = true;
            }
            if (ImGui.SmallButton("Remove Event"u8))
                remove = item;
            ImGui.PopID();
        }
        if (remove != null)
        {
            remove.Remove();
            animationEditorDirty = true;
        }
    }

    private void DrawAnimationCurves(AssetNode xml, float duration)
    {
        ImGui.SeparatorText("Curves"u8);
        var curves = xml.Children("curve").ToArray();
        if (curves.Length == 0)
        {
            ImGui.TextDisabled("This clip has no numeric curves."u8);
            return;
        }
        animationCurveSelection = Math.Clamp(animationCurveSelection, 0, curves.Length - 1);
        var curve = curves[animationCurveSelection];
        var label = (((string?)curve.Property("path") ?? "<root>") + " / " + ((string?)curve.Property("property") ?? "value"));
        if (ImGui.BeginCombo("##animation-curve"u8, U8.Get(label)))
        {
            for (var index = 0; index < curves.Length; index++)
            {
                var candidate = curves[index];
                var candidateLabel = (((string?)candidate.Property("path") ?? "<root>") + " / " + ((string?)candidate.Property("property") ?? "value"));
                if (ImGui.Selectable(U8.Get(candidateLabel + "##" + index), index == animationCurveSelection))
                    animationCurveSelection = index;
            }
            ImGui.EndCombo();
        }
        if (ImGui.Button("Add Key at Playhead"u8))
        {
            var prior = curve.Children("key").OrderBy(key => ReadFloat(key, "time", 0)).LastOrDefault(key => ReadFloat(key, "time", 0) <= animationPlayhead);
            curve.Add(new AssetNode("key", new AssetProperty("time", animationPlayhead.ToString("R", CultureInfo.InvariantCulture)),
                new AssetProperty("value", ReadFloat(prior ?? curve.Children("key").FirstOrDefault() ?? new AssetNode("key"), "value", 0).ToString("R", CultureInfo.InvariantCulture)),
                new AssetProperty("in", "0"), new AssetProperty("out", "0"), new AssetProperty("inWeight", "0.333333343"),
                new AssetProperty("outWeight", "0.333333343"), new AssetProperty("weightedMode", "0")));
            SortAnimationKeys(curve);
            animationEditorDirty = true;
        }
        var keys = curve.Children("key").ToArray();
        AssetNode? remove = null;
        for (var index = 0; index < keys.Length; index++)
        {
            var key = keys[index];
            ImGui.PushID(index);
            var time = ReadFloat(key, "time", 0);
            FieldLabel("Key time");
            if (ImGui.DragFloat("##key-time"u8, ref time, .01f, 0, Math.Max(duration, .01f), flags: ImGuiSliderFlags.AlwaysClamp))
            {
                key.SetProperty("time", time.ToString("R", CultureInfo.InvariantCulture));
                SortAnimationKeys(curve);
                animationEditorDirty = true;
            }
            var value = ReadFloat(key, "value", 0);
            FieldLabel("Value");
            if (ImGui.DragFloat("##key-value"u8, ref value, .01f))
            {
                key.SetProperty("value", value.ToString("R", CultureInfo.InvariantCulture));
                animationEditorDirty = true;
            }
            var incoming = ReadFloat(key, "in", 0);
            FieldLabel("In tangent");
            if (ImGui.DragFloat("##key-in"u8, ref incoming, .01f))
            {
                key.SetProperty("in", incoming.ToString("R", CultureInfo.InvariantCulture));
                animationEditorDirty = true;
            }
            var outgoing = ReadFloat(key, "out", 0);
            FieldLabel("Out tangent");
            if (ImGui.DragFloat("##key-out"u8, ref outgoing, .01f))
            {
                key.SetProperty("out", outgoing.ToString("R", CultureInfo.InvariantCulture));
                animationEditorDirty = true;
            }
            if (ImGui.SmallButton("Remove Key"u8))
            {
                remove = key;
                animationEditorDirty = true;
            }
            ImGui.PopID();
        }
        if (remove != null)
            remove.Remove();
    }

    private static void SortAnimationKeys(AssetNode curve)
    {
        var ordered = curve.Children("key").OrderBy(key => ReadFloat(key, "time", 0)).ToArray();
        foreach (var key in ordered)
            key.Remove();
        curve.Add(ordered);
    }

    private void DrawControllerEditor()
    {
        if (!controllerEditorOpen)
            return;
        if (!ImGui.Begin("Animation Controller"u8, ref controllerEditorOpen))
        {
            ImGui.End();
            if (!controllerEditorOpen && controllerEditorDirty)
                Try(SaveControllerEditor);
            return;
        }
        var controllers = contentEntries.Where(entry => AnimatorControllerData.IsAsset(entry.Type, entry.Name)).ToArray();
        if (controllerEditorPath == null && controllers.Length > 0)
            Try(OpenSelectedController);
        var current = controllers.FirstOrDefault(entry => string.Equals(ContentFullPath(entry), controllerEditorPath, StringComparison.OrdinalIgnoreCase));
        ImGui.SetNextItemWidth(-1);
        if (ImGui.BeginCombo("##controller-asset"u8, U8.Get(current?.Name ?? "Select or create controller")))
        {
            foreach (var asset in controllers)
            {
                if (ImGui.Selectable(U8.Get(asset.Name + "##" + asset.Path), ReferenceEquals(current, asset)))
                    Try(() => OpenControllerEditor(ContentFullPath(asset)));
            }
            ImGui.EndCombo();
        }
        ImGui.SetNextItemWidth(220);
        ImGui.InputTextWithHint("##new-controller-name"u8, "New controller name"u8, controllerFileName);
        ImGui.SameLine();
        if (ImGui.Button("Create"u8))
            Try(CreateAnimationController);
        ImGui.SameLine();
        if (ImGui.Button("Create Override From Current"u8))
            Try(CreateOverrideController);
        if (controllerEditorPath != null && File.Exists(controllerEditorPath) && !controllerEditorDirty
            && File.GetLastWriteTimeUtc(controllerEditorPath) != controllerEditorStamp)
            Try(() => OpenControllerEditor(controllerEditorPath));
        if (controllerEditorXml is { } xml && controllerEditorPath is { } path)
        {
            ImGui.TextDisabled(U8.Get(Path.GetRelativePath(project.AssetRoot, path).Replace('\\', '/')));
            DrawAnimatorPreview();
            if (AnimatorControllerData.IsOverride(xml))
                DrawOverrideController(xml);
            else if (xml.Name == "animationController")
                DrawNativeAnimationController(xml);
            else if (HasImportedClipList(xml))
                DrawImportedAnimationController(xml);
            else
                DrawImportedControllerGraph(xml);
            ImGui.Separator();
            if (ImGui.Button(controllerEditorDirty ? "Save *"u8 : "Save"u8))
                Try(SaveControllerEditor);
            ImGui.SameLine();
            if (ImGui.Button("Revert"u8))
                Try(() => RevertControllerEditor(path));
            ImGui.SameLine();
            if (ImGui.Button("Ping Asset"u8))
                RevealContentReference(Path.GetRelativePath(project.AssetRoot, path).Replace('\\', '/'));
        }
        ImGui.End();
        if (!controllerEditorOpen && controllerEditorDirty)
            Try(SaveControllerEditor);
    }

    private void CreateAnimationController()
    {
        var name = controllerFileName.ToString().Trim();
        if (name.Length == 0 || name is "." or ".." || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || name.Contains('/') || name.Contains('\\'))
            throw new InvalidDataException("Enter a valid controller name.");
        var folder = Path.Combine(project.AssetRoot, contentFolder.Length > 0 ? contentFolder : "Animations");
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, name + ".controller.json");
        if (File.Exists(path))
            throw new IOException("An animation controller with that name already exists.");
        var xml = new AssetNode("animationController", new AssetProperty("version", "1"), new AssetProperty("name", name), new AssetProperty("defaultState", ""),
            new AssetNode("states"), new AssetNode("transitions"));
        SaveContentXml(path, xml);
        var catalogPath = BrutalForge.Runtime.Assets.GameAssetCatalog.CatalogFilePath(project.AssetRoot);
        var catalog = File.Exists(catalogPath) ? GameProject.ReadDocument(catalogPath) : new AssetNode("assets", new AssetProperty("version", 1));
        catalog.Add(new AssetNode("asset", new AssetProperty("id", "animator-controller-" + Guid.NewGuid().ToString("N")), new AssetProperty("name", name), new AssetProperty("type", "Engine.AnimatorController"), new AssetProperty("path", Path.GetRelativePath(project.AssetRoot, path).Replace('\\', '/'))));
        SaveContentXml(catalogPath, catalog);
        controllerFileName.SetValue(ReadOnlySpan<char>.Empty);
        RefreshContentIndex();
        OpenControllerEditor(path);
    }

    private void DrawNativeAnimationController(AssetNode xml)
    {
        ImGui.TextDisabled("Native controller states and transitions run during weapon playback. A blank condition waits for clip exit; named conditions use a trigger or the specified boolean/numeric value."u8);
        var name = (string?)xml.Property("name") ?? "";
        FieldLabel("Name");
        var nameBuffer = EditorBuffer("controller-name", name.AsSpan());
        if (ImGui.InputText("##controller-name"u8, nameBuffer))
        {
            xml.SetProperty("name", nameBuffer.ToString());
            controllerEditorDirty = true;
        }
        var states = xml.Child("states") ?? AddControllerChild(xml, "states");
        var stateList = states.Children("state").ToArray();
        ImGui.SeparatorText("States"u8);
        if (ImGui.Button("Add State"u8))
        {
            var index = stateList.Length + 1;
            var stateName = "State " + index;
            while (stateList.Any(state => string.Equals((string?)state.Property("name"), stateName, StringComparison.OrdinalIgnoreCase)))
                stateName = "State " + (++index);
            states.Add(new AssetNode("state", new AssetProperty("name", stateName), new AssetProperty("clip", ""), new AssetProperty("speed", "1"), new AssetProperty("loop", "true")));
            if (string.IsNullOrEmpty((string?)xml.Property("defaultState")))
                xml.SetProperty("defaultState", stateName);
            controllerEditorDirty = true;
            stateList = states.Children("state").ToArray();
        }
        var transitions = xml.Child("transitions") ?? AddControllerChild(xml, "transitions");
        DrawNativeAnimatorGraph(stateList, transitions, (string?)xml.Property("defaultState") ?? "");
        var clips = contentEntries.Where(entry => entry.Type == "Engine.AnimationClip").ToArray();
        for (var index = 0; index < stateList.Length; index++)
        {
            var state = stateList[index];
            ImGui.PushID(index);
            ImGui.Separator();
            ImGui.Text(U8.Get($"State {index + 1}"));
            var stateName = (string?)state.Property("name") ?? "";
            FieldLabel("State name");
            var stateBuffer = EditorBuffer($"controller-state-{index}-name", stateName.AsSpan());
            if (ImGui.InputText("##state-name"u8, stateBuffer))
            {
                var updatedName = stateBuffer.ToString();
                state.SetProperty("name", updatedName);
                if (string.Equals((string?)xml.Property("defaultState"), stateName, StringComparison.Ordinal))
                    xml.SetProperty("defaultState", updatedName);
                foreach (var transition in transitions.Children("transition"))
                    foreach (var endpoint in new[] { "from", "to" })
                        if (string.Equals((string?)transition.Property(endpoint), stateName, StringComparison.Ordinal))
                            transition.SetProperty(endpoint, updatedName);
                controllerEditorDirty = true;
            }
            var clipReference = (string?)state.Property("clip") ?? "";
            var selectedClip = clips.FirstOrDefault(asset => asset.Id == clipReference || asset.Path == clipReference);
            FieldLabel("Animation clip");
            if (ImGui.BeginCombo("##state-clip"u8, U8.Get(selectedClip?.Name ?? (clipReference.Length == 0 ? "None" : clipReference))))
            {
                if (ImGui.Selectable("None"u8, selectedClip == null))
                {
                    state.SetProperty("clip", "");
                    controllerEditorDirty = true;
                }
                foreach (var clip in clips)
                    if (ImGui.Selectable(U8.Get(clip.Name + "##" + clip.Path), ReferenceEquals(selectedClip, clip)))
                    {
                        state.SetProperty("clip", clip.Id ?? clip.Path);
                        controllerEditorDirty = true;
                    }
                ImGui.EndCombo();
            }
            var speed = ReadFloat(state, "speed", 1);
            FieldLabel("Speed");
            if (ImGui.DragFloat("##state-speed"u8, ref speed, .01f, .01f, 10, flags: ImGuiSliderFlags.AlwaysClamp))
            {
                state.SetProperty("speed", speed.ToString("R", CultureInfo.InvariantCulture));
                controllerEditorDirty = true;
            }
            var loop = (bool?)state.Property("loop") ?? true;
            if (ImGui.Checkbox("Loop"u8, ref loop))
            {
                state.SetProperty("loop", loop);
                controllerEditorDirty = true;
            }
            if (ImGui.SmallButton("Remove State"u8))
            {
                var removedName = stateName;
                state.Remove();
                transitions.Children("transition").Where(item =>
                    string.Equals((string?)item.Property("from"), removedName, StringComparison.Ordinal)
                    || string.Equals((string?)item.Property("to"), removedName, StringComparison.Ordinal)).Remove();
                if (string.Equals((string?)xml.Property("defaultState"), removedName, StringComparison.Ordinal))
                    xml.SetProperty("defaultState", states.Children("state").Select(item => (string?)item.Property("name")).FirstOrDefault() ?? "");
                controllerEditorDirty = true;
            }
            ImGui.PopID();
        }
        stateList = states.Children("state").ToArray();
        var defaultState = (string?)xml.Property("defaultState") ?? "";
        FieldLabel("Default State");
        if (ImGui.BeginCombo("##default-state"u8, U8.Get(defaultState.Length == 0 ? "None" : defaultState)))
        {
            if (ImGui.Selectable("None"u8, defaultState.Length == 0))
            {
                xml.SetProperty("defaultState", "");
                controllerEditorDirty = true;
            }
            foreach (var state in stateList)
            {
                var stateName = (string?)state.Property("name") ?? "";
                if (ImGui.Selectable(U8.Get(stateName), stateName == defaultState))
                {
                    xml.SetProperty("defaultState", stateName);
                    controllerEditorDirty = true;
                }
            }
            ImGui.EndCombo();
        }
        ImGui.SeparatorText("Transitions"u8);
        if (ImGui.Button("Add Transition"u8) && stateList.Length > 1)
        {
            transitions.Add(new AssetNode("transition", new AssetProperty("from", (string?)stateList[0].Property("name") ?? ""),
                new AssetProperty("to", (string?)stateList[1].Property("name") ?? ""), new AssetProperty("duration", "0.1"),
                new AssetProperty("condition", ""), new AssetProperty("value", "")));
            controllerEditorDirty = true;
        }
        var stateNames = stateList.Select(state => (string?)state.Property("name") ?? "").ToArray();
        var transitionList = transitions.Children("transition").ToArray();
        for (var index = 0; index < transitionList.Length; index++)
        {
            var transition = transitionList[index];
            ImGui.PushID(1000 + index);
            ImGui.Separator();
            var transitionOpen = ImGui.TreeNodeEx(U8.Get($"Transition {index + 1}##native-transition-{index}"),
                nativeAnimatorTransitionSelection == $"native-transition-{index}" ? ImGuiTreeNodeFlags.DefaultOpen : ImGuiTreeNodeFlags.None);
            if (transitionOpen)
            {
                DrawControllerStateCombo(transition, "from", stateNames, "From");
                DrawControllerStateCombo(transition, "to", stateNames, "To");
                var duration = ReadFloat(transition, "duration", .1f);
                FieldLabel("Blend duration");
                if (ImGui.DragFloat("##transition-duration"u8, ref duration, .01f, 0, 10, flags: ImGuiSliderFlags.AlwaysClamp))
                {
                    transition.SetProperty("duration", duration.ToString("R", CultureInfo.InvariantCulture));
                    controllerEditorDirty = true;
                }
                var condition = EditorBuffer($"controller-transition-{index}-condition", ((string?)transition.Property("condition") ?? "").AsSpan());
                FieldLabel("Condition");
                if (ImGui.InputText("##transition-condition"u8, condition))
                {
                    transition.SetProperty("condition", condition.ToString());
                    controllerEditorDirty = true;
                }
                var value = EditorBuffer($"controller-transition-{index}-value", ((string?)transition.Property("value") ?? "").AsSpan());
                FieldLabel("Value");
                if (ImGui.InputText("##transition-value"u8, value))
                {
                    transition.SetProperty("value", value.ToString());
                    controllerEditorDirty = true;
                }
                if (ImGui.SmallButton("Remove Transition"u8))
                {
                    transition.Remove();
                    controllerEditorDirty = true;
                }
                ImGui.TreePop();
            }
            ImGui.PopID();
        }
    }

    private void DrawNativeAnimatorGraph(AssetNode[] states, AssetNode transitions, string entry)
    {
        if (!ImGui.BeginChild("Native animation state graph"u8, new float2(0, 250), ImGuiChildFlags.Borders))
        {
            ImGui.EndChild();
            return;
        }
        var available = ImGui.GetContentRegionAvail();
        var nodes = states.Select((state, index) =>
        {
            var name = (string?)state.Property("name") ?? "State";
            var fallback = new float2(index % 3 * 220, index / 3 * 100);
            var position = new float2(ReadFloat(state, "editorX", fallback.X), ReadFloat(state, "editorY", fallback.Y));
            var clip = (string?)state.Property("clip") ?? "";
            return new StateGraphNode(name, (name == entry ? "[Entry] " : "") + name, clip.Length == 0 ? "No clip" : FindContentReference(clip)?.Name ?? clip, position, name == entry);
        }).ToArray();
        var edges = transitions.Children("transition").Select((transition, index) =>
            new StateGraphEdge("native-transition-" + index, (string?)transition.Property("from") ?? "", (string?)transition.Property("to") ?? "",
                (string?)transition.Property("condition") is { Length: > 0 } condition ? condition : "Transition")).ToArray();
        nativeAnimatorGraph.Draw(available, nodes, edges, new(180, 58), "Drag state ports to create transitions; drag nodes to arrange the graph.",
            (id, position) =>
            {
                var state = states.FirstOrDefault(item => ((string?)item.Property("name")) == id);
                if (state == null)
                    return;
                state.SetProperty("editorX", position.X.ToString("R", CultureInfo.InvariantCulture));
                state.SetProperty("editorY", position.Y.ToString("R", CultureInfo.InvariantCulture));
                controllerEditorDirty = true;
            },
            (from, to) =>
            {
                var index = transitions.Children("transition").Count();
                transitions.Add(new AssetNode("transition", new AssetProperty("from", from), new AssetProperty("to", to),
                    new AssetProperty("duration", "0.1"), new AssetProperty("condition", ""), new AssetProperty("value", "")));
                nativeAnimatorTransitionSelection = "native-transition-" + index;
                nativeAnimatorGraph.SelectedNode = from;
                controllerEditorDirty = true;
            });
        if (nativeAnimatorGraph.SelectedEdge is { } selected && selected.StartsWith("native-transition-", StringComparison.Ordinal))
            nativeAnimatorTransitionSelection = selected;
        else if (nativeAnimatorGraph.SelectedNode != null)
            nativeAnimatorTransitionSelection = null;
        if (nativeAnimatorGraph.SelectedNode is { } selectedState && states.All(state => (string?)state.Property("name") != selectedState))
            nativeAnimatorGraph.SelectedNode = null;
        ImGui.EndChild();
    }

    private void DrawControllerStateCombo(AssetNode transition, string attribute, string[] names, string label)
    {
        var value = (string?)transition.Property(attribute) ?? "";
        FieldLabel(label);
        var comboLabel = new ValueStringBuilder<byte>(stackalloc byte[64]);
        comboLabel.Append($"##transition-{attribute}");
        if (ImGui.BeginCombo(comboLabel.WrittenSpan, U8.Get(value.Length == 0 ? "None" : value)))
        {
            foreach (var name in names)
            if (ImGui.Selectable(U8.Get(name), name == value))
            {
                transition.SetProperty(attribute, name);
                controllerEditorDirty = true;
            }
            ImGui.EndCombo();
        }
    }

    private void DrawImportedAnimationController(AssetNode xml)
    {
        ImGui.TextWrapped("Imported animation set. Add or remove clip references while preserving the source document format."u8);
        var fields = xml.Children("field").Where(field => ((string?)field.Property("name"))?.StartsWith("clips[", StringComparison.Ordinal) == true).ToArray();
        var clips = contentEntries.Where(entry => entry.Type == "Engine.AnimationClip").ToArray();
        for (var index = 0; index < fields.Length; index++)
        {
            var field = fields[index];
            var reference = (string?)field.Property("ref") ?? "";
            var asset = clips.FirstOrDefault(clip => clip.Id == reference || clip.Path == reference);
            ImGui.PushID(index);
            FieldLabel("Clip");
            if (ImGui.BeginCombo("##imported-controller-clip"u8, U8.Get(asset?.Name ?? reference)))
            {
                foreach (var clip in clips)
                if (ImGui.Selectable(U8.Get(clip.Name + "##" + clip.Path), ReferenceEquals(asset, clip)))
                {
                    field.SetProperty("ref", clip.Id ?? clip.Path);
                    controllerEditorDirty = true;
                }
                ImGui.EndCombo();
            }
            if (ImGui.SmallButton("Remove Clip"u8))
            {
                field.Remove();
                controllerEditorDirty = true;
            }
            ImGui.PopID();
        }
        fields = xml.Children("field").Where(field => ((string?)field.Property("name"))?.StartsWith("clips[", StringComparison.Ordinal) == true).ToArray();
        for (var index = 0; index < fields.Length; index++)
            fields[index].SetProperty("name", $"clips[{index}]");
        if (ImGui.Button("Add Clip"u8) && clips.Length > 0)
        {
            var index = fields.Length;
            xml.Add(new AssetNode("field", new AssetProperty("name", $"clips[{index}]"), new AssetProperty("ref", clips[0].Id ?? clips[0].Path)));
            controllerEditorDirty = true;
        }
    }

    private void DrawSerializedUnityController(AssetNode xml)
    {
        ImGui.TextWrapped("Imported Animator Controller metadata. State-machine subassets are not currently exposed by the imported controller format."u8);
        var nameField = xml.Children("field").FirstOrDefault(field => (string?)field.Property("name") == "m_Name");
        if (nameField != null)
        {
            var name = EditorBuffer("unity-controller-name", nameField.Value.AsSpan());
            FieldLabel("Name");
            if (ImGui.InputText("##unity-controller-name"u8, name))
            {
                nameField.Value = name.ToString();
                controllerEditorDirty = true;
            }
        }
        var sizeField = xml.Children("field").FirstOrDefault(field => (string?)field.Property("name") == "m_AnimatorParameters.Array.size");
        if (sizeField != null)
            ImGui.TextDisabled(U8.Get("Animator parameters: " + sizeField.Value));
        if (xml.Children("field").Any(field => ((string?)field.Property("name"))?.Contains("m_AnimatorLayers", StringComparison.Ordinal) == true))
            ImGui.TextDisabled("Layer and state machine links are preserved, but editing them requires imported state-machine subassets."u8);
    }

    private static bool HasImportedClipList(AssetNode xml) => xml.Children("field").Any(field => ((string?)field.Property("name"))?.StartsWith("clips[", StringComparison.Ordinal) == true);
    private static AssetNode AddControllerChild(AssetNode parent, string name)
    {
        var child = new AssetNode(name);
        parent.Add(child);
        return child;
    }
    private static void ValidateAnimationController(AssetNode xml)
    {
        if (xml.Name != "animationController")
            return;
        var states = xml.Child("states")?.Children("state").ToArray() ?? [];
        var names = states.Select(state => ((string?)state.Property("name") ?? "").Trim()).ToArray();
        if (names.Any(name => name.Length == 0) || names.Distinct(StringComparer.OrdinalIgnoreCase).Count() != names.Length)
            throw new InvalidDataException("Controller state names must be non-empty and unique.");
        var valid = names.ToHashSet(StringComparer.Ordinal);
        var defaultState = (string?)xml.Property("defaultState") ?? "";
        if (defaultState.Length > 0 && !valid.Contains(defaultState))
            throw new InvalidDataException("The default state must reference a state in this controller.");
        foreach (var transition in xml.Child("transitions")?.Children("transition") ?? [])
        {
            if (!valid.Contains((string?)transition.Property("from") ?? "") || !valid.Contains((string?)transition.Property("to") ?? ""))
                throw new InvalidDataException("Every transition must reference valid source and destination states.");
            if (ReadFloat(transition, "duration", -.1f) < 0)
                throw new InvalidDataException("Transition blend duration cannot be negative.");
        }
    }
    private ImInputString EditorBuffer(string key, ReadOnlySpan<char> value)
    {
        if (!animationEditorBuffers.TryGetValue(key, out var buffer))
            animationEditorBuffers[key] = buffer = new(512);
        if (buffer.ToString().AsSpan().SequenceEqual(value) == false)
            buffer.SetValue(value);
        return buffer;
    }
    private static float ReadFloat(AssetNode element, string attribute, float fallback)
        => float.TryParse((string?)element.Property(attribute), NumberStyles.Float, CultureInfo.InvariantCulture, out var value) && float.IsFinite(value) ? value : fallback;
}
