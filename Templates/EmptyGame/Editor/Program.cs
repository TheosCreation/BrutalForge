using BrutalForge.Editor;

string? Option(string name) {var i=Array.IndexOf(args,name);return i>=0 && i+1<args.Length ? args[i+1] : null;}
var root=new DirectoryInfo(AppContext.BaseDirectory);
while(root!=null && !File.Exists(Path.Combine(root.FullName,"game.project.json")) && !File.Exists(Path.Combine(root.FullName,"game.project.xml"))) root=root.Parent;
var project=root==null ? throw new FileNotFoundException("Cannot find game.project.json.") : Path.Combine(root.FullName,File.Exists(Path.Combine(root.FullName,"game.project.json")) ? "game.project.json" : "game.project.xml");
using var editor=new EditorApp(Option("--project") ?? project,Option("--prefab") ?? Option("--scene"));
if(Option("--main-editor-content") is { } channel) editor.SetMainEditorContentChannel(channel);
if(Option("--window-bounds") is { } bounds) editor.SetInitialWindowBounds(bounds);
editor.Run(args.Contains("--smoke-test"));
