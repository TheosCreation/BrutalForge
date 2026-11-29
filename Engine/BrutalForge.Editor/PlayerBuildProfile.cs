using System.Diagnostics;
using BrutalForge.Runtime.Projects;

namespace BrutalForge.Editor;

internal sealed record PlayerBuildProfile(string Id, string Name, string Script, string[] Arguments)
{
    public static PlayerBuildProfile[] Load(GameProject project) => GameProject.ReadDocument(project.FilePath).Child("build")?.Children("profile")
        .Select(profile => new PlayerBuildProfile(
            (string)profile.Property("id")!,
            (string)profile.Property("name")!,
            project.Resolve((string)profile.Property("script")!),
            profile.Children("argument").Select(argument => argument.Value).ToArray())).ToArray() ?? [];

    public string OutputDirectory(string parent, string runtimeIdentifier = "win-x64")
    {
        if (string.IsNullOrWhiteSpace(Id) || Id.Any(c => !char.IsAsciiLetterOrDigit(c) && c != '-'))
            throw new InvalidDataException("Build profile IDs must contain only letters, numbers and hyphens.");
        return Path.Combine(Path.GetFullPath(parent), Id + "-" + runtimeIdentifier + "-" + DateTime.Now.ToString("yyyyMMdd-HHmmss-fff"));
    }

    public ProcessStartInfo CreateStartInfo(GameProject project, string outputDirectory, string applicationIcon, string runtimeIdentifier = "win-x64")
    {
        if (!File.Exists(Script))
            throw new FileNotFoundException("The configured player build script is missing.", Script);
        var shell = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "PowerShell", "7", "pwsh.exe");
        var info = new ProcessStartInfo(File.Exists(shell) ? shell : "pwsh")
        {
            WorkingDirectory = project.Root,
            CreateNoWindow = true,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        foreach (var argument in new[] { "-NoProfile", "-File", Script, "-Project", project.FilePath, "-OutputDirectory", outputDirectory })
            info.ArgumentList.Add(argument);
        info.ArgumentList.Add("-RuntimeIdentifier");
        info.ArgumentList.Add(runtimeIdentifier);
        if (runtimeIdentifier == "win-x64")
        {
            info.ArgumentList.Add("-ApplicationIcon");
            info.ArgumentList.Add(applicationIcon);
        }
        foreach (var argument in Arguments)
            info.ArgumentList.Add(argument);
        return info;
    }
}
