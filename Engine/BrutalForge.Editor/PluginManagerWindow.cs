using System.Runtime.InteropServices;
using Brutal.ImGuiApi;
using Brutal.Numerics;
using BrutalForge.Runtime.Physics;
using BrutalForge.Runtime.Plugins;
using BrutalForge.Runtime.Text;

namespace BrutalForge.Editor;

public sealed partial class EditorApp
{
    private bool pluginManagerOpen;
    private PluginManager? pluginManager;
    private PluginCatalogEntry[] pluginCatalog = [];
    private Task<PluginCatalogEntry[]>? pluginCatalogTask;
    private Task? pluginOperation;
    private string pluginStatus = "", pluginSelected = "";
    private readonly ImInputString pluginSearch = new(256), pluginRegistryUrl = new(2048);
    private int pluginFilter;
    private PluginManager Packages => pluginManager ??= new(project.Root);
    private void OpenPluginManager()
    {
        pluginManagerOpen = true;
        RefreshPluginCatalog();
    }
    private void RefreshPluginCatalog()
    {
        if (pluginCatalogTask != null)
            return;
        pluginCatalogTask = Task.Run(async () =>
        {
            var (entries, failures) = await Packages.ReadAllAsync();
            pluginStatus = failures.Length == 0 ? "Catalog refreshed." : string.Join("\n", failures);
            return entries.OrderBy(entry => entry.Builtin ? 0 : entry.Trust == PluginRegistrySource.Community ? 2 : 1).ThenBy(entry => entry.Name, StringComparer.Ordinal).ToArray();
        });
    }
    private void PluginOperation(Func<Task> operation)
    {
        if (pluginOperation != null)
            return;
        pluginStatus = "Working...";
        pluginOperation = Task.Run(operation);
    }
    private void PluginManagerWindow()
    {
        if (!pluginManagerOpen)
            return;
        if (pluginCatalogTask?.IsCompleted == true)
        {
            try
            {
                pluginCatalog = pluginCatalogTask.GetAwaiter().GetResult();
            }
            catch (Exception error) { pluginStatus = error.Message; }
            pluginCatalogTask = null;
        }
        if (pluginOperation?.IsCompleted == true)
        {
            try
            {
                pluginOperation.GetAwaiter().GetResult();
                pluginStatus = "Done. Runtime changes apply on the next Play session. Restart the editor to apply editor plugin changes.";
            }
            catch (Exception error) { pluginStatus = error.GetBaseException().Message; }
            pluginOperation = null;
        }
        ImGui.SetNextWindowSize(new float2(850, 610), ImGuiCond.FirstUseEver);
        if (ImGui.Begin("Package Manager"u8, ref pluginManagerOpen, ImGuiWindowFlags.NoDocking | ImGuiWindowFlags.NoCollapse))
        {
            var busy = pluginCatalogTask != null || pluginOperation != null;
            ImGui.SetNextItemWidth(280);
            ImGui.InputTextWithHint("##plugin-search"u8, "Search plugins"u8, pluginSearch);
            ImGui.SameLine();
            ImGui.SetNextItemWidth(150);
            ImGui.Combo("##plugin-filter"u8, ref pluginFilter, "All packages\0Installed\0Available\0"u8);
            ImGui.SameLine();
            ImGui.BeginDisabled(busy);
            if (ImGui.Button("Refresh"u8))
                RefreshPluginCatalog();
            ImGui.EndDisabled();
            ImGui.SameLine();
            ImGui.BeginDisabled(busy || play != null);
            if (ImGui.Button("Install from file..."u8))
                Try(() => { var path = dialogs?.PickFile(document.Path, false); if (path != null) PluginOperation(() => Packages.InstallFileAsync(path)); });
            ImGui.EndDisabled();
            ImGui.Separator();
            IReadOnlyList<InstalledPlugin> installed;
            try
            {
                installed = Packages.Installed;
            }
            catch (Exception error) { installed = []; pluginStatus = "Plugin lock: " + error.Message; busy = true; }
            var search = pluginSearch.ToString();
            if (ImGui.BeginChild("Package list"u8, new float2(270, -155)))
            {
                foreach (var entry in pluginCatalog.Where(entry => (search.Length == 0 || (entry.Name + " " + entry.Description + " " + entry.Id).Contains(search, StringComparison.OrdinalIgnoreCase)) && (pluginFilter == 0 || (pluginFilter == 1) == (entry.Builtin || installed.Any(plugin => plugin.Id == entry.Id)))))
                {
                    var key = entry.Id + "@" + entry.Version;
                    var tag = entry.Builtin ? " (built in)" : installed.Any(plugin => plugin.Id == entry.Id) ? " (installed)" : entry.Trust == PluginRegistrySource.Community ? " (community)" : entry.Trust == PluginRegistrySource.Local ? " (local build)" : "";
                    if (ImGui.Selectable(U8.Get(entry.Name + tag + "##" + key), pluginSelected == key))
                        pluginSelected = key;
                }
                foreach (var item in installed.Where(item => pluginFilter != 2 && item.Id.Contains(search, StringComparison.OrdinalIgnoreCase) && !pluginCatalog.Any(entry => entry.Id == item.Id)))
                if (ImGui.Selectable(U8.Get(item.Id + " (installed)"), pluginSelected == item.Id))
                    pluginSelected = item.Id;
            }
            ImGui.EndChild();
            ImGui.SameLine();
            if (ImGui.BeginChild("Package details"u8, new float2(0, -155)))
            {
                var entry = pluginCatalog.FirstOrDefault(entry => entry.Id + "@" + entry.Version == pluginSelected);
                if (entry == null && installed.FirstOrDefault(item => item.Id == pluginSelected) is { } local)
                {
                    var manifest = Path.Combine(Packages.InstalledDirectory(local), "plugin.json");
                    if (File.Exists(manifest))
                        entry = PluginJson.Read<PluginCatalogEntry>(manifest);
                }
                if (entry != null)
                {
                    ImGui.Text(U8.Get(entry.Name));
                    ImGui.TextWrapped(U8.Get(entry.Id + "  " + entry.Version + "  |  " + entry.Category));
                    ImGui.Separator();
                    ImGui.TextWrapped(U8.Get(entry.Description));
                    ImGui.TextWrapped(U8.Get("Author: " + entry.Author));
                    ImGui.TextWrapped(U8.Get("License: " + entry.License));
                    if (entry.Website.Length > 0)
                        ImGui.TextWrapped(U8.Get(entry.Website));
                    if (entry.Repository.Length > 0)
                        ImGui.TextWrapped(U8.Get("Repository: " + entry.Repository));
                    if (entry.Source.Length > 0)
                        ImGui.TextWrapped(U8.Get("Source: " + entry.Source));
                    if (entry.Trust == PluginRegistrySource.Community)
                        ImGui.TextColored(new float4(1, .75f, .3f, 1), "Community plugin: not reviewed by BrutalForge. Installing runs its code in the editor and player; install only plugins you trust."u8);
                    var current = installed.FirstOrDefault(item => item.Id == entry.Id);
                    ImGui.BeginDisabled(busy || play != null);
                    if (entry.Builtin)
                        ImGui.TextWrapped("Included with the engine and enabled by default."u8);
                    else if (current == null)
                    {
                        var compatible = entry.Platforms.Length == 0 || entry.Platforms.Contains(RuntimeInformation.RuntimeIdentifier);
                        ImGui.BeginDisabled(!compatible || entry.DownloadUrl.Length == 0);
                        if (ImGui.Button("Install"u8))
                            PluginOperation(() => Packages.InstallAsync(entry));
                        ImGui.EndDisabled();
                        if (!compatible)
                            ImGui.TextWrapped(U8.Get("Supported platforms: " + string.Join(", ", entry.Platforms)));
                    }
                    else
                    {
                        var ready = entry.RuntimeFile.Length == 0 || File.Exists(Path.Combine(Packages.InstalledDirectory(current), entry.RuntimeFile));
                        ImGui.BeginDisabled(!ready);
                        var enabled = current.Enabled;
                        if (ImGui.Checkbox("Enabled"u8, ref enabled))
                            Try(() => Packages.SetEnabled(current.Id, enabled));
                        ImGui.EndDisabled();
                        if (ImGui.Button("Remove"u8))
                            PluginOperation(() => Task.Run(() => Packages.Remove(current.Id)));
                        if (entry.RuntimeFile.Length > 0)
                        {
                            var present = File.Exists(Path.Combine(Packages.InstalledDirectory(current), entry.RuntimeFile));
                            var backend = entry.AudioBackendId.Length > 0 || entry.PhysicsBackend3DId.Length > 0 || entry.PhysicsBackend2DId.Length > 0;
                            ImGui.TextWrapped(U8.Get(present
                                ? backend ? "Runtime ready. Select this backend in Project Settings." : "Runtime ready."
                                : "Add " + entry.RuntimeFile + " from your SDK to enable this package."));
                            if (!present && ImGui.Button("Add runtime DLL..."u8))
                                Try(() => { var source = dialogs?.PickCustomAssetFile(document.Path, "Plugin native runtime", ["dll", "so", "dylib"]); if (source != null) Packages.AddRuntime(current.Id, source); });
                        }
                    }
                    ImGui.EndDisabled();
                }
                else
                {
                    var current = installed.FirstOrDefault(item => item.Id == pluginSelected);
                    if (current != null)
                    {
                        ImGui.Text(U8.Get(current.Id + " " + current.Version));
                        ImGui.BeginDisabled(busy || play != null);
                        if (ImGui.Button("Remove"u8))
                            PluginOperation(() => Task.Run(() => Packages.Remove(current.Id)));
                        ImGui.EndDisabled();
                    }
                    else
                        ImGui.TextWrapped("Select a package to see its details."u8);
                }
                if (play != null)
                    ImGui.TextWrapped("Stop Play to change project plugins."u8);
            }
            ImGui.EndChild();
            ImGui.Separator();
            ImGui.TextWrapped(U8.Get(pluginStatus));
            if (ImGui.CollapsingHeader("Registries"u8))
            {
                foreach (var source in Packages.Sources().Where(source => source.Trust != PluginRegistrySource.Project))
                    ImGui.TextWrapped(U8.Get(source.Name + " (" + source.Trust + "): " + source.Url));
                foreach (var source in Packages.Registries)
                {
                    ImGui.PushID(U8.Get(source));
                    ImGui.TextWrapped(U8.Get(source));
                    ImGui.SameLine();
                    if (ImGui.SmallButton("Remove"u8))
                    {
                        Try(() => Packages.RemoveRegistry(source));
                        RefreshPluginCatalog();
                    }
                    ImGui.PopID();
                }
                ImGui.SetNextItemWidth(-110);
                ImGui.InputTextWithHint("##registry-url"u8, "GitHub owner/repo, HTTPS catalog URL or local catalog.json"u8, pluginRegistryUrl);
                ImGui.SameLine();
                if (ImGui.Button("Add registry"u8))
                    Try(() => { Packages.AddRegistry(pluginRegistryUrl.ToString()); pluginRegistryUrl.SetValue("".AsSpan()); RefreshPluginCatalog(); });
            }
        }
        ImGui.End();
    }
    private bool AudioBackendPreference()
    {
        var choices = new List<(string Id, string Name)> { ("openal", "OpenAL Soft (built in)") };
        choices.AddRange(InstalledBackendChoices(manifest => manifest.AudioBackendId));
        return BackendPreference("Audio engine"u8, playerSettings.AudioBackendId, choices, value => playerSettings.AudioBackendId = value, "Manage audio plugins..."u8);
    }
    private bool PhysicsBackend3DPreference()
    {
        var choices = new List<(string Id, string Name)> { ("jolt", "Jolt (built in)") };
        choices.AddRange(InstalledBackendChoices(manifest => manifest.PhysicsBackend3DId));
        return BackendPreference("3D physics engine"u8, playerSettings.PhysicsBackend3DId, choices, value => playerSettings.PhysicsBackend3DId = value, "Manage 3D physics plugins..."u8);
    }
    private bool PhysicsBackend2DPreference()
    {
        var choices = new List<(string Id, string Name)> { ("box2d", "Box2D (built in)") };
        choices.AddRange(InstalledBackendChoices(manifest => manifest.PhysicsBackend2DId));
        return BackendPreference("2D physics engine"u8, playerSettings.PhysicsBackend2DId, choices, value => playerSettings.PhysicsBackend2DId = value, "Manage 2D physics plugins..."u8);
    }
    private List<(string Id, string Name)> InstalledBackendChoices(Func<PluginManifest, string> backendId)
    {
        var choices = new List<(string Id, string Name)>();
        foreach (var plugin in Packages.Installed.Where(plugin => plugin.Enabled))
        {
            var root = Packages.InstalledDirectory(plugin);
            var manifest = PluginJson.Read<PluginManifest>(Path.Combine(root, "plugin.json"));
            var id = backendId(manifest);
            if (id.Length > 0 && (manifest.RuntimeFile.Length == 0 || File.Exists(Path.Combine(root, manifest.RuntimeFile))))
                choices.Add((id, manifest.Name));
        }
        return choices;
    }
    private bool BackendPreference(ReadOnlySpan<byte> label, string selectedId, List<(string Id, string Name)> choices, Action<string> select, ReadOnlySpan<byte> manageLabel)
    {
        if (choices.All(choice => choice.Id != selectedId))
            choices.Insert(0, (selectedId, "Unavailable: " + selectedId));
        var selected = choices.FindIndex(choice => choice.Id == selectedId);
        var changed = false;
        ImGui.BeginDisabled(play != null);
        if (ImGui.BeginCombo(label, U8.Get(choices[selected].Name)))
        {
            foreach (var choice in choices)
            if (ImGui.Selectable(U8.Get(choice.Name), choice.Id == selectedId) && choice.Id != selectedId)
            {
                select(choice.Id);
                changed = true;
            }
            ImGui.EndCombo();
        }
        ImGui.EndDisabled();
        ImGui.SameLine();
        if (ImGui.Button(manageLabel))
            OpenPluginManager();
        return changed;
    }
}
