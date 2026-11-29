using Brutal.ImGuiApi;
using Brutal.Numerics;
using BrutalForge.Runtime.Diagnostics;
using BrutalForge.Runtime.Logging;
using BrutalForge.Runtime.Text;

namespace BrutalForge.Editor;

internal enum ConsoleSeverity
{
    Info, Warning, Error
}
internal sealed record ConsoleEntry(long Id, DateTime Time, ConsoleSeverity Severity, string Message)
{
    internal string GroupKey { get; } = ConsoleLog.GroupMessage(Message);
    internal string? DebugFilterId { get; } = DebugLogFilters.TryReadFilterId(Message, out var id) ? id : null;
}
internal sealed record ConsoleRow(ConsoleEntry Entry, int Count);
internal sealed class ConsoleSelection
{
    private readonly HashSet<long> selected = [];
    private long anchorId = -1;
    internal int Count => selected.Count;
    internal bool Contains(long id) => selected.Contains(id);
    internal void Clear()
    {
        selected.Clear();
        anchorId = -1;
    }
    internal void SelectSingle(long id)
    {
        selected.Clear();
        selected.Add(id);
        anchorId = id;
    }
    internal void Select(ConsoleRow[] rows, long id, bool control, bool shift)
    {
        if (shift)
        {
            var anchor = Array.FindIndex(rows, row => row.Entry.Id == anchorId);
            var target = Array.FindIndex(rows, row => row.Entry.Id == id);
            if (anchor >= 0 && target >= 0)
            {
                if (!control)
                    selected.Clear();
                for (var index = Math.Min(anchor, target); index <= Math.Max(anchor, target); index++)
                    selected.Add(rows[index].Entry.Id);
            }
            else
            {
                if (!control)
                    selected.Clear();
                selected.Add(id);
            }
        }
        else if (control)
        {
            if (!selected.Add(id))
                selected.Remove(id);
        }
        else
        {
            selected.Clear();
            selected.Add(id);
        }
        anchorId = id;
    }
    internal string Copy(IEnumerable<ConsoleEntry> entries)
        => string.Join(Environment.NewLine, entries.Where(entry => selected.Contains(entry.Id)).Select(entry => entry.Message));
}
internal sealed class ConsoleLog
{
    private long sequence;
    private long rowsVersion = -1;
    private int rowsEntryCount = -1, rowsVisibility, rowsDebugFilterVersion = -1;
    private bool rowsCollapsed;
    private string rowsSearch = "";
    private ConsoleRow[] cachedRows = [];
    private static readonly System.Text.RegularExpressions.Regex timestamp = new(@"^\s*(?:\[)?\d{2}:\d{2}:\d{2}(?:[.,]\d+)?(?:\])?\s+", System.Text.RegularExpressions.RegexOptions.Compiled);
    private static readonly System.Text.RegularExpressions.Regex successfulBuild = new(@"^\s*0\s+(Error|Warning)\(s\)", System.Text.RegularExpressions.RegexOptions.Compiled | System.Text.RegularExpressions.RegexOptions.IgnoreCase);
    private static readonly System.Text.RegularExpressions.Regex successfulBuildHeader = new(@"^\s*Build succeeded(?:\s+with\s+\d+\s+Warning\(s\))?\.?\s*$", System.Text.RegularExpressions.RegexOptions.Compiled | System.Text.RegularExpressions.RegexOptions.IgnoreCase);
    internal static bool IsSuccessfulBuildNoise(string message)
        => successfulBuild.IsMatch(message) || successfulBuildHeader.IsMatch(message)
            || message.TrimStart().StartsWith("Time Elapsed ", StringComparison.OrdinalIgnoreCase);
    internal static string GroupMessage(string message) => timestamp.Replace(message, "", 1);
    internal static string Summary(string message)
    {
        var end = message.IndexOfAny(['\r', '\n']);
        if (end < 0)
            end = message.Length;
        return message[..Math.Min(end, 500)] + (end > 500 ? "..." : "");
    }
    internal List<ConsoleEntry> Entries { get; } = [];
    internal SortedSet<string> DebugFilterIds { get; } = new(StringComparer.Ordinal);
    internal static ConsoleSeverity Severity(string message)
    {
        if (successfulBuild.IsMatch(message))
            return ConsoleSeverity.Info;
        return message.Contains("error", StringComparison.OrdinalIgnoreCase) || message.Contains("exception", StringComparison.OrdinalIgnoreCase) || message.Contains("fatal", StringComparison.OrdinalIgnoreCase) || message.Contains("fail:", StringComparison.OrdinalIgnoreCase) ? ConsoleSeverity.Error : message.Contains("warning", StringComparison.OrdinalIgnoreCase) || message.Contains("[warn]", StringComparison.OrdinalIgnoreCase) || message.Contains("warn:", StringComparison.OrdinalIgnoreCase) ? ConsoleSeverity.Warning : ConsoleSeverity.Info;
    }
    internal ConsoleEntry Add(string message, ConsoleSeverity? severity = null)
    {
        var entry = new ConsoleEntry(++sequence, DateTime.Now, severity ?? Severity(message), message);
        Entries.Add(entry);
        if (entry.DebugFilterId is { } filterId)
            DebugFilterIds.Add(filterId);
        // Evict in batches rather than shifting 10,000 references for every incoming line.
        if (Entries.Count > 10000)
            Entries.RemoveRange(0, 1000);
        return entry;
    }
    internal void RegisterDebugFilter(string id) => DebugFilterIds.Add(id);
    internal IEnumerable<ConsoleRow> Rows(bool collapse, string search, bool[] visible, Func<string, bool>? debugFilterVisible = null, int debugFilterVersion = 0)
    {
        var visibility = (visible[0] ? 1 : 0) | (visible[1] ? 2 : 0) | (visible[2] ? 4 : 0);
        if (rowsVersion == sequence && rowsEntryCount == Entries.Count && rowsCollapsed == collapse && rowsSearch == search && rowsVisibility == visibility && rowsDebugFilterVersion == debugFilterVersion)
            return cachedRows;
        var filtered = Entries.Where(e => visible[(int)e.Severity] && (e.DebugFilterId == null || debugFilterVisible?.Invoke(e.DebugFilterId) != false)
            && e.Message.Contains(search, StringComparison.OrdinalIgnoreCase));
        cachedRows = collapse
            ? filtered.GroupBy(e => (e.Severity, Message: e.GroupKey)).Select(g => new ConsoleRow(g.First(), g.Count())).ToArray()
            : filtered.Select(e => new ConsoleRow(e, 1)).ToArray();
        rowsVersion = sequence;
        rowsEntryCount = Entries.Count;
        rowsCollapsed = collapse;
        rowsSearch = search;
        rowsVisibility = visibility;
        rowsDebugFilterVersion = debugFilterVersion;
        return cachedRows;
    }
}

public sealed partial class EditorApp
{
    private readonly ConsoleLog consoleLog = new();
    private readonly ImInputString consoleSearch = new(1024);
    private readonly bool[] consoleVisible = [true, true, true];
    private ConsoleEntry? consoleSelected;
    private readonly ConsoleSelection consoleSelection = new();
    private bool consoleScroll, consoleAutoScroll = true;
    private ImInputString? consoleDetails;
    private long consoleDetailsId = -1;
    private void SelectConsoleEntry(ConsoleEntry entry)
    {
        consoleSelected = entry;
        consoleAutoScroll = false;
        consoleSelection.SelectSingle(entry.Id);
    }
    private void SelectConsoleRow(ConsoleEntry entry, ConsoleRow[] rows)
    {
        consoleSelected = entry;
        consoleAutoScroll = false;
        var io = ImGui.GetIO();
        consoleSelection.Select(rows, entry.Id, io.KeyCtrl, io.KeyShift);
    }
    private void CopySelectedConsoleLines()
    {
        var text = consoleSelection.Copy(consoleLog.Entries);
        if (text.Length > 0)
            ImGui.SetClipboardText(U8.Get(text));
    }
    private void CopyLatestConsoleError()
    {
        var error = consoleLog.Entries.LastOrDefault(e => e.Severity == ConsoleSeverity.Error);
        if (error != null)
        {
            SelectConsoleEntry(error);
            ImGui.SetClipboardText(U8.Get(error.Message));
        }
    }
    private void ClearConsole()
    {
        consoleLog.Entries.Clear();
        messages.Clear();
        consoleSelected = null;
        consoleSelection.Clear();
        consoleDetails = null;
        consoleDetailsId = -1;
    }
    private void AddConsoleMessage(string message, ConsoleSeverity? severity = null)
    {
        if (DebugLogFilters.TryReadRegistration(message, out var filterId))
        {
            consoleLog.RegisterDebugFilter(filterId);
            return;
        }
        messages.Add(message);
        if (messages.Count > 10000)
            messages.RemoveRange(0, 1000);
        var entry = consoleLog.Add(message, severity);
        consoleScroll = true;
        CapturePlayDiagnostic(entry);
        if (entry.Severity == ConsoleSeverity.Error && preferences.ConsoleErrorPause && play is { Paused: false })
            play.TogglePause();
    }
    private void ConsolePanel()
    {
        if (play != null)
        foreach (var line in play.DrainMessages())
        {
            AddConsoleMessage(line);
        }
        if (play?.Building != true)
            playBuildWasActive = false;
        var visible = ImGui.Begin("Console"u8);
        if (focusConsoleAfterPlay)
        {
            ImGui.SetWindowFocus("Console"u8);
            focusConsoleAfterPlay = false;
        }
        if (visible)
        {
            if (ImGui.Button("Clear"u8))
                ClearConsole();
            ImGui.SameLine();
            ImGui.Checkbox("Collapse Duplicates"u8, ref preferences.ConsoleCollapse);
            ImGui.SameLine();
            ImGui.Checkbox("Clear on Play"u8, ref preferences.ConsoleClearOnPlay);
            ImGui.SameLine();
            ImGui.Checkbox("Error Pause"u8, ref preferences.ConsoleErrorPause);
            ImGui.Checkbox("Auto Scroll"u8, ref consoleAutoScroll);
            ImGui.SameLine();
            if (ImGui.Button("Copy Latest Error"u8))
                CopyLatestConsoleError();
            ImGui.SameLine();
            ImGui.BeginDisabled(consoleSelection.Count == 0);
            if (ImGui.Button(U8.Get($"Copy Selected ({consoleSelection.Count})")))
                CopySelectedConsoleLines();
            ImGui.EndDisabled();
            ImGui.SetNextItemWidth(Math.Max(80, ImGui.GetContentRegionAvail().X - 280));
            ImGui.InputTextWithHint("##console-search"u8, "Search..."u8, consoleSearch);
            for (var i = 0; i < 3; i++)
            {
                ImGui.SameLine();
                ImGui.PushID(i);
                var severity = (ConsoleSeverity)i;
                var count = consoleLog.Entries.Count(e => e.Severity == severity);
                ImGui.Checkbox(U8.Get($"{severity} {count}"), ref consoleVisible[i]);
                ImGui.PopID();
            }
            ImGui.Separator();
            var available = ImGui.GetContentRegionAvail();
            if (ImGui.BeginChild("Messages"u8, new float2(0, Math.Max(55, available.Y * .58f))))
            {
                var follow = consoleAutoScroll && ImGui.GetScrollY() >= ImGui.GetScrollMaxY() - 5;
                var rows = consoleLog.Rows(preferences.ConsoleCollapse, consoleSearch.ToString(), consoleVisible,
                    id => preferences.DebugFilterEnabled.GetValueOrDefault(id, false), debugFilterVersion) as ConsoleRow[] ?? [];
                var rowHeight = ImGui.GetTextLineHeightWithSpacing();
                var start = Math.Clamp((int)(ImGui.GetScrollY() / rowHeight) - 1, 0, rows.Length);
                var end = Math.Min(rows.Length, start + (int)(ImGui.GetWindowHeight() / rowHeight) + 3);
                if (start > 0)
                    ImGui.Dummy(new float2(0, Math.Max(0, start * rowHeight - ImGui.GetStyle().ItemSpacing.Y)));
                for (var index = start; index < end; index++)
                {
                    var row = rows[index];
                    var entry = row.Entry;
                    ImGui.PushID((int)entry.Id);
                    var color = entry.Severity == ConsoleSeverity.Error ? new float4(1, .43f, .37f, 1) : entry.Severity == ConsoleSeverity.Warning ? (userPreferences.Theme == "Light" ? new float4(.6f, .38f, 0, 1) : new float4(1, .79f, .29f, 1)) : (userPreferences.Theme == "Light" ? new float4(.14f, .16f, .2f, 1) : new float4(.82f, .85f, .9f, 1));
                    var title = $"[{entry.Time:HH:mm:ss}] {ConsoleLog.Summary(entry.Message)}" + (row.Count > 1 ? $"  ({row.Count})" : "");
                    ImGui.PushStyleColor(ImGuiCol.Text, color);
                    if (ImGui.Selectable(U8.Get(title + "###entry"), consoleSelection.Contains(entry.Id)))
                        SelectConsoleRow(entry, rows);
                    ImGui.PopStyleColor();
                    if (ImGui.BeginPopupContextItem("Message actions"u8))
                    {
                        if (ImGui.MenuItem("Copy"u8))
                            ImGui.SetClipboardText(U8.Get(entry.Message));
                        ImGui.EndPopup();
                    }
                    ImGui.PopID();
                }
                if (end < rows.Length)
                    ImGui.Dummy(new float2(0, Math.Max(0, (rows.Length - end) * rowHeight - ImGui.GetStyle().ItemSpacing.Y)));
                if (consoleScroll && follow)
                    ImGui.SetScrollHereY(1);
                consoleScroll = false;
            }
            ImGui.EndChild();
            ImGui.Separator();
            if (ImGui.BeginChild("Details"u8, new float2(0, 0)))
            {
                if (consoleSelected != null)
                {
                    if (consoleDetailsId != consoleSelected.Id)
                    {
                        consoleDetailsId = consoleSelected.Id;
                        var text = consoleSelected.Message;
                        var preview = text[..Math.Min(text.Length, 32768)];
                        consoleDetails = new ImInputString(System.Text.Encoding.UTF8.GetByteCount(preview) + 1);
                        consoleDetails.SetValue(preview.AsSpan());
                    }
                    if (consoleSelected.Message.Length > 32768)
                        ImGui.TextWrapped("Preview limited to 32K characters. Copy Selected copies the complete message."u8);
                    ImGui.InputTextMultiline("##console-details"u8, consoleDetails!, ImGui.GetContentRegionAvail(), ImGuiInputTextFlags.ReadOnly);
                }
            }
            ImGui.EndChild();
        }
        ImGui.End();
    }

    private void DebugFiltersWindow()
    {
        if (!debugFiltersOpen)
            return;
        ImGui.SetNextWindowSize(new float2(420, 420), ImGuiCond.FirstUseEver);
        if (ImGui.Begin("Debug Filters"u8, ref debugFiltersOpen))
        {
            var showPhysicsGizmos = debugGizmosEnabled;
            if (ImGui.Checkbox("Physics query gizmos"u8, ref showPhysicsGizmos))
            {
                debugGizmosEnabled = showPhysicsGizmos;
                DebugGizmos.Enabled = showPhysicsGizmos;
                play?.SetPhysicsDebugGizmos(showPhysicsGizmos);
                preferences.DebugGizmosEnabled = showPhysicsGizmos;
                Try(() => preferences.Save(document.Path));
            }
            ImGui.SeparatorText("Log Categories"u8);
            var ids = consoleLog.DebugFilterIds.Concat(DebugLogFilters.Registered.Select(filter => filter.Id))
                .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
            if (ids.Length == 0)
                ImGui.TextWrapped("Registered categories appear here when the game reports them. Tag diagnostic messages with a DebugLogFilter to add a category."u8);
            foreach (var id in ids)
            {
                var enabled = preferences.DebugFilterEnabled.GetValueOrDefault(id, false);
                ImGui.PushID(U8.Get(id));
                if (ImGui.Checkbox(U8.Get($"{id}##enabled"), ref enabled))
                {
                    preferences.DebugFilterEnabled[id] = enabled;
                    DebugLogFilters.SetEnabled(id, enabled);
                    debugFilterVersion++;
                    play?.SetDebugFilter(id, enabled);
                    Try(() => preferences.Save(document.Path));
                }
                ImGui.PopID();
            }
        }
        ImGui.End();
    }
}
