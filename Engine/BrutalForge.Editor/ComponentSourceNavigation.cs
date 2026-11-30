using System.Diagnostics;
using BrutalForge.Runtime.Scenes;
using Brutal.ImGuiApi;

namespace BrutalForge.Editor;

public sealed partial class EditorApp
{
    private void ComponentSourceMenu(string componentType)
    {
        if (ImGui.MenuItem("Open in IDE"u8))
        {
            Try(() => OpenComponentInIde(componentType));
        }
    }

    private void OpenComponentInIde(string componentType)
    {
        var builtin = BuiltinComponents.All.FirstOrDefault(item => item.Type == componentType);
        var typeName = builtin?.Class.Name ?? componentType.Split('.').Last();
        var root = new DirectoryInfo(project.Root);
        while (root.Parent != null && !Directory.EnumerateFiles(root.FullName, "*.sln*").Any())
        {
            root = root.Parent;
        }
        if (root.Parent == null)
        {
            root = new DirectoryInfo(project.Root);
        }
        var matches = FindComponentSources(root.FullName, typeName + ".cs").ToArray();
        if (matches.Length != 1)
        {
            throw new InvalidOperationException(matches.Length == 0
                ? $"Source file for {componentType} was not found in {root.FullName}."
                : $"Multiple source files match {componentType}: {string.Join(", ", matches)}");
        }
        var executable = FindSourceIdeExecutable();
        var start = new ProcessStartInfo(executable)
        {
            UseShellExecute = false,
            WorkingDirectory = root.FullName
        };
        start.ArgumentList.Add(matches[0]);
        Process.Start(start);
    }

    private void OpenProjectInIde()
    {
        var target = project.Root;
        if (userPreferences.SourceIde != "VS Code")
        {
            for (var directory = new DirectoryInfo(project.Root); directory != null; directory = directory.Parent)
            {
                var solutions = Directory.EnumerateFiles(directory.FullName)
                    .Where(file => Path.GetExtension(file).ToLowerInvariant() is ".slnx" or ".sln")
                    .Order(StringComparer.OrdinalIgnoreCase).ToArray();
                var solution = solutions.FirstOrDefault(file => Path.GetFileNameWithoutExtension(file)
                        .Equals(project.Name, StringComparison.OrdinalIgnoreCase))
                    ?? solutions.FirstOrDefault(file => Path.GetFileName(file).Equals("BrutalForge.slnx", StringComparison.OrdinalIgnoreCase))
                    ?? solutions.FirstOrDefault();
                if (solution != null)
                {
                    target = solution;
                    break;
                }
            }
        }
        var start = new ProcessStartInfo(FindSourceIdeExecutable())
        {
            UseShellExecute = false,
            WorkingDirectory = project.Root
        };
        start.ArgumentList.Add(target);
        Process.Start(start)?.Dispose();
    }

    private string FindSourceIdeExecutable()
    {
        if (!string.IsNullOrWhiteSpace(userPreferences.SourceIdeExecutable))
        {
            var path = Path.GetFullPath(Environment.ExpandEnvironmentVariables(userPreferences.SourceIdeExecutable));
            if (!File.Exists(path))
            {
                throw new FileNotFoundException("Configured IDE executable was not found. Update Project > Preferences > Source IDE.", path);
            }
            return path;
        }
        if (userPreferences.SourceIde == "Rider")
        {
            return FindRiderExecutable();
        }
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var programs = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        IEnumerable<string> candidates = userPreferences.SourceIde switch
        {
            "VS Code" => new[] { Path.Combine(local, "Programs", "Microsoft VS Code", "Code.exe"),
                Path.Combine(programs, "Microsoft VS Code", "Code.exe") },
            "Visual Studio" => Directory.Exists(Path.Combine(programs, "Microsoft Visual Studio"))
                ? Directory.EnumerateFiles(Path.Combine(programs, "Microsoft Visual Studio"), "devenv.exe", SearchOption.AllDirectories) : [],
            _ => []
        };
        var found = candidates.FirstOrDefault(File.Exists);
        return found ?? throw new FileNotFoundException("IDE was not found. Set its executable in Project > Preferences > Source IDE.");
    }

    private static string FindRiderExecutable()
    {
        // Prefer the running IDE so multiple installed versions do not open another instance.
        foreach (var process in Process.GetProcessesByName("rider64"))
        {
            using (process)
            {
                try
                {
                    if (process.MainModule?.FileName is { } path && File.Exists(path))
                    {
                        return path;
                    }
                }
                catch (Exception error) when (error is System.ComponentModel.Win32Exception or InvalidOperationException) { }
            }
        }
        var roots = new[]
        {
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "Rider"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "JetBrains", "Rider")
        };
        foreach (var root in roots)
        {
            var executable = Path.Combine(root, "bin", "rider64.exe");
            if (File.Exists(executable))
            {
                return executable;
            }
        }
        foreach (var directory in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator))
        {
            var executable = Path.Combine(directory, OperatingSystem.IsWindows() ? "rider64.exe" : "rider");
            if (File.Exists(executable))
            {
                return executable;
            }
        }
        throw new FileNotFoundException("Rider executable was not found. Set its executable in Project > Preferences > Source IDE.");
    }

    private static IEnumerable<string> FindComponentSources(string directory, string fileName)
    {
        foreach (var file in Directory.EnumerateFiles(directory, fileName))
        {
            yield return file;
        }
        foreach (var child in Directory.EnumerateDirectories(directory))
        {
            var name = Path.GetFileName(child);
            if (name.StartsWith('.') || name is "bin" or "obj" or "node_modules" or "artifacts")
            {
                continue;
            }
            foreach (var file in FindComponentSources(child, fileName))
            {
                yield return file;
            }
        }
    }
}
