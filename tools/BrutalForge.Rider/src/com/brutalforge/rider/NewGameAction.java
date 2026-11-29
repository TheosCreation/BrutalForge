package com.brutalforge.rider;

import com.intellij.openapi.actionSystem.*;
import com.intellij.openapi.command.WriteCommandAction;
import com.intellij.openapi.fileEditor.FileDocumentManager;
import com.intellij.openapi.progress.ProgressIndicator;
import com.intellij.openapi.progress.Task;
import com.intellij.openapi.project.DumbAwareAction;
import com.intellij.openapi.project.Project;
import com.intellij.openapi.ui.InputValidator;
import com.intellij.openapi.ui.Messages;
import com.intellij.openapi.vfs.LocalFileSystem;
import com.jetbrains.rider.projectView.SolutionManager;
import java.nio.file.Files;
import java.nio.file.Path;
import java.util.List;
import java.util.concurrent.ConcurrentHashMap;

public final class NewGameAction extends DumbAwareAction {
    private static final java.util.Set<Path> creating = ConcurrentHashMap.newKeySet();

    @Override public ActionUpdateThread getActionUpdateThread() { return ActionUpdateThread.BGT; }

    @Override public void update(AnActionEvent event) {
        Path workspace = workspace(event.getProject());
        event.getPresentation().setEnabledAndVisible(workspace != null && !creating.contains(workspace));
    }

    private static Path workspace(Project project) {
        if (project == null || project.getBasePath() == null) return null;
        for (Path path = Path.of(project.getBasePath()); path != null; path = path.getParent())
            if (Files.isRegularFile(path.resolve("Engine/BrutalForge.Cli/BrutalForge.Cli.csproj")) &&
                Files.isRegularFile(path.resolve("Templates/EmptyGame/.template.config/template.json"))) return path;
        return null;
    }

    static Path solution(Project project, Path workspace) {
        String mapped = SolutionManager.INSTANCE.getSolutionPathByProjectDir(Path.of(project.getBasePath()));
        if (mapped != null) {
            if (SolutionLayout.isEngineOnly(Path.of(mapped)))
                throw new IllegalArgumentException("BrutalForge.Engine.slnx is the engine-only solution kept in Git.\nOpen BrutalForge.slnx (run tools/Update-Workspace.ps1 if it is missing) to add games and plugins.");
            if (mapped.endsWith(".slnx") && Files.isRegularFile(Path.of(mapped))) return Path.of(mapped);
            throw new IllegalArgumentException("Open the workspace's .slnx solution before creating a game.");
        }
        Path named = workspace.resolve(project.getName() + ".slnx");
        if (Files.isRegularFile(named)) return named;
        throw new IllegalArgumentException("Open the workspace's .slnx solution before creating a game.");
    }

    @Override public void actionPerformed(AnActionEvent event) {
        Project project = event.getProject();
        Path workspace = workspace(project);
        if (workspace == null) return;
        final Path solution;
        try { solution = solution(project, workspace); }
        catch (Exception error) { Messages.showErrorDialog(project, error.getMessage(), "New BrutalForge Game"); return; }
        String name = Messages.showInputDialog(project, "Game name", "New BrutalForge Game", Messages.getQuestionIcon(), "NewGame", new InputValidator() {
            public boolean checkInput(String text) { return text.matches("[A-Za-z_][A-Za-z0-9_]*") && !Files.exists(workspace.resolve("Games").resolve(text)); }
            public boolean canClose(String text) { return checkInput(text); }
        });
        if (name == null || !creating.add(workspace)) return;
        FileDocumentManager.getInstance().saveAllDocuments();
        Path destination = workspace.resolve("Games").resolve(name);
        new Task.Backgroundable(project, "Creating " + name, false) {
            private Exception failure;
            private List<String> projects;

            @Override public void run(ProgressIndicator indicator) {
                try {
                    indicator.setIndeterminate(true);
                    Path logFolder = workspace.resolve(".build/rider");
                    Files.createDirectories(logFolder);
                    Path log = Files.createTempFile(logFolder, "new-game-", ".log");
                    var process = new ProcessBuilder("dotnet", "run", "--project", workspace.resolve("Engine/BrutalForge.Cli/BrutalForge.Cli.csproj").toString(),
                        "--", "new", name, destination.toString(), "--engine", workspace.resolve("Engine").toString())
                        .directory(workspace.toFile()).redirectErrorStream(true).redirectOutput(log.toFile()).start();
                    if (process.waitFor() != 0) throw new IllegalStateException("Game creation failed.\n" + Files.readString(log));
                    projects = SolutionLayout.projects(solution, destination.resolve(name + ".slnx"));
                } catch (Exception error) { failure = error; }
            }

            @Override public void onSuccess() {
                try {
                    if (failure != null) throw failure;
                    if (project.isDisposed()) return;
                    // Use the current IDE document on the UI thread, preserving edits made while generation ran.
                    var file = LocalFileSystem.getInstance().refreshAndFindFileByNioFile(solution);
                    if (file == null) throw new IllegalStateException("Solution file disappeared: " + solution);
                    var document = FileDocumentManager.getInstance().getDocument(file);
                    if (document == null) throw new IllegalStateException("Cannot edit the solution: " + solution);
                    String updated = SolutionLayout.addGame(document.getText(), name, projects);
                    WriteCommandAction.runWriteCommandAction(project, "Add " + name + " to solution", null, () -> {
                        document.setText(updated);
                        FileDocumentManager.getInstance().saveDocument(document);
                    });
                    LocalFileSystem.getInstance().refreshNioFiles(List.of(destination), true, true, null);
                } catch (Exception error) {
                    Messages.showErrorDialog(project, error.getMessage() + "\n\nIf files were generated, they remain at " + destination + ".", "New BrutalForge Game");
                } finally { creating.remove(workspace); }
            }

            @Override public void onThrowable(Throwable error) {
                creating.remove(workspace);
                if (!project.isDisposed()) Messages.showErrorDialog(project, error.toString(), "New BrutalForge Game");
            }
        }.queue();
    }
}
