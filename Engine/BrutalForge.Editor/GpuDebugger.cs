using System.Text;
using System.Text.Json;
using Brutal.RenderDocApi;
using Brutal.ImGuiApi;
using Brutal.Strings;
using BrutalForge.Runtime.Text;

namespace BrutalForge.Editor;

public sealed partial class EditorApp
{
    private bool gpuDebuggerOpen;
    private readonly ImInputString renderDocCapturePath = new(512);
    private string renderDocStatus = "RenderDoc is disabled. Enable it in the GPU Debugger or Preferences and reopen the editor.";
    private bool renderDocRequested, renderDocPreferenceAtStartup;
    private void InitializeGpuDebugging()
    {
        using var process = System.Diagnostics.Process.GetCurrentProcess();
        var injected = process.Modules.Cast<System.Diagnostics.ProcessModule>().Any(m => m.ModuleName.Equals("renderdoc.dll", StringComparison.OrdinalIgnoreCase) || m.ModuleName.StartsWith("librenderdoc.so", StringComparison.OrdinalIgnoreCase));
        renderDocPreferenceAtStartup = userPreferences.RenderDocEnabled;
        renderDocRequested = injected || userPreferences.RenderDocEnabled || Environment.GetCommandLineArgs().Any(a => a.Equals("--renderdoc", StringComparison.OrdinalIgnoreCase));
        if (!renderDocRequested)
            return;
        LoadRenderDocApi();
    }
    private void LoadRenderDocApi()
    {
        try
        {
            var loaded = userPreferences.RenderDocLibrary.Length > 0 ? RenderDoc.LoadApi(customSearchPaths: [userPreferences.RenderDocLibrary]) : RenderDoc.LoadApi();
            renderDocStatus = loaded ? "RenderDoc is ready. Capture a frame or open the replay UI." : "RenderDoc could not load. Install RenderDoc or set its library path in Preferences, then reopen the editor.";
            if (loaded)
            {
                var captures = Path.Combine(project.Root, "artifacts", "RenderDoc");
                Directory.CreateDirectory(captures);
                RenderDoc.CaptureFilePathTemplate = Encoding.UTF8.GetBytes(Path.Combine(captures, "capture"));
                ApplySavedRenderDocPreferences();
            }
        }
        catch (Exception error) when (error is DllNotFoundException or BadImageFormatException or EntryPointNotFoundException or IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            renderDocStatus = "RenderDoc unavailable: " + error.Message;
        }
    }
    private void ApplySavedRenderDocPreferences()
    {
        if (userPreferences.RenderDocOverlayBits is int overlayBits)
            RenderDoc.OverlayBits = (OverlayBits)overlayBits;
        if (userPreferences.RenderDocCapturePath is { } path)
            RenderDoc.CaptureFilePathTemplate = Encoding.UTF8.GetBytes(path);
        foreach (var option in typeof(RenderDoc.CaptureOptions).GetProperties())
        {
            if (!userPreferences.RenderDocCaptureOptions.TryGetValue(option.Name, out var stored))
                continue;
            object? value = null;
            if (option.PropertyType == typeof(bool) && stored.ValueKind is JsonValueKind.True or JsonValueKind.False)
                value = stored.GetBoolean();
            else if (option.PropertyType == typeof(float) && stored.TryGetSingle(out var single) && float.IsFinite(single))
                value = single;
            else if (option.PropertyType == typeof(uint) && stored.TryGetUInt32(out var unsigned))
                value = unsigned;
            if (value != null)
                option.SetValue(null, value);
        }
    }
    private void OpenRenderDocReplayUi()
    {
        if (RenderDoc.IsTargetControlConnected)
            RenderDoc.ShowReplayUI();
        else
            RenderDoc.LaunchReplayUI(true, default);
    }
    private void SetRenderDocWindow()
    {
        if (RenderDoc.IsAvailable && OperatingSystem.IsWindows() && window != null)
            RenderDoc.SetActiveWindow(0, Brutal.GlfwApi.Glfw.PInvoke.GetWin32Window(window));
    }
    private void DrawGpuDebugger()
    {
        if (gpuDebuggerOpen)
        {
            if (ImGui.Begin("GPU Debugger"u8, ref gpuDebuggerOpen))
            {
                var enableRenderDoc = userPreferences.RenderDocEnabled;
                if (ImGui.Checkbox("Enable RenderDoc at startup"u8, ref enableRenderDoc))
                {
                    userPreferences.RenderDocEnabled = enableRenderDoc;
                    Try(() => userPreferences.Save());
                }
                if (enableRenderDoc != renderDocPreferenceAtStartup)
                {
                    if (enableRenderDoc && RenderDoc.IsAvailable)
                        ImGui.TextWrapped("Preference saved. RenderDoc is already active for this session; restart to enable it automatically at startup."u8);
                    else if (enableRenderDoc)
                        ImGui.TextWrapped("Preference saved. Restart the editor to load RenderDoc before graphics initialization."u8);
                    else if (RenderDoc.IsAvailable)
                        ImGui.TextWrapped("Preference saved. RenderDoc hooks remain active until restart; restart to remove them and restore normal performance."u8);
                    else
                        ImGui.TextWrapped("Preference saved. RenderDoc will remain disabled after restart."u8);
                }
                else if (RenderDoc.IsAvailable)
                    ImGui.TextWrapped("RenderDoc is loaded and can add performance overhead, even when not capturing."u8);
                else
                    ImGui.TextWrapped("RenderDoc hooks are inactive. Enable this setting and restart to load them before graphics initialization."u8);
                ImGui.SeparatorText("RenderDoc"u8);
                ImGui.TextWrapped(U8.Get(renderDocStatus));
                ImGui.BeginDisabled(!RenderDoc.IsAvailable);
                if (ImGui.Button("Capture Next Frame"u8))
                    RenderDoc.TriggerCapture();
                ImGui.SameLine();
                if (ImGui.Button("Open RenderDoc"u8))
                    OpenRenderDocReplayUi();
                if (RenderDoc.IsAvailable)
                    ImGui.Text(U8.Get($"Saved captures: {RenderDoc.NumCaptures}"));
                ImGui.EndDisabled();
                DrawAdvancedRenderDocTools();
                if (!renderDocRequested && !userPreferences.RenderDocEnabled)
                    ImGui.TextWrapped("Enable RenderDoc above or in Preferences before opening a graphics context, or launch the editor with --renderdoc."u8);
            }
            ImGui.End();
        }
    }
    private void DrawAdvancedRenderDocTools()
    {
        if (!ImGui.TreeNode("Advanced RenderDoc"u8))
            return;
        if (!RenderDoc.IsAvailable)
        {
            ImGui.TextWrapped(U8.Get(renderDocStatus));
            ImGui.BeginDisabled(RenderDoc.ApiLoaded);
            if (ImGui.Button("Load RenderDoc API"u8))
            {
                renderDocRequested = true;
                LoadRenderDocApi();
            }
            ImGui.EndDisabled();
            if (RenderDoc.ApiLoaded && ImGui.Button("Remove RenderDoc hooks"u8))
                RenderDoc.RemoveHooks();
            ImGui.TreePop();
            return;
        }

        var preferencesChanged = false;
        var overlayBits = RenderDoc.OverlayBits;
        var overlayEnabled = (overlayBits & OverlayBits.Enabled) != 0;
        if (ImGui.Checkbox("Enable overlay"u8, ref overlayEnabled))
        {
            RenderDoc.OverlayBits = overlayEnabled ? overlayBits | OverlayBits.Enabled : overlayBits & ~OverlayBits.Enabled;
            userPreferences.RenderDocOverlayBits = (int)RenderDoc.OverlayBits;
            preferencesChanged = true;
        }
        if (ImGui.TreeNode("Overlay entries"u8))
        {
            overlayBits = RenderDoc.OverlayBits;
            var overlayChanged = false;
            foreach (var flag in Enum.GetValues<OverlayBits>())
            {
                if (flag is OverlayBits.None or OverlayBits.Enabled or OverlayBits.Default or OverlayBits.All)
                    continue;
                var enabled = (overlayBits & flag) != 0;
                if (ImGui.Checkbox(U8.Get(flag.ToString()), ref enabled))
                {
                    overlayBits = enabled ? overlayBits | flag : overlayBits & ~flag;
                    overlayChanged = true;
                }
            }
            if (overlayChanged)
            {
                RenderDoc.OverlayBits = overlayBits;
                userPreferences.RenderDocOverlayBits = (int)overlayBits;
                preferencesChanged = true;
            }
            ImGui.TreePop();
        }
        if (ImGui.Button(RenderDoc.IsTargetControlConnected ? "Focus RenderDoc app"u8 : "Open RenderDoc app"u8))
            OpenRenderDocReplayUi();
        if (ImGui.TreeNode("More RenderDoc tools"u8))
        {
            ImGui.Text(U8.Get($"Target control connected: {RenderDoc.IsTargetControlConnected}"));
            if (ImGui.Button("Launch replay UI"u8))
                RenderDoc.LaunchReplayUI(true, default);
            if (ImGui.Button("Show replay UI"u8))
                RenderDoc.ShowReplayUI();
            if (ImGui.Button("Set active window"u8))
                SetRenderDocWindow();
            if (ImGui.Button("Unload crash handler"u8))
                RenderDoc.UnloadCrashHandler();
            if (ImGui.Button("Remove RenderDoc hooks"u8))
                RenderDoc.RemoveHooks();
            ImGui.TreePop();
        }
        if (ImGui.TreeNode("Capture options"u8))
        {
            foreach (var option in typeof(RenderDoc.CaptureOptions).GetProperties())
            {
                if (option.PropertyType == typeof(bool))
                {
                    var value = (bool)option.GetValue(null)!;
                    if (ImGui.Checkbox(U8.Get(option.Name), ref value))
                    {
                        option.SetValue(null, value);
                        userPreferences.RenderDocCaptureOptions[option.Name] = JsonSerializer.SerializeToElement(value);
                        preferencesChanged = true;
                    }
                }
                else if (option.PropertyType == typeof(float))
                {
                    var value = (float)option.GetValue(null)!;
                    if (ImGui.InputFloat(U8.Get(option.Name), ref value))
                    {
                        option.SetValue(null, value);
                        userPreferences.RenderDocCaptureOptions[option.Name] = JsonSerializer.SerializeToElement(value);
                        preferencesChanged = true;
                    }
                }
                else if (option.PropertyType == typeof(uint))
                {
                    var raw = (uint)option.GetValue(null)!;
                    var value = (int)Math.Min(raw, int.MaxValue);
                    if (ImGui.InputInt(U8.Get(option.Name), ref value))
                    {
                        var updated = (uint)Math.Max(0, value);
                        option.SetValue(null, updated);
                        userPreferences.RenderDocCaptureOptions[option.Name] = JsonSerializer.SerializeToElement(updated);
                        preferencesChanged = true;
                    }
                }
            }
            renderDocCapturePath.SetValue(RenderDoc.CaptureFilePathTemplate);
            ImGui.Text("Capture file path template"u8);
            ImGui.SameLine();
            if (ImGui.InputText("##renderdoc-capture-path"u8, renderDocCapturePath))
            {
                RenderDoc.CaptureFilePathTemplate = renderDocCapturePath.ValueSpan;
                userPreferences.RenderDocCapturePath = Utf8.GetString(renderDocCapturePath.ValueSpan);
                preferencesChanged = true;
            }
            ImGui.TreePop();
        }
        var captureCount = RenderDoc.NumCaptures;
        if (ImGui.TreeNode(U8.Get($"Captures ({captureCount})")))
        {
            if (ImGui.Button("Trigger capture"u8))
                RenderDoc.TriggerCapture();
            if (captureCount == 0)
                ImGui.TextDisabled("No captures yet."u8);
            else if (ImGui.BeginTable("renderdoc-captures"u8, 4, ImGuiTableFlags.Borders))
            {
                ImGui.TableSetupColumn("#"u8, ImGuiTableColumnFlags.WidthFixed);
                ImGui.TableSetupColumn("Time"u8, ImGuiTableColumnFlags.WidthFixed);
                ImGui.TableSetupColumn("File"u8);
                ImGui.TableSetupColumn(""u8, ImGuiTableColumnFlags.WidthFixed);
                ImGui.TableHeadersRow();
                for (var i = 0; i < captureCount; i++)
                {
                    ImGui.PushID(i);
                    ImGui.TableNextRow();
                    ImGui.TableNextColumn();
                    ImGui.Text(U8.Get($"#{i}"));
                    if (RenderDoc.TryGetCapture(i, out var path, out var time))
                    {
                        ImGui.TableNextColumn();
                        ImGui.Text(U8.Get($"{time:g}"));
                        ImGui.TableNextColumn();
                        ImGui.Text($"<{Utf8.Path.GetFileName(path)}>");
                        ImGui.TableNextColumn();
                        if (ImGui.Button("Open"u8))
                            OpenRenderDocReplayUi();
                    }
                    else
                    {
                        ImGui.TableNextColumn();
                        ImGui.Text("N/A"u8);
                        ImGui.TableNextColumn();
                        ImGui.Text("N/A"u8);
                        ImGui.TableNextColumn();
                    }
                    ImGui.PopID();
                }
                ImGui.EndTable();
            }
            ImGui.TreePop();
        }
        if (preferencesChanged)
            Try(() => userPreferences.Save());
        ImGui.TreePop();
    }
}
