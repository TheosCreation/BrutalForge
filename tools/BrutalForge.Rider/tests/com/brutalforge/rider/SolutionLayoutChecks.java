package com.brutalforge.rider;

import java.nio.file.Files;
import java.nio.file.Path;
import java.util.List;

public final class SolutionLayoutChecks {
    public static void main(String[] args) throws Exception {
        var projects = List.of("Games/MyGame/Game/MyGame.Game.csproj", "Games/MyGame/Player/MyGame.Player.csproj", "Games/MyGame/Editor/MyGame.Editor.csproj");
        String original = "<Solution>\r\n  <!-- keep this -->\r\n  <Folder Name=\"/Engine/\"><Project Path=\"Engine/Runtime.csproj\" /></Folder>\r\n</Solution>\r\n";
        String updated = SolutionLayout.addGame(original, "MyGame", projects);
        require(updated.contains("<!-- keep this -->") && updated.contains("Path=\"Engine/Runtime.csproj\""), "Unrelated solution content lost");
        var parsed = SolutionLayout.parse(updated);
        var folders = parsed.getElementsByTagName("Folder");
        var game = (org.w3c.dom.Element)folders.item(1);
        require(game.getAttribute("Name").equals("/Games/MyGame/"), "Wrong parent folder");
        require(game.getElementsByTagName("Project").getLength() == 3, "Projects are not nested in the game folder");
        require(!updated.replace("\r\n", "").contains("\n"), "Changed newline format");
        require(SolutionLayout.parse(SolutionLayout.addGame("<Solution />", "MyGame", projects)).getElementsByTagName("Project").getLength() == 3, "Empty solution unsupported");
        expectFailure(() -> SolutionLayout.addGame(updated, "MyGame", projects));
        expectFailure(() -> SolutionLayout.addGame(original, "../bad", projects));
        expectFailure(() -> SolutionLayout.addGame("<Solution><Project Path=\"Games/MyGame/Game/MyGame.Game.csproj\" /></Solution>", "MyGame", projects));
        var escaped = SolutionLayout.addGame("<Solution />", "MyGame", List.of("Games/A & B/Game.csproj"));
        require(escaped.contains("A &amp; B"), "Paths not escaped");
        var plugin = List.of("Plugins/Acme.Water/Acme.Water.csproj", "Plugins/Acme.Water.Editor/Acme.Water.Editor.csproj");
        String engine = "<Solution>\r\n  <Folder Name=\"/Engine/\">\r\n    <Project Path=\"Engine/Runtime.csproj\" />\r\n  </Folder>\r\n  <Folder Name=\"/Plugins/\">\r\n    <Project Path=\"Plugins/Csg/Csg.csproj\" />\r\n  </Folder>\r\n  <Folder Name=\"/Tests/\" />\r\n</Solution>\r\n";
        String withPlugin = SolutionLayout.addToFolder(engine, "/Plugins/", plugin);
        var pluginFolder = (org.w3c.dom.Element)SolutionLayout.parse(withPlugin).getElementsByTagName("Folder").item(1);
        require(pluginFolder.getElementsByTagName("Project").getLength() == 3, "Plugin projects not added to the existing Plugins folder");
        require(withPlugin.contains("    <Project Path=\"Plugins/Acme.Water.Editor/Acme.Water.Editor.csproj\" />\r\n  </Folder>"), "Plugin projects not indented before the folder end");
        require(!withPlugin.replace("\r\n", "").contains("\n") && withPlugin.contains("Engine/Runtime.csproj"), "Plugin insert changed unrelated text");
        expectFailure(() -> SolutionLayout.addToFolder(withPlugin, "/Plugins/", plugin));
        var created = SolutionLayout.parse(SolutionLayout.addToFolder("<Solution>\n  <Folder Name=\"/Engine/\" />\n</Solution>\n", "/Plugins/", plugin));
        require(created.getElementsByTagName("Folder").getLength() == 2 && created.getElementsByTagName("Project").getLength() == 2, "Missing Plugins folder not created");
        var selfClosing = SolutionLayout.parse(SolutionLayout.addToFolder("<Solution>\n  <Folder Name=\"/Plugins/\" />\n</Solution>\n", "/Plugins/", plugin));
        require(selfClosing.getElementsByTagName("Folder").getLength() == 1 && selfClosing.getElementsByTagName("Project").getLength() == 2, "Self-closing Plugins folder not expanded");
        require(SolutionLayout.parse(SolutionLayout.addToFolder("<Solution />", "/Plugins/", plugin)).getElementsByTagName("Project").getLength() == 2, "Empty solution unsupported for plugins");
        require(SolutionLayout.isEngineOnly(Path.of("x/BrutalForge.Engine.slnx")) && !SolutionLayout.isEngineOnly(Path.of("x/BrutalForge.slnx")), "Engine-only solution not recognised");
        require(SolutionLayout.pluginFolder("BrutalForge.Water").equals("Water") && SolutionLayout.pluginFolder("Acme.Water").equals("Acme.Water"), "Plugin folder rule wrong");
        require("Acme.Water".matches(SolutionLayout.PLUGIN_NAME) && !"../x".matches(SolutionLayout.PLUGIN_NAME) && !"a..b".matches(SolutionLayout.PLUGIN_NAME), "Plugin name rule wrong");
        if (args.length > 0) {
            Path generated = Path.of(args[0]).toAbsolutePath();
            Path parent = generated.getParent().getParent().resolve("Workspace.slnx");
            var paths = SolutionLayout.projects(parent, generated);
            String xml = SolutionLayout.addGame("<Solution />", "IntegrationGame", paths);
            var integration = SolutionLayout.parse(xml);
            require(integration.getElementsByTagName("Project").getLength() == 3, "Scaffold integration failed");
            Files.writeString(parent, xml);
        }
        System.out.println("Solution grouping checks passed.");
    }
    private static void require(boolean condition, String message) { if (!condition) throw new AssertionError(message); }
    private static void expectFailure(Check action) throws Exception {
        try { action.run(); } catch (IllegalArgumentException expected) { return; }
        throw new AssertionError("Expected duplicate or invalid game rejection");
    }
    interface Check { void run() throws Exception; }
}
