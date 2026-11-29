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
