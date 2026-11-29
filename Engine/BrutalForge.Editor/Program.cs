using BrutalForge.Editor;

string? Option(string name) { var i = Array.IndexOf(args, name); return i >= 0 && i + 1 < args.Length ? args[i + 1] : null; }
var project = Option("--project") ?? EditorApp.FindDefaultProject();
using var editor = new EditorApp(project, Option("--prefab") ?? Option("--scene"));
if (Option("--select") is { } selection) editor.SelectObject(selection);
if (Option("--main-editor-content") is { } channel) editor.SetMainEditorContentChannel(channel);
if (Option("--window-bounds") is { } bounds) editor.SetInitialWindowBounds(bounds);
if (Option("--settings-tab") is { } settingsTab) editor.ShowSettings(settingsTab);
if (Option("--inspect-asset") is { } asset) editor.SelectAsset(asset);
editor.DetachGameForSmoke = args.Contains("--detached-play-smoke-test");
editor.Run(args.Contains("--smoke-test") || args.Contains("--play-smoke-test") || editor.DetachGameForSmoke, args.Contains("--play-smoke-test") || editor.DetachGameForSmoke);
