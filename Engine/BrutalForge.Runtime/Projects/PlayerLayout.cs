using System.Reflection.PortableExecutable;

namespace BrutalForge.Runtime.Projects;

/// <summary>
/// The folder layout of a published player: the executable, managed assemblies and .NET host metadata
/// at the top, everything else in <c>&lt;name&gt;_Data</c>, native libraries in <c>&lt;name&gt;_Data/Plugins/x86_64</c>.
/// <see cref="EnginePaths.ContentRoot"/> and <see cref="NativeLibraryPaths"/> find them there.
/// </summary>
public static class PlayerLayout
{
    /// <summary>Name of the folder that holds a build's diagnostics (symbols, reports); never shipped.</summary>
    public const string DiagnosticsFolder = "DoNotIncludeWhenShipping";

    /// <summary>
    /// A build's diagnostics folder: <c>&lt;build&gt;_DoNotIncludeWhenShipping</c> beside the build folder, not inside it,
    /// so uploading the build folder (a SteamPipe content root) cannot carry it, not even as an empty folder.
    /// </summary>
    public static string DiagnosticsDirectory(string buildDirectory) =>
        Path.GetFullPath(buildDirectory).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + "_" + DiagnosticsFolder;

    /// <summary>Moves symbols (and an older in-build diagnostics folder) out of a build into its diagnostics folder.</summary>
    public static string MoveDiagnostics(string buildDirectory)
    {
        var diagnostics = DiagnosticsDirectory(buildDirectory);
        var inside = Path.Combine(buildDirectory, DiagnosticsFolder);
        if (Directory.Exists(inside))
            MoveDirectory(inside, diagnostics);
        foreach (var symbols in Directory.GetFiles(buildDirectory, "*.pdb"))
            MoveFile(symbols, Path.Combine(diagnostics, Path.GetFileName(symbols)));
        return diagnostics;
    }

    /// <summary>Moves a published player's content into its data folder. Safe to run again after more content is added.</summary>
    /// <returns>The data folder.</returns>
    public static string Arrange(string buildDirectory, string assemblyName, string runtimeIdentifier)
    {
        buildDirectory = Path.GetFullPath(buildDirectory);
        var dataName = assemblyName + EnginePaths.DataFolderSuffix;
        var data = Path.Combine(buildDirectory, dataName);
        var natives = Path.Combine(data, "Plugins", EnginePaths.NativeArchitectureFolder(Architecture(runtimeIdentifier)));
        var keep = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            assemblyName, assemblyName + ".exe", assemblyName + ".x86_64", assemblyName + ".app", dataName,
            assemblyName + ".deps.json", assemblyName + ".runtimeconfig.json",
        };
        MoveDiagnostics(buildDirectory);
        // Build-time scratch (the prefab preview bake's compile cache); players keep their caches in local app data.
        foreach (var cache in new[] { Path.Combine(buildDirectory, ".cache"), Path.Combine(data, ".cache") })
            if (Directory.Exists(cache))
                Directory.Delete(cache, true);
        foreach (var directory in Directory.GetDirectories(buildDirectory))
        {
            var name = Path.GetFileName(directory);
            if (!keep.Contains(name))
                MoveDirectory(directory, Path.Combine(data, name));
        }
        foreach (var file in Directory.GetFiles(buildDirectory))
        {
            var name = Path.GetFileName(file);
            // Managed assemblies the single-file host did not bundle must stay beside it to be found.
            if (keep.Contains(name) || IsManagedAssembly(file))
                continue;
            MoveFile(file, Path.Combine(IsNativeLibrary(file) ? natives : data, name));
        }
        return data;
    }

    private static System.Runtime.InteropServices.Architecture Architecture(string runtimeIdentifier) =>
        runtimeIdentifier.EndsWith("-arm64", StringComparison.OrdinalIgnoreCase) ? System.Runtime.InteropServices.Architecture.Arm64
        : runtimeIdentifier.EndsWith("-x86", StringComparison.OrdinalIgnoreCase) ? System.Runtime.InteropServices.Architecture.X86
        : System.Runtime.InteropServices.Architecture.X64;

    public static bool IsNativeLibrary(string file)
    {
        var name = Path.GetFileName(file);
        if (name.EndsWith(".dylib", StringComparison.OrdinalIgnoreCase) || System.Text.RegularExpressions.Regex.IsMatch(name, @"\.so(\.\d+)*$"))
            return true;
        return name.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) && !IsManagedAssembly(file);
    }

    public static bool IsManagedAssembly(string file)
    {
        if (!file.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
            return false;
        try
        {
            using var stream = File.OpenRead(file);
            using var reader = new PEReader(stream);
            return reader.HasMetadata;
        }
        catch (BadImageFormatException)
        {
            return false;
        }
    }

    private static void MoveFile(string source, string destination)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        File.Move(source, destination, true);
    }

    private static void MoveDirectory(string source, string destination)
    {
        if (!Directory.Exists(destination))
        {
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            Directory.Move(source, destination);
            return;
        }
        foreach (var file in Directory.GetFiles(source))
            MoveFile(file, Path.Combine(destination, Path.GetFileName(file)));
        foreach (var directory in Directory.GetDirectories(source))
            MoveDirectory(directory, Path.Combine(destination, Path.GetFileName(directory)));
        Directory.Delete(source, false);
    }
}
