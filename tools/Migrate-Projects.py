from pathlib import Path
import re, shutil

root=Path(__file__).resolve().parent.parent
old=root/'HelloBrutal'
assert old.is_dir(), 'Migration already applied'

def block(s, marker):
    start=s.index(marker); opening=s.index('{',start); depth=1; i=opening+1
    while depth:
        if s[i]=='{': depth+=1
        elif s[i]=='}': depth-=1
        i+=1
    return s[:start]+s[i:]

debug=(old/'Editor/DebugUi.cs').read_text()
load=debug[debug.index('    public void Load('):debug.index('    public void BeginFrame()')]
load=load.replace('GameLog.Assets.Info', 'GameLog.Assets.Info')
host='''using Brutal.GlfwApi;
using Brutal.ImGuiApi;
using Brutal.ImGuiApi.Backends;
using HelloBrutal.Engine.Assets;
using HelloBrutal.Engine.Logging;
using HelloBrutal.Engine.Maps;
using HelloBrutal.Engine.Rendering;
using HelloBrutal.Engine.Physics;
using HelloBrutal.Engine.Audio;
namespace HelloBrutal.Gameplay;
internal sealed class GameUiHost : IDisposable {
    private readonly ImGuiContextPtr context;
    private readonly GlfwBackend platform;
    private readonly OpenGlBackend graphics;
    private readonly UiDrawRenderer uiRenderer=new();
    private AssetMounts? assets;
    private readonly ImInputString mapPath=new(2048),basePath=new(2048);
    private string[] availableMaps=[];
    public AudioEngine? Audio {get;init;}
    public string? SelectedMap {get;set;}
    public string Status {get;private set;}="";
    public bool WantsMouse=>ImGui.GetIO().WantCaptureMouse;
    public GameUiHost(GlfwWindow window,string? dependencies) {
        context=ImGui.CreateContext();ImGui.StyleColorsDark();
        ImGui.GetIO().IniFilename=default;
        ImGui.GetIO().ConfigFlags|=ImGuiConfigFlags.NavEnableKeyboard|ImGuiConfigFlags.NavEnableGamepad;
        platform=new(window,GlfwBackend.ClientApi.OpenGL);graphics=new();basePath.SetValue((dependencies ?? "").AsSpan());
    }
'''+load+'''
    public void BeginFrame() {graphics.NewFrame();platform.NewFrame();ImGui.NewFrame();}
    public void Render() {ImGui.Render();uiRenderer.Render(graphics,ImGui.GetDrawData());}
    public void Dispose() {assets?.Dispose();uiRenderer.Dispose();graphics.Dispose();platform.Dispose();ImGui.DestroyContext(context);}
}
'''
(old/'Gameplay/GameUiHost.cs').write_text(host)

s=(old/'Gameplay/Game.cs').read_text()
s=re.sub(r'^using HelloBrutal\.(Checks|Editor(?:\.Levels)?);\n','',s,flags=re.M)
start=s.index('        if (args.Contains("--model-import-test"))'); end=s.index('        GameLog.Runtime.Info("WASD',start)
s=s[:start]+'        if(GameDiagnostics.Dispatch?.Invoke(args)==true) return;\n'+s[end:]
start=s.index('#if EDITOR_PROFILE');end=s.index('        Glfw.WindowHint',start);s=s[:start]+s[end:]
start=s.index('        if (args.Contains("--port-particle-render-test"))');end=s.index('        renderer.UseTextures',start)
s=s[:start]+'        if(GameDiagnostics.WindowCheck?.Invoke(args,renderer,window)==true) return;\n'+s[end:]
s=s.replace('internal static class Game','public static class Game').replace('DebugUi','GameUiHost')
s=s.replace('(args.Length==0 || editorLaunch)','args.Length==0').replace(' || editorLaunch','')
s=s.replace('        if(Option("--map")!=null) menu?.Show(CampaignPage.None);','        if(Option("--map")!=null) menu?.Show(CampaignPage.None);')
start=s.index('        var mapPath =');end=s.index('        var settings=',start)
s=s[:start]+'        var mapPath=Option("--map") ?? mainMenuPath ?? ProjectPaths.DefaultMap;\n'+s[end:]
s=s.replace('campaign==null || editorLaunch','campaign==null')
s=s.replace('        if (args.Contains("--port-ui-render-test")) {UiRenderChecks.Run(ui,window,campaign!.Assets,renderer);return;}','        if(GameDiagnostics.UiCheck?.Invoke(args,ui,window,campaign?.Assets,renderer)==true) return;')
start=s.index('        GameLevelEditor? levelEditor=');end=s.index('        if (combatSmoke)',start);s=s[:start]+s[end:]
s=s.replace('        var editorHeld=false;\n','').replace('        if(menu!=null) menu.EditingUi=args.Contains("--ui-editor");\n','')
s=block(s,'        void ApplyEditorPlayCommand(')
start=s.index('                    if(pendingCommand.Action==CampaignAction.Editor)');end=s.index('                    pendingCommand=default;',start)
s=s[:start]+'                    Capture(pendingCommand.Action!=CampaignAction.MainMenu);\n'+s[end:]
s=s.replace(';currentScenePath=prepared.Path','')
s=s.replace('if(!editing) menu?.Show','menu?.Show')
s=re.sub(r'            var editorGameFocus=.*?\n','',s)
s=s.replace('(editing ? editorGameFocus : !ui.WantsMouse)','!ui.WantsMouse')
s=re.sub(r'^.*if \(ui.RequestPlay\).*\n','',s,flags=re.M)
start=s.index('            var edit=!cheats.Enabled');end=s.index('            var remount=',start);s=s[:start]+s[end:]
start=s.index('            var editorCamera=');end=s.index('            if (captured) {',start);s=s[:start]+s[end:]
s=s.replace('captured || editorCamera','captured').replace('campaign==null || editorCamera','campaign==null')
s=re.sub(r'^.*if\(editorCamera\).*\n','',s,flags=re.M)
s=s.replace(' && !editing','').replace(' || editorPlayMode','').replace(' && !editorPlayMode','').replace('!editorPlayMode && ','')
s=s.replace(' || ui.Fly','').replace('ui.Fly || ','').replace(' && !ui.Fly','').replace('ui.Fly ? null : player.Position','player.Position')
start=s.index('            var editorPlayMode=');end=s.index('            if ((focused || smokeTest)',start);s=s[:start]+s[end:]
s=s.replace(' && (!editing)','').replace('(!playPaused || advancePausedStep) && ','')
s=s.replace('                if(advancePausedStep) {accumulator=PhysicsWorld.StepTime;playStepRequested=false;}\n                else accumulator +=','                accumulator +=')
s=re.sub(r'^.*if\(advancePausedStep\).*\n','',s,flags=re.M)
s=re.sub(r'^.*if\(editorPlayMode && combat\?\.Player.Dead.*\n','',s,flags=re.M).replace('            else if (combat?.Player.Dead','            if (combat?.Player.Dead')
s=s.replace(' || editorPlayMode && playPaused','')
start=s.index('            else if(editing && levelEditor');end=s.index('            else\n            {',start);s=s[:start]+s[end:]
s=s.replace('            else\n            {\n                menu.DrawHud','            else if(menu!=null)\n            {\n                menu.DrawHud')
s=s.replace('                    case CampaignAction.Editor:\n                        QueueLoad(new(CampaignAction.Editor,0));\n                        break;\n','')
start=s.index('                if(editing)');end=s.index('                titleTime =',start)
s=s[:start]+'''                var speed=new Vector2(player.Velocity.X,player.Velocity.Z).Length();
                window.Title=$"You're Here Again | {speed:F1} m/s | {(captured ? "Playing" : "Paused")}";
'''+s[end:]
s=block(s,'    private static void SaveLastEditorScene(')
s=s.replace('            audio.Update(world.Audio,','            if(combat?.Player.Dead==true) world.Audio.Loops.Clear();\n            audio.Update(world.Audio,')
(old/'Gameplay/Game.cs').write_text(s)

s=(old/'Gameplay/UI/CampaignMenu.cs').read_text().replace('using HelloBrutal.Editor.Levels;\n','')
s=s.replace('    private readonly UiLayoutEditor layoutEditor;\n','').replace('    public bool EditingUi {get=>layoutEditor.Active;set=>layoutEditor.Active=value;}\n','')
s=s.replace(';layoutEditor=new(layout);',';')
s=block(s,'    internal void DrawLayoutPreview(')
s=re.sub(r'^.*ImGui.IsKeyPressed\(ImGuiKey.F3.*\n','',s,flags=re.M)
s=s.replace('layoutEditor.Active ? 0 : ','').replace('            ImGui.BeginDisabled(layoutEditor.Active);\n','').replace('            ImGui.EndDisabled();layoutEditor.Overlay(canvas);\n','')
s=s.replace('End();if(Page==CampaignPage.Main) layoutEditor.Inspector();return command;','End();return command;')
s=re.sub(r'^.*canvas.Button\("editor","Open Level Editor".*\n','',s,flags=re.M)
s=s.replace(' Quit, Editor }',' Quit }')
(old/'Gameplay/UI/CampaignMenu.cs').write_text(s)

game=root/'Games/YoureHereAgain/Runtime';game.mkdir(parents=True)
for name in ['Gameplay','Engine','Shaders','ThirdParty','Native','asset-settings.json','Properties']:
    src=old/name;dst=game/name
    assert dst.resolve().is_relative_to(root)
    if src.exists():shutil.move(str(src),str(dst))
# Editor tools live exclusively outside the player. Retained for migration checks.
editor=root/'Tools/ImportEditor';editor.mkdir(parents=True)
for name in ['Editor','Checks']:
    src=old/name;dst=editor/name;assert dst.resolve().is_relative_to(root);shutil.move(str(src),str(dst))
runtime=root/'Engine/BrutalForge.Runtime';runtime.mkdir(parents=True)
for folder,files in {'Assets':['GameAssetCatalog.cs','GameComponentData.cs'],'Input':['ActiveInputDevice.cs','GamepadInput.cs','DoublePress.cs','WeaponSwitchGate.cs'],'Text':['U8.cs'],'Logging':['GameLog.cs'],'Rendering':['TextureImage.cs','UiDrawRenderer.cs']}.items():
    for name in files:
        src=game/'Engine'/folder/name;dst=runtime/folder/name;dst.parent.mkdir(parents=True,exist_ok=True);shutil.move(str(src),str(dst))
# UI renderer's shader location is supplied by the engine rather than the game.
p=runtime/'Rendering/UiDrawRenderer.cs';s=p.read_text().replace('using HelloBrutal.Engine.Maps;','using BrutalForge.Runtime;').replace('ProjectPaths.Shaders','EnginePaths.Shaders');p.write_text(s)
for name in ['ui-text.vert','ui-plain.frag']:
    dst=runtime/'Shaders'/name;dst.parent.mkdir(exist_ok=True);shutil.copy2(game/'Shaders'/name,dst)
print('Project sources separated; project files and runtime/editor contracts are next.')
