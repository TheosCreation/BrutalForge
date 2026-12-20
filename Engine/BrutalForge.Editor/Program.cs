using BrutalForge.Editor;

string? Option(string name) { var i = Array.IndexOf(args, name); return i >= 0 && i + 1 < args.Length ? args[i + 1] : null; }
var project = Option("--project");
if (project == null)
{
    var packagedCli = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "cli", "BrutalForge.Cli.dll"));
    var binaryCli = Path.Combine(AppContext.BaseDirectory, "Tools", "cli", "BrutalForge.Cli.dll");
    if (File.Exists(binaryCli))
        packagedCli = binaryCli;
    project = File.Exists(packagedCli) ? ProjectLauncher.Show(packagedCli) : EditorApp.FindDefaultProject();
    if (project == null)
        return;
}
using var editor = new EditorApp(project, Option("--prefab") ?? Option("--scene"));
if (Option("--select") is { } selection) editor.SelectObject(selection);
if (Option("--main-editor-content") is { } channel) editor.SetMainEditorContentChannel(channel);
if (Option("--window-bounds") is { } bounds) editor.SetInitialWindowBounds(bounds);
if (Option("--settings-tab") is { } settingsTab) editor.ShowSettings(settingsTab);
if (Option("--inspect-asset") is { } asset) editor.SelectAsset(asset);
if (args.Contains("--render-camera"))
{
    var renderPath = Option("--render-camera") is { } file && !file.StartsWith("--", StringComparison.Ordinal) ? file : null;
    if (!BrutalForge.Runtime.Rendering.CameraCapture.TryParseSizes(Option("--render-size") ?? "1920x1080", out var renderSizes))
    {
        Console.Error.WriteLine("--render-size must look like 3840x1240 or 3840x1240,1438x410.");
        return;
    }
    editor.RenderCameraOnStart(renderPath, renderSizes);
    if (Option("--render-view") is { } viewText)
    {
        if (!EditorApp.TryParseRenderView(viewText, out var view))
        {
            Console.Error.WriteLine("--render-view must look like \"0,2,10;0,1,0;50\" (eye;target;fov) or \"0,2,10;0,1,0;ortho8\".");
            return;
        }
        editor.RenderCameraViewOnStart(view);
    }
}
editor.DetachGameForSmoke = args.Contains("--detached-play-smoke-test");
var playSmoke = args.Contains("--play-smoke-test") || editor.DetachGameForSmoke;
var smoke = args.Contains("--smoke-test") || playSmoke;
if (!smoke)
    RecentProjects.Remember(project);
editor.Run(smoke, playSmoke);
