using Brutal.Numerics;
using BrutalForge.Editor.Contracts;
using Brutal.ImGuiApi;
using BrutalForge.Runtime.Player;
using BrutalForge.Runtime.Projects;
using BrutalForge.Runtime.Rendering;
using BrutalForge.Runtime.Text;

namespace BrutalForge.Editor;

public sealed partial class EditorApp
{
    private readonly UserPreferences userPreferences = UserPreferences.Load();
    private PlayerSettings playerSettings = null!;
    private readonly CreditsPanel creditsPanel = new();
    private SplashRenderer? splashPreview;
    private bool settingsOpen, settingsDirty, previewSplash;
    private enum PlayerImagePickerAction
    {
        SetIcon, SetCursor, SetSplash, AddSplash
    }
    private PlayerImagePickerAction? playerImagePickerAction;
    private PlayerCursorKind playerImagePickerCursorKind = PlayerCursorKind.Arrow;
    private int playerImagePickerSplashIndex = -1;
    private bool openPlayerImagePicker;
    private readonly ImInputString playerImageSearch = new(512);
    private ContentTexturePreview? playerIconPreview;
    private string? playerIconPreviewPath, playerIconPreviewError;
    private ContentTexturePreview? playerCursorPreview;
    private string? playerCursorPreviewPath, playerCursorPreviewError;
    private PlayerCursorKind playerCursorPreviewKind = PlayerCursorKind.Arrow;
    private int settingsTab, requestedSettingsTab = -1;
    private double splashPreviewStarted;
    private readonly Dictionary<string, ImInputString> settingsBuffers = [];
    private void OpenSettings(int tab)
    {
        settingsOpen = true;
        requestedSettingsTab = tab;
    }
    public void ShowSettings(string tab) => OpenSettings(tab.ToLowerInvariant() switch { "preferences" => 1, "credits" => 2, _ => 0 });
    private void Toolbar()
    {
        if (embeddedOptions != null) { EmbeddedToolbar(); return; }
        if (!ImGui.BeginMenuBar())
            return;
        var menuWidth = UiButtonWidth(L("File")) + UiButtonWidth(L("Edit")) + UiButtonWidth(L("Project"))
            + UiButtonWidth(L("Window")) + UiButtonWidth(L("Help")) + ImGui.GetStyle().ItemSpacing.X * 5;
        var compactMenus = menuWidth > ImGui.GetContentRegionAvail().X;
        if (!compactMenus || ImGui.BeginMenu(U8.Get(L("Menu"))))
        {
            if (ImGui.BeginMenu(U8.Get(L("File"))))
            {
                if (ImGui.MenuItem(U8.Get(L("New Scene"))))
                    Try(RequestNewScene);
                SceneTemplatesMenu();
                if (ImGui.MenuItem(U8.Get(L("Open..."))))
                    Try(() => { var path = dialogs?.PickFile(document.Path, false); if (path != null) Open(path); });
                if (ImGui.MenuItem(U8.Get(L(document.Scene.Root.Name == "prefab" ? "Save Prefab" : "Save"))))
                    Try(SaveInspectorSelection);
                ImGui.Separator();
                ImGui.BeginDisabled(play != null || playerBuildTask != null || playerCompileRequested);
                if (ImGui.BeginMenu(U8.Get(L("Build Player..."))))
                {
                    if (ImGui.MenuItem(U8.Get(L("Build Windows..."))))
                        Try(RequestPlayerPublish);
                    if (ImGui.MenuItem("Build Linux..."u8)) Try(() => RequestTargetPlayerPublish("linux-x64"));
                    if (ImGui.MenuItem("Build Windows + Linux..."u8)) Try(() => RequestTargetPlayerPublish("win-x64", "linux-x64"));
                    BuildSupportMenuItems();
                    foreach (var item in pluginBuildMenus)
                    {
                        ImGui.BeginDisabled(!item.Enabled);
                        if (ImGui.MenuItem(U8.Get(item.Label))) Try(item.Action);
                        ImGui.EndDisabled();
                    }
                    foreach (var profile in playerBuildProfiles ??= PlayerBuildProfile.Load(project))
                        if (ImGui.MenuItem(U8.Get(L(profile.Name) + "...")))
                            Try(() => RequestConfiguredPlayerPublish(profile));
                    ImGui.EndMenu();
                }
                ImGui.EndDisabled();
                ImGui.EndMenu();
            }
            if (ImGui.BeginMenu(U8.Get(L("Edit"))))
            {
                if (ImGui.MenuItem(U8.Get(L("Undo")), "Ctrl+Z"u8))
                    UndoInspectorSelection(false);
                if (ImGui.MenuItem(U8.Get(L("Redo")), "Ctrl+Y"u8))
                    UndoInspectorSelection(true);
                ImGui.Separator();
                if (ImGui.MenuItem(U8.Get(L("Duplicate")), "Ctrl+D"u8) && play == null)
                    DuplicateHierarchySelection();
                if (ImGui.MenuItem(U8.Get(L("Unparent")), "Ctrl+Shift+P"u8) && play == null)
                    ReparentHierarchySelection(null);
                if (ImGui.MenuItem(U8.Get(L("Delete")), "Delete"u8) && play == null)
                    DeleteHierarchySelection();
                ImGui.EndMenu();
            }
            if (ImGui.BeginMenu(U8.Get(L("Project"))))
            {
                if (ImGui.BeginMenu("Play Mode"u8))
                {
                    if (ImGui.MenuItem("Standalone"u8, selected: playLaunchMode == PlayLaunch.Standalone)) playLaunchMode = PlayLaunch.Standalone;
                    // Further modes (e.g. two connected players) come from plugins such as Multiplayer.
                    foreach (var mode in playLaunchExtensions.SelectMany(extension => extension.Modes))
                        if (ImGui.MenuItem(U8.Get(mode), selected: playLaunchMode == mode)) playLaunchMode = mode;
                    ImGui.EndMenu();
                }
                if (ImGui.BeginMenu("Play Platform"u8))
                {
                    // Online services the Play player uses. Auto lets each platform decide (Epic only from its launcher).
                    foreach (var name in (string[])[BrutalForge.Runtime.Plugins.PlatformServices.Automatic, BrutalForge.Runtime.Plugins.PlatformServices.NoPlatform, .. BrutalForge.Runtime.Plugins.PlatformServices.Names])
                        if (ImGui.MenuItem(U8.Get(name), selected: userPreferences.PlayPlatform.Equals(name, StringComparison.OrdinalIgnoreCase)))
                        {
                            userPreferences.PlayPlatform = name;
                            Try(userPreferences.Save);
                        }
                    ImGui.EndMenu();
                }
                if (ImGui.MenuItem("Post Processing..."u8))
                    OpenSettings(3);
                if (ImGui.MenuItem(U8.Get(L("Player Settings..."))))
                    OpenSettings(0);
                if (ImGui.MenuItem(U8.Get(L("Preferences..."))))
                    OpenSettings(1);
                if (ImGui.MenuItem(U8.Get(L("Package Manager..."))))
                    OpenPluginManager();
                ImGui.EndMenu();
            }
            if (ImGui.BeginMenu(U8.Get(L("Window"))))
            {
                if (ImGui.MenuItem("GPU Debugger"u8, selected: gpuDebuggerOpen))
                    gpuDebuggerOpen = !gpuDebuggerOpen;
                if (ImGui.MenuItem("Debug Filters"u8, selected: debugFiltersOpen))
                    debugFiltersOpen = !debugFiltersOpen;
                if (ImGui.MenuItem(U8.Get(L("Animation"))))
                {
                    animationEditorOpen = true;
                    if (animationEditorPath == null)
                        Try(OpenSelectedAnimation);
                }
                if (ImGui.MenuItem(U8.Get(L("Animation Controller"))))
                {
                    controllerEditorOpen = true;
                    if (controllerEditorPath == null)
                        Try(OpenSelectedController);
                }
                if (ImGui.MenuItem("State Machine"u8))
                    Try(OpenSelectedStateMachine);
                ImGui.EndMenu();
            }
            if (ImGui.BeginMenu(U8.Get(L("Help"))))
            {
                if (releaseUpdates.Available && ImGui.MenuItem("Check for Updates"u8))
                    releaseUpdates.Open();
                if (ImGui.MenuItem(U8.Get(L("Credits and Licenses"))))
                    OpenSettings(2);
                ImGui.EndMenu();
            }
            if (compactMenus)
                ImGui.EndMenu();
        }
        var playWidth = UiButtonWidth(L("Play"), 52);
        var stopWidth = UiButtonWidth(L("Stop"), 52);
        var pauseWidth = UiButtonWidth(L(play?.Paused == true ? "Play" : "Pause"), 58);
        var transportWidth = play == null ? playWidth : stopWidth + ImGui.GetStyle().ItemSpacing.X + pauseWidth;
        var compileButtonSize = ImGui.GetFrameHeight();
        var ideWidth = UiButtonWidth(L("Open IDE"), 68);
        var spacing = ImGui.GetStyle().ItemSpacing.X;
        var rightWidth = ideWidth + spacing + compileButtonSize;
        var rightStart = ImGui.GetWindowWidth() - ImGui.GetStyle().WindowPadding.X - rightWidth;
        var transportStart = (ImGui.GetWindowWidth() - transportWidth) * .5f;
        var wrapped = Math.Max(ImGui.GetCursorPosX(), transportStart) + transportWidth + spacing > rightStart;
        if (wrapped)
            ImGui.EndMenuBar();
        ImGui.SetCursorPosX(Math.Max(ImGui.GetCursorPosX(), Math.Min(transportStart, rightStart - transportWidth - spacing)));
        if (play == null)
        {
            ImGui.BeginDisabled(playerBuildTask != null || playerCompileRequested);
            EditorTheme.PushPrimaryAction();
            if (ImGui.Button(U8.Get(L("Play")), new float2(playWidth, 0)))
                Try(StartPlay);
            ImGui.PopStyleColor(4);
            ImGui.EndDisabled();
        }
        else
        {
            var currentPlay = play;
            if (ImGui.Button(U8.Get(L("Stop")), new float2(stopWidth, 0)))
                StopPlay();
            else
            {
                ImGui.SameLine();
                if (ImGui.Button(U8.Get(L(currentPlay.Paused ? "Play" : "Pause")), new float2(pauseWidth, 0)))
                    currentPlay.TogglePause();
            }
        }
        ImGui.SameLine();
        ImGui.SetCursorPosX(Math.Max(ImGui.GetCursorPosX(), rightStart));
        if (ImGui.Button(U8.Get(L("Open IDE")), new float2(ideWidth, 0)))
            Try(OpenProjectInIde);
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Open the game solution in your configured IDE."u8);
        ImGui.SameLine();
        var iconOrigin = ImGui.GetCursorScreenPos();
        EditorTheme.PushPrimaryAction();
        if (ImGui.Button("##compile-game"u8, new float2(compileButtonSize, compileButtonSize)))
            RequestPlayerCompile();
        ImGui.PopStyleColor(4);
        var iconSize = compileButtonSize * .7f;
        var iconStart = iconOrigin + new float2((compileButtonSize - iconSize) * .5f, (compileButtonSize - iconSize) * .5f);
        var draw = ImGui.GetWindowDrawList();
        var head = new ImColor8(225, 231, 237);
        var handle = EditorTheme.BrandGold;
        var iconLine = Math.Max(1.5f, iconSize * .12f);
        draw.AddLine(iconStart + new float2(iconSize * .14f, iconSize * .88f), iconStart + new float2(iconSize * .62f, iconSize * .4f), handle, iconLine);
        draw.AddLine(iconStart + new float2(iconSize * .4f, iconSize * .24f), iconStart + new float2(iconSize * .78f, iconSize * .62f), head, iconLine);
        draw.AddLine(iconStart + new float2(iconSize * .4f, iconSize * .24f), iconStart + new float2(iconSize * .55f, iconSize * .09f), head, iconLine);
        draw.AddLine(iconStart + new float2(iconSize * .78f, iconSize * .62f), iconStart + new float2(iconSize * .68f, iconSize * .72f), head, iconLine);
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip(U8.Get(L(play != null ? "Compile changes and restart Play." : playerBuildTask != null ? "Compile game code again after the current build." : "Compile game code for the next Play session.")));
        if (!wrapped)
            ImGui.EndMenuBar();
    }
    private string playLaunchMode = PlayLaunch.Standalone;
    private readonly List<IPlayLaunchExtension> playLaunchExtensions = [];
    /// <summary>Chooses the Play mode by name: <see cref="PlayLaunch.Standalone"/> or one a plugin registered.</summary>
    public void SetPlayMode(string mode) => playLaunchMode = mode;
    private void StartPlay() => StartPlay(alreadyBuilt: false);
    private void StartPlay(bool alreadyBuilt)
    {
        if (playerBuildTask != null || playerCompileRequested)
        {
            status = "Wait for the game compile to finish before entering Play.";
            return;
        }
        runtimeSelected = null;
        runtimeSceneName = null;
        ResetLiveEdits();
        if (preferences.ConsoleClearOnPlay && !alreadyBuilt)
            ClearConsole();
        DisposeRuntimeSceneTexture();
        DisposePlayerGameTexture();
        playHierarchySnapshot = new(document.Scene.Root);
        CaptureGameViewSnapshot();
        buildProgressOpen = false;
        buildProgressActive = false;
        buildProgressKeepOpen = false;
        focusConsoleAfterPlay = !prefabMode;
        play = new(project, document) { Platform = userPreferences.PlayPlatform };
        play.Start(buildProject: !alreadyBuilt, launchMode: playLaunchExtensions.Any(extension => extension.Modes.Contains(playLaunchMode)) ? playLaunchMode : PlayLaunch.Standalone,
            launchExtensions: playLaunchExtensions);
        play.SetPhysicsDebugGizmos(debugGizmosEnabled);
        foreach (var (id, enabled) in preferences.DebugFilterEnabled)
            play.SetDebugFilter(id, enabled);
        focusGameView = true;
    }
    private void StopPlay()
    {
        play?.ReleaseEditorPointerCapture(window);
        play?.Dispose();
        play = null;
        playHierarchySnapshot = null;
        pausedRuntimeHierarchy = null;
        DisposeGameViewSnapshot();
        DisposeRuntimeSceneTexture();
        DisposePlayerGameTexture();
        viewport?.ClearRuntimeScene();
        RestoreEditorRuntimePreview();
    }
    private bool SettingsText(string key, string label, string value, Action<string> write)
    {
        if (!settingsBuffers.TryGetValue(key, out var buffer))
        {
            buffer = new(Math.Max(1024, value.Length * 4 + 32));
            buffer.SetValue(value.AsSpan());
            settingsBuffers[key] = buffer;
        }
        ImGui.PushID(U8.Get(key));
        FieldLabel(label);
        var changed = ImGui.InputText("##value"u8, buffer);
        if (changed)
            write(buffer.ToString());
        ImGui.PopID();
        return changed;
    }
    private static bool SettingsColor(string id, ref float3 color)
    {
        var value = new float3(color.X, color.Y, color.Z);
        var changed = ImGui.ColorEdit3(U8.Get(id), ref value);
        if (changed)
            color = new(value.X, value.Y, value.Z);
        return changed;
    }
    private void SettingsWindow()
    {
        if (!settingsOpen)
            return;
        var maximum = FitEditorWindow(new float2(800, 650));
        ImGui.SetNextWindowSize(maximum, ImGuiCond.FirstUseEver);
        ImGui.SetNextWindowSizeConstraints(float2.Min(new float2(UiPixels(240), UiPixels(180)), maximum),
            FitEditorWindow(new float2(float.MaxValue)));
        ImGui.SetNextWindowBgAlpha(1);
        if (ImGui.Begin(U8.Get(L("Settings")), ref settingsOpen, ImGuiWindowFlags.NoDocking | ImGuiWindowFlags.NoCollapse))
        {
            if (ImGui.BeginTabBar("Settings tabs"u8))
            {
                foreach (var (name, index) in new[] { ("Player Settings", 0), ("Preferences", 1), ("Credits", 2), ("Post Processing", 3), ("Physics", 4) })
                {
                    if (ImGui.BeginTabItem(U8.Get(L(name)), requestedSettingsTab == index ? ImGuiTabItemFlags.SetSelected : ImGuiTabItemFlags.None))
                    {
                        settingsTab = index;
                        if (index == 0)
                            PlayerSettingsPanel();
                        else if (index == 1)
                            PreferencesPanel();
                        else if (index == 2)
                            creditsPanel.Draw(true);
                        else if (index == 4)
                            PhysicsLayersPanel();
                        else if (viewport is BrutalForge.Editor.Contracts.IRenderSettingsEditor renderSettings)
                            renderSettings.DrawRenderSettings();
                        else
                            ImGui.TextWrapped("This project does not provide rendering controls."u8);
                        ImGui.EndTabItem();
                    }
                }
                requestedSettingsTab = -1;
                ImGui.EndTabBar();
            }
        }
        ImGui.End();
    }
    private void PlayerSettingsPanel()
    {
        settingsDirty |= SettingsText("product", "Product Name", playerSettings.ProductName, s => playerSettings.ProductName = s);
        settingsDirty |= SettingsText("company", "Company Name", playerSettings.CompanyName, s => playerSettings.CompanyName = s);
        FieldLabel("Window Size");
        var resolution = new int2(playerSettings.Width, playerSettings.Height);
        if (ImGui.InputInt2("##resolution"u8, ref resolution))
        {
            playerSettings.Width = resolution.X;
            playerSettings.Height = resolution.Y;
            settingsDirty = true;
        }
        ImGui.SeparatorText("Project Subsystems"u8);
        settingsDirty |= AudioBackendPreference();
        settingsDirty |= PhysicsBackend3DPreference();
        settingsDirty |= PhysicsBackend2DPreference();
        ImGui.TextWrapped("Backend selections are saved with this project. A game can still reject a backend if it lacks capabilities required by that game."u8);
        ImGui.SeparatorText("Rendering"u8);
        FieldLabel("Render Pipeline");
        // The pipeline choice is saved on its own straight away so the Scene view switches to it without Save Player Settings.
        ReferenceControl(playerSettings.RenderPipeline, id => Try(() =>
        {
            playerSettings.RenderPipeline = id;
            if (!PlayerSettings.WriteRenderPipeline(project, id))
                settingsDirty = true;
        }), "RenderPipeline");
        ImGui.TextWrapped("The render pipeline asset (rendering path, shading model, real-time lights) the game and the Scene view use. Empty: forward shading with the built-in Lambert model."u8);
        foreach (var platform in PlayerSettings.RenderPlatforms)
        {
            var label = platform switch { "macos" => "macOS", "ios" => "iOS", _ => char.ToUpperInvariant(platform[0]) + platform[1..] };
            FieldLabel($"{label} Pipeline");
            ImGui.PushID(platform);
            ReferenceControl(playerSettings.PlatformRenderPipelines.GetValueOrDefault(platform, ""), id => Try(() =>
            {
                playerSettings.PlatformRenderPipelines[platform] = id;
                if (!PlayerSettings.WriteRenderPipeline(project, id, platform))
                    settingsDirty = true;
            }), "RenderPipeline");
            ImGui.PopID();
        }
        ImGui.TextWrapped("Optional per-platform pipelines that replace the one above on that platform, for example a forward pipeline for Android and iOS: phone GPUs pay heavily for a deferred G-buffer. Empty: the platform uses the Render Pipeline above."u8);
        ImGui.SeparatorText("Input"u8);
        FieldLabel("Input Actions");
        ReferenceControl(playerSettings.InputActions, id => { playerSettings.InputActions = id; settingsDirty = true; }, "Engine.InputSystem.InputActionAsset");
        settingsDirty |= SettingsText("rebindableInputGroups", "Rebindable Groups", playerSettings.RebindableInputGroups, s => playerSettings.RebindableInputGroups = s);
        ImGui.TextWrapped("The engine binds this Input Actions asset when the game starts. Bindings in the rebindable groups (e.g. Keyboard&Mouse; separate several with ;) can be changed by players; other groups' bindings, such as Gamepad, always work alongside them. Empty: every binding is rebindable."u8);
        ImGui.SeparatorText(U8.Get(L("Game Icon")));
        ImGui.TextWrapped(U8.Get(L("Used for the standalone player executable, window and taskbar icon. Leave it unset to use the BrutalForge default.")));
        if (playerSettings.Icon.Length > 0)
            ImGui.TextWrapped(U8.Get(playerSettings.Icon));
        else
            ImGui.TextDisabled(U8.Get(L("Using the BrutalForge default icon")));
        if (ImGui.Button(U8.Get(L("Choose Game Icon..."))))
            OpenPlayerImagePicker(PlayerImagePickerAction.SetIcon);
        if (playerSettings.Icon.Length > 0)
        {
            ImGui.SameLine();
            if (ImGui.Button(U8.Get(L("Use Default Icon"))))
            {
                playerSettings.Icon = "";
                settingsDirty = true;
            }
        }
        DrawGameIconPreviews();
        ImGui.SeparatorText(U8.Get(L("Cursor Shapes")));
        ImGui.TextWrapped(U8.Get(L("Assign a texture to customize each pointer shape. Unassigned shapes use the operating-system cursor where available, otherwise the default arrow.")));
        DrawPlayerCursorTable();
        var previewCursor = playerSettings.GetCursor(playerCursorPreviewKind);
        if (previewCursor.Image.Length > 0)
            DrawPlayerCursorPreview(previewCursor, playerCursorPreviewKind);
        foreach (var section in pluginPlayerSettings) settingsDirty |= section.Draw();
        ImGui.SeparatorText("Discord Rich Presence"u8);
        settingsDirty |= ImGui.Checkbox("Enable Discord Rich Presence for this project"u8, ref playerSettings.Discord.Enabled);
        settingsDirty |= SettingsText("game-discord-id", "Discord Application ID", playerSettings.Discord.ApplicationId, s => playerSettings.Discord.ApplicationId = s.Trim());
        settingsDirty |= SettingsText("game-discord-details", "Activity Details", playerSettings.Discord.Details, s => playerSettings.Discord.Details = s);
        settingsDirty |= SettingsText("game-discord-image", "Large Image Key", playerSettings.Discord.LargeImage, s => playerSettings.Discord.LargeImage = s);
        settingsDirty |= SettingsText("game-discord-image-text", "Image Hover Text", playerSettings.Discord.LargeImageText, s => playerSettings.Discord.LargeImageText = s);
        ImGui.TextWrapped("Saved in ProjectSettings/Player.json and shared with collaborators. The editor uses the same Application ID and enabled setting for project, scene, and Edit/Play/Paused activity; the standalone game uses the details and image settings above."u8);
        var discordId = playerSettings.Discord.ApplicationId.Trim();
        ImGui.TextWrapped(U8.Get(prefabMode ? "Editor presence is managed by the main editor window." : !playerSettings.Discord.Enabled ? "Discord Rich Presence is disabled for this project." : !BrutalForge.Runtime.Platform.DiscordPresenceSettings.ValidApplicationId(discordId) ? "Enter a numeric Discord Application ID to enable project presence." : editorDiscord?.Status ?? "Connecting to Discord..."));
        if (editorDiscord?.LastError is { Length: > 0 } discordError)
            ImGui.TextWrapped(U8.Get(discordError));
        ImGui.SeparatorText("Feedback Reports"u8);
        settingsDirty |= SettingsText("game-feedback-email", "Feedback Email", playerSettings.FeedbackEmail, s => playerSettings.FeedbackEmail = s.Trim());
        settingsDirty |= SettingsText("game-feedback-endpoint", "Feedback Endpoint", playerSettings.FeedbackEndpoint, s => playerSettings.FeedbackEndpoint = s.Trim());
        ImGui.TextWrapped("Reports are sent to the Feedback Email through this HTTPS endpoint. Leave it empty to open a prefilled email draft instead."u8);
        ImGui.SeparatorText(U8.Get(L("Startup Splash Screens")));
        ImGui.TextWrapped(U8.Get(L("BRUTAL is always first. Its logo is chosen automatically for contrast and displayed unaltered. Custom splashes follow in the order below.")));
        ImGui.TextWrapped(U8.Get(L("BRUTAL stays visible for at least 3 seconds, or as long as your longest custom splash.")));
        ImGui.PushID("BRUTAL"u8);
        ImGui.Text("1. BRUTAL"u8);
        FieldLabel("Background");
        settingsDirty |= SettingsColor("##background", ref playerSettings.BrutalBackground);
        FieldLabel("Duration (seconds)");
        settingsDirty |= ImGui.DragFloat("##duration"u8, ref playerSettings.BrutalSeconds, .1f, PlayerSettings.MinimumBrutalSeconds, 30, flags: ImGuiSliderFlags.AlwaysClamp);
        ImGui.TextDisabled(U8.Get(L(SplashSequence.UseBlackLogo(playerSettings.BrutalBackground) ? "Black logo selected automatically" : "White logo selected automatically")));
        ImGui.PopID();
        var remove = -1;
        var moveFrom = -1;
        var moveTo = -1;
        for (var i = 0; i < playerSettings.Splashes.Count; i++)
        {
            var splash = playerSettings.Splashes[i];
            ImGui.PushID(i);
            ImGui.Separator();
            ImGui.Text(U8.Get($"{i + 2}. {splash.Name}"));
            ImGui.SameLine();
            if (i > 0 && ImGui.SmallButton(U8.Get(L("Up"))))
            {
                moveFrom = i;
                moveTo = i - 1;
            }
            ImGui.SameLine();
            if (i + 1 < playerSettings.Splashes.Count && ImGui.SmallButton(U8.Get(L("Down"))))
            {
                moveFrom = i;
                moveTo = i + 1;
            }
            ImGui.SameLine();
            if (ImGui.SmallButton(U8.Get(L("Remove"))))
                remove = i;
            settingsDirty |= SettingsText("splash-name/" + i, "Name", splash.Name, s => splash.Name = s);
            ImGui.TextWrapped(U8.Get(splash.Image));
            if (ImGui.Button(U8.Get(L("Choose Image..."))))
                OpenPlayerImagePicker(PlayerImagePickerAction.SetSplash, i);
            FieldLabel("Background");
            settingsDirty |= SettingsColor("##background", ref splash.Background);
            FieldLabel("Duration (seconds)");
            settingsDirty |= ImGui.DragFloat("##duration"u8, ref splash.Seconds, .1f, .5f, 30, flags: ImGuiSliderFlags.AlwaysClamp);
            ImGui.PopID();
        }
        if (remove >= 0)
        {
            playerSettings.Splashes.RemoveAt(remove);
            settingsBuffers.Clear();
            settingsDirty = true;
        }
        else if (moveFrom >= 0)
        {
            (playerSettings.Splashes[moveFrom], playerSettings.Splashes[moveTo]) = (playerSettings.Splashes[moveTo], playerSettings.Splashes[moveFrom]);
            settingsBuffers.Clear();
            settingsDirty = true;
        }
        if (ImGui.Button(U8.Get(L("Add Custom Splash..."))))
            OpenPlayerImagePicker(PlayerImagePickerAction.AddSplash);
        ImGui.Separator();
        if (ImGui.Button(U8.Get(L(settingsDirty ? "Save Player Settings *" : "Save Player Settings"))))
            Try(() => { foreach (var section in pluginPlayerSettings) section.Save(); playerSettings.Save(project); settingsDirty = false; viewportDirty = true; status = "Player settings saved."; });
        ImGui.SameLine();
        if (ImGui.Button(U8.Get(L("Revert"))))
            Try(() => { foreach (var section in pluginPlayerSettings) section.Reload(); playerSettings = PlayerSettings.Load(project); settingsBuffers.Clear(); settingsDirty = false; });
        ImGui.SameLine();
        if (ImGui.Button(U8.Get(L(previewSplash ? "Restart Preview" : "Preview Sequence"))))
        {
            previewSplash = true;
            splashPreviewStarted = ImGui.GetTime();
        }
        ImGui.TextWrapped(U8.Get("Saved with the project: " + Path.GetRelativePath(project.Root, PlayerSettings.PathFor(project))));
        if (previewSplash)
            Try(() =>
            {
                var sequence = SplashSequence.Build(playerSettings, project.Root);
                var index = SplashSequence.At(sequence, ImGui.GetTime() - splashPreviewStarted);
                if (index < 0)
                {
                    previewSplash = false;
                    return;
                }
                splashPreview ??= new();
                var size = new float2(ImGui.GetContentRegionAvail().X, 200);
                splashPreview.Draw(sequence[index], ImGui.GetCursorScreenPos(), size);
                ImGui.Dummy(size);
            });
        DrawPlayerImagePicker();
    }
    private void OpenPlayerImagePicker(PlayerImagePickerAction action, int splashIndex = -1)
    {
        EnsureContentIndex();
        playerImagePickerAction = action;
        playerImagePickerSplashIndex = splashIndex;
        playerImageSearch.SetValue(ReadOnlySpan<char>.Empty);
        openPlayerImagePicker = true;
    }
    private void OpenPlayerCursorImagePicker(PlayerCursorKind kind)
    {
        EnsureContentIndex();
        playerImagePickerAction = PlayerImagePickerAction.SetCursor;
        playerImagePickerCursorKind = kind;
        playerCursorPreviewKind = kind;
        playerImagePickerSplashIndex = -1;
        playerImageSearch.SetValue(ReadOnlySpan<char>.Empty);
        openPlayerImagePicker = true;
    }
    private void DrawGameIconPreviews()
    {
        var imagePath = playerSettings.Icon.Length > 0
            ? PlayerSettings.ResolveImage(project.Root, playerSettings.Icon)
            : Path.Combine(AppContext.BaseDirectory, "Branding", "engine-icon.png");
        if (imagePath != playerIconPreviewPath)
        {
            playerIconPreviewPath = imagePath;
            playerIconPreviewError = null;
        }
        if (playerIconPreviewError != null)
        {
            ImGui.TextWrapped(U8.Get("Could not preview the game icon: " + playerIconPreviewError));
            return;
        }
        try
        {
            playerIconPreview ??= new();
            playerIconPreview.DrawIconSizes(imagePath);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException or NotSupportedException)
        {
            playerIconPreviewError = error.Message;
            ImGui.TextWrapped(U8.Get("Could not preview the game icon: " + error.Message));
        }
    }
    private void DrawPlayerCursorPreview(PlayerCursorSettings cursor, PlayerCursorKind kind)
    {
        var imagePath = PlayerSettings.ResolveImage(project.Root, cursor.Image);
        if (imagePath != playerCursorPreviewPath)
        {
            playerCursorPreviewPath = imagePath;
            playerCursorPreviewError = null;
        }
        if (playerCursorPreviewError != null)
        {
            ImGui.TextWrapped(U8.Get($"Could not preview the {CursorKindLabel(kind)} cursor: " + playerCursorPreviewError));
            return;
        }
        try
        {
            playerCursorPreview ??= new();
            ImGui.Text(U8.Get(L("Preview: ") + CursorKindLabel(kind)));
            playerCursorPreview.DrawCursor(imagePath, ImGui.GetContentRegionAvail().X, cursor.Scale, cursor.HotspotX, cursor.HotspotY);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException or NotSupportedException)
        {
            playerCursorPreviewError = error.Message;
            ImGui.TextWrapped(U8.Get($"Could not preview the {CursorKindLabel(kind)} cursor: " + error.Message));
        }
    }
    private void DrawPlayerCursorTable()
    {
        if (!ImGui.BeginTable("player-cursor-shapes"u8, 5, ImGuiTableFlags.Borders | ImGuiTableFlags.Resizable | ImGuiTableFlags.RowBg))
            return;
        ImGui.TableSetupColumn(U8.Get(L("Shape")));
        ImGui.TableSetupColumn(U8.Get(L("Texture")));
        ImGui.TableSetupColumn(U8.Get(L("Scale")));
        ImGui.TableSetupColumn(U8.Get(L("Hotspot")));
        ImGui.TableSetupColumn(U8.Get(L("Preview")));
        ImGui.TableHeadersRow();
        foreach (var (kind, index) in Enum.GetValues<PlayerCursorKind>().Select((kind, index) => (kind, index)))
        {
            var cursor = playerSettings.GetCursor(kind);
            var assigned = cursor.Image.Length > 0;
            ImGui.PushID(index);
            ImGui.TableNextRow();
            ImGui.TableNextColumn();
            ImGui.Text(U8.Get(L(CursorKindLabel(kind))));
            ImGui.TableNextColumn();
            if (assigned)
                ImGui.TextWrapped(U8.Get(cursor.Image));
            else
                ImGui.TextDisabled(U8.Get(L("System Default")));
            if (ImGui.Button(U8.Get(L(assigned ? "Replace..." : "Assign Texture..."))))
                OpenPlayerCursorImagePicker(kind);
            if (assigned)
            {
                ImGui.SameLine();
                if (ImGui.Button(U8.Get(L("Use Default"))))
                {
                    cursor.Image = "";
                    cursor.Scale = 1;
                    cursor.HotspotX = 0;
                    cursor.HotspotY = 0;
                    settingsDirty = true;
                    if (playerCursorPreviewKind == kind)
                        playerCursorPreviewKind = PlayerCursorKind.Arrow;
                    if (kind == PlayerCursorKind.Arrow)
                    {
                        playerCursorPreviewPath = null;
                        playerCursorPreviewError = null;
                    }
                }
            }
            ImGui.TableNextColumn();
            ImGui.BeginDisabled(!assigned);
            ImGui.SetNextItemWidth(-1);
            if (ImGui.DragFloat("##cursor-scale"u8, ref cursor.Scale, .05f, .25f, 4, "%.2fx"u8, ImGuiSliderFlags.AlwaysClamp))
                settingsDirty = true;
            ImGui.TableNextColumn();
            var hotspot = new float2(cursor.HotspotX * 100, cursor.HotspotY * 100);
            ImGui.SetNextItemWidth(-1);
            if (ImGui.DragFloat2("##cursor-hotspot"u8, ref hotspot, .5f, 0, 100, "%.0f%%"u8, ImGuiSliderFlags.AlwaysClamp))
            {
                cursor.HotspotX = hotspot.X / 100;
                cursor.HotspotY = hotspot.Y / 100;
                settingsDirty = true;
            }
            ImGui.EndDisabled();
            ImGui.TableNextColumn();
            if (assigned && ImGui.SmallButton(U8.Get(L("Preview"))))
                playerCursorPreviewKind = kind;
            ImGui.PopID();
        }
        ImGui.EndTable();
    }
    private static string CursorKindLabel(PlayerCursorKind kind) => kind switch
    {
        PlayerCursorKind.Arrow => "Arrow",
        PlayerCursorKind.TextInput => "Text Input",
        PlayerCursorKind.ResizeAll => "Resize All",
        PlayerCursorKind.ResizeNS => "Resize Vertical",
        PlayerCursorKind.ResizeEW => "Resize Horizontal",
        PlayerCursorKind.ResizeNESW => "Resize Diagonal (NE-SW)",
        PlayerCursorKind.ResizeNWSE => "Resize Diagonal (NW-SE)",
        PlayerCursorKind.Hand => "Clickable / Hand",
        PlayerCursorKind.Wait => "Wait",
        PlayerCursorKind.Progress => "Progress",
        PlayerCursorKind.NotAllowed => "Not Allowed",
        _ => kind.ToString()
    };
    private void DrawPlayerImagePicker()
    {
        if (playerImagePickerAction == null)
            return;
        if (openPlayerImagePicker)
        {
            ImGui.OpenPopup("Choose Content Image"u8);
            openPlayerImagePicker = false;
        }
        ImGui.SetNextWindowSize(new float2(560, 440), ImGuiCond.Appearing);
        if (!ImGui.BeginPopupModal("Choose Content Image"u8, ImGuiWindowFlags.NoSavedSettings))
            return;
        ImGui.TextWrapped(U8.Get(L("Choose a compatible texture from the project's Assets. The selected image is copied into ProjectSettings for portable player settings.")));
        ImGui.SetNextItemWidth(-1);
        ImGui.InputTextWithHint("##player-image-search"u8, U8.Get(L("Filter textures...")), playerImageSearch);
        ImGui.Separator();
        if (!contentIndexReady)
            ImGui.TextWrapped(U8.Get(contentIndexError == null ? "Indexing project assets..." : "Could not load project assets: " + contentIndexError));
        else
        {
            var filter = playerImageSearch.ToString();
            var images = contentEntries.Where(IsCompatiblePlayerImage)
                .Where(entry => filter.Length == 0 || (entry.Name + " " + entry.Path).Contains(filter, StringComparison.OrdinalIgnoreCase))
                .OrderBy(entry => entry.Path, ContentNameComparer).ToArray();
            if (ImGui.BeginChild("Player image assets"u8, new float2(0, 330)))
            {
                foreach (var entry in images)
                {
                    var label = "Assets/" + entry.Path;
                    ImGui.PushID(U8.Get(entry.Id ?? entry.Path));
                    if (ImGui.Selectable(U8.Get(label)))
                        Try(() => SelectPlayerImage(entry));
                    if (ImGui.IsItemHovered())
                        ImGui.SetTooltip(U8.Get(entry.Type));
                    ImGui.PopID();
                }
                ImGui.EndChild();
            }
            if (images.Length == 0)
                ImGui.TextDisabled(U8.Get(L("No compatible textures found in Assets.")));
        }
        ImGui.Separator();
        if (ImGui.Button("Cancel"u8))
        {
            playerImagePickerAction = null;
            playerImagePickerSplashIndex = -1;
            ImGui.CloseCurrentPopup();
        }
        ImGui.EndPopup();
    }
    private static bool IsCompatiblePlayerImage(ContentEntry entry)
        => Path.GetExtension(entry.PackagePath).ToLowerInvariant() is ".png" or ".jpg" or ".jpeg" or ".bmp" or ".tga";
    private void SelectPlayerImage(ContentEntry entry)
    {
        var fullPath = ContentFullPath(entry);
        if (!File.Exists(fullPath))
            throw new FileNotFoundException("The selected content texture could not be found.", fullPath);
        var action = playerImagePickerAction ?? throw new InvalidOperationException("No player image selection is active.");
        var image = action switch
        {
            PlayerImagePickerAction.SetIcon => PlayerSettings.ImportIcon(project, fullPath),
            PlayerImagePickerAction.SetCursor => PlayerSettings.ImportCursorImage(project, fullPath),
            _ => PlayerSettings.ImportImage(project, fullPath)
        };
        switch (action)
        {
            case PlayerImagePickerAction.SetIcon:
                playerSettings.Icon = image;
                break;
            case PlayerImagePickerAction.SetCursor:
                playerSettings.GetCursor(playerImagePickerCursorKind).Image = image;
                playerCursorPreviewKind = playerImagePickerCursorKind;
                break;
            case PlayerImagePickerAction.SetSplash:
                if (playerImagePickerSplashIndex < 0 || playerImagePickerSplashIndex >= playerSettings.Splashes.Count)
                    throw new InvalidOperationException("The selected startup splash is no longer available.");
                playerSettings.Splashes[playerImagePickerSplashIndex].Image = image;
                break;
            case PlayerImagePickerAction.AddSplash:
                playerSettings.Splashes.Add(new()
                {
                    Name = Path.GetFileNameWithoutExtension(entry.Name),
                    Image = image
                });
                break;
            default:
                throw new InvalidOperationException("No player image selection is active.");
        }
        settingsDirty = true;
        playerImagePickerAction = null;
        playerImagePickerSplashIndex = -1;
        playerImagePickerCursorKind = PlayerCursorKind.Arrow;
        ImGui.CloseCurrentPopup();
    }
    private void ApplyUserPreferences()
    {
        editorUiScale.SetTheme(userPreferences.Theme == "Light");
        editorUiScale.Apply(window == null ? new float2(1440, 900) : new float2(window.Size.X, window.Size.Y), userPreferences.UiScale);
    }
    private void PreferencesPanel()
    {
        FieldLabel("Source IDE");
        var ideChanged = false;
        if (ImGui.BeginCombo("##source-ide"u8, U8.Get(userPreferences.SourceIde)))
        {
            foreach (var ide in new[] { "Rider", "VS Code", "Visual Studio", "Custom" })
            {
                if (ImGui.Selectable(U8.Get(ide), userPreferences.SourceIde == ide))
                {
                    userPreferences.SourceIde = ide;
                    ideChanged = true;
                }
            }
            ImGui.EndCombo();
        }
        ideChanged |= SettingsText("source-ide-executable", "IDE Executable (optional override)", userPreferences.SourceIdeExecutable,
            value => userPreferences.SourceIdeExecutable = value.Trim().Trim('"'));
        ImGui.TextWrapped("Open in IDE uses this executable with the selected C# file as an argument. Custom requires an executable path."u8);
        if (ideChanged)
        {
            Try(userPreferences.Save);
        }
        var changed = false;
        ImGui.SeparatorText("GPU Debugging"u8);
        changed |= ImGui.Checkbox("Enable RenderDoc on editor startup"u8, ref userPreferences.RenderDocEnabled);
        changed |= SettingsText("renderdoc-library", "RenderDoc Library Path", userPreferences.RenderDocLibrary, s => userPreferences.RenderDocLibrary = s.Trim());
        ImGui.TextWrapped("Leave the path empty to detect RenderDoc. Reopen the editor after changing these settings so capture hooks load before the graphics context."u8);
        if (ImGui.Button("Open GPU Debugger"u8))
            gpuDebuggerOpen = true;
        ImGui.SeparatorText(U8.Get(L("Appearance")));
        FieldLabel("Editor Language");
        if (ImGui.BeginCombo("##editor-language"u8, U8.Get(L(EditorLocalization.LanguageName(userPreferences.Language)))))
        {
            foreach (var (language, label) in new[] { ("en", "English"), ("zh-Hans", "简体中文") })
                if (ImGui.Selectable(U8.Get(L(label)), userPreferences.Language == language))
                {
                    userPreferences.Language = language;
                    changed = true;
                }
            ImGui.EndCombo();
        }
        FieldLabel("Theme");
        if (ImGui.BeginCombo("##theme"u8, U8.Get(L(userPreferences.Theme))))
        {
            foreach (var theme in new[] { "Dark", "Light" })
            if (ImGui.Selectable(U8.Get(L(theme)), userPreferences.Theme == theme))
            {
                userPreferences.Theme = theme;
                changed = true;
            }
            ImGui.EndCombo();
        }
        FieldLabel("UI Scale");
        changed |= ImGui.SliderFloat("##ui-scale"u8, ref userPreferences.UiScale, .75f, 2);
        if (ImGui.Button(U8.Get(L("Choose Editor Font..."))))
            Try(() => { var path = dialogs?.PickFont(userPreferences.FontPath); if (path != null) { userPreferences.FontPath = path; userPreferences.Save(); } });
        ImGui.TextWrapped(U8.Get(userPreferences.FontPath.Length > 0 ? $"{userPreferences.FontPath} ({L("applies after reopening the editor")})" : L("System font (font changes apply after reopening the editor).")));
        ImGui.SeparatorText(U8.Get(L("Scene View")));
        FieldLabel("Navigation Speed");
        changed |= ImGui.DragFloat("##scene-speed"u8, ref userPreferences.SceneSpeed, .5f, 1, 100, flags: ImGuiSliderFlags.AlwaysClamp);
        changed |= ImGui.Checkbox(U8.Get(L("Show 3D Grid")), ref showGrid);
        userPreferences.ShowGrid = showGrid;
        changed |= ImGui.Checkbox(U8.Get(L("Reopen Last Scene")), ref userPreferences.RememberScene);
        ImGui.SeparatorText(U8.Get(L("Code Compilation")));
        changed |= ImGui.Checkbox(U8.Get(L("Compile code changes when the editor regains focus")), ref userPreferences.AutoCompileOnFocus);
        ImGui.TextWrapped(U8.Get(L("When enabled (the default), BrutalForge watches C# files in the player project and its project references. Changes are compiled after you return focus to the editor, which lets you save from another code editor first. Turn this off to compile manually instead.")));
        changed |= ImGui.Checkbox(U8.Get(L("Compile on Save (does not wait for refocus)")), ref userPreferences.CompileOnSave);
        ImGui.TextWrapped(U8.Get(L("Overrides the refocus delay: compile after a watched C# file has finished changing, even while BrutalForge remains focused. During Play, the game process is stopped, rebuilt, and restarted; gameplay state resets. The hammer button in the top-right starts a manual compile or restarts Play after compiling.")));
        ImGui.SeparatorText(U8.Get(L("Console")));
        changed |= ImGui.Checkbox(U8.Get(L("Collapse Duplicates")), ref preferences.ConsoleCollapse);
        changed |= ImGui.Checkbox(U8.Get(L("Clear on Play")), ref preferences.ConsoleClearOnPlay);
        changed |= ImGui.Checkbox(U8.Get(L("Pause on Error")), ref preferences.ConsoleErrorPause);
        if (changed)
        {
            ApplyUserPreferences();
            Try(() => { userPreferences.Save(); preferences.Save(document.Path); });
        }
        ImGui.TextWrapped(U8.Get(L("Editor preferences are saved for your user account. Player Settings are saved with the game project.")));
    }
}
