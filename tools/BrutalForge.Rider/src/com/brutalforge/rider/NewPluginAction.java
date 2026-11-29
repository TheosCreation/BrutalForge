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
import java.nio.file.Files;
import java.nio.file.Path;
import java.util.List;
import java.util.concurrent.ConcurrentHashMap;

/**
 * Creates Plugins/&lt;Area&gt;/&lt;Name&gt; and &lt;Name&gt;.Editor from Templates/Plugin through BrutalForge.Cli
 * (Area is the name without a "BrutalForge." prefix), then adds both projects to the
 * /Plugins/&lt;Area&gt;/ folder of the open solution (the generated BrutalForge.slnx).
 */
public final class NewPluginAction extends DumbAwareAction {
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
                Files.isRegularFile(path.resolve("Templates/Plugin/.template.config/template.json"))) return path;
        return null;
    }

    @Override public void actionPerformed(AnActionEvent event) {
        Project project = event.getProject();
        Path workspace = workspace(project);
        if (workspace == null) return;
        Path plugins = workspace.resolve("Plugins");
        final Path open;
        try { open = NewGameAction.solution(project, workspace); }
        catch (Exception error) { Messages.showErrorDialog(project, error.getMessage(), "New BrutalForge Plugin"); return; }
        String name = Messages.showInputDialog(project, "Plugin name (a C# namespace, for example BrutalForge.Water)", "New BrutalForge Plugin",
            Messages.getQuestionIcon(), "BrutalForge.MyPlugin", new InputValidator() {
                public boolean checkInput(String text) {
                    return text.matches(SolutionLayout.PLUGIN_NAME) && !Files.exists(plugins.resolve(SolutionLayout.pluginFolder(text)));
                }
                public boolean canClose(String text) { return checkInput(text); }
            });
        if (name == null || !creating.add(workspace)) return;
        FileDocumentManager.getInstance().saveAllDocuments();
        String area = SolutionLayout.pluginFolder(name);
        Path folder = plugins.resolve(area);
        Path runtime = folder.resolve(name).resolve(name + ".csproj");
        Path editor = folder.resolve(name + ".Editor").resolve(name + ".Editor.csproj");
        new Task.Backgroundable(project, "Creating " + name, false) {
            private Exception failure;

            @Override public void run(ProgressIndicator indicator) {
                try {
                    indicator.setIndeterminate(true);
                    Path logFolder = workspace.resolve(".build/rider");
                    Files.createDirectories(logFolder);
                    Path log = Files.createTempFile(logFolder, "new-plugin-", ".log");
                    var process = new ProcessBuilder("dotnet", "run", "--project", workspace.resolve("Engine/BrutalForge.Cli/BrutalForge.Cli.csproj").toString(),
                        "--", "new-plugin", name, plugins.toString(), "--engine", workspace.resolve("Engine").toString())
                        .directory(workspace.toFile()).redirectErrorStream(true).redirectOutput(log.toFile()).start();
                    if (process.waitFor() != 0) throw new IllegalStateException("Plugin creation failed.\n" + Files.readString(log));
                    if (!Files.isRegularFile(runtime) || !Files.isRegularFile(editor)) throw new IllegalStateException("Generated projects are missing.\n" + Files.readString(log));
                } catch (Exception error) { failure = error; }
            }

            @Override public void onSuccess() {
                try {
                    if (failure != null) throw failure;
                    if (project.isDisposed()) return;
                    LocalFileSystem.getInstance().refreshNioFiles(List.of(folder), true, true, null);
                    add(project, open.toAbsolutePath().normalize(), "/Plugins/" + area + "/", List.of(runtime, editor));
                } catch (Exception error) {
                    Messages.showErrorDialog(project, error.getMessage() + "\n\nIf files were generated, they remain under " + folder + ".", "New BrutalForge Plugin");
                } finally { creating.remove(workspace); }
            }

            @Override public void onThrowable(Throwable error) {
                creating.remove(workspace);
                if (!project.isDisposed()) Messages.showErrorDialog(project, error.toString(), "New BrutalForge Plugin");
            }
        }.queue();
    }

    /** Edits through the IDE document so unsaved or concurrent solution edits are kept. */
    private static void add(Project project, Path solution, String solutionFolder, List<Path> projects) throws Exception {
        var file = LocalFileSystem.getInstance().refreshAndFindFileByNioFile(solution);
        if (file == null) throw new IllegalStateException("Solution file disappeared: " + solution);
        var document = FileDocumentManager.getInstance().getDocument(file);
        if (document == null) throw new IllegalStateException("Cannot edit the solution: " + solution);
        var relative = projects.stream().map(p -> solution.getParent().relativize(p).toString().replace('\\', '/')).toList();
        String updated = SolutionLayout.addToFolder(document.getText(), solutionFolder, relative);
        WriteCommandAction.runWriteCommandAction(project, "Add plugin to " + solution.getFileName(), null, () -> {
            document.setText(updated);
            FileDocumentManager.getInstance().saveDocument(document);
        });
    }
}
